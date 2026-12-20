using System.Runtime.InteropServices;

namespace ClevoCore.Dchu;

/// <summary>
/// Zero-polling background listener for Clevo hardware Fn notify events delivered via the existing
/// WHQL-signed acpibridge1 driver (ACPI\CLV0001). Works non-elevated and is Riot Vanguard safe.
/// </summary>
public sealed class AcpiEventListener : IDisposable
{
    public const string DefaultDevicePath = @"\\?\ACPI#CLV0001#1#{86994c74-ad43-4812-b7e7-0c420b5c5fd7}";

    private const uint IoctlWaitEvent = 0x00322404;
    private const uint IoctlGetNotifyValue = 0x00322408;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareReadWrite = 0x00000003;
    private const uint OpenExisting = 3;
    private const uint WaitObject0 = 0x00000000;
    private const uint WaitInfinite = 0xFFFFFFFF;
    private const uint IdleNotifyCode = 0xFC;

    private readonly object _sync = new();
    private readonly nint _hDev;
    private readonly nint _acpiEvent;
    private readonly nint _stopEvent;
    private readonly byte[] _handleBytes;
    private readonly Thread _thread;
    private bool _disposed;

    public event Action<uint>? EventReceived;

    private AcpiEventListener(nint hDev, nint acpiEvent, nint stopEvent)
    {
        _hDev = hDev;
        _acpiEvent = acpiEvent;
        _stopEvent = stopEvent;
        _handleBytes = BitConverter.GetBytes(acpiEvent.ToInt64());

        _thread = new Thread(ListenLoop)
        {
            IsBackground = true,
            Name = "AcpiEventListener",
        };
        _thread.Start();
    }

    public static AcpiEventListener? TryStart(string devicePath = DefaultDevicePath)
    {
        if (!Environment.Is64BitProcess) return null;

        nint hDev = CreateFileW(devicePath, GenericRead | GenericWrite, FileShareReadWrite, 0, OpenExisting, 0, 0);
        if (hDev == -1)
        {
            hDev = CreateFileW(devicePath, GenericRead, FileShareReadWrite, 0, OpenExisting, 0, 0);
        }
        if (hDev == -1) return null;

        nint acpiEvent = CreateEventW(0, manualReset: true, initialState: false, null);
        nint stopEvent = CreateEventW(0, manualReset: true, initialState: false, null);
        if (acpiEvent == 0 || stopEvent == 0)
        {
            if (acpiEvent != 0) CloseHandle(acpiEvent);
            if (stopEvent != 0) CloseHandle(stopEvent);
            CloseHandle(hDev);
            return null;
        }

        byte[] handleBytes = BitConverter.GetBytes(acpiEvent.ToInt64());
        if (!DeviceIoControl(hDev, IoctlWaitEvent, handleBytes, 8, null, 0, out _, 0))
        {
            CloseHandle(acpiEvent);
            CloseHandle(stopEvent);
            CloseHandle(hDev);
            return null;
        }

        return new AcpiEventListener(hDev, acpiEvent, stopEvent);
    }

    /// <summary>
    /// Re-registers the Win32 event handle with acpibridge1 (e.g., after Modern Standby / S3 resume).
    /// </summary>
    public void Rearm()
    {
        lock (_sync)
        {
            if (_disposed) return;
            DeviceIoControl(_hDev, IoctlWaitEvent, _handleBytes, 8, null, 0, out _, 0);
        }
    }

    private void ListenLoop()
    {
        nint[] handles = [_stopEvent, _acpiEvent];
        byte[] zeroIn = new byte[4];
        byte[] outBuf = new byte[8];

        while (!_disposed)
        {
            uint wait = WaitForMultipleObjects(2, handles, bWaitAll: false, WaitInfinite);
            if (wait != WaitObject0 + 1)
            {
                // Index 0 is _stopEvent; any wait failure also exits cleanly.
                break;
            }

            uint code = 0;
            bool gotCode;
            lock (_sync)
            {
                if (_disposed) break;
                ResetEvent(_acpiEvent);
                gotCode = DeviceIoControl(_hDev, IoctlGetNotifyValue, zeroIn, 4, outBuf, 8, out uint ret, 0) && ret >= 4;
                if (gotCode)
                {
                    code = BitConverter.ToUInt32(outBuf, 0);
                }
                // Re-arm immediately so rapid Fn keypresses (e.g., Fn + +) are never missed.
                DeviceIoControl(_hDev, IoctlWaitEvent, _handleBytes, 8, null, 0, out _, 0);
            }

            if (gotCode && code != 0 && code != IdleNotifyCode)
            {
                try
                {
                    EventReceived?.Invoke(code);
                }
                catch
                {
                    // Keep listener thread alive if a UI callback throws.
                }
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            SetEvent(_stopEvent);
        }

        _thread.Join(500);
        CloseHandle(_acpiEvent);
        CloseHandle(_stopEvent);
        CloseHandle(_hDev);
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, nint lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, nint hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateEventW(
        nint lpEventAttributes, [MarshalAs(UnmanagedType.Bool)] bool manualReset,
        [MarshalAs(UnmanagedType.Bool)] bool initialState, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetEvent(nint hEvent);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ResetEvent(nint hEvent);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForMultipleObjects(
        uint nCount, nint[] lpHandles, [MarshalAs(UnmanagedType.Bool)] bool bWaitAll, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        nint hDevice, uint dwIoControlCode, byte[]? lpInBuffer, uint nInBufferSize,
        byte[]? lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, nint lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);
}
