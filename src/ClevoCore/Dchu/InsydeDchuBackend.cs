using System.ComponentModel;
using System.Runtime.InteropServices;
using ClevoCore.Models;

namespace ClevoCore.Dchu;

/// <summary>
/// Thread-safe x64 P/Invoke backend for Clevo's signed acpibridge1 / InsydeDCHU.dll userspace bridge.
/// </summary>
public sealed class InsydeDchuBackend : IDchuBackend
{
    public const string DefaultDllPath = @"C:\Program Files (x86)\ControlCenter\DCHU\InsydeDCHU.dll";

    private const uint LoadLibrarySearchDllLoadDir = 0x00000100;
    private const uint LoadLibrarySearchDefaultDirs = 0x00001000;

    private readonly object _sync = new();
    private readonly nint _handle;
    private readonly GetDchuDataIntegerDelegate _getInteger;
    private readonly GetDchuDataBufferDelegate _getBuffer;
    private readonly SetDchuDataDelegate _setData;
    private readonly SetDchuDataExDelegate _setDataEx;
    private readonly ReadAppSettingsDelegate _readAppSettings;
    private readonly WriteAppSettingsDelegate _writeAppSettings;
    private bool _disposed;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetDchuDataIntegerDelegate(int command, ref int data);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetDchuDataBufferDelegate(int command, ref byte buffer);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int SetDchuDataDelegate(int command, byte[] buffer, int length);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int SetDchuDataExDelegate(int command, byte[] buffer, int length, ref byte outputBuffer);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadAppSettingsDelegate(int page, int offset, int length, ref byte buffer);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int WriteAppSettingsDelegate(int page, int offset, int length, ref byte buffer);

    public bool IsAvailable => !_disposed && _handle != 0;
    public DeviceCommandMap CommandMap { get; }
    public string DllPath { get; }

    private InsydeDchuBackend(string dllPath, nint handle, DeviceCommandMap commandMap)
    {
        DllPath = dllPath;
        _handle = handle;
        CommandMap = commandMap;

        _getInteger = BindExport<GetDchuDataIntegerDelegate>("GetDCHU_Data_Integer");
        _getBuffer = BindExport<GetDchuDataBufferDelegate>("GetDCHU_Data_Buffer");
        _setData = BindExport<SetDchuDataDelegate>("SetDCHU_Data");
        _setDataEx = BindExport<SetDchuDataExDelegate>("SetDCHU_DataEx");
        _readAppSettings = BindExport<ReadAppSettingsDelegate>("ReadAppSettings");
        _writeAppSettings = BindExport<WriteAppSettingsDelegate>("WriteAppSettings");
    }

    public static InsydeDchuBackend? TryLoad(
        out string? errorMessage,
        string dllPath = DefaultDllPath,
        DeviceCommandMap? commandMap = null)
    {
        errorMessage = null;
        if (!Environment.Is64BitProcess)
        {
            errorMessage = "InsydeDCHU.dll requires an x64 process.";
            return null;
        }

        string? resolvedPath = ResolveDllPath(dllPath);
        if (resolvedPath is null)
        {
            errorMessage = $"InsydeDCHU.dll not found at '{dllPath}' or acpibridge1 DriverStore.";
            return null;
        }

        nint handle = LoadLibraryExW(resolvedPath, 0, LoadLibrarySearchDllLoadDir | LoadLibrarySearchDefaultDirs);
        if (handle == 0)
        {
            int err = Marshal.GetLastWin32Error();
            errorMessage = $"LoadLibraryExW failed for '{resolvedPath}' (Win32 error {err}).";
            return null;
        }

        try
        {
            return new InsydeDchuBackend(resolvedPath, handle, commandMap ?? DeviceCommandMap.AspireA715_59G);
        }
        catch (Exception ex)
        {
            NativeLibrary.Free(handle);
            errorMessage = ex.Message;
            return null;
        }
    }

    /// <summary>
    /// Resolves InsydeDCHU.dll preferring the explicit path, then app folder, then the signed acpibridge1 DriverStore
    /// package so the app survives uninstalling the Control Center 3.0 UWP package.
    /// </summary>
    public static string? ResolveDllPath(string? preferredPath = DefaultDllPath)
    {
        if (!string.IsNullOrWhiteSpace(preferredPath))
        {
            string full = Path.GetFullPath(preferredPath);
            if (File.Exists(full)) return full;
        }

        string localCopy = Path.Combine(AppContext.BaseDirectory, "InsydeDCHU.dll");
        if (File.Exists(localCopy)) return localCopy;

        string driverStore = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "System32", "DriverStore", "FileRepository");

        if (Directory.Exists(driverStore))
        {
            try
            {
                return Directory.EnumerateDirectories(driverStore, "acpibridge1.inf_*")
                    .Select(dir => Path.Combine(dir, "InsydeDCHU.dll"))
                    .Where(File.Exists)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
            }
            catch
            {
                // Ignore DriverStore enumeration failures on locked-down hosts.
            }
        }

        return null;
    }

    public EcTelemetry ReadTelemetry()
    {
        byte[] buf = ReadBuffer(CommandMap.CmdReadTelemetry);
        return CommandMap.DecodeTelemetry(buf);
    }

    public PowerProfileId? ReadPowerMode()
    {
        byte[] data = ReadApp(CommandMap.AppPageState, CommandMap.AppOffsetPowerMode, 1);
        return CommandMap.DecodePowerModeByte(data[0]);
    }

    public void SetPowerMode(PowerProfileId profile)
    {
        byte modeByte = CommandMap.ToEcPowerModeByte(profile);
        byte[] payload = CommandMap.EncodePowerModePayload(profile);

        lock (_sync)
        {
            ThrowIfDisposed();
            _setData(CommandMap.CmdMasterControl, payload, payload.Length);

            // Keep AppSettings page 1 mirrors synchronized with EC state (matches CC 3.0).
            byte[] mirror = [modeByte];
            _writeAppSettings(CommandMap.AppPageState, CommandMap.AppOffsetPowerMode, 1, ref mirror[0]);
            _writeAppSettings(CommandMap.AppPageState, CommandMap.AppOffsetPowerModeMirror, 1, ref mirror[0]);
        }
    }

    public EcFanCurves ReadFanCurves()
    {
        byte[] buf = ReadBuffer(CommandMap.CmdReadFanTable);
        return CommandMap.DecodeFanCurves(buf);
    }

    public byte ReadEcThermalFlag()
    {
        byte[] buf = ReadBuffer(CommandMap.CmdReadFanTable);
        return buf[0x0E];
    }

    public void SetFanMode(FanMode mode)
    {
        byte[] payload = CommandMap.EncodeFanModePayload(mode);
        byte appByte = CommandMap.ToEcFanModeByte(mode);

        lock (_sync)
        {
            ThrowIfDisposed();
            _setData(CommandMap.CmdMasterControl, payload, payload.Length);

            byte[] mirror = [appByte];
            _writeAppSettings(CommandMap.AppPageFan, CommandMap.AppOffsetFanMode, 1, ref mirror[0]);
        }
    }

    public void SetCustomFanCurves(FanCurvePoint[] cpuCurve, FanCurvePoint[] gpuCurve)
    {
        byte[] table = CommandMap.EncodeCustomFanCurveBuffer(cpuCurve, gpuCurve);
        byte[] customModePayload = CommandMap.EncodeFanModePayload(FanMode.Custom);
        byte appByte = CommandMap.ToEcFanModeByte(FanMode.Custom);

        lock (_sync)
        {
            ThrowIfDisposed();
            _setData(CommandMap.CmdWriteCustomFanTable, table, table.Length);
            _setData(CommandMap.CmdMasterControl, customModePayload, customModePayload.Length);

            byte[] mirror = [appByte];
            _writeAppSettings(CommandMap.AppPageFan, CommandMap.AppOffsetFanMode, 1, ref mirror[0]);
        }
    }

    public int ReadFanOffsetPercent()
    {
        byte[] data = ReadApp(CommandMap.AppPageFan, CommandMap.AppOffsetFanOffset, 1);
        return Math.Clamp((int)data[0], 0, 100);
    }

    public void SetFanOffsetPercent(int offsetPercent)
    {
        int clamped = Math.Clamp(offsetPercent, 0, 100);
        byte[] payload = CommandMap.EncodeFanOffsetPayload(clamped);
        byte[] appMirror = [(byte)clamped];

        lock (_sync)
        {
            ThrowIfDisposed();
            _setData(CommandMap.CmdMasterControl, payload, payload.Length);
            _writeAppSettings(CommandMap.AppPageFan, CommandMap.AppOffsetFanOffset, 1, ref appMirror[0]);
        }
    }

    public FlexiChargerMode? ReadFlexiCharger()
    {
        byte[] data = ReadApp(CommandMap.AppPageState, CommandMap.AppOffsetFlexiCharger, 1);
        return CommandMap.DecodeFlexiChargerByte(data[0]);
    }

    public void SetFlexiCharger(FlexiChargerMode mode, int customStartPercent = 70, int customStopPercent = 80)
    {
        byte[] payload = CommandMap.EncodeFlexiChargerPayload(mode, customStartPercent, customStopPercent);
        byte[] outBuf = new byte[CommandMap.BufferSize];
        byte[] appByte = [CommandMap.ToAppFlexiChargerByte(mode)];

        lock (_sync)
        {
            ThrowIfDisposed();
            _setDataEx(CommandMap.CmdFlexiChargerEx, payload, payload.Length, ref outBuf[0]);
            _writeAppSettings(CommandMap.AppPageState, CommandMap.AppOffsetFlexiCharger, 1, ref appByte[0]);
        }
    }

    public KeyboardBacklightState ReadKeyboardBacklight()
    {
        byte[] page2 = ReadApp(CommandMap.AppPageKeyboard, 0, 96);
        int level = Math.Clamp((int)page2[CommandMap.AppOffsetKbBrightness], 0, 4);
        bool enabled = level > 0;
        byte g = page2[CommandMap.AppOffsetKbGrb];
        byte r = page2[CommandMap.AppOffsetKbGrb + 1];
        byte b = page2[CommandMap.AppOffsetKbGrb + 2];
        bool sleepOn = page2[CommandMap.AppOffsetKbSleepEnabled] != 0;
        int sleepSeconds = sleepOn ? BitConverter.ToUInt16(page2, CommandMap.AppOffsetKbSleepSeconds) : 0;
        bool bootEnabled = page2[CommandMap.AppOffsetKbBootEnabled] != 0;
        return new KeyboardBacklightState(enabled, level, r, g, b, sleepSeconds, bootEnabled);
    }

    public void SetKeyboardBootEnabled(bool enabled)
    {
        byte[] payload = CommandMap.EncodeKeyboardBootPayload(enabled);
        byte[] appMirror = [(byte)(enabled ? 0x01 : 0x00)];

        lock (_sync)
        {
            ThrowIfDisposed();
            _setData(CommandMap.CmdMasterControl, payload, payload.Length);
            _writeAppSettings(CommandMap.AppPageKeyboard, CommandMap.AppOffsetKbBootEnabled, 1, ref appMirror[0]);
        }
    }

    public void SetKeyboardSleepTimer(int timeoutSeconds)
    {
        byte[] payload = CommandMap.EncodeKeyboardSleepTimerPayload(timeoutSeconds);
        byte[] enableMirror = [(byte)(timeoutSeconds > 0 ? 0x01 : 0x00)];
        ushort clamped = (ushort)(timeoutSeconds > 0 ? Math.Clamp(timeoutSeconds, 5, 3600) : 0);
        byte[] secMirror = BitConverter.GetBytes(clamped);

        lock (_sync)
        {
            ThrowIfDisposed();
            _setData(CommandMap.CmdMasterControl, payload, payload.Length);
            _writeAppSettings(CommandMap.AppPageKeyboard, CommandMap.AppOffsetKbSleepEnabled, 1, ref enableMirror[0]);
            if (timeoutSeconds > 0)
            {
                _writeAppSettings(CommandMap.AppPageKeyboard, CommandMap.AppOffsetKbSleepSeconds, 2, ref secMirror[0]);
            }
        }
    }

    public void SetKeyboardBacklight(bool enabled, int brightnessLevel, byte r, byte g, byte b)
    {
        int clampedLevel = enabled ? Math.Clamp(brightnessLevel, 1, 4) : 0;
        byte[] brightnessPayload = CommandMap.EncodeKeyboardBrightnessPayload(clampedLevel);
        byte[] colorPayload = CommandMap.EncodeKeyboardColorPayload(r, g, b);

        byte[] levelMirror = [(byte)clampedLevel];
        byte[] grbMirror = [g, r, b];

        lock (_sync)
        {
            ThrowIfDisposed();
            // Live brightness is controlled via 0x67/0xF4 without touching 0x79/0x1E (boot backlight flag).
            _setData(CommandMap.CmdKeyboardLed, brightnessPayload, brightnessPayload.Length);
            if (enabled)
            {
                _setData(CommandMap.CmdKeyboardLed, colorPayload, colorPayload.Length);
            }

            _writeAppSettings(CommandMap.AppPageKeyboard, CommandMap.AppOffsetKbBrightness, 1, ref levelMirror[0]);
            _writeAppSettings(CommandMap.AppPageKeyboard, CommandMap.AppOffsetKbGrb, 3, ref grbMirror[0]);
        }
    }

    /// <summary>
    /// Fast EC-RAM-only RGB update for live animations (Breathe/Rainbow/Ambient); skips AppSettings writes.
    /// </summary>
    public void SetKeyboardColorLive(byte r, byte g, byte b)
    {
        byte[] colorPayload = CommandMap.EncodeKeyboardColorPayload(r, g, b);
        lock (_sync)
        {
            ThrowIfDisposed();
            _setData(CommandMap.CmdKeyboardLed, colorPayload, colorPayload.Length);
        }
    }

    /// <summary>
    /// Calls verified GetAP (cmd 0x46 / 70) so the Clevo EC enables ACPI Fn hotkey notifications after cold boot or resume.
    /// </summary>
    public int EnableHotkeyEvents() => ReadInteger(CommandMap.CmdGetAp);

    /// <summary>
    /// Reads hardware camera USB power state via verified GetPowerStateForCamera (cmd 0x06).
    /// </summary>
    public bool? ReadCameraHardwarePower() => ReadInteger(CommandMap.CmdGetCameraPower) != 0;

    /// <summary>
    /// Powers the hardware USB camera on or off via verified SetCamera (cmd 0x22 / 34).
    /// </summary>
    public void SetCameraHardwarePower(bool enabled)
    {
        byte[] payload = CommandMap.EncodeCameraPowerPayload(enabled);
        lock (_sync)
        {
            ThrowIfDisposed();
            _setData(CommandMap.CmdSetCameraPower, payload, payload.Length);
        }
    }

    private int ReadInteger(int command)
    {
        int value = 0;
        lock (_sync)
        {
            ThrowIfDisposed();
            _getInteger(command, ref value);
        }
        return value;
    }

    private byte[] ReadBuffer(int command)
    {
        byte[] buffer = new byte[CommandMap.BufferSize];
        lock (_sync)
        {
            ThrowIfDisposed();
            _getBuffer(command, ref buffer[0]);
        }
        return buffer;
    }

    private byte[] ReadApp(int page, int offset, int length)
    {
        byte[] buffer = new byte[length];
        lock (_sync)
        {
            ThrowIfDisposed();
            _readAppSettings(page, offset, length, ref buffer[0]);
        }
        return buffer;
    }

    private T BindExport<T>(string exportName) where T : Delegate
    {
        if (!NativeLibrary.TryGetExport(_handle, exportName, out nint addr))
        {
            throw new EntryPointNotFoundException($"Export '{exportName}' not found in '{DllPath}'.");
        }
        return Marshal.GetDelegateForFunctionPointer<T>(addr);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            if (_handle != 0)
            {
                NativeLibrary.Free(_handle);
            }
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint LoadLibraryExW(string lpLibFileName, nint hFile, uint dwFlags);
}
