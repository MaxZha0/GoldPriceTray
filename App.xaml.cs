using System.IO;
using System.Windows;
using System.Windows.Media.Animation;
using Application = System.Windows.Application;

namespace GoldPriceTray;

public partial class App : Application
{
    private readonly AppConfig _config = AppConfig.Load();
    private PriceService? _service;
    private TrayController? _tray;
    private BubbleWindow? _bubble;
    private MiniBarWindow? _mini;

    public App()
    {
        // 全局异常落盘：崩溃原因写入 %LOCALAPPDATA%\GoldPriceTray\crash.log，并拦截避免闪退
        DispatcherUnhandledException += (_, e) =>
        {
            LogCrash("Dispatcher", e.Exception);
            e.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogCrash("Task", e.Exception);
            e.SetObserved();
        };
    }

    private static void LogCrash(string source, Exception ex)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GoldPriceTray");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}]\r\n{ex}\r\n\r\n");
        }
        catch
        {
            // 日志失败时不再抛出
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppDomain.CurrentDomain.UnhandledException += (_, e2) =>
        {
            if (e2.ExceptionObject is Exception ex) LogCrash("AppDomain", ex);
        };

        _service = new PriceService();
        _mini = new MiniBarWindow(SwitchToBubble);
        _bubble = new BubbleWindow();
        _bubble.SetAnchor(_mini);
        _bubble.SetSwitchCallback(SwitchToMini);
        _tray = new TrayController(
            toggleView: ToggleView,
            refresh: () => _ = _service.RefreshNowAsync(),
            exit: ExitApp,
            _config,
            onDisplayChanged: ApplyDisplayConfig);

        _service.QuoteUpdated += q => Dispatcher.Invoke(() =>
        {
            _tray.UpdateQuote(q);
            _mini.UpdateQuote(q);
            _bubble.UpdateQuote(q);
        });

        ApplyDisplayConfig(); // 启动时按配置显隐品种
        _service.Start();

        // 启动时为最小化状态：只显示迷你字样条
        _mini.PositionBottomRight();
        _mini.Show();

        // 预热气泡窗口：提前创建 HWND 与完成首次布局，避免首次展开时动画起点卡顿
        _bubble.PositionBottomRight();
        _bubble.Show();
        _bubble.Hide();
    }

    private void ApplyDisplayConfig()
    {
        _bubble?.ApplyVisibility(_config.ShowGold, _config.ShowSilver);
        _mini?.ApplyVisibility(_config.ShowGold, _config.ShowSilver);
    }

    /// <summary>托盘左键/菜单：在气泡与字样条之间切换。</summary>
    private void ToggleView()
    {
        if (_bubble is { IsVisible: true }) SwitchToMini();
        else SwitchToBubble();
    }

    /// <summary>字样条单击 → 展开气泡：以右下角为共享锚点，气泡从字样条尺寸原地长大。</summary>
    private void SwitchToBubble()
    {
        if (_bubble is null || _mini is null || _bubble.IsVisible) return;

        _bubble.PositionBottomRight(); // 目标位置：与字样条右下角重合
        double bh = _bubble.ActualHeight > 1 ? _bubble.ActualHeight : 120;
        double sx = _mini.ActualWidth / _bubble.Width;  // 起始缩放 = 字样条尺寸 / 气泡尺寸
        double sy = _mini.ActualHeight / bh;

        FadeOutThenHide(_mini);
        _bubble.Show();
        _bubble.BeginAnimation(Window.OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        _bubble.PlayScaleAnimation(sx, sy, 1, 1, finished: () =>
        {
            _bubble.PositionBottomRight(); // 用实际高度重新对齐右下角
        });
    }

    /// <summary>气泡单击 → 缩回字样条：气泡向右下角收缩成字样条尺寸，字样条在收缩终点淡入。</summary>
    private void SwitchToMini()
    {
        if (_bubble is null || _mini is null || _mini.IsVisible) return;

        double toL, toT;
        if (_bubble.ActualHeight > 1 && _mini.ActualWidth > 1)
        {
            toL = _bubble.Left + _bubble.ActualWidth - _mini.ActualWidth; // 右缘对齐气泡
            toT = _bubble.Top + _bubble.ActualHeight - _mini.ActualHeight; // 底缘对齐气泡
        }
        else
        {
            _mini.PositionBottomRight();
            toL = _mini.Left;
            toT = _mini.Top;
        }

        double bw = _bubble.Width;
        double bh = _bubble.ActualHeight > 1 ? _bubble.ActualHeight : 120;
        double sx = _mini.ActualWidth / bw;
        double sy = _mini.ActualHeight / bh;

        // 气泡：向右下角收缩 + 整体淡出（同步 220ms），结束时隐藏
        _bubble.PlayScaleAnimation(1, 1, sx, sy, finished: () => _bubble.Hide());
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new QuadraticEase(),
        };
        fade.Completed += (_, _) =>
        {
            _bubble.BeginAnimation(Window.OpacityProperty, null);
            _bubble.Opacity = 1;
        };
        _bubble.BeginAnimation(Window.OpacityProperty, fade);

        // 字样条在收缩终点（右下角重合处）淡入，稍延迟让收缩过程先可见
        _mini.Left = toL;
        _mini.Top = toT;
        _mini.Opacity = 0;
        _mini.Show();
        _mini.BeginAnimation(Window.OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)) { BeginTime = TimeSpan.FromMilliseconds(90) });
    }

    /// <summary>淡出窗口并在动画结束后隐藏（恢复透明度，避免下次显示时不可见）。</summary>
    private static void FadeOutThenHide(Window w)
    {
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120));
        fade.Completed += (_, _) =>
        {
            w.Hide();
            w.BeginAnimation(Window.OpacityProperty, null);
            w.Opacity = 1;
        };
        w.BeginAnimation(Window.OpacityProperty, fade);
    }

    private void ExitApp()
    {
        _tray?.Dispose();
        _service?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _service?.Dispose();
        base.OnExit(e);
    }
}
