using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ClearFPS.Models;
using ClearFPS.Native;
using ClearFPS.Services;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;
using Orientation = System.Windows.Controls.Orientation;

namespace ClearFPS.Views;

/// <summary>
/// ゲーム画面の最前面に完全Read-only・クリックスルーで表示するオーバーレイウィンドウ
/// </summary>
public partial class OverlayWindow : Window
{
    private IntPtr _hwnd;
    private bool _isDragMode;
    private bool _excludeFromCapture = true;
    private NativeMethods.RECT _currentMonitorBounds = new() { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
    private double _currentScaleX = 1.0;
    private double _currentScaleY = 1.0;

    /// <summary>ドラッグ配置完了時に新しいオフセット(論理ピクセル)を通知</summary>
    public event Action<double, double>? PositionDragged;

    public IntPtr WindowHandle => _hwnd;

    public OverlayWindow()
    {
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        ApplyWindowStyles(dragMode: false);
        ApplyDisplayAffinity(_excludeFromCapture);
    }

    /// <summary>
    /// 録画・スクリーンショットからの除外 (WDA_EXCLUDEFROMCAPTURE) を適用する
    /// </summary>
    public void ApplyDisplayAffinity(bool excludeFromCapture)
    {
        _excludeFromCapture = excludeFromCapture;
        if (_hwnd == IntPtr.Zero) return;

        uint affinity = excludeFromCapture
            ? NativeMethods.WDA_EXCLUDEFROMCAPTURE
            : NativeMethods.WDA_NONE;
        NativeMethods.SetWindowDisplayAffinity(_hwnd, affinity);
    }

    /// <summary>クリックスルー／ドラッグ配置モードを切り替え</summary>
    public void SetDragMode(bool enabled)
    {
        _isDragMode = enabled;
        DragHintText.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        RootBorder.BorderBrush = enabled
            ? new SolidColorBrush(Color.FromRgb(255, 209, 102))
            : System.Windows.Media.Brushes.Transparent;
        Cursor = enabled ? System.Windows.Input.Cursors.SizeAll : System.Windows.Input.Cursors.Arrow;

        ApplyWindowStyles(enabled);
    }

    private void ApplyWindowStyles(bool dragMode)
    {
        if (_hwnd == IntPtr.Zero) return;

        int exStyle = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TOPMOST | NativeMethods.WS_EX_LAYERED;

        if (dragMode)
        {
            // ドラッグ配置中のみマウス入力を受け付ける
            exStyle &= ~NativeMethods.WS_EX_TRANSPARENT;
            exStyle &= ~NativeMethods.WS_EX_NOACTIVATE;
        }
        else
        {
            // 通常時は完全クリックスルー・非アクティブ化（ゲーム操作を一切邪魔しない）
            exStyle |= NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE;
        }

        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, exStyle);
        EnsureTopmost();
    }

    /// <summary>最前面表示を維持（フォーカスは奪わない）</summary>
    public void EnsureTopmost()
    {
        if (_hwnd == IntPtr.Zero || !IsVisible) return;

        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>設定を即座にオーバーレイへ反映（リアルタイムプレビュー対応）</summary>
    public void ApplySettings(AppSettings settings)
    {
        var fontFamily = new FontFamily(settings.FontFamily);
        double fontSize = settings.FontSize;
        var textBrush = ParseBrush(settings.TextColor, Colors.SpringGreen);
        var labelBrush = ParseBrush(settings.LabelColor, Color.FromRgb(184, 196, 212));
        var bgColor = ParseColor(settings.BackgroundColor, Color.FromRgb(15, 20, 30));
        bgColor.A = (byte)Math.Clamp(settings.BackgroundOpacity * 255.0, 0, 255);

        RootBorder.Background = new SolidColorBrush(bgColor);

        bool isHorizontal = settings.Layout == OverlayLayout.Horizontal;
        MetricsPanel.Orientation = isHorizontal
            ? Orientation.Horizontal
            : Orientation.Vertical;

        // 縦並び・横並びに応じて項目間の余白を最適化
        FpsRow.Margin = isHorizontal ? new Thickness(0, 0, 14, 0) : new Thickness(0, 1, 0, 1);
        GpuTempRow.Margin = isHorizontal ? new Thickness(0, 0, 14, 0) : new Thickness(0, 1, 0, 1);
        LatencyRow.Margin = isHorizontal ? new Thickness(0, 0, 14, 0) : new Thickness(0, 1, 0, 1);
        NetSpeedRow.Margin = isHorizontal ? new Thickness(0, 0, 14, 0) : new Thickness(0, 1, 0, 1);
        WifiLinkRow.Margin = isHorizontal ? new Thickness(0, 0, 14, 0) : new Thickness(0, 1, 0, 1);
        TimeRow.Margin = isHorizontal ? new Thickness(0, 0, 0, 0) : new Thickness(0, 1, 0, 1);
        GameNameText.Margin = isHorizontal ? new Thickness(0, 0, 14, 0) : new Thickness(0, 0, 0, 3);
        GameNameText.VerticalAlignment = isHorizontal ? VerticalAlignment.Center : VerticalAlignment.Top;

        ApplyTextStyle(FpsLabel, fontFamily, fontSize, labelBrush);
        ApplyTextStyle(FpsValue, fontFamily, fontSize, textBrush);
        ApplyTextStyle(GpuTempLabel, fontFamily, fontSize, labelBrush);
        ApplyTextStyle(GpuTempValue, fontFamily, fontSize, textBrush);
        ApplyTextStyle(LatencyLabel, fontFamily, fontSize, labelBrush);
        ApplyTextStyle(LatencyValue, fontFamily, fontSize, textBrush);
        ApplyTextStyle(NetSpeedLabel, fontFamily, fontSize, labelBrush);
        ApplyTextStyle(NetSpeedValue, fontFamily, fontSize, textBrush);
        ApplyTextStyle(WifiLinkLabel, fontFamily, fontSize, labelBrush);
        ApplyTextStyle(WifiLinkValue, fontFamily, fontSize, textBrush);
        ApplyTextStyle(TimeLabel, fontFamily, fontSize, labelBrush);
        ApplyTextStyle(TimeValue, fontFamily, fontSize, textBrush);

        GameNameText.FontFamily = fontFamily;
        GameNameText.FontSize = Math.Max(10, fontSize * 0.75);
        GameNameText.Foreground = labelBrush;

        var labelVisibility = settings.ShowLabels ? Visibility.Visible : Visibility.Collapsed;
        FpsLabel.Visibility = labelVisibility;
        GpuTempLabel.Visibility = labelVisibility;
        LatencyLabel.Visibility = labelVisibility;
        NetSpeedLabel.Visibility = labelVisibility;
        WifiLinkLabel.Visibility = labelVisibility;
        TimeLabel.Visibility = labelVisibility;

        FpsRow.Visibility = settings.ShowFps ? Visibility.Visible : Visibility.Collapsed;
        GpuTempRow.Visibility = settings.ShowGpuTemp ? Visibility.Visible : Visibility.Collapsed;
        LatencyRow.Visibility = settings.ShowLatency ? Visibility.Visible : Visibility.Collapsed;
        NetSpeedRow.Visibility = settings.ShowNetworkSpeed ? Visibility.Visible : Visibility.Collapsed;
        WifiLinkRow.Visibility = settings.ShowWifiLinkSpeed ? Visibility.Visible : Visibility.Collapsed;
        TimeRow.Visibility = settings.ShowCurrentTime ? Visibility.Visible : Visibility.Collapsed;
        GameNameText.Visibility = settings.ShowGameName ? Visibility.Visible : Visibility.Collapsed;

        // 録画・スクリーンショット除外設定をリアルタイム適用
        ApplyDisplayAffinity(settings.ExcludeFromCapture);

        // レイアウト再計算後に位置を更新
        UpdateLayout();
        UpdatePosition(settings, _currentMonitorBounds, _currentScaleX, _currentScaleY);
    }

    /// <summary>計測メトリクスを表示へ反映</summary>
    public void UpdateMetrics(OverlayMetrics metrics, AppSettings settings)
    {
        FpsValue.Text = metrics.HasFps ? $"{metrics.Fps:0.0}" : "--";
        GpuTempValue.Text = metrics.GpuTemperatureC.HasValue ? $"{metrics.GpuTemperatureC.Value:0.0} °C" : "N/A";
        LatencyValue.Text = metrics.HasLatency ? $"{metrics.GraphicLatencyMs:0.0} ms" : "-- ms";
        NetSpeedValue.Text = metrics.HasNetworkSpeed
            ? $"↓{NetworkMonitorService.FormatBitrate(metrics.DownloadBps)} / ↑{NetworkMonitorService.FormatBitrate(metrics.UploadBps)}"
            : "N/A";
        WifiLinkValue.Text = metrics.WifiLinkSpeedMbps.HasValue
            ? $"{metrics.WifiLinkSpeedMbps.Value:0} Mbps"
            : "未接続";
        TimeValue.Text = DateTime.Now.ToString("HH:mm");

        if (settings.ShowGameName)
        {
            GameNameText.Text = string.IsNullOrEmpty(metrics.TargetProcessName)
                ? "[待機中]"
                : $"[{metrics.TargetProcessName}]";
        }
    }

    /// <summary>
    /// マルチディスプレイおよびモニター別DPIを考慮して正確な論理座標へ配置
    /// </summary>
    public void UpdatePosition(AppSettings settings, NativeMethods.RECT monitorBounds, double scaleX, double scaleY)
    {
        _currentMonitorBounds = monitorBounds;
        _currentScaleX = Math.Max(scaleX, 0.5);
        _currentScaleY = Math.Max(scaleY, 0.5);

        if (_isDragMode) return;

        // 物理モニター座標をWPF論理座標(DIP)へ変換
        double monLeft = monitorBounds.Left / _currentScaleX;
        double monTop = monitorBounds.Top / _currentScaleY;
        double monWidth = monitorBounds.Width / _currentScaleX;
        double monHeight = monitorBounds.Height / _currentScaleY;

        double winW = ActualWidth > 0 ? ActualWidth : DesiredSize.Width;
        double winH = ActualHeight > 0 ? ActualHeight : DesiredSize.Height;

        double targetLeft;
        double targetTop;

        switch (settings.Anchor)
        {
            case OverlayAnchor.TopLeft:
                targetLeft = monLeft + settings.OffsetX;
                targetTop = monTop + settings.OffsetY;
                break;

            case OverlayAnchor.TopCenter:
                targetLeft = monLeft + (monWidth - winW) / 2.0 + settings.OffsetX;
                targetTop = monTop + settings.OffsetY;
                break;

            case OverlayAnchor.TopRight:
                targetLeft = monLeft + monWidth - winW - settings.OffsetX;
                targetTop = monTop + settings.OffsetY;
                break;

            case OverlayAnchor.BottomLeft:
                targetLeft = monLeft + settings.OffsetX;
                targetTop = monTop + monHeight - winH - settings.OffsetY;
                break;

            case OverlayAnchor.BottomRight:
                targetLeft = monLeft + monWidth - winW - settings.OffsetX;
                targetTop = monTop + monHeight - winH - settings.OffsetY;
                break;

            case OverlayAnchor.Custom:
            default:
                targetLeft = monLeft + settings.OffsetX;
                targetTop = monTop + settings.OffsetY;
                break;
        }

        // モニター外へ完全にはみ出さないようクランプ
        double maxLeft = monLeft + Math.Max(0, monWidth - winW);
        double maxTop = monTop + Math.Max(0, monHeight - winH);
        Left = Math.Clamp(targetLeft, monLeft, maxLeft);
        Top = Math.Clamp(targetTop, monTop, maxTop);
    }

    private void RootBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragMode) return;
        try
        {
            DragMove();
            NotifyDraggedPosition();
        }
        catch
        {
            // DragMove中断時は無視
        }
    }

    private void RootBorder_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragMode) return;
        NotifyDraggedPosition();
    }

    private void NotifyDraggedPosition()
    {
        double monLeft = _currentMonitorBounds.Left / _currentScaleX;
        double monTop = _currentMonitorBounds.Top / _currentScaleY;
        double relX = Math.Round(Math.Max(0, Left - monLeft), 0);
        double relY = Math.Round(Math.Max(0, Top - monTop), 0);
        PositionDragged?.Invoke(relX, relY);
    }

    private static void ApplyTextStyle(TextBlock tb, FontFamily font, double size, System.Windows.Media.Brush brush)
    {
        tb.FontFamily = font;
        tb.FontSize = size;
        tb.Foreground = brush;
    }

    private static System.Windows.Media.Brush ParseBrush(string hex, Color fallback)
        => new SolidColorBrush(ParseColor(hex, fallback));

    private static Color ParseColor(string hex, Color fallback)
    {
        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color c)
            {
                return c;
            }
        }
        catch
        {
            // 不正な色文字列時はフォールバック
        }

        return fallback;
    }
}
