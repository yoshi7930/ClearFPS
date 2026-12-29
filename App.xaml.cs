using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using ClearFPS.Models;
using ClearFPS.Services;
using ClearFPS.Views;
using Forms = System.Windows.Forms;
using Application = System.Windows.Application;

namespace ClearFPS;

/// <summary>
/// アプリケーションの常駐制御・非同期高速起動・終了時リソース解放を担当
/// </summary>
public partial class App : Application
{
    private const string SingleInstanceMutexName = "Local\\ClearFPS_SingleInstance_Mutex";

    private Mutex? _singleInstanceMutex;
    private SettingsService? _settingsService;
    private AppSettings _settings = new();
    private HotkeyService? _hotkeyService;
    private volatile HardwareMonitorService? _hardwareMonitor;
    private FrameMetricsService? _frameMetrics;
    private NetworkMonitorService? _networkMonitor;
    private GameProcessDetector? _processDetector;

    private OverlayWindow? _overlayWindow;
    private SettingsWindow? _settingsWindow;
    private Forms.NotifyIcon? _trayIcon;
    private Icon? _generatedTrayIcon;
    private DispatcherTimer? _updateTimer;
    private System.Threading.Timer? _auxSensorTimer;

    // バックグラウンドで非同期更新される補助センサー（GPU・ネットワーク）のキャッシュ
    private readonly object _auxSync = new();
    private float? _cachedGpuTemp;
    private string _cachedGpuName = "検出中...";
    private double _cachedDownBps;
    private double _cachedUpBps;
    private bool _cachedHasNetSpeed;
    private double? _cachedWifiLinkMbps;

    private bool _userOverlayVisible = true;
    private bool _isDragMode;
    private volatile bool _isSettingsOpen;
    private bool _isExiting;
    private bool _isInitialized;
    private bool _isSplashFinished;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 二重起動防止
        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            System.Windows.MessageBox.Show(
                "ClearFPS はすでに起動しています。タスクトレイのアイコンから設定を開いてください。",
                "ClearFPS",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // 1. スプラッシュ画面を最優先で即時表示（重いサービス初期化でUIスレッドをブロックしない）
        var splashWindow = new SplashWindow();
        splashWindow.SplashFinished += OnSplashFinished;
        splashWindow.Show();

        // 2. スプラッシュ表示と並行して即座にバックグラウンド初期化を開始
        _ = InitializeApplicationAsync();
    }

    private async Task InitializeApplicationAsync()
    {
        try
        {
            // GPU監視は初期化が重いためバックグラウンドで独立起動し、フレーム計測の開始を待たせない
            _ = Task.Run(() =>
            {
                var hw = new HardwareMonitorService();
                if (_isExiting)
                {
                    hw.Dispose();
                    return;
                }
                _hardwareMonitor = hw;
            });

            // 設定読み込み・ETWフレーム計測セッション開始を最速で完了
            var initResult = await Task.Run(() =>
            {
                var settingsService = new SettingsService();
                var settings = settingsService.Load();
                var frameMetrics = new FrameMetricsService();
                var detector = new GameProcessDetector(frameMetrics);

                return (settingsService, settings, frameMetrics, detector);
            });

            if (_isExiting)
            {
                initResult.frameMetrics.Dispose();
                return;
            }

            _settingsService = initResult.settingsService;
            _settings = initResult.settings;
            _userOverlayVisible = _settings.OverlayVisibleOnStartup;
            _frameMetrics = initResult.frameMetrics;
            _networkMonitor = new NetworkMonitorService();
            _processDetector = initResult.detector;

            // グローバルホットキー登録（専用メッセージウィンドウで常時受信）
            _hotkeyService = new HotkeyService();
            _hotkeyService.ToggleOverlayPressed += OnToggleOverlay;
            _hotkeyService.Register(
                _settings.HotkeyModifiers,
                _settings.HotkeyVirtualKey);

            // オーバーレイウィンドウ初期化
            _overlayWindow = new OverlayWindow();
            _overlayWindow.PositionDragged += OnOverlayPositionDragged;
            _overlayWindow.Show();
            _overlayWindow.ApplySettings(_settings);

            // タスクトレイアイコン構築
            InitializeTrayIcon();

            // 設定画面を構築（表示はスプラッシュ終了後）
            _settingsWindow = new SettingsWindow(
                _settings,
                _settingsService.SettingsFilePath,
                () => _processDetector.GetSelectableRunningProcesses());
            _settingsWindow.SettingsChanged += OnSettingsChanged;
            _settingsWindow.HotkeyChanged += OnHotkeyChanged;
            _settingsWindow.ToggleOverlayRequested += OnToggleOverlay;
            _settingsWindow.DragModeToggled += OnDragModeToggled;
            _settingsWindow.ExitAppRequested += ExitApplication;
            _settingsWindow.UpdateOverlayState(_userOverlayVisible);

            // 補助センサー（GPU温度・ネットワーク）はUIスレッドをブロックしないよう別スレッドで1秒ごとに更新
            _auxSensorTimer = new System.Threading.Timer(_ => UpdateAuxiliarySensors(), null, 0, 1000);

            // 高速フレームレート更新タイマー開始（UIスレッドをブロックせず200ms周期で追従）
            int intervalMs = Math.Clamp(_settings.UpdateIntervalMs, 100, 250);
            _updateTimer = new DispatcherTimer(DispatcherPriority.Normal)
            {
                Interval = TimeSpan.FromMilliseconds(intervalMs)
            };
            _updateTimer.Tick += OnUpdateTick;
            _updateTimer.Start();

            // 初回メトリクス即時反映
            OnUpdateTick(null, EventArgs.Empty);

            _isInitialized = true;
            if (_isSplashFinished && !_isExiting)
            {
                ShowSettingsWindow();
            }
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                $"初期化中にエラーが発生しました:\n{ex.Message}",
                "ClearFPS",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            ExitApplication();
        }
    }

    private void OnSplashFinished()
    {
        _isSplashFinished = true;
        if (_isInitialized && !_isExiting)
        {
            ShowSettingsWindow();
        }
    }

    private void InitializeTrayIcon()
    {
        _generatedTrayIcon = CreateTrayIcon();
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _generatedTrayIcon,
            Text = "ClearFPS - ゲームオーバーレイ",
            Visible = true
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("設定を開く", null, (_, _) => Dispatcher.Invoke(ShowSettingsWindow));
        menu.Items.Add("オーバーレイ表示切替", null, (_, _) => Dispatcher.Invoke(OnToggleOverlay));
        menu.Items.Add("マウスで位置をドラッグ調整", null, (_, _) => Dispatcher.Invoke(() => OnDragModeToggled(!_isDragMode)));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("終了", null, (_, _) => Dispatcher.Invoke(ExitApplication));

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(ShowSettingsWindow);
    }

    private static Icon CreateTrayIcon()
    {
        // Blender で制作したマルチ解像度アイコンを優先使用
        string icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (File.Exists(icoPath))
        {
            try
            {
                return new Icon(icoPath);
            }
            catch
            {
                // 読み込み失敗時はフォールバック描画へ
            }
        }

        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(17, 22, 34));
        using var pen = new Pen(Color.FromArgb(0, 212, 138), 2.5f);
        g.DrawRectangle(pen, 3, 3, 25, 25);
        using var font = new Font("Consolas", 11, System.Drawing.FontStyle.Bold);
        using var brush = new SolidBrush(Color.FromArgb(0, 255, 156));
        g.DrawString("FP", font, brush, 4, 7);

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            Native.NativeMethods.DestroyIcon(hIcon);
        }
    }

    private void ShowSettingsWindow()
    {
        if (_settingsWindow is null) return;
        _settingsWindow.Show();
        if (_settingsWindow.WindowState == WindowState.Minimized)
        {
            _settingsWindow.WindowState = WindowState.Normal;
        }
        _settingsWindow.Activate();
    }

    /// <summary>GPU温度・通信速度などの重いI/Oをバックグラウンドで非同期更新</summary>
    private void UpdateAuxiliarySensors()
    {
        if (_isExiting) return;

        bool needGpu = _settings.ShowGpuTemp || _isSettingsOpen;
        bool needNet = _settings.ShowNetworkSpeed || _settings.ShowWifiLinkSpeed;

        float? gpuTemp = null;
        string gpuName = "検出中...";
        bool updatedGpu = false;

        if (needGpu && _hardwareMonitor is { } hw)
        {
            (gpuTemp, gpuName) = hw.Update();
            updatedGpu = true;
        }

        double downBps = 0, upBps = 0;
        bool hasNet = false;
        double? wifiMbps = null;
        bool updatedNet = false;

        if (needNet && _networkMonitor is { } net)
        {
            (downBps, upBps, hasNet, wifiMbps, _) = net.Update();
            updatedNet = true;
        }

        lock (_auxSync)
        {
            if (updatedGpu)
            {
                _cachedGpuTemp = gpuTemp;
                _cachedGpuName = gpuName;
            }
            if (updatedNet)
            {
                _cachedDownBps = downBps;
                _cachedUpBps = upBps;
                _cachedHasNetSpeed = hasNet;
                _cachedWifiLinkMbps = wifiMbps;
            }
        }
    }

    private void OnUpdateTick(object? sender, EventArgs e)
    {
        if (_isExiting || _overlayWindow is null ||
            _frameMetrics is null || _processDetector is null)
        {
            return;
        }

        // 1. ターゲットゲームとモニター/DPI情報を取得
        var target = _processDetector.DetectCurrentTarget(_settings.ManualTargetProcessName);
        int targetPid = target?.ProcessId ?? 0;

        // 2. FPS・遅延はインメモリから即座に取得し、GPU/ネットワークはバックグラウンドキャッシュを参照
        var (fps, latencyMs, hasFrameData) = _frameMetrics.GetMetricsForProcess(
            targetPid,
            Environment.ProcessId,
            target?.RelatedProcessIds);

        float? gpuTemp;
        string gpuName;
        double downBps, upBps;
        bool hasNetSpeed;
        double? wifiLinkMbps;
        lock (_auxSync)
        {
            gpuTemp = _cachedGpuTemp;
            gpuName = _cachedGpuName;
            downBps = _cachedDownBps;
            upBps = _cachedUpBps;
            hasNetSpeed = _cachedHasNetSpeed;
            wifiLinkMbps = _cachedWifiLinkMbps;
        }

        var metrics = new OverlayMetrics
        {
            Fps = fps,
            HasFps = hasFrameData,
            GpuTemperatureC = gpuTemp,
            GpuName = gpuName,
            GraphicLatencyMs = latencyMs,
            HasLatency = hasFrameData,
            DownloadBps = downBps,
            UploadBps = upBps,
            HasNetworkSpeed = hasNetSpeed,
            WifiLinkSpeedMbps = wifiLinkMbps,
            TargetProcessName = target?.ProcessName ?? string.Empty,
            TargetProcessId = targetPid,
            IsGameDetected = target is not null,
            IsEtwActive = _frameMetrics.IsEtwActive,
            StatusNote = _frameMetrics.ModeDescription
        };

        // 3. 表示判定（設定画面表示中やドラッグ配置中はリアルタイムプレビューのため表示を維持）
        bool isSettingsOpen = _settingsWindow is { IsVisible: true };
        _isSettingsOpen = isSettingsOpen;
        bool shouldShow = _userOverlayVisible &&
                          (!_settings.ShowOnlyWhenGameFocused || target is not null || isSettingsOpen || _isDragMode);

        if (shouldShow)
        {
            if (!_overlayWindow.IsVisible)
            {
                _overlayWindow.Show();
                _overlayWindow.SetDragMode(_isDragMode);
            }

            _overlayWindow.UpdateMetrics(metrics, _settings);

            if (target is not null)
            {
                _overlayWindow.UpdatePosition(_settings, target.MonitorBounds, target.DpiScaleX, target.DpiScaleY);
            }
            else
            {
                var (bounds, sx, sy) = _processDetector.GetFallbackMonitorInfo();
                _overlayWindow.UpdatePosition(_settings, bounds, sx, sy);
            }

            _overlayWindow.EnsureTopmost();
        }
        else if (_overlayWindow.IsVisible)
        {
            _overlayWindow.Hide();
        }

        // 4. 設定画面が開いていればライブステータスを更新
        if (isSettingsOpen)
        {
            _settingsWindow!.UpdateLiveStatus(metrics);
        }
    }

    private void OnToggleOverlay()
    {
        _userOverlayVisible = !_userOverlayVisible;
        _settings.OverlayVisibleOnStartup = _userOverlayVisible;
        _settingsService?.Save(_settings);

        if (!_userOverlayVisible && _isDragMode)
        {
            OnDragModeToggled(false);
        }

        _settingsWindow?.UpdateOverlayState(_userOverlayVisible);
        OnUpdateTick(null, EventArgs.Empty);
    }

    private void OnDragModeToggled(bool enabled)
    {
        _isDragMode = enabled;
        if (enabled && !_userOverlayVisible)
        {
            _userOverlayVisible = true;
            _settingsWindow?.UpdateOverlayState(true);
        }

        _overlayWindow?.SetDragMode(enabled);
        _settingsWindow?.UpdateDragModeState(enabled);
        OnUpdateTick(null, EventArgs.Empty);
    }

    private void OnOverlayPositionDragged(double x, double y)
    {
        _settings.Anchor = OverlayAnchor.Custom;
        _settings.OffsetX = x;
        _settings.OffsetY = y;
        _settingsService?.Save(_settings);
        _settingsWindow?.SyncPositionFromDrag(x, y);
    }

    private void OnSettingsChanged(AppSettings updated)
    {
        _settings = updated;
        _settingsService?.Save(_settings);
        _overlayWindow?.ApplySettings(_settings);
        OnUpdateTick(null, EventArgs.Empty);
    }

    private bool OnHotkeyChanged(uint modifiers, uint virtualKey)
    {
        if (_hotkeyService is null) return false;
        return _hotkeyService.Register(modifiers, virtualKey);
    }

    private void ExitApplication()
    {
        if (_isExiting) return;
        _isExiting = true;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // 終了時の全リソース自動解放
        _updateTimer?.Stop();
        _auxSensorTimer?.Dispose();
        _hotkeyService?.Dispose();
        _frameMetrics?.Dispose();
        _hardwareMonitor?.Dispose();

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _generatedTrayIcon?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();

        base.OnExit(e);
    }
}
