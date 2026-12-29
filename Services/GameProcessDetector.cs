using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using ClearFPS.Native;

namespace ClearFPS.Services;

/// <summary>
/// 検出されたターゲットゲーム情報と配置先モニター情報
/// </summary>
public sealed class TargetGameInfo
{
    public int ProcessId { get; init; }
    /// <summary>同名マルチプロセス（Electron/Chromium/子プロセス描画ゲーム等）の関連PID一覧</summary>
    public IReadOnlyList<int> RelatedProcessIds { get; init; } = [];
    public string ProcessName { get; init; } = string.Empty;
    public string WindowTitle { get; init; } = string.Empty;
    public IntPtr WindowHandle { get; init; }
    public bool IsForeground { get; init; }

    /// <summary>ターゲットウィンドウが属するモニターの物理座標</summary>
    public NativeMethods.RECT MonitorBounds { get; init; }

    /// <summary>対象モニターのDPIスケール (例: 1.0, 1.25, 1.5, 2.0)</summary>
    public double DpiScaleX { get; init; } = 1.0;
    public double DpiScaleY { get; init; } = 1.0;
}

/// <summary>
/// ランチャー経由ゲームおよびスタンドアローン型ゲームを自動・手動識別するサービス
/// </summary>
public sealed class GameProcessDetector
{
    private readonly int _selfProcessId = Environment.ProcessId;
    private readonly FrameMetricsService _frameMetrics;

    private TargetGameInfo? _lastDetectedGame;

    /// <summary>
    /// ターゲットから除外するランチャー・OSシステム・一般常駐プロセス名（大文字小文字無視）
    /// </summary>
    private static readonly HashSet<string> ExcludedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // ゲームランチャー（ランチャー本体ではなく起動されたゲーム本体をターゲットにする）
        "steam", "steamwebhelper", "steamservice", "gameoverlayui",
        "EpicGamesLauncher", "EpicWebHelper", "EOSOverlayRenderer-Win64-Shipping",
        "Battle.net", "Agent",
        "EADesktop", "EABackgroundService", "Origin", "OriginWebHelperService",
        "upc", "UbisoftConnect", "UplayWebCore",
        "RiotClientServices", "RiotClientUx", "RiotClientUxRender",
        "GalaxyClient", "GalaxyClient Helper",
        "XboxPcApp", "XboxPcAppFT", "GamingServices",
        "Playnite.DesktopApp", "Playnite.FullscreenApp",

        // Windows システム・シェル・自身
        "ClearFPS", "explorer", "dwm", "csrss", "winlogon", "svchost",
        "ApplicationFrameHost", "SystemSettings", "TextInputHost",
        "SearchHost", "SearchApp", "StartMenuExperienceHost", "ShellExperienceHost",
        "LockApp", "Taskmgr", "Perfmon", "mmc", "cmd", "powershell", "pwsh", "WindowsTerminal"
    };

    public GameProcessDetector(FrameMetricsService frameMetrics)
    {
        _frameMetrics = frameMetrics;
    }

    /// <summary>
    /// 現在のターゲットゲーム（自動または手動指定）を検出して返す
    /// </summary>
    public TargetGameInfo? DetectCurrentTarget(string manualProcessName)
    {
        // 1. 手動指定プロセスがある場合は最優先で探索
        if (!string.IsNullOrWhiteSpace(manualProcessName))
        {
            var manual = FindWindowByProcessName(manualProcessName.Trim());
            if (manual is not null)
            {
                _lastDetectedGame = manual;
                return manual;
            }
        }

        // 2. フォアグラウンドウィンドウを検査
        IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
        if (fgHwnd != IntPtr.Zero && NativeMethods.IsWindowVisible(fgHwnd) && !NativeMethods.IsIconic(fgHwnd))
        {
            NativeMethods.GetWindowThreadProcessId(fgHwnd, out uint fgPidRaw);
            int fgPid = (int)fgPidRaw;

            if (fgPid == _selfProcessId)
            {
                // ClearFPS 設定画面を操作中は直前のゲームターゲットを維持（リアルタイムプレビュー用）
                if (_lastDetectedGame is not null && IsProcessStillAlive(_lastDetectedGame.ProcessId))
                {
                    return RefreshMonitorInfo(_lastDetectedGame, isForeground: false);
                }

                return null;
            }

            if (fgPid > 4)
            {
                string? procName = TryGetProcessName(fgPid);
                if (!string.IsNullOrEmpty(procName) && !ExcludedProcessNames.Contains(procName))
                {
                    bool isPresenting = _frameMetrics.IsProcessPresenting(fgPid);
                    bool isFullOrBorderless = IsFullscreenOrBorderless(fgHwnd);

                    // DXGI描画中 または フルスクリーン/ボーダーレス表示のアプリをゲームとして識別
                    if (isPresenting || isFullOrBorderless)
                    {
                        var info = BuildTargetInfo(fgPid, procName, fgHwnd, isForeground: true);
                        _lastDetectedGame = info;
                        return info;
                    }
                }
            }
        }

        // 3. ETWで活発にDXGI描画しているバックグラウンド/ボーダーレスゲームを探索
        int? activeDxgiPid = _frameMetrics.GetMostActivePresentProcessId(_selfProcessId);
        if (activeDxgiPid.HasValue)
        {
            string? procName = TryGetProcessName(activeDxgiPid.Value);
            if (!string.IsNullOrEmpty(procName) && !ExcludedProcessNames.Contains(procName))
            {
                IntPtr hwnd = FindMainVisibleWindow(activeDxgiPid.Value);
                if (hwnd != IntPtr.Zero)
                {
                    var info = BuildTargetInfo(activeDxgiPid.Value, procName, hwnd, hwnd == fgHwnd);
                    _lastDetectedGame = info;
                    return info;
                }
            }
        }

        // 4. 直前ターゲットが生存していれば維持
        if (_lastDetectedGame is not null && IsProcessStillAlive(_lastDetectedGame.ProcessId))
        {
            return RefreshMonitorInfo(_lastDetectedGame, _lastDetectedGame.WindowHandle == fgHwnd);
        }

        _lastDetectedGame = null;
        return null;
    }

    /// <summary>設定画面の手動選択ドロップダウン用に、現在可視ウィンドウを持つ候補プロセス一覧を返す</summary>
    public List<string> GetSelectableRunningProcesses()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hWnd)) return true;
            if (NativeMethods.GetWindowTextLength(hWnd) == 0) return true;

            NativeMethods.GetWindowThreadProcessId(hWnd, out uint pidRaw);
            int pid = (int)pidRaw;
            if (pid <= 4 || pid == _selfProcessId) return true;

            var name = TryGetProcessName(pid);
            if (!string.IsNullOrEmpty(name) && !ExcludedProcessNames.Contains(name))
            {
                names.Add(name);
            }

            return true;
        }, IntPtr.Zero);

        return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>プライマリまたはフォアグラウンドウィンドウのモニター情報を取得（ゲーム未起動時の配置用）</summary>
    public (NativeMethods.RECT Bounds, double ScaleX, double ScaleY) GetFallbackMonitorInfo()
    {
        IntPtr hwnd = NativeMethods.GetForegroundWindow();
        return GetMonitorBoundsAndDpi(hwnd);
    }

    private TargetGameInfo? FindWindowByProcessName(string processName)
    {
        string normalized = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName;

        try
        {
            var procs = Process.GetProcessesByName(normalized);
            IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
            var allPids = new List<int>(procs.Length);
            int mainPid = 0;
            string mainName = normalized;
            IntPtr mainHwnd = IntPtr.Zero;

            foreach (var proc in procs)
            {
                using (proc)
                {
                    allPids.Add(proc.Id);
                    if (mainHwnd != IntPtr.Zero) continue;

                    IntPtr hwnd = proc.MainWindowHandle;
                    if (hwnd == IntPtr.Zero)
                    {
                        hwnd = FindMainVisibleWindow(proc.Id);
                    }

                    if (hwnd != IntPtr.Zero && NativeMethods.IsWindowVisible(hwnd))
                    {
                        mainPid = proc.Id;
                        mainName = proc.ProcessName;
                        mainHwnd = hwnd;
                    }
                }
            }

            if (mainHwnd != IntPtr.Zero)
            {
                return BuildTargetInfo(mainPid, mainName, mainHwnd, mainHwnd == fgHwnd, allPids);
            }
        }
        catch
        {
            // プロセスアクセス不可時は無視
        }

        return null;
    }

    private static IntPtr FindMainVisibleWindow(int targetPid)
    {
        IntPtr found = IntPtr.Zero;
        long bestArea = 0;

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hWnd)) return true;

            NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid != (uint)targetPid) return true;

            if (NativeMethods.GetWindowRect(hWnd, out var rect))
            {
                long area = (long)rect.Width * rect.Height;
                if (area > bestArea && rect.Width >= 320 && rect.Height >= 240)
                {
                    bestArea = area;
                    found = hWnd;
                }
            }

            return true;
        }, IntPtr.Zero);

        return found;
    }

    private static bool IsFullscreenOrBorderless(IntPtr hWnd)
    {
        if (!NativeMethods.GetWindowRect(hWnd, out var winRect)) return false;
        if (winRect.Width < 640 || winRect.Height < 480) return false;

        IntPtr hMonitor = NativeMethods.MonitorFromWindow(hWnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var monitorInfo = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(hMonitor, ref monitorInfo)) return false;

        int monW = monitorInfo.rcMonitor.Width;
        int monH = monitorInfo.rcMonitor.Height;
        if (monW <= 0 || monH <= 0) return false;

        double widthRatio = (double)winRect.Width / monW;
        double heightRatio = (double)winRect.Height / monH;

        return widthRatio >= 0.90 && heightRatio >= 0.85;
    }

    private static TargetGameInfo BuildTargetInfo(
        int pid,
        string procName,
        IntPtr hWnd,
        bool isForeground,
        IReadOnlyList<int>? relatedPids = null)
    {
        var (bounds, scaleX, scaleY) = GetMonitorBoundsAndDpi(hWnd);
        return new TargetGameInfo
        {
            ProcessId = pid,
            RelatedProcessIds = relatedPids ?? [pid],
            ProcessName = procName,
            WindowTitle = GetWindowTitle(hWnd),
            WindowHandle = hWnd,
            IsForeground = isForeground,
            MonitorBounds = bounds,
            DpiScaleX = scaleX,
            DpiScaleY = scaleY
        };
    }

    private static TargetGameInfo RefreshMonitorInfo(TargetGameInfo previous, bool isForeground)
    {
        var (bounds, scaleX, scaleY) = GetMonitorBoundsAndDpi(previous.WindowHandle);
        return new TargetGameInfo
        {
            ProcessId = previous.ProcessId,
            RelatedProcessIds = previous.RelatedProcessIds,
            ProcessName = previous.ProcessName,
            WindowTitle = previous.WindowTitle,
            WindowHandle = previous.WindowHandle,
            IsForeground = isForeground,
            MonitorBounds = bounds,
            DpiScaleX = scaleX,
            DpiScaleY = scaleY
        };
    }

    public static (NativeMethods.RECT Bounds, double ScaleX, double ScaleY) GetMonitorBoundsAndDpi(IntPtr hWnd)
    {
        IntPtr hMonitor = NativeMethods.MonitorFromWindow(hWnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var monitorInfo = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };

        NativeMethods.RECT bounds = new() { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
        if (NativeMethods.GetMonitorInfo(hMonitor, ref monitorInfo))
        {
            bounds = monitorInfo.rcMonitor;
        }

        double scaleX = 1.0;
        double scaleY = 1.0;
        try
        {
            if (NativeMethods.GetDpiForMonitor(hMonitor, NativeMethods.MDT_EFFECTIVE_DPI, out uint dpiX, out uint dpiY) == 0)
            {
                scaleX = Math.Max(dpiX / 96.0, 0.5);
                scaleY = Math.Max(dpiY / 96.0, 0.5);
            }
        }
        catch
        {
            // 非対応環境では1.0スケール
        }

        return (bounds, scaleX, scaleY);
    }

    private static string? TryGetProcessName(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsProcessStillAlive(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return !proc.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static string GetWindowTitle(IntPtr hWnd)
    {
        int len = NativeMethods.GetWindowTextLength(hWnd);
        if (len <= 0) return string.Empty;

        var sb = new StringBuilder(len + 1);
        NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }
}
