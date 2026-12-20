using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ClevoCore.Windows;

public readonly record struct CameraState(
    bool HardwarePresent,
    bool PrivacyAllowed)
{
    public bool IsActive => HardwarePresent && PrivacyAllowed;
}

public readonly record struct KeyboardLockStates(
    bool WinKeyLocked,
    bool TouchpadEnabled,
    bool TouchpadSupported,
    CameraState Camera,
    bool CapsLockOn,
    bool NumLockOn,
    bool ScrollLockOn,
    bool WinKeyLockSupported);

/// <summary>
/// Manages keyboard lock toggles for the Preference bar:
/// - Caps Lock / Num Lock / Scroll Lock via standard Win32 user32.dll (GetKeyState + SendInput).
/// - Win Key Lock via Clevo's existing WHQL-signed HKKbdFltr.sys / HKFltrLib.dll (zero custom kernel drivers; Vanguard-safe).
/// </summary>
public sealed class PreferenceManager : IDisposable
{
    public const string DefaultHkFltrDllPath = @"C:\Program Files (x86)\ControlCenter\Driver\x64\HKFltrLib.dll";

    private const int VkCapital = 0x14;
    private const int VkNumLock = 0x90;
    private const int VkScroll = 0x91;
    private const ushort VkLWin = 0x5B;
    private const ushort VkF24 = 0x87;
    private const ushort VkLControl = 0xA2;
    private const uint InputKeyboard = 1;
    private const uint KeyEventFKeyUp = 0x0002;
    private const uint SpiGetTouchpadParameters = 0x00AE;
    private const uint TouchpadParametersVersion1 = 1;
    private const uint TouchpadFlagPresent = 0x01;
    private const uint TouchpadFlagEnabled = 0x08;
    private const string PrecisionTouchPadStatusKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status";
    private const string WebcamConsentKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";
    private const string CameraSetupClassGuid = "{ca3e7ab9-b4c3-4ae6-8251-579ef933890f}";
    private const uint CrSuccess = 0;
    private const uint CmGetIdListFilterClass = 0x00000200;
    private const uint CmGetIdListFilterPresent = 0x00000100;
    private const uint CmLocateDevNodeNormal = 0x00000000;
    private const uint DnStarted = 0x00000008;

    // PS/2 extended make codes for Left Win (0xE05B) and Right Win (0xE05C).
    private const ushort ScanCodeLeftWin = 0xE05B;
    private const ushort ScanCodeRightWin = 0xE05C;
    private const int HkFltrDevKeyboard = 0;
    private const int HkFltrKeyKeyboard = 0;
    private const int HkFltrSuccess = 0;

    private readonly nint _hkDllHandle;
    private readonly OpenDeviceDel? _openDevice;
    private readonly CloseDeviceDel? _closeDevice;
    private readonly CreateKeyColDel? _createCol;
    private readonly DeleteKeyColDel? _deleteCol;
    private readonly AddKeyCodeDel? _addKeyCode;
    private readonly AddFilterMacroDel? _addFilterMacro;
    private readonly ClearFilterMacroDel? _clearFilterMacro;
    private readonly EnableFilterDel? _enableFilter;

    private nint _kbdDev;
    private bool _winKeyLocked;
    private bool _disposed;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint OpenDeviceDel(int devType);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CloseDeviceDel(nint dev);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint CreateKeyColDel();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DeleteKeyColDel(nint col);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int AddKeyCodeDel(nint col, int keyType, ushort keyCode, uint makeDelayMs, uint breakDelayMs);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int AddFilterMacroDel(nint dev, nint hotKeyCol, nint macroCol);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ClearFilterMacroDel(nint dev);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EnableFilterDel(nint dev, [MarshalAs(UnmanagedType.Bool)] bool enable);

    public bool IsWinKeyLockSupported => _hkDllHandle != 0 && _kbdDev != 0;
    public bool IsWinKeyLocked => _winKeyLocked;

    public PreferenceManager(string dllPath = DefaultHkFltrDllPath)
    {
        if (!Environment.Is64BitProcess || !File.Exists(dllPath))
        {
            return;
        }

        if (!NativeLibrary.TryLoad(dllPath, out _hkDllHandle))
        {
            return;
        }

        try
        {
            _openDevice = Bind<OpenDeviceDel>("HKFltrLib_OpenDevice");
            _closeDevice = Bind<CloseDeviceDel>("HKFltrLib_CloseDevice");
            _createCol = Bind<CreateKeyColDel>("HKFltrLib_CreateKeyCollection");
            _deleteCol = Bind<DeleteKeyColDel>("HKFltrLib_DeleteKeyCollection");
            _addKeyCode = Bind<AddKeyCodeDel>("HKFltrLib_AddKeyCode");
            _addFilterMacro = Bind<AddFilterMacroDel>("HKFltrLib_AddFilterMacro");
            _clearFilterMacro = Bind<ClearFilterMacroDel>("HKFltrLib_ClearFilterMacro");
            _enableFilter = Bind<EnableFilterDel>("HKFltrLib_EnableFilter");

            _kbdDev = _openDevice(HkFltrDevKeyboard);
        }
        catch
        {
            NativeLibrary.Free(_hkDllHandle);
            _hkDllHandle = 0;
            _kbdDev = 0;
        }
    }

    public KeyboardLockStates ReadStates()
    {
        var (tpSupported, tpEnabled) = ReadTouchpadState();
        return new(
            WinKeyLocked: _winKeyLocked,
            TouchpadEnabled: tpEnabled,
            TouchpadSupported: tpSupported,
            Camera: ReadCameraState(),
            CapsLockOn: IsVirtualKeyToggled(VkCapital),
            NumLockOn: IsVirtualKeyToggled(VkNumLock),
            ScrollLockOn: IsVirtualKeyToggled(VkScroll),
            WinKeyLockSupported: IsWinKeyLockSupported);
    }

    public bool SetWinKeyLock(bool locked)
    {
        if (_disposed || !IsWinKeyLockSupported)
        {
            return false;
        }

        if (!locked)
        {
            _clearFilterMacro!(_kbdDev);
            _enableFilter!(_kbdDev, false);
            _winKeyLocked = false;
            return true;
        }

        _clearFilterMacro!(_kbdDev);

        bool leftOk = AddBypassKey(ScanCodeLeftWin);
        bool rightOk = AddBypassKey(ScanCodeRightWin);
        if (!leftOk && !rightOk)
        {
            _enableFilter!(_kbdDev, false);
            _winKeyLocked = false;
            return false;
        }

        bool enabled = _enableFilter!(_kbdDev, true) == HkFltrSuccess;
        _winKeyLocked = enabled;
        return enabled;
    }

    public bool ToggleWinKeyLock() => SetWinKeyLock(!_winKeyLocked);

    public void ToggleCapsLock() => SendToggleKey(VkCapital);
    public void ToggleNumLock() => SendToggleKey(VkNumLock);
    public void ToggleScrollLock() => SendToggleKey(VkScroll);

    /// <summary>
    /// Toggles Windows Precision Touchpad via the OS-native Ctrl+Win+F24 shortcut (no elevation or driver required).
    /// </summary>
    public bool ToggleTouchpad()
    {
        var inputs = new Input[]
        {
            MakeKeyInput(VkLControl, keyUp: false),
            MakeKeyInput(VkLWin, keyUp: false),
            MakeKeyInput(VkF24, keyUp: false),
            MakeKeyInput(VkF24, keyUp: true),
            MakeKeyInput(VkLWin, keyUp: true),
            MakeKeyInput(VkLControl, keyUp: true),
        };
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;
    }

    public static (bool Supported, bool Enabled) ReadTouchpadState()
    {
        var param = new TouchpadParametersV1 { VersionNumber = TouchpadParametersVersion1 };
        if (SystemParametersInfoW(
            SpiGetTouchpadParameters,
            (uint)Marshal.SizeOf<TouchpadParametersV1>(),
            ref param,
            0))
        {
            return DecodeTouchpadFlags(param.Flags1);
        }

        // Fallback for Windows builds prior to 11 24H2 where SPI_GETTOUCHPADPARAMETERS is unavailable.
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PrecisionTouchPadStatusKey);
            if (key?.GetValue("Enabled") is int enabledVal)
            {
                return (true, enabledVal != 0);
            }
        }
        catch
        {
            // Ignore registry access failures.
        }

        return (false, false);
    }

    public static (bool Present, bool Enabled) DecodeTouchpadFlags(uint flags1) =>
        ((flags1 & TouchpadFlagPresent) != 0, (flags1 & TouchpadFlagEnabled) != 0);

    public static CameraState ReadCameraState()
    {
        bool hwPresent = IsAnyCameraHardwarePresent();
        string? consent = null;
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(WebcamConsentKey);
            consent = key?.GetValue("Value") as string;
        }
        catch
        {
            // Default to allowed if registry key cannot be read.
        }
        return EvaluateCameraState(hwPresent, consent);
    }

    public static CameraState EvaluateCameraState(bool hardwarePresent, string? consentValue) =>
        new(hardwarePresent, !string.Equals(consentValue, "Deny", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Toggles Windows Camera Privacy (Allow/Deny) when hardware USB camera is powered on.
    /// Does not guess EC power writes when hardware camera is disconnected via Fn+F10.
    /// </summary>
    public static (bool Changed, CameraState State) ToggleCameraPrivacy()
    {
        CameraState current = ReadCameraState();
        if (!current.HardwarePresent)
        {
            return (false, current);
        }

        bool nextAllowed = !current.PrivacyAllowed;
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(WebcamConsentKey, writable: true);
            key.SetValue("Value", nextAllowed ? "Allow" : "Deny", RegistryValueKind.String);
            return (true, new CameraState(true, nextAllowed));
        }
        catch
        {
            return (false, current);
        }
    }

    private static bool IsAnyCameraHardwarePresent()
    {
        uint flags = CmGetIdListFilterClass | CmGetIdListFilterPresent;
        if (CM_Get_Device_ID_List_SizeW(out uint charLen, CameraSetupClassGuid, flags) != CrSuccess || charLen <= 1)
        {
            return false;
        }

        char[] buf = new char[charLen];
        if (CM_Get_Device_ID_ListW(CameraSetupClassGuid, buf, charLen, flags) != CrSuccess)
        {
            return false;
        }

        foreach (string id in new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (CM_Locate_DevNodeW(out uint devInst, id, CmLocateDevNodeNormal) == CrSuccess
                && CM_Get_DevNode_Status(out uint status, out uint problem, devInst, 0) == CrSuccess
                && (status & DnStarted) != 0
                && problem == 0)
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsVirtualKeyToggled(int vk) => (GetKeyState(vk) & 0x0001) != 0;

    private bool AddBypassKey(ushort scanCode)
    {
        nint col = _createCol!();
        if (col == 0) return false;
        try
        {
            if (_addKeyCode!(col, HkFltrKeyKeyboard, scanCode, 0, 0) != HkFltrSuccess)
            {
                return false;
            }
            // NULL macro collection instructs HKKbdFltr to suppress/bypass the registered key.
            return _addFilterMacro!(_kbdDev, col, 0) == HkFltrSuccess;
        }
        finally
        {
            _deleteCol!(col);
        }
    }

    private static Input MakeKeyInput(ushort vk, bool keyUp) => new()
    {
        Type = InputKeyboard,
        Union = new InputUnion { Ki = new KeybdInput { Vk = vk, Flags = keyUp ? KeyEventFKeyUp : 0 } },
    };

    private static void SendToggleKey(ushort vk)
    {
        var inputs = new Input[]
        {
            MakeKeyInput(vk, keyUp: false),
            MakeKeyInput(vk, keyUp: true),
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
    }

    private T Bind<T>(string name) where T : Delegate
    {
        nint addr = NativeLibrary.GetExport(_hkDllHandle, name);
        return Marshal.GetDelegateForFunctionPointer<T>(addr);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            // Always release Win Key Lock on exit so the Windows key is never left blocked.
            if (_kbdDev != 0)
            {
                if (_winKeyLocked)
                {
                    _clearFilterMacro?.Invoke(_kbdDev);
                    _enableFilter?.Invoke(_kbdDev, false);
                    _winKeyLocked = false;
                }
                _closeDevice?.Invoke(_kbdDev);
                _kbdDev = 0;
            }
        }
        catch
        {
            // Never throw during app shutdown.
        }

        if (_hkDllHandle != 0)
        {
            NativeLibrary.Free(_hkDllHandle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mi;
        [FieldOffset(0)] public KeybdInput Ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx, Dy;
        public uint MouseData, Flags, Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeybdInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TouchpadParametersV1
    {
        public uint VersionNumber;
        public uint MaxSupportedContacts;
        public uint LegacyTouchpadFeatures;
        public uint Flags1;
        public uint Flags2;
        public uint SensitivityLevel;
        public uint CursorSpeed;
        public uint FeedbackIntensity;
        public uint ClickForceSensitivity;
        public uint RightClickZoneWidth;
        public uint RightClickZoneHeight;
    }

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, Input[] pInputs, int cbSize);

    [DllImport("user32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(
        uint uiAction,
        uint uiParam,
        ref TouchpadParametersV1 pvParam,
        uint fWinIni);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint pulLen, string pszFilter, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_ListW(string pszFilter, [Out] char[] buffer, uint bufferLen, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_Status(out uint pulStatus, out uint pulProblemNumber, uint dnDevInst, uint ulFlags);
}
