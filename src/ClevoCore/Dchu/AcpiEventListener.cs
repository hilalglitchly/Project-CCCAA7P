using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ClevoCore.Dchu;

/// <summary>
/// Zero-polling background listener for Clevo hardware Fn notify events.
/// Prefers subscribing to DCHUService's "OutLog" Windows Event Log channel (wevtapi.dll EvtSubscribe)
/// when CCDCHUService is running/auto-start so we never race DCHUService.exe over the single
/// ACPI\CLV0001 wait-event slot at boot or resume. Falls back to direct ACPI\CLV0001 IOCTL otherwise.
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
    private const string DchuServiceKeyPath = @"SYSTEM\CurrentControlSet\Services\CCDCHUService";

    private readonly object _sync = new();
    private readonly nint _hDev;
    private readonly nint _evtSubscription;
    private readonly nint _signalEvent;
    private readonly nint _stopEvent;
    private readonly byte[]? _handleBytes;
    private readonly Thread _thread;
    private bool _disposed;

    public string TransportName { get; }
    public event Action<uint>? EventReceived;

    private AcpiEventListener(nint hDev, nint evtSubscription, nint signalEvent, nint stopEvent, string transportName)
    {
        _hDev = hDev;
        _evtSubscription = evtSubscription;
        _signalEvent = signalEvent;
        _stopEvent = stopEvent;
        TransportName = transportName;
        _handleBytes = hDev != 0 ? BitConverter.GetBytes(signalEvent.ToInt64()) : null;

        _thread = new Thread(_evtSubscription != 0 ? OutLogListenLoop : DirectAcpiListenLoop)
        {
            IsBackground = true,
            Name = "AcpiEventListener",
        };
        _thread.Start();
    }

    public static AcpiEventListener? TryStart(string devicePath = DefaultDevicePath)
    {
        if (!Environment.Is64BitProcess) return null;

        if (IsDchuServiceExpected())
        {
            AcpiEventListener? outLogListener = TryStartOutLog(DefaultOutLogChannel);
            if (outLogListener is not null)
            {
                return outLogListener;
            }
        }

        return TryStartDirectAcpi(devicePath);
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

    private static bool IsDchuServiceExpected()
    {
        try
        {
            if (Process.GetProcessesByName("DCHUService").Length > 0)
            {
                return true;
            }
        }
        catch
        {
            // Fall through to service StartType registry check.
        }

        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(DchuServiceKeyPath);
            if (key?.GetValue("Start") is int startType && startType == 2) // SERVICE_AUTO_START
            {
                return true;
            }
        }
        catch
        {
            // Ignore registry access failures.
        }

        return false;
    }

    private static AcpiEventListener? TryStartOutLog(string channel)
    {
        nint signalEvent = CreateEventW(0, manualReset: true, initialState: false, null);
        nint stopEvent = CreateEventW(0, manualReset: true, initialState: false, null);
        if (signalEvent == 0 || stopEvent == 0)
        {
            if (signalEvent != 0) CloseHandle(signalEvent);
            if (stopEvent != 0) CloseHandle(stopEvent);
            return null;
        }

        nint sub = EvtSubscribe(0, signalEvent, channel, "*", 0, 0, 0, EvtSubscribeToFutureEvents);
        if (sub == 0)
        {
            CloseHandle(signalEvent);
            CloseHandle(stopEvent);
            return null;
        }

        return new AcpiEventListener(0, sub, signalEvent, stopEvent, channel);
    }

    private static AcpiEventListener? TryStartDirectAcpi(string devicePath)
    {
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

        return new AcpiEventListener(hDev, 0, acpiEvent, stopEvent, @"ACPI\CLV0001");
    }

    /// <summary>
    /// Re-registers the Win32 event handle with acpibridge1 when running in direct ACPI fallback mode.
    /// In OutLog mode the Event Log subscription survives sleep/resume automatically.
    /// </summary>
    public void Rearm()
    {
        lock (_sync)
        {
            if (_disposed || _hDev == 0 || _handleBytes is null) return;
            DeviceIoControl(_hDev, IoctlWaitEvent, _handleBytes, 8, null, 0, out _, 0);
        }
    }

    private void OutLogListenLoop()
    {
        nint[] handles = [_stopEvent, _signalEvent];
        nint[] batch = new nint[16];
        byte[] xmlBuf = new byte[4096];

        while (!_disposed)
        {
            uint wait = WaitForMultipleObjects(2, handles, bWaitAll: false, WaitInfinite);
            if (wait != WaitObject0 + 1)
            {
                break;
            }

            // Reset before draining EvtNext so concurrent arrivals re-signal instead of losing a wakeup.
            ResetEvent(_signalEvent);

            while (!_disposed && EvtNext(_evtSubscription, batch.Length, batch, timeout: 0, flags: 0, out int count) && count > 0)
            {
                for (int i = 0; i < count; i++)
                {
                    nint hEvent = batch[i];
                    try
                    {
                        string? xml = RenderEventXml(hEvent, ref xmlBuf);
                        if (TryParseOutLogNotifyCode(xml, out uint code))
                        {
                            DispatchNotify(code);
                        }
                    }
                    finally
                    {
                        EvtClose(hEvent);
                    }
                }
            }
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

    private void DirectAcpiListenLoop()
    {
        nint[] handles = [_stopEvent, _signalEvent];
        byte[] zeroIn = new byte[4];
        byte[] outBuf = new byte[8];

        while (!_disposed)
        {
            uint wait = WaitForMultipleObjects(2, handles, bWaitAll: false, WaitInfinite);
            if (wait != WaitObject0 + 1)
            {
                break;
            }

            uint code = 0;
            bool gotCode;
            lock (_sync)
            {
                if (_disposed) break;
                ResetEvent(_signalEvent);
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
        if (_evtSubscription != 0) EvtClose(_evtSubscription);
        CloseHandle(_signalEvent);
        CloseHandle(_stopEvent);
        if (_hDev != 0) CloseHandle(_hDev);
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
