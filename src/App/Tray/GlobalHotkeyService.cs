using System.Runtime.InteropServices;
using System.Windows.Interop;
using ClevoCore.Models;

namespace ProjectCCCAA7P.Tray;

/// <summary>
/// Lightweight Win32 RegisterHotKey listener on a hidden message-only HWND supporting customizable shortcuts.
/// </summary>
internal sealed class GlobalHotkeyService : IDisposable
{
    private const int HotkeyId = 0x5043; // "PC"
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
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

    public bool Configure(bool enabled, uint modifiers, uint virtualKey)
    {
        if (_disposed) return false;

        if (_registered)
        {
            UnregisterHotKey(_source.Handle, HotkeyId);
            _registered = false;
        }

        if (!enabled)
        {
            return true;
        }

        if (!AppConfig.IsValidHotkey(modifiers, virtualKey))
        {
            return false;
        }

        _registered = RegisterHotKey(_source.Handle, HotkeyId, modifiers | ModNoRepeat, virtualKey);
        return _registered;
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
