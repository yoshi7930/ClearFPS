using System.Windows.Input;
using System.Windows.Interop;
using ClearFPS.Native;

namespace ClearFPS.Services;

/// <summary>
/// グローバルホットキーの登録・解除を管理するサービス
/// オーバーレイウィンドウの表示・非表示(Hide/Show)の影響を受けないよう、
/// 専用の非表示メッセージウィンドウ(HWND_MESSAGE)で WM_HOTKEY を常時受信する
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private const int ToggleOverlayHotkeyId = 0x5101;
    private static readonly IntPtr HwndMessage = new(-3);

    private HwndSource? _messageWindow;
    private bool _isRegistered;
    private bool _disposed;

    public event Action? ToggleOverlayPressed;

    public HotkeyService()
    {
        var parameters = new HwndSourceParameters("ClearFPS_HotkeyMessageSink")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0,
            ParentWindow = HwndMessage
        };

        _messageWindow = new HwndSource(parameters);
        _messageWindow.AddHook(WndProc);
    }

    /// <summary>ホットキーを登録する</summary>
    public bool Register(uint modifiers, uint virtualKey)
    {
        Unregister();

        if (_disposed || _messageWindow is null || _messageWindow.Handle == IntPtr.Zero || virtualKey == 0)
        {
            return false;
        }

        // MOD_NOREPEAT を付与して長押し連打を防止
        _isRegistered = NativeMethods.RegisterHotKey(
            _messageWindow.Handle,
            ToggleOverlayHotkeyId,
            modifiers | NativeMethods.MOD_NOREPEAT,
            virtualKey);

        return _isRegistered;
    }

    /// <summary>登録中のホットキーを解除する</summary>
    public void Unregister()
    {
        if (_isRegistered && _messageWindow is not null && _messageWindow.Handle != IntPtr.Zero)
        {
            NativeMethods.UnregisterHotKey(_messageWindow.Handle, ToggleOverlayHotkeyId);
            _isRegistered = false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == ToggleOverlayHotkeyId)
        {
            ToggleOverlayPressed?.Invoke();
            handled = true;
        }

        return IntPtr.Zero;
    }

    /// <summary>修飾キーと仮想キーを表示用テキストに変換する</summary>
    public static string FormatHotkey(uint modifiers, uint virtualKey)
    {
        var parts = new List<string>();
        if ((modifiers & NativeMethods.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((modifiers & NativeMethods.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((modifiers & NativeMethods.MOD_ALT) != 0) parts.Add("Alt");
        if ((modifiers & NativeMethods.MOD_WIN) != 0) parts.Add("Win");

        var key = KeyInterop.KeyFromVirtualKey((int)virtualKey);
        parts.Add(key == Key.None ? $"VK_{virtualKey:X2}" : key.ToString());
        return string.Join(" + ", parts);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Unregister();
        if (_messageWindow is not null)
        {
            _messageWindow.RemoveHook(WndProc);
            _messageWindow.Dispose();
            _messageWindow = null;
        }
    }
}
