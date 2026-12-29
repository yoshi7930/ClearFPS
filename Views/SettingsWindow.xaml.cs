using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClearFPS.Models;
using ClearFPS.Native;
using ClearFPS.Services;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace ClearFPS.Views;

/// <summary>
/// リアルタイムプレビュー・ホットキー設定・位置微調整を行う設定画面
/// </summary>
public partial class SettingsWindow : Window
{
    private const string AutoDetectLabel = "自動検出（ランチャー除外・スタンドアローン対応）";

    private readonly AppSettings _settings;
    private readonly Func<List<string>> _getProcessesFunc;
    private bool _isInitializing = true;
    private bool _isDragMode;
    private bool _isCapturingHotkey;

    public event Action<AppSettings>? SettingsChanged;
    public event Func<uint, uint, bool>? HotkeyChanged;
    public event Action? ToggleOverlayRequested;
    public event Action<bool>? DragModeToggled;
    public event Action? ExitAppRequested;

    public SettingsWindow(AppSettings settings, string settingsFilePath, Func<List<string>> getProcessesFunc)
    {
        InitializeComponent();
        _settings = settings;
        _getProcessesFunc = getProcessesFunc;
        SettingsPathText.Text = $"設定保存先: {settingsFilePath}";

        PopulateFonts();
        RefreshProcessList();
        LoadSettingsToControls();

        _isInitializing = false;
    }

    private void PopulateFonts()
    {
        var preferred = new[] { "Consolas", "Cascadia Mono", "Segoe UI", "Meiryo UI", "Arial", "Bahnschrift" };
        var systemFonts = Fonts.SystemFontFamilies
            .Select(f => f.Source)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var ordered = preferred
            .Where(p => systemFonts.Contains(p, StringComparer.OrdinalIgnoreCase))
            .Concat(systemFonts.Where(s => !preferred.Contains(s, StringComparer.OrdinalIgnoreCase)))
            .ToList();

        FontFamilyComboBox.ItemsSource = ordered;
    }

    private void RefreshProcessList()
    {
        bool prevInit = _isInitializing;
        _isInitializing = true;

        var items = new List<string> { AutoDetectLabel };
        items.AddRange(_getProcessesFunc());

        if (!string.IsNullOrWhiteSpace(_settings.ManualTargetProcessName) &&
            !items.Contains(_settings.ManualTargetProcessName, StringComparer.OrdinalIgnoreCase))
        {
            items.Add(_settings.ManualTargetProcessName);
        }

        ProcessComboBox.ItemsSource = items;
        ProcessComboBox.SelectedItem = string.IsNullOrWhiteSpace(_settings.ManualTargetProcessName)
            ? AutoDetectLabel
            : items.FirstOrDefault(i => i.Equals(_settings.ManualTargetProcessName, StringComparison.OrdinalIgnoreCase)) ?? AutoDetectLabel;

        _isInitializing = prevInit;
    }

    private void LoadSettingsToControls()
    {
        HotkeyTextBox.Text = HotkeyService.FormatHotkey(_settings.HotkeyModifiers, _settings.HotkeyVirtualKey);
        ShowFpsCheck.IsChecked = _settings.ShowFps;
        ShowGpuTempCheck.IsChecked = _settings.ShowGpuTemp;
        ShowLatencyCheck.IsChecked = _settings.ShowLatency;
        ShowNetSpeedCheck.IsChecked = _settings.ShowNetworkSpeed;
        ShowWifiLinkCheck.IsChecked = _settings.ShowWifiLinkSpeed;
        ShowCurrentTimeCheck.IsChecked = _settings.ShowCurrentTime;
        ShowLabelsCheck.IsChecked = _settings.ShowLabels;
        ShowGameNameCheck.IsChecked = _settings.ShowGameName;
        OnlyWhenGameCheck.IsChecked = _settings.ShowOnlyWhenGameFocused;
        ExcludeFromCaptureCheck.IsChecked = _settings.ExcludeFromCapture;

        FontFamilyComboBox.SelectedItem = _settings.FontFamily;
        if (FontFamilyComboBox.SelectedItem is null && FontFamilyComboBox.Items.Count > 0)
        {
            FontFamilyComboBox.SelectedIndex = 0;
        }

        FontSizeSlider.Value = _settings.FontSize;
        FontSizeValueText.Text = $"{_settings.FontSize:0} px";

        VerticalLayoutRadio.IsChecked = _settings.Layout == OverlayLayout.Vertical;
        HorizontalLayoutRadio.IsChecked = _settings.Layout == OverlayLayout.Horizontal;

        TextColorHexBox.Text = _settings.TextColor;

        BgOpacitySlider.Value = _settings.BackgroundOpacity;
        BgOpacityValueText.Text = $"{_settings.BackgroundOpacity * 100:0}%";

        OffsetXSlider.Value = Math.Clamp(_settings.OffsetX, OffsetXSlider.Minimum, OffsetXSlider.Maximum);
        OffsetYSlider.Value = Math.Clamp(_settings.OffsetY, OffsetYSlider.Minimum, OffsetYSlider.Maximum);
        OffsetXValueText.Text = $"{_settings.OffsetX:0} px";
        OffsetYValueText.Text = $"{_settings.OffsetY:0} px";
    }

    /// <summary>ドラッグ配置による座標変更を設定画面スライダーへ同期</summary>
    public void SyncPositionFromDrag(double x, double y)
    {
        _isInitializing = true;
        _settings.Anchor = OverlayAnchor.Custom;
        _settings.OffsetX = x;
        _settings.OffsetY = y;
        OffsetXSlider.Value = Math.Clamp(x, OffsetXSlider.Minimum, OffsetXSlider.Maximum);
        OffsetYSlider.Value = Math.Clamp(y, OffsetYSlider.Minimum, OffsetYSlider.Maximum);
        OffsetXValueText.Text = $"{x:0} px";
        OffsetYValueText.Text = $"{y:0} px";
        _isInitializing = false;
    }

    /// <summary>オーバーレイ表示状態ボタンの文言を更新</summary>
    public void UpdateOverlayState(bool isVisible)
    {
        ToggleOverlayButton.Content = isVisible ? "オーバーレイ: 表示中" : "オーバーレイ: 非表示";
    }

    /// <summary>ドラッグ配置モードのボタン状態を更新</summary>
    public void UpdateDragModeState(bool enabled)
    {
        _isDragMode = enabled;
        DragModeButton.Content = enabled ? "ドラッグ配置を終了" : "マウスで位置をドラッグ調整";
    }

    /// <summary>リアルタイムのハードウェア・ターゲット情報を画面に反映</summary>
    public void UpdateLiveStatus(OverlayMetrics metrics)
    {
        GpuStatusText.Text = metrics.GpuTemperatureC.HasValue
            ? $"{metrics.GpuName} ({metrics.GpuTemperatureC.Value:0.0} °C)"
            : metrics.GpuName;

        TargetStatusText.Text = metrics.IsGameDetected
            ? $"{metrics.TargetProcessName} (PID: {metrics.TargetProcessId})"
            : "自動検出待機中（ゲームを起動すると自動追従します）";

        MeasureModeText.Text = metrics.StatusNote;
        RestartAdminButton.Visibility = metrics.IsEtwActive ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SettingControl_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;

        _settings.ShowFps = ShowFpsCheck.IsChecked == true;
        _settings.ShowGpuTemp = ShowGpuTempCheck.IsChecked == true;
        _settings.ShowLatency = ShowLatencyCheck.IsChecked == true;
        _settings.ShowNetworkSpeed = ShowNetSpeedCheck.IsChecked == true;
        _settings.ShowWifiLinkSpeed = ShowWifiLinkCheck.IsChecked == true;
        _settings.ShowCurrentTime = ShowCurrentTimeCheck.IsChecked == true;
        _settings.ShowLabels = ShowLabelsCheck.IsChecked == true;
        _settings.ShowGameName = ShowGameNameCheck.IsChecked == true;
        _settings.ShowOnlyWhenGameFocused = OnlyWhenGameCheck.IsChecked == true;
        _settings.ExcludeFromCapture = ExcludeFromCaptureCheck.IsChecked == true;

        if (FontFamilyComboBox.SelectedItem is string font)
        {
            _settings.FontFamily = font;
        }

        _settings.FontSize = Math.Round(FontSizeSlider.Value, 0);
        FontSizeValueText.Text = $"{_settings.FontSize:0} px";

        _settings.Layout = HorizontalLayoutRadio.IsChecked == true
            ? OverlayLayout.Horizontal
            : OverlayLayout.Vertical;

        _settings.BackgroundOpacity = Math.Round(BgOpacitySlider.Value, 2);
        BgOpacityValueText.Text = $"{_settings.BackgroundOpacity * 100:0}%";

        _settings.OffsetX = Math.Round(OffsetXSlider.Value, 0);
        _settings.OffsetY = Math.Round(OffsetYSlider.Value, 0);
        OffsetXValueText.Text = $"{_settings.OffsetX:0} px";
        OffsetYValueText.Text = $"{_settings.OffsetY:0} px";

        SettingsChanged?.Invoke(_settings);
    }

    private void TextColorHexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitializing) return;
        string text = TextColorHexBox.Text.Trim();
        if (text.StartsWith('#') && (text.Length == 7 || text.Length == 9))
        {
            _settings.TextColor = text;
            SettingsChanged?.Invoke(_settings);
        }
    }

    private void ColorPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string hex })
        {
            TextColorHexBox.Text = hex;
            _settings.TextColor = hex;
            SettingsChanged?.Invoke(_settings);
        }
    }

    private void AnchorPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<OverlayAnchor>(tag, out var anchor))
        {
            _isInitializing = true;
            _settings.Anchor = anchor;
            _settings.OffsetX = 16;
            _settings.OffsetY = 16;
            OffsetXSlider.Value = 16;
            OffsetYSlider.Value = 16;
            OffsetXValueText.Text = "16 px";
            OffsetYValueText.Text = "16 px";
            _isInitializing = false;

            SettingsChanged?.Invoke(_settings);
        }
    }

    private void ProcessComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;

        if (ProcessComboBox.SelectedItem is string selected)
        {
            _settings.ManualTargetProcessName = selected == AutoDetectLabel ? string.Empty : selected;
            SettingsChanged?.Invoke(_settings);
        }
    }

    private void RefreshProcessesButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshProcessList();
    }

    private void HotkeyTextBox_GotFocus(object sender, RoutedEventArgs e)
    {
        _isCapturingHotkey = true;
        HotkeyStatusText.Text = "キーを入力してください...";
    }

    private void HotkeyTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _isCapturingHotkey = false;
        HotkeyTextBox.Text = HotkeyService.FormatHotkey(_settings.HotkeyModifiers, _settings.HotkeyVirtualKey);
    }

    private void HotkeyTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_isCapturingHotkey) return;
        e.Handled = true;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        // 修飾キー単体の押下は確定させない
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.None)
        {
            return;
        }

        uint modifiers = 0;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) modifiers |= NativeMethods.MOD_CONTROL;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) modifiers |= NativeMethods.MOD_SHIFT;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) modifiers |= NativeMethods.MOD_ALT;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) modifiers |= NativeMethods.MOD_WIN;

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return;

        bool ok = HotkeyChanged?.Invoke(modifiers, vk) ?? false;
        if (ok)
        {
            _settings.HotkeyModifiers = modifiers;
            _settings.HotkeyVirtualKey = vk;
            HotkeyTextBox.Text = HotkeyService.FormatHotkey(modifiers, vk);
            HotkeyStatusText.Text = "登録完了・保存済み";
            SettingsChanged?.Invoke(_settings);
        }
        else
        {
            HotkeyStatusText.Text = "他アプリと競合しています";
        }
    }

    private void ToggleOverlayButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleOverlayRequested?.Invoke();
    }

    private void DragModeButton_Click(object sender, RoutedEventArgs e)
    {
        DragModeToggled?.Invoke(!_isDragMode);
    }

    private void RestartAdminButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath)) return;

            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas"
            });

            ExitAppRequested?.Invoke();
        }
        catch
        {
            // ユーザーがUACをキャンセルした場合はそのまま継続
        }
    }

    private void MinimizeToTrayButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    private void ExitAppButton_Click(object sender, RoutedEventArgs e)
    {
        ExitAppRequested?.Invoke();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // ×ボタンで閉じた場合は終了せずタスクトレイへ常駐
        e.Cancel = true;
        if (_isDragMode)
        {
            DragModeToggled?.Invoke(false);
        }
        Hide();
    }
}
