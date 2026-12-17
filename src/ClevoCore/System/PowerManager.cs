using System.ComponentModel;
using System.Runtime.InteropServices;
using ClevoCore.Models;

namespace ClevoCore.Windows;

public readonly record struct PowerSourceInfo(bool IsOnAc, int BatteryPercent, bool IsCharging);

public readonly record struct CpuPowerState(
    Guid ActiveSchemeGuid,
    bool IsOnAc,
    CpuBoostMode BoostMode,
    int MinCpuPercent,
    int MaxCpuPercent);

/// <summary>
/// Manages Windows processor power settings (PERFBOOSTMODE, PROCTHROTTLEMIN, PROCTHROTTLEMAX)
/// on the active power scheme via official Win32 powrprof.dll APIs.
/// </summary>
public sealed class PowerManager
{
    public static readonly Guid SubgroupProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    public static readonly Guid SettingProcThrottleMin = new("893dee8e-2bef-41e0-89c6-b55d0929964c");
    public static readonly Guid SettingProcThrottleMax = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    public static readonly Guid SettingPerfBoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");

    private const uint ErrorSuccess = 0;

    public PowerSourceInfo GetPowerSource()
    {
        if (!GetSystemPowerStatus(out SystemPowerStatus status))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "GetSystemPowerStatus failed.");
        }

        // ACLineStatus: 0 = Offline (Battery), 1 = Online (AC), 255 = Unknown (treat as AC).
        bool isOnAc = status.ACLineStatus != 0;
        int pct = status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : -1;
        bool isCharging = (status.BatteryFlag & 0x08) != 0;
        return new PowerSourceInfo(isOnAc, pct, isCharging);
    }

    public CpuPowerState ReadCurrentCpuState()
    {
        bool isOnAc = GetPowerSource().IsOnAc;
        Guid scheme = GetActiveSchemeGuid();

        uint boost = ReadValueIndex(scheme, SettingPerfBoostMode, isOnAc);
        uint min = ReadValueIndex(scheme, SettingProcThrottleMin, isOnAc);
        uint max = ReadValueIndex(scheme, SettingProcThrottleMax, isOnAc);

        CpuBoostMode boostMode = Enum.IsDefined((CpuBoostMode)boost)
            ? (CpuBoostMode)boost
            : CpuBoostMode.Disabled;

        return new CpuPowerState(scheme, isOnAc, boostMode, (int)min, (int)max);
    }

    public CpuPowerState ApplyProfile(ProfileSettings profile, bool? forceAc = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        profile.Normalize();

        bool isOnAc = forceAc ?? GetPowerSource().IsOnAc;
        Guid scheme = GetActiveSchemeGuid();

        WriteValueIndex(scheme, SettingPerfBoostMode, (uint)profile.BoostMode, isOnAc);
        WriteValueIndex(scheme, SettingProcThrottleMin, (uint)profile.MinCpuPercent, isOnAc);
        WriteValueIndex(scheme, SettingProcThrottleMax, (uint)profile.MaxCpuPercent, isOnAc);

        uint err = PowerSetActiveScheme(0, in scheme);
        if (err != ErrorSuccess)
        {
            throw new Win32Exception((int)err, $"PowerSetActiveScheme failed (Win32 error {err}).");
        }

        return new CpuPowerState(scheme, isOnAc, profile.BoostMode, profile.MinCpuPercent, profile.MaxCpuPercent);
    }

    private static Guid GetActiveSchemeGuid()
    {
        uint err = PowerGetActiveScheme(0, out nint ptr);
        if (err != ErrorSuccess || ptr == 0)
        {
            throw new Win32Exception((int)err, $"PowerGetActiveScheme failed (Win32 error {err}).");
        }

        try
        {
            return Marshal.PtrToStructure<Guid>(ptr);
        }
        finally
        {
            LocalFree(ptr);
        }
    }

    private static uint ReadValueIndex(Guid scheme, Guid setting, bool isOnAc)
    {
        uint err = isOnAc
            ? PowerReadACValueIndex(0, in scheme, in SubgroupProcessor, in setting, out uint value)
            : PowerReadDCValueIndex(0, in scheme, in SubgroupProcessor, in setting, out value);

        if (err != ErrorSuccess)
        {
            throw new Win32Exception((int)err, $"PowerRead{(isOnAc ? "AC" : "DC")}ValueIndex({setting}) failed (Win32 error {err}).");
        }

        return value;
    }

    private static void WriteValueIndex(Guid scheme, Guid setting, uint value, bool isOnAc)
    {
        uint err = isOnAc
            ? PowerWriteACValueIndex(0, in scheme, in SubgroupProcessor, in setting, value)
            : PowerWriteDCValueIndex(0, in scheme, in SubgroupProcessor, in setting, value);

        if (err != ErrorSuccess)
        {
            throw new Win32Exception((int)err, $"PowerWrite{(isOnAc ? "AC" : "DC")}ValueIndex({setting}={value}) failed (Win32 error {err}).");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint LocalFree(nint hMem);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(nint userRootPowerKey, out nint activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(nint userRootPowerKey, in Guid schemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(
        nint rootPowerKey,
        in Guid schemeGuid,
        in Guid subGroupOfPowerSettingsGuid,
        in Guid powerSettingGuid,
        out uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(
        nint rootPowerKey,
        in Guid schemeGuid,
        in Guid subGroupOfPowerSettingsGuid,
        in Guid powerSettingGuid,
        out uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(
        nint rootPowerKey,
        in Guid schemeGuid,
        in Guid subGroupOfPowerSettingsGuid,
        in Guid powerSettingGuid,
        uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(
        nint rootPowerKey,
        in Guid schemeGuid,
        in Guid subGroupOfPowerSettingsGuid,
        in Guid powerSettingGuid,
        uint dcValueIndex);
}
