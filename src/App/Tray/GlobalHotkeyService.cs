using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace ProjectCCCAA7P.Tray;

/// <summary>
/// Lightweight Win32 RegisterHotKey listener (Ctrl+Alt+P) on a hidden message-only HWND.
/// </summary>
internal sealed class GlobalHotkeyService : IDisposable
{
    private const int HotkeyId = 0x5043; // "PC"
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkP = 0x50;
    private static readonly nint HwndMessage = new(-3);

    private readonly HwndSource _source;
    private bool _registered;
    private bool _disposed;

    public event Action? HotkeyPressed;
    public bool IsRegistered => _registered;

    public GlobalHotkeyService()
    {
        var parameters = new HwndSourceParameters("CCCAA7P_HotkeySink")
        {
            ParentWindow = HwndMessage,
            Width = 0,
            Height = 0,
            WindowStyle = 0,
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
    }

    public bool SetEnabled(bool enabled)
    {
        if (_disposed) return false;

        if (enabled && !_registered)
        {
            _registered = RegisterHotKey(_source.Handle, HotkeyId, ModControl | ModAlt | ModNoRepeat, VkP);
            return _registered;
        }

        if (!enabled && _registered)
        {
            UnregisterHotKey(_source.Handle, HotkeyId);
            _registered = false;
        }

        return true;
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam == HotkeyId)
        {
            HotkeyPressed?.Invoke();
            handled = true;
        }
        return 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_registered)
        {
            UnregisterHotKey(_source.Handle, HotkeyId);
            _registered = false;
        }
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint hWnd, int id);
}
