using System.Reflection;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GoldPriceTray;

/// <summary>
/// 托盘图标：使用固定 app.ico（大号金黄色 Au + 厚描边，透明底），
/// 悬停提示显示价格。左键切换气泡，右键出菜单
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
            Icon = LoadAppIcon(), // 固定图标：app.ico（金色 Au 厚描边，透明底）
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

    /// <summary>从内嵌资源加载 app.ico，按系统小图标尺寸选取对应帧；失败则退回 exe 关联图标。</summary>
    private static Icon LoadAppIcon()
    {
        using (var stream = Assembly.GetExecutingAssembly()
                   .GetManifestResourceStream("GoldPriceTray.app.ico"))
        {
            if (stream is not null)
                return new Icon(stream, SystemInformation.SmallIconSize);
        }

        var exe = Assembly.GetEntryAssembly()?.Location;
        if (!string.IsNullOrEmpty(exe))
        {
            var icon = Icon.ExtractAssociatedIcon(exe);
            if (icon is not null) return icon;
        }
        return (Icon)SystemIcons.Application.Clone();
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Icon?.Dispose();
        _icon.Dispose();
    }
}
