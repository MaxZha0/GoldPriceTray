using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace GoldPriceTray;

public partial class BubbleWindow : Window
{
    // 涨跌配色（国内习惯：红涨绿跌）
    private static readonly SolidColorBrush UpBrush = new(Color.FromRgb(0xEF, 0x53, 0x50));
    private static readonly SolidColorBrush DownBrush = new(Color.FromRgb(0x4C, 0xAF, 0x50));
    private static readonly SolidColorBrush ErrorBrush = new(Color.FromRgb(0xEF, 0x53, 0x50));
    private static readonly SolidColorBrush FlatBrush = new(Color.FromRgb(0x99, 0x99, 0x99));
    private static readonly SolidColorBrush GoldBrush = new(Color.FromRgb(0xFF, 0xD5, 0x4A));
    private static readonly SolidColorBrush SilverBrush = new(Color.FromRgb(0xD8, 0xDC, 0xE2));

    // 连续失败达到该次数后，该项显示 ------（不再保留旧价格）
    private const int ShowDashesAfterFails = 5;

    private Window? _anchor; // 迷你字样条：气泡停靠与共享右下角锚点
    private Action? _onSwitch; // 单击（非拖动）时切回迷你字样条
    private Point _downScreenPos;
    private bool _movedByUser; // 用户手动拖动过则不再自动贴角
    private bool _showGold = true;
    private bool _showSilver = true;
    private bool _hasSilverData;
    private GoldQuote? _lastQuote;

    public BubbleWindow()
    {
        InitializeComponent();
        PositionBottomRight();
        // 窗口高度自适应（SizeToContent），渲染完成后重新停靠一次以对准底部
        ContentRendered += (_, _) => PositionBottomRight();
        // 内容变化导致高度变化时（如切换白银显隐），保持右下角贴角
        SizeChanged += (_, _) => { if (!_movedByUser) PositionBottomRight(); };
    }

    /// <summary>设置锚点窗口：气泡展开时停靠在锚点正上方。</summary>
    public void SetAnchor(Window anchor) => _anchor = anchor;

    /// <summary>设置单击切换回调（切回迷你字样条）。</summary>
    public void SetSwitchCallback(Action onSwitch) => _onSwitch = onSwitch;

    /// <summary>停靠：优先与锚点（字样条）右下角重合，否则屏幕右下角（工作区，避开任务栏）。</summary>
    public void PositionBottomRight()
    {
        var wa = SystemParameters.WorkArea;
        var h = ActualHeight > 1 ? ActualHeight : 120;
        if (_anchor is { } a && a.ActualHeight > 1)
        {
            Left = a.Left + a.ActualWidth - Width;
            Top = a.Top + a.ActualHeight - h;
        }
        else
        {
            Left = wa.Right - Width - 8;
            Top = wa.Bottom - h - 8;
        }
    }

    /// <summary>按托盘菜单勾选的品种显隐对应区块。</summary>
    public void ApplyVisibility(bool showGold, bool showSilver)
    {
        _showGold = showGold;
        _showSilver = showSilver;
        if (_lastQuote is not null) UpdateQuote(_lastQuote);
    }

    /// <summary>
    /// 以 RootBorder（窗口内容根元素）右下角为锚点的缩放动画——共享元素变形的核心。
    /// Window 本身的 RenderTransform 对顶层窗口不可靠，故作用在内部根元素上。
    /// </summary>
    public void PlayScaleAnimation(double fromSx, double fromSy, double toSx, double toSy, Action? finished)
    {
        var st = new ScaleTransform(fromSx, fromSy);
        RootBorder.RenderTransformOrigin = new Point(1, 1);
        RootBorder.RenderTransform = st;

        var dur = TimeSpan.FromMilliseconds(220);
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        var ax = new DoubleAnimation(fromSx, toSx, dur) { EasingFunction = ease };
        var ay = new DoubleAnimation(fromSy, toSy, dur) { EasingFunction = ease };
        ay.Completed += (_, _) =>
        {
            RootBorder.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            RootBorder.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            RootBorder.RenderTransform = null;
            finished?.Invoke();
        };
        st.BeginAnimation(ScaleTransform.ScaleXProperty, ax);
        st.BeginAnimation(ScaleTransform.ScaleYProperty, ay);
    }

    public void UpdateQuote(GoldQuote q)
    {
        _lastQuote = q;

        if (q.Error is not null)
        {
            UpdateGoldError(q);
            UpdateSilverError(q);
            return;
        }

        UpdateGoldSection(q);
        UpdateSilverSection(q);
    }

    private void UpdateGoldError(GoldQuote q)
    {
        if (!_showGold) return;

        if (q.Fails >= ShowDashesAfterFails)
        {
            // 连续失败过久：放弃旧数据，显示 ------
            CnyText.Text = "------";
            CnyText.Foreground = FlatBrush;
            CnyText.Visibility = Visibility.Visible;
            ChangeText.Visibility = Visibility.Collapsed;
            PriceText.Visibility = Visibility.Collapsed;
            return;
        }

        // 短暂失败：保留上次数字，涨跌位显示错误状态
        ChangeText.Text = "更新失败";
        ChangeText.Foreground = ErrorBrush;
        ChangeText.Visibility = Visibility.Visible;
    }

    private void UpdateSilverError(GoldQuote q)
    {
        if (!_showSilver || !_hasSilverData) return;

        if (q.Fails >= ShowDashesAfterFails)
        {
            SilverCnyText.Text = "------";
            SilverCnyText.Foreground = FlatBrush;
            SilverCnyText.Visibility = Visibility.Visible;
            SilverChangeText.Visibility = Visibility.Collapsed;
            SilverText.Visibility = Visibility.Collapsed;
            return;
        }

        SilverChangeText.Text = "更新失败";
        SilverChangeText.Foreground = ErrorBrush;
        SilverChangeText.Visibility = Visibility.Visible;
    }

    private void UpdateGoldSection(GoldQuote q)
    {
        if (!_showGold)
        {
            CnyText.Visibility = Visibility.Collapsed;
            ChangeText.Visibility = Visibility.Collapsed;
            PriceText.Visibility = Visibility.Collapsed;
            return;
        }

        CnyText.Text = $"¥ {q.PricePerGramCny:F1}";
        CnyText.Foreground = GoldBrush;
        CnyText.Visibility = q.PricePerGramCny > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (q.TickChange is { } t)
        {
            var arrow = t > 0 ? "▲" : t < 0 ? "▼" : "—";
            ChangeText.Text = $"{arrow} {Math.Abs(t):F2}";
            ChangeText.Foreground = t > 0 ? UpBrush : t < 0 ? DownBrush : FlatBrush;
            ChangeText.Visibility = Visibility.Visible;
        }
        else
        {
            ChangeText.Visibility = Visibility.Collapsed; // 首次刷新无对比基准
        }

        PriceText.Text = q.UsdCny > 0
            ? $"$ {q.Price:N2}（汇率 {q.UsdCny:0.0000}）"
            : $"$ {q.Price:N2}";
        PriceText.Visibility = Visibility.Visible;
    }

    private void UpdateSilverSection(GoldQuote q)
    {
        if (!_showSilver || q.SilverPrice is not { } silver)
        {
            HideSilverSection();
            return;
        }

        _hasSilverData = true;

        SilverCnyText.Text = $"¥ {q.SilverPerGramCny:F2}";
        SilverCnyText.Foreground = SilverBrush;
        SilverCnyText.Visibility = q.SilverPerGramCny > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (q.SilverTickChange is { } t)
        {
            var sArrow = t > 0 ? "▲" : t < 0 ? "▼" : "—";
            SilverChangeText.Text = $"{sArrow} {Math.Abs(t):F2}";
            SilverChangeText.Foreground = t > 0 ? UpBrush : t < 0 ? DownBrush : FlatBrush;
            SilverChangeText.Visibility = Visibility.Visible;
        }
        else
        {
            SilverChangeText.Visibility = Visibility.Collapsed;
        }

        SilverText.Text = q.UsdCny > 0
            ? $"$ {silver:N2}（汇率 {q.UsdCny:0.0000}）"
            : $"$ {silver:N2}";
        SilverText.Visibility = Visibility.Visible;
    }

    private void HideSilverSection()
    {
        SilverCnyText.Visibility = Visibility.Collapsed;
        SilverChangeText.Visibility = Visibility.Collapsed;
        SilverText.Visibility = Visibility.Collapsed;
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        _downScreenPos = PointToScreen(e.GetPosition(this));
        try { DragMove(); }
        catch (InvalidOperationException) { /* 已释放鼠标 */ }

        // 拖动距离极小视为单击：切回迷你字样条；否则标记为用户手动定位
        var p = System.Windows.Forms.Cursor.Position;
        var dx = p.X - _downScreenPos.X;
        var dy = p.Y - _downScreenPos.Y;
        if (dx * dx + dy * dy < 16)
        {
            _onSwitch?.Invoke();
        }
        else
        {
            _movedByUser = true;
        }
    }
}
