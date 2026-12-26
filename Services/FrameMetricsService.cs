using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ClearFPS.Native;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace ClearFPS.Services;

/// <summary>
/// Windows標準 ETW (Microsoft-Windows-DXGI) を用いた完全読み取り専用のフレームレート・グラフィック遅延計測サービス
/// ゲームプロセスへのインジェクションやメモリ読み取りを一切行わないためアンチチートに安全
/// </summary>
public sealed class FrameMetricsService : IDisposable
{
    private const string SessionName = "ClearFPS-DXGI-Monitor";
    private static readonly Guid DxgiProviderGuid = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private const int DxgiPresentStartEventId = 42;
    private const int DxgiPresentStopEventId = 43;

    private sealed class ProcessFrameBuffer
    {
        public readonly object Sync = new();
        public readonly Queue<double> PresentTimestampsMs = new();
        public double LastPresentStartMs;
        public double SmoothedPresentDurationMs;
        public double LastActivityMs;
    }

    private readonly ConcurrentDictionary<int, ProcessFrameBuffer> _buffers = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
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
                StopOnDispose = true
            };

            // DXGI Present イベントのみを低オーバーヘッドで購読
            _session.EnableProvider(DxgiProviderGuid, TraceEventLevel.Always, 0x00000001);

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
            ModeDescription = "DXGI ETW 高精度計測";
        }
        catch (UnauthorizedAccessException)
        {
            // 非管理者起動時はクラッシュさせず DWM フォールバックへ移行
            IsEtwActive = false;
            ModeDescription = "標準モード（管理者実行で高精度DXGI計測）";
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

        int eventId = (int)data.ID;
        if (eventId != DxgiPresentStartEventId && eventId != DxgiPresentStopEventId)
        {
            return;
        }

        double nowMs = _clock.Elapsed.TotalMilliseconds;
        var buffer = _buffers.GetOrAdd(pid, _ => new ProcessFrameBuffer());

        lock (buffer.Sync)
        {
            buffer.LastActivityMs = nowMs;

            if (eventId == DxgiPresentStartEventId)
            {
                buffer.PresentTimestampsMs.Enqueue(nowMs);
                buffer.LastPresentStartMs = nowMs;

                // 直近1.5秒より古いフレームを破棄
                double cutoff = nowMs - 1500.0;
                while (buffer.PresentTimestampsMs.Count > 0 && buffer.PresentTimestampsMs.Peek() < cutoff)
                {
                    buffer.PresentTimestampsMs.Dequeue();
                }
            }
            else if (eventId == DxgiPresentStopEventId && buffer.LastPresentStartMs > 0)
            {
                double duration = nowMs - buffer.LastPresentStartMs;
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
    public (double Fps, double LatencyMs, bool HasData) GetMetricsForProcess(int targetPid)
    {
        if (IsEtwActive && targetPid > 0 && _buffers.TryGetValue(targetPid, out var buffer))
        {
            double nowMs = _clock.Elapsed.TotalMilliseconds;
            lock (buffer.Sync)
            {
                // 古いタイムスタンプを整理（直近1000msウィンドウ）
                double cutoff = nowMs - 1000.0;
                while (buffer.PresentTimestampsMs.Count > 0 && buffer.PresentTimestampsMs.Peek() < cutoff)
                {
                    buffer.PresentTimestampsMs.Dequeue();
                }

                int count = buffer.PresentTimestampsMs.Count;
                if (count >= 2 && (nowMs - buffer.LastActivityMs) < 2000.0)
                {
                    double oldest = buffer.PresentTimestampsMs.Peek();
                    double spanMs = Math.Max(nowMs - oldest, 100.0);
                    double fps = (count - 1) * 1000.0 / spanMs;

                    // グラフィック遅延 = 1フレーム間隔(ms) + Present実行時間(ms)
                    double frameTimeMs = fps > 0.1 ? (1000.0 / fps) : 0.0;
                    double graphicLatencyMs = frameTimeMs + buffer.SmoothedPresentDurationMs;

                    return (Math.Round(fps, 1), Math.Round(graphicLatencyMs, 2), true);
                }
            }
        }

        // ETW未有効または該当PIDのPresent待機時は DWM タイミング情報からフォールバック計測
        return GetDwmFallbackMetrics();
    }

    /// <summary>
    /// 直近2秒以内にDXGIフレームを出力しているか判定（スタンドアローン/ランチャーゲームの自動識別用）
    /// </summary>
    public bool IsProcessPresenting(int pid)
    {
        if (!IsEtwActive || pid <= 0) return false;

        if (_buffers.TryGetValue(pid, out var buffer))
        {
            double nowMs = _clock.Elapsed.TotalMilliseconds;
            lock (buffer.Sync)
            {
                return (nowMs - buffer.LastActivityMs) < 2000.0 && buffer.PresentTimestampsMs.Count >= 2;
            }
        }

        return false;
    }

    /// <summary>
    /// 現在最も活発にDXGIフレームを描画しているプロセスIDを返す
    /// </summary>
    public int? GetMostActivePresentProcessId(int excludePid)
    {
        if (!IsEtwActive) return null;

        double nowMs = _clock.Elapsed.TotalMilliseconds;
        int? bestPid = null;
        int bestCount = 3;

        foreach (var kvp in _buffers)
        {
            if (kvp.Key == excludePid) continue;

            lock (kvp.Value.Sync)
            {
                if (nowMs - kvp.Value.LastActivityMs > 2500.0) continue;

                int count = kvp.Value.PresentTimestampsMs.Count;
                if (count > bestCount)
                {
                    bestCount = count;
                    bestPid = kvp.Key;
                }
            }
        }

        return bestPid;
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

                // DWM QPC間隔が取れれば合成遅延を加味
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
