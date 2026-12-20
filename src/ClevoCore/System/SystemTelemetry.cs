using System.Runtime.InteropServices;

namespace ClevoCore.Windows;

public readonly record struct BatteryTelemetry(
    bool Present,
    bool IsOnAc,
    bool IsCharging,
    bool IsDischarging,
    int Percent,
    double RateWatts,
    int RemainingMinutes,
    uint FullChargedMwh,
    uint DesignedMwh,
    double? HealthPercent);

/// <summary>
/// Anti-wake user-mode CPU utilization and battery wattage/health telemetry using official Win32 APIs
/// (GetSystemTimes, CallNtPowerInformation, SetupAPI IOCTL_BATTERY_QUERY_INFORMATION). Zero NVAPI or kernel drivers.
/// </summary>
public sealed class SystemTelemetry
{
    private const int SystemBatteryStateLevel = 5;
    private const uint DigcfPresent = 0x02;
    private const uint DigcfDeviceInterface = 0x10;
    private const uint GenericReadWrite = 0xC0000000;
    private const uint FileShareReadWrite = 0x03;
    private const uint OpenExisting = 3;
    private const uint IoctlBatteryQueryTag = 0x294040;
    private const uint IoctlBatteryQueryInformation = 0x294044;
    private static readonly Guid GuidDevClassBattery = new("72631e54-78a4-11d0-bcf7-00aa00b7b32a");

    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasCpuSample;
    private int _lastCpuUsage = -1;

    private uint _cachedDesignedMwh;
    private bool _designedCapacityQueried;

    public int ReadCpuUsagePercent()
    {
        if (!GetSystemTimes(out FileTime idleFt, out FileTime kernelFt, out FileTime userFt))
        {
            return _lastCpuUsage;
        }

        ulong idle = ToUInt64(idleFt);
        ulong kernel = ToUInt64(kernelFt);
        ulong user = ToUInt64(userFt);

        if (!_hasCpuSample)
        {
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _hasCpuSample = true;
            return _lastCpuUsage;
        }

        int pct = ComputeCpuUsagePercent(idle - _prevIdle, kernel - _prevKernel, user - _prevUser);
        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;
        if (pct >= 0)
        {
            _lastCpuUsage = pct;
        }
        return _lastCpuUsage;
    }

    public BatteryTelemetry ReadBatteryTelemetry()
    {
        int size = Marshal.SizeOf<SystemBatteryState>();
        uint status = CallNtPowerInformation(SystemBatteryStateLevel, 0, 0, out SystemBatteryState state, size);
        if (status != 0 || !state.BatteryPresent)
        {
            return new BatteryTelemetry(false, true, false, false, -1, 0, -1, 0, 0, null);
        }

        uint designedMwh = GetOrQueryDesignedCapacityMwh();
        int pct = state.MaxCapacity > 0
            ? (int)Math.Clamp(Math.Round(state.RemainingCapacity * 100.0 / state.MaxCapacity), 0, 100)
            : -1;

        double rateW = Math.Round(state.Rate / 1000.0, 1);
        int estMinutes = state.EstimatedTime != uint.MaxValue && state.EstimatedTime > 0 && state.EstimatedTime < 60 * 60 * 48
            ? (int)(state.EstimatedTime / 60)
            : -1;

        double? health = ComputeBatteryHealthPercent(state.MaxCapacity, designedMwh);

        return new BatteryTelemetry(
            Present: true,
            IsOnAc: state.AcOnLine,
            IsCharging: state.Charging,
            IsDischarging: state.Discharging,
            Percent: pct,
            RateWatts: rateW,
            RemainingMinutes: estMinutes,
            FullChargedMwh: state.MaxCapacity,
            DesignedMwh: designedMwh,
            HealthPercent: health);
    }

    public static int ComputeCpuUsagePercent(ulong deltaIdle, ulong deltaKernel, ulong deltaUser)
    {
        // On Windows, kernel time includes idle time.
        ulong total = deltaKernel + deltaUser;
        if (total == 0) return -1;
        ulong busy = total > deltaIdle ? total - deltaIdle : 0;
        return (int)Math.Clamp(Math.Round(busy * 100.0 / total), 0, 100);
    }

    public static double? ComputeBatteryHealthPercent(uint fullChargedMwh, uint designedMwh)
    {
        if (fullChargedMwh == 0 || designedMwh == 0) return null;
        return Math.Round(Math.Clamp(fullChargedMwh * 100.0 / designedMwh, 1.0, 110.0), 1);
    }

    public static string FormatRemainingTime(int minutes)
    {
        if (minutes <= 0) return string.Empty;
        int h = minutes / 60;
        int m = minutes % 60;
        return h > 0 ? $"{h}h {m:D2}m" : $"{m}m";
    }

    private uint GetOrQueryDesignedCapacityMwh()
    {
        if (_designedCapacityQueried) return _cachedDesignedMwh;
        _designedCapacityQueried = true;

        Guid batGuid = GuidDevClassBattery;
        nint hDev = SetupDiGetClassDevsW(ref batGuid, 0, 0, DigcfPresent | DigcfDeviceInterface);
        if (hDev == 0 || hDev == -1) return 0;

        try
        {
            var did = new SpDeviceInterfaceData { cbSize = (uint)Marshal.SizeOf<SpDeviceInterfaceData>() };
            if (!SetupDiEnumDeviceInterfaces(hDev, 0, ref batGuid, 0, ref did)) return 0;

            SetupDiGetDeviceInterfaceDetailW(hDev, ref did, 0, 0, out uint reqSize, 0);
            if (reqSize <= 4) return 0;

            nint detailPtr = Marshal.AllocHGlobal((int)reqSize);
            try
            {
                // SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize is 8 on x64, 6 on x86.
                Marshal.WriteInt32(detailPtr, nint.Size == 8 ? 8 : 6);
                if (!SetupDiGetDeviceInterfaceDetailW(hDev, ref did, detailPtr, reqSize, out _, 0)) return 0;

                string? devicePath = Marshal.PtrToStringUni(detailPtr + 4);
                if (string.IsNullOrEmpty(devicePath)) return 0;

                nint hBat = CreateFileW(devicePath, GenericReadWrite, FileShareReadWrite, 0, OpenExisting, 0, 0);
                if (hBat == 0 || hBat == -1) return 0;

                try
                {
                    uint wait = 0;
                    if (!DeviceIoControlTag(hBat, IoctlBatteryQueryTag, ref wait, 4, out uint tag, 4, out _, 0) || tag == 0)
                    {
                        return 0;
                    }

                    var query = new BatteryQueryInformation { BatteryTag = tag, InformationLevel = 0 };
                    if (DeviceIoControlInfo(
                        hBat,
                        IoctlBatteryQueryInformation,
                        ref query,
                        Marshal.SizeOf<BatteryQueryInformation>(),
                        out BatteryInformation info,
                        Marshal.SizeOf<BatteryInformation>(),
                        out _,
                        0))
                    {
                        _cachedDesignedMwh = info.DesignedCapacity;
                        return _cachedDesignedMwh;
                    }
                }
                finally
                {
                    CloseHandle(hBat);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(detailPtr);
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(hDev);
        }

        return 0;
    }

    private static ulong ToUInt64(FileTime ft) => ((ulong)ft.High << 32) | ft.Low;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemBatteryState
    {
        [MarshalAs(UnmanagedType.I1)] public bool AcOnLine;
        [MarshalAs(UnmanagedType.I1)] public bool BatteryPresent;
        [MarshalAs(UnmanagedType.I1)] public bool Charging;
        [MarshalAs(UnmanagedType.I1)] public bool Discharging;
        public byte Spare1, Spare2, Spare3, Tag;
        public uint MaxCapacity;
        public uint RemainingCapacity;
        public int Rate;
        public uint EstimatedTime;
        public uint DefaultAlert1;
        public uint DefaultAlert2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public nint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryQueryInformation
    {
        public uint BatteryTag;
        public int InformationLevel;
        public int AtRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryInformation
    {
        public uint Capabilities;
        public byte Technology;
        public byte Reserved1, Reserved2, Reserved3;
        public uint Chemistry;
        public uint DesignedCapacity;
        public uint FullChargedCapacity;
        public uint DefaultAlert1;
        public uint DefaultAlert2;
        public uint CriticalBias;
        public uint CycleCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(
        int informationLevel,
        nint inputBuffer,
        int inputBufferLength,
        out SystemBatteryState outputBuffer,
        int outputBufferLength);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SetupDiGetClassDevsW(ref Guid classGuid, nint enumerator, nint hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        nint deviceInfoSet, nint deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(
        nint deviceInfoSet, ref SpDeviceInterfaceData deviceInterfaceData, nint deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, nint deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(nint deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, nint lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, nint hTemplateFile);

    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    private static extern bool DeviceIoControlTag(
        nint hDevice, uint dwIoControlCode, ref uint lpInBuffer, int nInBufferSize, out uint lpOutBuffer, int nOutBufferSize, out uint lpBytesReturned, nint lpOverlapped);

    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    private static extern bool DeviceIoControlInfo(
        nint hDevice, uint dwIoControlCode, ref BatteryQueryInformation lpInBuffer, int nInBufferSize, out BatteryInformation lpOutBuffer, int nOutBufferSize, out uint lpBytesReturned, nint lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint hObject);
}
