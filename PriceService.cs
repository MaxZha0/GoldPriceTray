using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Web.Script.Serialization;

namespace GoldPriceTray;

/// <summary>
/// 一条行情快照。Error 非 null 表示本次抓取失败（Price 无效）。
/// SilverPrice 为 null 表示白银本次未取到。
/// Change/ChangePct 较当日记录（托盘用）；TickChange 较上一次刷新（气泡用），首次刷新为 null。
/// Fails 为连续抓取失败次数（成功时为 0）。
/// </summary>
public sealed class GoldQuote
{
    public double Price { get; }
    public double Change { get; }
    public double ChangePct { get; }
    public DateTime UpdateTimeLocal { get; }
    public double PricePerGramCny { get; }   // 人民币/克，0 表示汇率未取到
    public double UsdCny { get; }
    public double? TickChange { get; }
    public double? SilverPrice { get; }      // 白银现价（美元/盎司）
    public double SilverPerGramCny { get; }  // 白银人民币/克
    public double? SilverTickChange { get; }
    public int Fails { get; }
    public string? Error { get; }

    public GoldQuote(
        double price, double change, double changePct, DateTime updateTimeLocal,
        double pricePerGramCny, double usdCny, double? tickChange,
        double? silverPrice, double silverPerGramCny, double? silverTickChange,
        int fails, string? error)
    {
        Price = price;
        Change = change;
        ChangePct = changePct;
        UpdateTimeLocal = updateTimeLocal;
        PricePerGramCny = pricePerGramCny;
        UsdCny = usdCny;
        TickChange = tickChange;
        SilverPrice = silverPrice;
        SilverPerGramCny = silverPerGramCny;
        SilverTickChange = silverTickChange;
        Fails = fails;
        Error = error;
    }
}

/// <summary>
/// 每 30 秒轮询 gold-api.com 的现货金价（XAU/USD，免 key），
/// 每 12 小时刷新一次美元兑人民币汇率（frankfurter.dev，欧洲央行日频）。
/// 托盘涨跌幅的基准 = 当日程序首次成功抓到的价格（持久化到本地，跨日重置）。
/// </summary>
public sealed class PriceService : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FxInterval = TimeSpan.FromHours(12);
    private const string ApiUrl = "https://api.gold-api.com/price/XAU";
    private const string SilverApiUrl = "https://api.gold-api.com/price/XAG";
    private const string FxApiUrl = "https://api.frankfurter.dev/v1/latest?base=USD&symbols=CNY";
    private const string CorpProxy = "http://proxy.hk.hihonor.com:8080";
    private const double GramPerOz = 31.1034768;

    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    private HttpClient _httpDirect;   // 系统默认（跟随系统代理）
    private HttpClient _httpViaProxy; // 显式公司代理兜底
    private bool _preferProxy;                 // 记住上次成功走的路径
    private readonly CancellationTokenSource _cts = new();
    private readonly string _statePath;
    private DateTime _openDate;
    private double _openPrice;
    private double? _prevGoldPrice;    // 上一次刷新价（气泡 TickChange 基准）
    private double? _prevSilverPrice;
    private int _failCount;            // 连续抓取失败次数，成功即清零
    private double _usdCny; // 0 表示尚未取到
    private int _busy;

    /// <summary>后台线程触发，订阅方需自行切回 UI 线程。</summary>
    public event Action<GoldQuote>? QuoteUpdated;

    public PriceService()
    {
        _httpDirect = CreateHttpClient(viaProxy: false);
        _httpViaProxy = CreateHttpClient(viaProxy: true);

        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GoldPriceTray");
        Directory.CreateDirectory(dir);
        _statePath = Path.Combine(dir, "state.json");
        LoadState();
    }

    private static HttpClient CreateHttpClient(bool viaProxy)
    {
        var client = viaProxy
            ? new HttpClient(new HttpClientHandler
            {
                Proxy = new WebProxy(CorpProxy),
                UseProxy = true,
            })
            : new HttpClient();
        client.Timeout = TimeSpan.FromSeconds(10);
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) GoldPriceTray/1.0");
        return client;
    }

    /// <summary>
    /// 自愈：长时间运行后连接池/系统代理解析可能失效，
    /// 连续失败达到阈值时重建 HttpClient 丢弃旧的连接池。
    /// </summary>
    private void RecreateHttpClients()
    {
        LogNet("连续失败过多，重建 HTTP 连接池");
        try { _httpDirect.Dispose(); } catch { /* 忽略 */ }
        try { _httpViaProxy.Dispose(); } catch { /* 忽略 */ }
        _httpDirect = CreateHttpClient(viaProxy: false);
        _httpViaProxy = CreateHttpClient(viaProxy: true);
    }

    public void Start()
    {
        Task.Run(() => LoopAsync(_cts.Token));
        Task.Run(() => LoopFxAsync(_cts.Token));
    }

    public async Task RefreshNowAsync()
    {
        await Task.Yield(); // 避免在 UI 线程同步等网络
        await FetchOnceAsync(_cts.Token);
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await FetchOnceAsync(ct);
            try { await Task.Delay(PollInterval, ct); }
            catch (TaskCanceledException) { break; }
        }
    }

    // 汇率是日频数据，12 小时刷新一次足够
    private async Task LoopFxAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await FetchFxOnceAsync(ct);
            try { await Task.Delay(FxInterval, ct); }
            catch (TaskCanceledException) { break; }
        }
    }

    private async Task FetchFxOnceAsync(CancellationToken ct)
    {
        foreach (var (client, _) in OrderedClients())
        {
            try
            {
                var json = await GetStringAsync(client, FxApiUrl, ct);
                var root = ParseJson(json);
                if (root.TryGetValue("rates", out var ratesObj)
                    && ratesObj is Dictionary<string, object> rates
                    && rates.TryGetValue("CNY", out var cny))
                {
                    _usdCny = ToDouble(cny);
                    return;
                }
            }
            catch
            {
                // 换下一条路径；都失败则沿用旧汇率
            }
        }
    }

    private async Task FetchOnceAsync(CancellationToken ct)
    {
        // 防止手动刷新与定时轮询并发
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            // 连续失败 10 的倍数时重建连接池自愈
            if (_failCount > 0 && _failCount % 10 == 0)
                RecreateHttpClients();

            Exception? lastEx = null;
            // 先走上次成功的路径，失败则换另一条（系统代理 vs 显式公司代理）
            foreach (var (client, viaProxy) in OrderedClients())
            {
                try
                {
                    var json = await GetStringAsync(client, ApiUrl, ct);
                    LogNet($"OK ${ParsePrice(json):F2}（{(viaProxy ? "代理路径" : "系统路径")}）");
                    PublishQuote(json, await FetchSilverAsync(ct));
                    _preferProxy = viaProxy;
                    return;
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                }
            }

            _failCount++;
            var msg = lastEx?.Message ?? "未知错误";
            if (msg.Length > 60) msg = msg.Substring(0, 60);
            LogNet($"FAIL #{_failCount}: {msg}");
            QuoteUpdated?.Invoke(new GoldQuote(0, 0, 0, DateTime.Now, 0, _usdCny, null, null, 0, null, _failCount, msg));
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    /// <summary>抓取结果落盘 %LOCALAPPDATA%\GoldPriceTray\net.log，超过 512KB 自动清空重写。</summary>
    private void LogNet(string msg)
    {
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GoldPriceTray", "net.log");
            if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024)
                File.WriteAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] (日志超限，重新开始)\r\n");
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}\r\n");
        }
        catch
        {
            // 日志失败不影响主流程
        }
    }

    private IEnumerable<(HttpClient Client, bool ViaProxy)> OrderedClients() =>
        _preferProxy
            ? new[] { (_httpViaProxy, true), (_httpDirect, false) }
            : new[] { (_httpDirect, false), (_httpViaProxy, true) };

    // 白银尽力抓取，失败不阻塞黄金展示（返回 null）
    private async Task<double?> FetchSilverAsync(CancellationToken ct)
    {
        foreach (var (client, _) in OrderedClients())
        {
            try
            {
                var json = await GetStringAsync(client, SilverApiUrl, ct);
                return ParsePrice(json);
            }
            catch
            {
                // 换下一条路径
            }
        }
        return null;
    }

    // net48 的 HttpClient 没有带 CancellationToken 的 GetStringAsync 重载，用 GetAsync 封装
    private static async Task<string> GetStringAsync(HttpClient client, string url, CancellationToken ct)
    {
        using (var response = await client.GetAsync(url, ct))
        {
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync();
        }
    }

    private static Dictionary<string, object> ParseJson(string json) =>
        Json.Deserialize<Dictionary<string, object>>(json);

    private static double ToDouble(object value) =>
        Convert.ToDouble(value, CultureInfo.InvariantCulture);

    private static double ParsePrice(string json) =>
        ToDouble(ParseJson(json)["price"]);

    private void PublishQuote(string json, double? silverPrice)
    {
        var obj = ParseJson(json);
        double price = ToDouble(obj["price"]);

        var utc = DateTime.UtcNow;
        try
        {
            if (obj.TryGetValue("updatedAt", out var ua)
                && ua is string uaStr
                && DateTime.TryParse(uaStr, out var t))
                utc = t;
        }
        catch
        {
            // 时间解析失败不影响价格
        }

        EnsureOpenForToday(price);
        double chg = price - _openPrice;
        double perGramCny = _usdCny > 0 ? price / GramPerOz * _usdCny : 0;
        double? tick = _prevGoldPrice is { } p ? price - p : null;
        _prevGoldPrice = price;

        double? sTick = null;
        double sCny = 0;
        if (silverPrice is { } s)
        {
            sTick = _prevSilverPrice is { } sp ? s - sp : null;
            _prevSilverPrice = s;
            sCny = _usdCny > 0 ? s / GramPerOz * _usdCny : 0;
        }

        _failCount = 0;
        QuoteUpdated?.Invoke(new GoldQuote(
            price, chg, _openPrice > 0 ? chg / _openPrice * 100 : 0,
            utc.ToLocalTime(), perGramCny, _usdCny, tick,
            silverPrice, sCny, sTick, 0, null));
    }

    private void EnsureOpenForToday(double price)
    {
        var today = DateTime.Today;
        if (_openDate == today && _openPrice > 0) return;
        _openDate = today;
        _openPrice = price;
        SaveState();
    }

    private void LoadState()
    {
        try
        {
            if (!File.Exists(_statePath)) return;
            var root = ParseJson(File.ReadAllText(_statePath));
            if (root.TryGetValue("date", out var dateObj)
                && dateObj is string dateStr
                && DateTime.TryParse(dateStr, out var d))
                _openDate = d.Date;
            if (root.TryGetValue("open", out var openObj))
                _openPrice = ToDouble(openObj);
        }
        catch
        {
            // 缓存损坏则忽略，下次成功抓取时重建
            _openDate = default;
            _openPrice = 0;
        }
    }

    private void SaveState()
    {
        try
        {
            var payload = Json.Serialize(new Dictionary<string, object>
            {
                { "date", _openDate.ToString("yyyy-MM-dd") },
                { "open", _openPrice },
            });
            File.WriteAllText(_statePath, payload);
        }
        catch
        {
            // 写缓存失败不影响主流程
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
        _httpDirect.Dispose();
        _httpViaProxy.Dispose();
        GC.SuppressFinalize(this);
    }
}