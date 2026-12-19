using System.Reflection;
using System.Runtime.InteropServices;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GoldPriceTray;

/// <summary>
/// 托盘图标：图标本身实时绘制当前价格整数位，
/// 悬停提示显示完整价格与涨跌幅。左键切换气泡，右键出菜单
/// （显示品种勾选、开机启动勾选、退出）。
/// </summary>
public sealed class TrayController : IDisposable
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "GoldPriceTray";

    private const int ShowDashesAfterFails = 5; // 与字样条/气泡一致：连续失败 5 次显示 ------

    private readonly NotifyIcon _icon;
    private readonly Action _toggleView;
    private readonly AppConfig _config;
    private readonly Action _onDisplayChanged;

    public TrayController(Action toggleView, Action refresh, Action exit,
        AppConfig config, Action onDisplayChanged)
    {
        _toggleView = toggleView;
        _config = config;
        _onDisplayChanged = onDisplayChanged;

        _icon = new NotifyIcon
        {
            Icon = MakeIcon("Au"), // 静态图标：深色圆底 + 金色「Au」，不随行情重绘
            Text = "正在获取金价…",
            Visible = true,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) toggleView(); };

        var menu = new ContextMenuStrip();
        menu.Items.Add("切换大小显示", null, (_, _) => toggleView());
        menu.Items.Add("立即刷新", null, (_, _) => refresh());
        menu.Items.Add(new ToolStripSeparator());

        // 显示品种勾选（至少保留一项）
        var miGold = new ToolStripMenuItem("显示黄金") { CheckOnClick = true, Checked = config.ShowGold };
        var miSilver = new ToolStripMenuItem("显示白银") { CheckOnClick = true, Checked = config.ShowSilver };
        miGold.CheckedChanged += (_, _) => OnVarietyChecked(miGold, miSilver, g => config.ShowGold = g);
        miSilver.CheckedChanged += (_, _) => OnVarietyChecked(miSilver, miGold, s => config.ShowSilver = s);
        menu.Items.AddRange(new ToolStripItem[] { miGold, miSilver });
        menu.Items.Add(new ToolStripSeparator());

        // 开机启动（HKCU Run 键）
        var miAutoStart = new ToolStripMenuItem("开机启动") { CheckOnClick = true, Checked = IsAutoStart() };
        miAutoStart.CheckedChanged += (_, _) => SetAutoStart(miAutoStart.Checked);
        menu.Items.Add(miAutoStart);

        menu.Items.Add("退出", null, (_, _) => exit());
        _icon.ContextMenuStrip = menu;
    }

    private void OnVarietyChecked(ToolStripMenuItem changed, ToolStripMenuItem other, Action<bool> apply)
    {
        // 至少保留一个品种
        if (!changed.Checked && !other.Checked)
        {
            changed.Checked = true; // 再次触发本事件并保存
            return;
        }
        apply(changed.Checked);
        _config.Save();
        _onDisplayChanged();
    }

    private static bool IsAutoStart()
    {
        try
        {
            return Registry.GetValue(
                $"HKEY_CURRENT_USER\\{RunKeyPath}", RunValueName, null) is not null;
        }
        catch
        {
            return false;
        }
    }

    private static void SetAutoStart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (key is null) return;
            if (enable)
            {
                // net48 没有 Environment.ProcessPath，用入口程序集位置获取 exe 路径
                var exe = Assembly.GetEntryAssembly()?.Location;
                if (string.IsNullOrEmpty(exe)) return;
                key.SetValue(RunValueName, $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(RunValueName, false);
            }
        }
        catch
        {
            // 注册表操作失败不影响主流程
        }
    }

    public void UpdateQuote(GoldQuote q)
    {
        // 悬停提示与迷你字样条内容一致
        if (q.Error is not null && q.Fails >= ShowDashesAfterFails)
        {
            _icon.Text = BuildDashes();
            return;
        }
        if (q.Error is not null)
        {
            _icon.Text = "更新失败，重试中…";
            return;
        }

        // NotifyIcon.Text 上限 63 字符，两段价格足够
        var parts = new List<string>();
        if (_config.ShowGold)
            parts.Add(q.PricePerGramCny > 0 ? $"¥{q.PricePerGramCny:F1}" : $"${q.Price:N0}");
        if (_config.ShowSilver && q.SilverPrice is not null)
            parts.Add(q.SilverPerGramCny > 0 ? $"¥{q.SilverPerGramCny:F2}" : $"${q.SilverPrice:N2}");
        _icon.Text = string.Join(" ｜ ", parts);
    }

    private string BuildDashes()
    {
        var parts = new List<string>();
        if (_config.ShowGold) parts.Add("------");
        if (_config.ShowSilver) parts.Add("------");
        return string.Join(" ｜ ", parts);
    }

    /// <summary>动态把价格整数位画进 16x16 托盘图标（深色底 + 金色字）。</summary>
    private static Icon MakeIcon(string digits)
    {
        if (digits.Length > 4) digits = digits.Substring(0, 4);

        using var bmp = new Bitmap(16, 16);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            using (var bg = new SolidBrush(Color.FromArgb(235, 27, 36, 49)))
                g.FillEllipse(bg, 0, 0, 15, 15);

            // 自适应字号：保证文字不超出圆面
            float size = 9f;
            while (size > 5f)
            {
                using var probe = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel);
                if (g.MeasureString(digits, probe).Width <= 13.5f) break;
                size -= 0.5f;
            }

            using var fg = new SolidBrush(Color.FromArgb(255, 255, 213, 74));
            var sf = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
            };
            using var font = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel);
            g.DrawString(digits, font, fg, 8, 8, sf);
        }

        var hIcon = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(hIcon).Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Icon?.Dispose();
        _icon.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
