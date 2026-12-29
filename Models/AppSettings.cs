namespace ClearFPS.Models;

/// <summary>
/// オーバーレイの基準配置位置
/// </summary>
public enum OverlayAnchor
{
    TopLeft,
    TopCenter,
    TopRight,
    BottomLeft,
    BottomRight,
    Custom
}

/// <summary>
/// オーバーレイの表示レイアウト
/// </summary>
public enum OverlayLayout
{
    Vertical,
    Horizontal
}

/// <summary>
/// アプリケーション設定（JSON永続化対象）
/// </summary>
public sealed class AppSettings
{
    // --- ホットキー設定 ---
    /// <summary>Win32修飾キーフラグ (MOD_ALT=1, MOD_CONTROL=2, MOD_SHIFT=4, MOD_WIN=8)</summary>
    public uint HotkeyModifiers { get; set; } = 0x0002 | 0x0004; // Ctrl + Shift

    /// <summary>Win32仮想キーコード (デフォルト: F10 = 0x79)</summary>
    public uint HotkeyVirtualKey { get; set; } = 0x79;

    // --- 表示項目 ---
    public bool ShowFps { get; set; } = true;
    public bool ShowGpuTemp { get; set; } = true;
    public bool ShowLatency { get; set; } = true;
    public bool ShowNetworkSpeed { get; set; } = true;
    public bool ShowWifiLinkSpeed { get; set; } = true;
    public bool ShowCurrentTime { get; set; } = true;
    public bool ShowLabels { get; set; } = true;
    public bool ShowGameName { get; set; } = false;
    public bool OverlayVisibleOnStartup { get; set; } = true;

    // --- 外観カスタマイズ ---
    public string FontFamily { get; set; } = "Consolas";
    public double FontSize { get; set; } = 16.0;
    public string TextColor { get; set; } = "#00FF9C";
    public string LabelColor { get; set; } = "#B8C4D4";
    public string BackgroundColor { get; set; } = "#0F141E";
    public double BackgroundOpacity { get; set; } = 0.72;
    public OverlayLayout Layout { get; set; } = OverlayLayout.Vertical;

    // --- 配置・位置微調整 ---
    public OverlayAnchor Anchor { get; set; } = OverlayAnchor.TopLeft;
    public double OffsetX { get; set; } = 16.0;
    public double OffsetY { get; set; } = 16.0;

    // --- ターゲット・モニター設定 ---
    /// <summary>trueの場合、ゲーム実行中のみ表示（設定画面表示中・配置モード中は常時表示）</summary>
    public bool ShowOnlyWhenGameFocused { get; set; } = false;

    /// <summary>trueの場合、画面録画・スクリーンショットからオーバーレイを自動除外する</summary>
    public bool ExcludeFromCapture { get; set; } = true;

    /// <summary>手動指定プロセス名（空文字の場合は自動検出）</summary>
    public string ManualTargetProcessName { get; set; } = string.Empty;

    /// <summary>更新間隔（ミリ秒）</summary>
    public int UpdateIntervalMs { get; set; } = 200;

    /// <summary>設定のディープコピーを作成</summary>
    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
