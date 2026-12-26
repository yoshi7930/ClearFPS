using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ClearFPS.Native;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace ClearFPS.Services;

/// <summary>
/// Windows標準 ETW (Microsoft-Windows-DXGI + Microsoft-Windows-DxgKrnl) を用いた
/// 完全読み取り専用のフレームレート・グラフィック遅延計測サービス
/// カーネル刻印タイムスタンプ (TimeStampRelativeMSec) を使用し、ETWバッチ配送でも正確なFPSを算出する
/// </summary>
public sealed class FrameMetricsService : IDisposable
{
    private const string SessionName = "ClearFPS-FrameMetrics-Monitor";

    // DXGI (DX10/11/12 + MPO)
    private static readonly Guid DxgiProviderGuid = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    // DxgKrnl (DX9/Vulkan/OpenGL/DX11/12 カーネルPresent)
    private static readonly Guid DxgKrnlProviderGuid = new("802EC45A-1E99-4B83-9920-87C98277BA9D");
    private const ulong DxgKrnlBaseKeyword = 0x0000000000000001;

    private enum FrameSource
    {
        Dxgi,
        DxgKrnl
    }

    private sealed class ProcessFrameBuffer
    {
        public readonly object Sync = new();
        /// <summary>カーネル刻印タイムスタンプ (ms) のキュー</summary>
        public readonly Queue<double> EventTimestampsMs = new();
        public double LastEventTimeMs = double.NegativeInfinity;
        public double LastPresentStartEventMs = double.NegativeInfinity;
        public double LastDxgiEventMs = double.NegativeInfinity;
        public double SmoothedPresentDurationMs;
        /// <summary>最後にイベントを受信した壁時計時刻 (ms)</summary>
        public double LastReceivedWallMs;
    }

    private readonly ConcurrentDictionary<int, ProcessFrameBuffer> _buffers = new();
    private readonly Stopwatch _wallClock = Stopwatch.StartNew();
    private readonly double _qpcToMs;

    private TraceEventSession? _session;
    private Thread? _etwThread;
    private volatile bool _disposed;

    public bool IsEtwActive { get; private set; }
    public string ModeDescription { get; private set; } = "初期化中";

    public FrameMetricsService()
    {
        NativeMethods.QueryPerformanceFrequency(out var freq);
        _qpcToMs = freq > 0 ? 1000.0 / freq : 0.0;
        StartEtwSession();
    }

    private void StartEtwSession()
    {
        try
        {
            // 前回異常終了した同名セッションが残っていればクリーンアップ
            using (var existing = TraceEventSession.GetActiveSession(SessionName))
            {
                existing?.Stop(true);
            }

            _session = new TraceEventSession(SessionName)
            {
                StopOnDispose = true,
                BufferSizeMB = 16
            };

            // 1. DXGI の全 Present / MPO イベントを漏れなく購読
            _session.EnableProvider(DxgiProviderGuid, TraceEventLevel.Informational, ulong.MaxValue);

            // 2. DxgKrnl の Base キーワードを購読（Vulkan / OpenGL / DX9 / Flip Model 対応）
            _session.EnableProvider(DxgKrnlProviderGuid, TraceEventLevel.Informational, DxgKrnlBaseKeyword);

            _session.Source.Dynamic.All += OnTraceEvent;

            _etwThread = new Thread(() =>
            {
                try
                {
                    _session.Source.Process();
                }
                catch
                {
                    // Stop() 呼び出しによる終了を正常処理
                }
            })
            {
                Name = "ClearFPS-ETW-Listener",
                IsBackground = true,
                Priority = ThreadPriority.BelowNormal
            };

            _etwThread.Start();
            IsEtwActive = true;
            ModeDescription = "DXGI + DxgKrnl ETW 高精度計測";
        }
        catch (UnauthorizedAccessException)
        {
            IsEtwActive = false;
            ModeDescription = "標準モード（管理者実行でゲーム実測FPSを有効化）";
            CleanupSession();
        }
        catch
        {
            IsEtwActive = false;
            ModeDescription = "標準モード（DWMタイミング推定）";
            CleanupSession();
        }
    }

    private void OnTraceEvent(TraceEvent data)
    {
        if (_disposed) return;

        int pid = data.ProcessID;
        if (pid <= 4) return;

        Guid provider = data.ProviderGuid;
        int eventId = (int)data.ID;
        double eventTimeMs = data.TimeStampRelativeMSec;

        if (provider == DxgiProviderGuid)
        {
            // DXGI PresentStart (42), PresentMultiplaneOverlayStart (55) など
            bool isStart = eventId is 42 or 55 ||
                           (data.EventName.Contains("Present", StringComparison.OrdinalIgnoreCase) &&
                            data.EventName.EndsWith("Start", StringComparison.OrdinalIgnoreCase));
            bool isStop = eventId is 43 or 56 ||
                          (data.EventName.Contains("Present", StringComparison.OrdinalIgnoreCase) &&
                           data.EventName.EndsWith("Stop", StringComparison.OrdinalIgnoreCase));

            if (isStart)
            {
                RecordFrameStart(pid, FrameSource.Dxgi, eventTimeMs);
            }
            else if (isStop)
            {
                RecordFrameStop(pid, FrameSource.Dxgi, eventTimeMs);
            }
        }
        else if (provider == DxgKrnlProviderGuid)
        {
            // DxgKrnl Present (184: Start, 185: Stop, 166: Blit等)
            bool isStart = eventId is 184 or 166 ||
                           (data.EventName.Contains("Present", StringComparison.OrdinalIgnoreCase) &&
                            data.EventName.EndsWith("Start", StringComparison.OrdinalIgnoreCase));
            bool isStop = eventId == 185 ||
                          (data.EventName.Contains("Present", StringComparison.OrdinalIgnoreCase) &&
                           data.EventName.EndsWith("Stop", StringComparison.OrdinalIgnoreCase));

            if (isStart)
            {
                RecordFrameStart(pid, FrameSource.DxgKrnl, eventTimeMs);
            }
            else if (isStop)
            {
                RecordFrameStop(pid, FrameSource.DxgKrnl, eventTimeMs);
            }
        }
    }

    private void RecordFrameStart(int pid, FrameSource source, double eventTimeMs)
    {
        double wallMs = _wallClock.Elapsed.TotalMilliseconds;
        var buffer = _buffers.GetOrAdd(pid, _ => new ProcessFrameBuffer());

        lock (buffer.Sync)
        {
            if (source == FrameSource.Dxgi)
            {
                buffer.LastDxgiEventMs = eventTimeMs;
            }
            else if ((eventTimeMs - buffer.LastDxgiEventMs) < 1000.0)
            {
                // DXGI で計測できているプロセスは DxgKrnl 側の二重カウントを防止
                return;
            }

            // 時刻逆転や 0.4ms 未満の重複イベントをカーネル時刻基準で除外
            if (eventTimeMs <= buffer.LastEventTimeMs + 0.4)
            {
                return;
            }

            buffer.LastEventTimeMs = eventTimeMs;
            buffer.LastPresentStartEventMs = eventTimeMs;
            buffer.LastReceivedWallMs = wallMs;
            buffer.EventTimestampsMs.Enqueue(eventTimeMs);

            // 最新カーネル時刻から直近 1500ms より古いフレームを破棄
            double cutoff = eventTimeMs - 1500.0;
            while (buffer.EventTimestampsMs.Count > 0 && buffer.EventTimestampsMs.Peek() < cutoff)
            {
                buffer.EventTimestampsMs.Dequeue();
            }
        }
    }

    private void RecordFrameStop(int pid, FrameSource source, double eventTimeMs)
    {
        if (!_buffers.TryGetValue(pid, out var buffer)) return;

        lock (buffer.Sync)
        {
            if (source == FrameSource.DxgKrnl && (eventTimeMs - buffer.LastDxgiEventMs) < 1000.0)
            {
                return;
            }

            if (!double.IsNegativeInfinity(buffer.LastPresentStartEventMs))
            {
                double duration = eventTimeMs - buffer.LastPresentStartEventMs;
                if (duration >= 0.0 && duration < 500.0)
                {
                    buffer.SmoothedPresentDurationMs = buffer.SmoothedPresentDurationMs == 0
                        ? duration
                        : (buffer.SmoothedPresentDurationMs * 0.8 + duration * 0.2);
                }
            }
        }
    }

    /// <summary>
    /// 指定プロセスの現在FPSおよびグラフィック遅延（フレーム時間＋Present遅延）を取得
    /// </summary>
    public (double Fps, double LatencyMs, bool HasData) GetMetricsForProcess(int targetPid, int selfPid = 0)
    {
        if (IsEtwActive)
        {
            // 1. 指定されたターゲット PID の実測値を取得
            if (targetPid > 0 && TryComputeMetrics(targetPid, out var fps, out var latencyMs))
            {
                return (fps, latencyMs, true);
            }

            // 2. マルチプロセス型ゲーム等で子プロセスが描画している場合、最も活発な描画 PID にフォールバック
            int? activePid = GetMostActivePresentProcessId(selfPid);
            if (activePid.HasValue && TryComputeMetrics(activePid.Value, out fps, out latencyMs))
            {
                return (fps, latencyMs, true);
            }

            return (0.0, 0.0, false);
        }

        // 非管理者起動（ETW無効）時のみ DWM タイミング情報からフォールバック
        return GetDwmFallbackMetrics();
    }

    private bool TryComputeMetrics(int pid, out double fps, out double graphicLatencyMs)
    {
        fps = 0.0;
        graphicLatencyMs = 0.0;

        if (!_buffers.TryGetValue(pid, out var buffer)) return false;

        double wallMs = _wallClock.Elapsed.TotalMilliseconds;
        lock (buffer.Sync)
        {
            // ETW のバッチ配送間隔（約1秒）を考慮し、直近 3 秒以内に受信があれば有効
            if ((wallMs - buffer.LastReceivedWallMs) > 3000.0)
            {
                return false;
            }

            double newest = buffer.LastEventTimeMs;
            if (double.IsNegativeInfinity(newest)) return false;

            // 最新フレームから直近 1000ms のウィンドウで正確に FPS を算出
            double cutoff = newest - 1000.0;
            while (buffer.EventTimestampsMs.Count > 0 && buffer.EventTimestampsMs.Peek() < cutoff)
            {
                buffer.EventTimestampsMs.Dequeue();
            }

            int count = buffer.EventTimestampsMs.Count;
            if (count >= 2)
            {
                double oldest = buffer.EventTimestampsMs.Peek();
                double spanMs = newest - oldest;
                if (spanMs >= 10.0)
                {
                    double rawFps = (count - 1) * 1000.0 / spanMs;
                    double frameTimeMs = rawFps > 0.1 ? (1000.0 / rawFps) : 0.0;

                    fps = Math.Round(rawFps, 1);
                    graphicLatencyMs = Math.Round(frameTimeMs + buffer.SmoothedPresentDurationMs, 2);
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// 直近3秒以内にフレームを出力しているか判定（スタンドアローン/ランチャーゲームの自動識別用）
    /// </summary>
    public bool IsProcessPresenting(int pid)
    {
        if (!IsEtwActive || pid <= 0) return false;

        if (_buffers.TryGetValue(pid, out var buffer))
        {
            double wallMs = _wallClock.Elapsed.TotalMilliseconds;
            lock (buffer.Sync)
            {
                return (wallMs - buffer.LastReceivedWallMs) < 3000.0 && buffer.EventTimestampsMs.Count >= 2;
            }
        }

        return false;
    }

    /// <summary>
    /// 現在最も活発にフレームを描画しているプロセスIDを返す（システムプロセス除外）
    /// </summary>
    public int? GetMostActivePresentProcessId(int excludePid)
    {
        if (!IsEtwActive) return null;

        double wallMs = _wallClock.Elapsed.TotalMilliseconds;
        int? bestPid = null;
        int bestCount = 3;

        foreach (var kvp in _buffers)
        {
            if (kvp.Key == excludePid) continue;

            int count;
            lock (kvp.Value.Sync)
            {
                if ((wallMs - kvp.Value.LastReceivedWallMs) > 3000.0) continue;
                count = kvp.Value.EventTimestampsMs.Count;
            }

            if (count > bestCount && !IsSystemCompositorProcess(kvp.Key))
            {
                bestCount = count;
                bestPid = kvp.Key;
            }
        }

        return bestPid;
    }

    private static bool IsSystemCompositorProcess(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            string name = proc.ProcessName;
            return name.Equals("dwm", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("csrss", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    private (double Fps, double LatencyMs, bool HasData) GetDwmFallbackMetrics()
    {
        try
        {
            var info = new NativeMethods.DWM_TIMING_INFO
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.DWM_TIMING_INFO>()
            };

            if (NativeMethods.DwmGetCompositionTimingInfo(IntPtr.Zero, ref info) == 0 &&
                info.rateCompose.uiDenominator > 0)
            {
                double composeFps = (double)info.rateCompose.uiNumerator / info.rateCompose.uiDenominator;
                double frameMs = composeFps > 0.1 ? 1000.0 / composeFps : 0.0;

                if (_qpcToMs > 0 && info.qpcRefreshPeriod > 0)
                {
                    frameMs = info.qpcRefreshPeriod * _qpcToMs;
                }

                return (Math.Round(composeFps, 1), Math.Round(frameMs, 2), true);
            }
        }
        catch
        {
            // 取得失敗時はデータなし扱い
        }

        return (0.0, 0.0, false);
    }

    private void CleanupSession()
    {
        try
        {
            _session?.Stop(true);
        }
        catch
        {
            // 無視
        }

        try
        {
            _session?.Dispose();
        }
        catch
        {
            // 無視
        }
        finally
        {
            _session = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CleanupSession();
        _buffers.Clear();
    }
}
