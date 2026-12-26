namespace ClearFPS.Models;

/// <summary>
/// オーバーレイに表示するリアルタイム計測値
/// </summary>
public sealed class OverlayMetrics
{
    /// <summary>現在のフレームレート (FPS)</summary>
    public double Fps { get; init; }

    /// <summary>FPSが実測値として有効か</summary>
    public bool HasFps { get; init; }

    /// <summary>GPU温度 (℃)</summary>
    public float? GpuTemperatureC { get; init; }

    /// <summary>検出されたGPU名</summary>
    public string GpuName { get; init; } = "未検出";

    /// <summary>グラフィック遅延 / フレーム時間 (ms)</summary>
    public double GraphicLatencyMs { get; init; }

    /// <summary>遅延値が有効か</summary>
    public bool HasLatency { get; init; }

    /// <summary>リアルタイム下り速度 (bps)</summary>
    public double DownloadBps { get; init; }

    /// <summary>リアルタイム上り速度 (bps)</summary>
    public double UploadBps { get; init; }

    /// <summary>通信速度データが有効か</summary>
    public bool HasNetworkSpeed { get; init; }

    /// <summary>Wi-Fi リンク速度 (Mbps)</summary>
    public double? WifiLinkSpeedMbps { get; init; }

    /// <summary>現在のターゲットプロセス名</summary>
    public string TargetProcessName { get; init; } = string.Empty;

    /// <summary>ターゲットプロセスID</summary>
    public int TargetProcessId { get; init; }

    /// <summary>ゲームウィンドウがアクティブまたは検出中か</summary>
    public bool IsGameDetected { get; init; }

    /// <summary>ETW高精度計測が有効か</summary>
    public bool IsEtwActive { get; init; }

    /// <summary>現在の計測ステータス説明</summary>
    public string StatusNote { get; init; } = string.Empty;
}
