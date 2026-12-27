using System.Runtime.InteropServices;
using System.Text;

namespace ClevoCore.Dchu;

/// <summary>
/// Zero-polling background listener for Clevo hardware Fn notify events via the existing
/// WHQL-signed acpibridge1 driver (ACPI\CLV0001). Also watches DCHUService's "OutLog" channel
/// (wevtapi.dll EvtSubscribe) on the same wait thread so if DCHUService.exe starts after us at boot
/// ("dchu^110") and claims the single ACPI\CLV0001 wait slot, we immediately re-arm and never lose events.
/// Works non-elevated and is Riot Vanguard safe.
/// </summary>
public sealed class AcpiEventListener : IDisposable
{
    public const string DefaultDevicePath = @"\\?\ACPI#CLV0001#1#{86994c74-ad43-4812-b7e7-0c420b5c5fd7}";
    public const string DefaultOutLogChannel = "OutLog";

    private const uint IoctlWaitEvent = 0x00322404;
    private const uint IoctlGetNotifyValue = 0x00322408;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareReadWrite = 0x00000003;
    private const uint OpenExisting = 3;
    private const uint WaitObject0 = 0x00000000;
    private const uint WaitInfinite = 0xFFFFFFFF;
    private const int EvtSubscribeToFutureEvents = 1;
    private const int EvtRenderEventXml = 1;
    private const int ErrorInsufficientBuffer = 122;

    private readonly object _sync = new();
    private readonly nint _hDev;
    private readonly nint _acpiEvent;
    private readonly nint _stopEvent;
    private readonly nint _outLogSub;
    private readonly nint _outLogEvent;
    private readonly byte[] _handleBytes;
    private readonly Thread _thread;
    private bool _disposed;

    public event Action<uint>? EventReceived;

    private AcpiEventListener(nint hDev, nint acpiEvent, nint stopEvent, nint outLogSub, nint outLogEvent)
    {
        _hDev = hDev;
        _acpiEvent = acpiEvent;
        _stopEvent = stopEvent;
        _outLogSub = outLogSub;
        _outLogEvent = outLogEvent;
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

        // Optional secondary watch on DCHUService's OutLog to detect boot/restart steal ("dchu^110").
        nint outLogEvent = CreateEventW(0, manualReset: true, initialState: false, null);
        nint outLogSub = 0;
        if (outLogEvent != 0)
        {
            outLogSub = EvtSubscribe(0, outLogEvent, DefaultOutLogChannel, "*", 0, 0, 0, EvtSubscribeToFutureEvents);
            if (outLogSub == 0)
            {
                CloseHandle(outLogEvent);
                outLogEvent = 0;
            }
        }

        return new AcpiEventListener(hDev, acpiEvent, stopEvent, outLogSub, outLogEvent);
    }

    /// <summary>
    /// Returns true if an OutLog message indicates DCHUService.exe just entered DoEventWork() ("dchu^110")
    /// and claimed the single ACPI\CLV0001 wait-event slot.
    /// </summary>
    public static bool IsDchuServiceClaimMessage(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        ReadOnlySpan<char> span = text.AsSpan().Trim();
        return span.Equals("dchu^110", StringComparison.Ordinal)
            || span.Contains("<Data>dchu^110</Data>", StringComparison.Ordinal);
    }

    /// <summary>
    /// Extracts the EC notify code from DCHUService's OutLog message ("Arg001^&lt;decimal&gt;")
    /// or its rendered Event XML ("...&lt;Data&gt;Arg001^&lt;decimal&gt;&lt;/Data&gt;...").
    /// </summary>
    public static bool TryParseOutLogNotifyCode(string? text, out uint code)
    {
        code = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        ReadOnlySpan<char> span = text.AsSpan().Trim();
        int idx = span.IndexOf("<Data>Arg001^", StringComparison.Ordinal);
        int start;
        if (idx >= 0)
        {
            start = idx + "<Data>Arg001^".Length;
        }
        else if (span.StartsWith("Arg001^", StringComparison.Ordinal))
        {
            start = "Arg001^".Length;
        }
        else
        {
            return false;
        }

        int end = start;
        while (end < span.Length && span[end] >= '0' && span[end] <= '9')
        {
            end++;
        }

        if (end == start) return false;
        if (end < span.Length && span[end] != '<' && !char.IsWhiteSpace(span[end])) return false;

        return uint.TryParse(span[start..end], out code) && code != 0;
    }

    /// <summary>
    /// Re-registers the Win32 event handle with acpibridge1 (e.g., after S3/Modern Standby resume
    /// or after DCHUService.exe starts and logs "dchu^110").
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
        nint[] handles = _outLogEvent != 0
            ? [_stopEvent, _acpiEvent, _outLogEvent]
            : [_stopEvent, _acpiEvent];

        byte[] zeroIn = new byte[4];
        byte[] outBuf = new byte[8];
        nint[] evtBatch = new nint[16];
        byte[] xmlBuf = new byte[4096];

        while (!_disposed)
        {
            uint wait = WaitForMultipleObjects((uint)handles.Length, handles, bWaitAll: false, WaitInfinite);
            if (wait == WaitObject0 + 1)
            {
                HandleDirectAcpiSignal(zeroIn, outBuf);
            }
            else if (_outLogEvent != 0 && wait == WaitObject0 + 2)
            {
                HandleOutLogSignal(evtBatch, ref xmlBuf);
            }
            else
            {
                // Index 0 is _stopEvent; any wait failure also exits cleanly.
                break;
            }
        }
    }

    private void HandleDirectAcpiSignal(byte[] zeroIn, byte[] outBuf)
    {
        uint code = 0;
        bool gotCode;
        lock (_sync)
        {
            if (_disposed) return;
            ResetEvent(_acpiEvent);
            gotCode = DeviceIoControl(_hDev, IoctlGetNotifyValue, zeroIn, 4, outBuf, 8, out uint ret, 0) && ret >= 4;
            if (gotCode)
            {
                code = BitConverter.ToUInt32(outBuf, 0);
            }
            // Re-arm immediately so rapid Fn keypresses (e.g., Fn + +) are never missed.
            DeviceIoControl(_hDev, IoctlWaitEvent, _handleBytes, 8, null, 0, out _, 0);
        }

        if (gotCode && code != 0)
        {
            DispatchNotify(code);
        }
    }

    private void HandleOutLogSignal(nint[] batch, ref byte[] xmlBuf)
    {
        ResetEvent(_outLogEvent);
        bool shouldRearm = false;

        while (!_disposed && EvtNext(_outLogSub, batch.Length, batch, timeout: 0, flags: 0, out int count) && count > 0)
        {
            for (int i = 0; i < count; i++)
            {
                nint hEvent = batch[i];
                try
                {
                    string? xml = RenderEventXml(hEvent, ref xmlBuf);
                    if (IsDchuServiceClaimMessage(xml))
                    {
                        shouldRearm = true;
                    }
                    else if (TryParseOutLogNotifyCode(xml, out uint code))
                    {
                        shouldRearm = true;
                        DispatchNotify(code);
                    }
                }
                finally
                {
                    EvtClose(hEvent);
                }
            }
        }

        if (shouldRearm && !_disposed)
        {
            // Give DCHUService.DoEventWork() ~300ms to finish its own initial IOCTL_ACPIBIOS_WAIT_EVENT, then reclaim.
            Thread.Sleep(300);
            Rearm();
        }
    }

    private static string? RenderEventXml(nint hEvent, ref byte[] buffer)
    {
        if (!EvtRender(0, hEvent, EvtRenderEventXml, buffer.Length, buffer, out int used, out _))
        {
            if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || used <= 0 || used > 65536)
            {
                return null;
            }
            buffer = new byte[used];
            if (!EvtRender(0, hEvent, EvtRenderEventXml, buffer.Length, buffer, out used, out _))
            {
                return null;
            }
        }

        int byteLen = used >= 2 && buffer[used - 1] == 0 && buffer[used - 2] == 0 ? used - 2 : used;
        return byteLen > 0 ? Encoding.Unicode.GetString(buffer, 0, byteLen) : null;
    }

    private void DispatchNotify(uint code)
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

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            SetEvent(_stopEvent);
        }

        _thread.Join(500);
        if (_outLogSub != 0) EvtClose(_outLogSub);
        if (_outLogEvent != 0) CloseHandle(_outLogEvent);
        CloseHandle(_acpiEvent);
        CloseHandle(_stopEvent);
        CloseHandle(_hDev);
    }

    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint EvtSubscribe(
        nint session, nint signalEvent, string channelPath, string query,
        nint bookmark, nint context, nint callback, int flags);

    [DllImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtNext(
        nint resultSet, int eventsSize, [Out] nint[] events, int timeout, int flags, out int returned);

    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtRender(
        nint context, nint fragment, int flags, int bufferSize, [Out] byte[] buffer,
        out int bufferUsed, out int propertyCount);

    [DllImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtClose(nint obj);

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
