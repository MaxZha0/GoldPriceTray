using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace GoldPriceTray;

/// <summary>
/// 迷你字样条：贴在任务栏右下角的超小行情条（托盘不支持显示文字的替代方案）。
/// 左键点击展开/收起完整气泡；可拖动换位置；数据规则与气泡一致（连续 5 次失败显示 ------）。
/// </summary>
public partial class MiniBarWindow : Window
{
    private static readonly SolidColorBrush UpBrush = new(Color.FromRgb(0xEF, 0x53, 0x50));
    private static readonly SolidColorBrush DownBrush = new(Color.FromRgb(0x4C, 0xAF, 0x50));
    private static readonly SolidColorBrush FlatBrush = new(Color.FromRgb(0x99, 0x99, 0x99));
    private static readonly SolidColorBrush GoldBrush = new(Color.FromRgb(0xFF, 0xD5, 0x4A));
    private static readonly SolidColorBrush SilverBrush = new(Color.FromRgb(0xD8, 0xDC, 0xE2));

    private const int ShowDashesAfterFails = 5;

    private readonly Action _toggleBubble;
    private bool _showGold = true;
    private bool _showSilver = true;
    private bool _movedByUser; // 用户手动拖动过则不再自动贴角
    private GoldQuote? _lastQuote;
    private Point _downScreenPos;

    public MiniBarWindow(Action toggleBubble)
    {
        InitializeComponent();
        _toggleBubble = toggleBubble;
        PositionBottomRight();
        ContentRendered += (_, _) => PositionBottomRight();
        // 内容变化导致框尺寸变化时（如切换白银显隐），保持右下角贴角
        SizeChanged += (_, _) => { if (!_movedByUser) PositionBottomRight(); };
    }

    public void PositionBottomRight()
    {
        var wa = SystemParameters.WorkArea;
        // 以框右下角实际渲染尺寸定位；首次渲染前用估算值兜底
        var w = ActualWidth > 1 ? ActualWidth : 150;
        var h = ActualHeight > 1 ? ActualHeight : 26;
        Left = wa.Right - w - 8;
        Top = wa.Bottom - h - 8;
    }

    public void ApplyVisibility(bool showGold, bool showSilver)
    {
        _showGold = showGold;
        _showSilver = showSilver;
        if (_lastQuote is not null) UpdateQuote(_lastQuote);
    }

    public void UpdateQuote(GoldQuote q)
    {
        _lastQuote = q;

        // 连续失败过久：显示 ------
        if (q.Error is not null && q.Fails >= ShowDashesAfterFails)
        {
            GoldPriceText.Text = "------";
            GoldPriceText.Foreground = FlatBrush;
            SilverPriceText.Text = "------";
            SilverPriceText.Foreground = FlatBrush;
            return;
        }

        // 黄金段（只显示价格，不显示涨幅）
        if (_showGold && q.Error is null)
        {
            GoldPriceText.Text = q.PricePerGramCny > 0
                ? $"¥{q.PricePerGramCny:F1}"
                : $"${q.Price:N0}";
            GoldPriceText.Foreground = GoldBrush;
        }
        else if (q.Error is null)
        {
            HideGoldSection();
        }
        // 短暂失败保留原样，不动

        // 白银段
        if (_showSilver && q.Error is null && q.SilverPrice is { } silver)
        {
            SepText.Visibility = Visibility.Visible;
            SilverPriceText.Visibility = Visibility.Visible;
            SilverPriceText.Text = q.SilverPerGramCny > 0
                ? $"¥{q.SilverPerGramCny:F2}"
                : $"${silver:N2}";
            SilverPriceText.Foreground = SilverBrush;
        }
        else if (q.Error is null)
        {
            HideSilverSection();
        }
    }

    private void HideGoldSection()
    {
        GoldPriceText.Text = "";
    }

    private void HideSilverSection()
    {
        SepText.Visibility = Visibility.Collapsed;
        SilverPriceText.Text = "";
        SilverPriceText.Visibility = Visibility.Collapsed;
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        _downScreenPos = PointToScreen(e.GetPosition(this));
        try { DragMove(); }
        catch (InvalidOperationException) { /* 已释放鼠标 */ }

        // 拖动距离极小视为点击：切换完整气泡；否则标记为用户手动定位
        var p = System.Windows.Forms.Cursor.Position;
        var dx = p.X - _downScreenPos.X;
        var dy = p.Y - _downScreenPos.Y;
        if (dx * dx + dy * dy < 16)
        {
            _toggleBubble();
        }
        else
        {
            _movedByUser = true;
        }
    }
}
