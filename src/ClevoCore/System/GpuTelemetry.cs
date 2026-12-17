using System.Runtime.InteropServices;
using ClevoCore.Dchu;

namespace ClevoCore.Windows;

public enum GpuPowerState
{
    Unknown = 0,
    ActiveD0 = 1,
    LowPowerD1D2 = 2,
    AsleepD3 = 3,
}

/// <summary>
/// Anti-wake dGPU state detector using Windows PnP DEVPKEY_Device_PowerData (cfgmgr32.dll).
/// Reads kernel-cached device D-state without opening nvlddmkm or calling NVAPI, so Optimus dGPUs stay in D3cold on battery.
/// </summary>
public sealed class GpuTelemetry
{
    private const uint CrSuccess = 0;
    private const uint CmGetIdListFilterEnumerator = 0x00000001;
    private const uint CmGetIdListFilterPresent = 0x00000100;
    private const uint CmLocateDevNodeNormal = 0x00000000;

    // DEVPKEY_Device_PowerData = {A45C254E-DF1C-4EFD-8020-67D146A850E0}, pid 32
    private static readonly DevPropKey DevPKeyDevicePowerData = new()
    {
        FmtId = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        Pid = 32,
    };

    private string? _cachedNvidiaInstanceId;
    private bool _discoveryAttempted;

    public GpuPowerState GetDiscreteGpuPowerState()
    {
        string? instanceId = GetOrFindNvidiaDisplayInstanceId();
        if (string.IsNullOrEmpty(instanceId))
        {
            return GpuPowerState.Unknown;
        }

        if (CM_Locate_DevNodeW(out uint devInst, instanceId, CmLocateDevNodeNormal) != CrSuccess)
        {
            return GpuPowerState.Unknown;
        }

        // CM_POWER_DATA is 56 bytes; byte offset 4 is PD_MostRecentPowerState (DEVICE_POWER_STATE).
        uint bufSize = 64;
        byte[] buffer = new byte[bufSize];
        DevPropKey key = DevPKeyDevicePowerData;
        uint cr = CM_Get_DevNode_PropertyW(devInst, in key, out _, buffer, ref bufSize, 0);
        if (cr != CrSuccess || bufSize < 8)
        {
            return GpuPowerState.Unknown;
        }

        int powerState = BitConverter.ToInt32(buffer, 4);
        return DecodeDevicePowerState(powerState);
    }

    public static GpuPowerState DecodeDevicePowerState(int devicePowerState) => devicePowerState switch
    {
        1 => GpuPowerState.ActiveD0,       // PowerDeviceD0
        2 or 3 => GpuPowerState.LowPowerD1D2, // PowerDeviceD1 / D2
        4 => GpuPowerState.AsleepD3,       // PowerDeviceD3 (D3hot / D3cold)
        _ => GpuPowerState.Unknown,
    };

    /// <summary>
    /// Returns GPU temperature from EC telemetry only when the discrete GPU is awake (or state unknown with non-zero reading).
    /// Returns null when the dGPU is asleep in D3 so UI displays "Sleep" and never triggers an NVAPI wake.
    /// </summary>
    public static int? GetSafeGpuTempC(EcTelemetry ec, GpuPowerState state)
    {
        if (state == GpuPowerState.AsleepD3)
        {
            return null;
        }

        return ec.GpuTempC > 0 ? ec.GpuTempC : null;
    }

    private string? GetOrFindNvidiaDisplayInstanceId()
    {
        if (_discoveryAttempted)
        {
            return _cachedNvidiaInstanceId;
        }
        _discoveryAttempted = true;

        uint flags = CmGetIdListFilterEnumerator | CmGetIdListFilterPresent;
        if (CM_Get_Device_ID_List_SizeW(out uint charLen, "PCI", flags) != CrSuccess || charLen == 0)
        {
            return null;
        }

        char[] buf = new char[charLen];
        if (CM_Get_Device_ID_ListW("PCI", buf, charLen, flags) != CrSuccess)
        {
            return null;
        }

        // Multi-SZ list: look for NVIDIA GPU PCI device (VEN_10DE), ignoring HDMI audio subfunctions (&DEV_... on function 0008 vs 0009, or prefer primary).
        string all = new(buf);
        foreach (string id in all.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (id.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase)
                && !id.Contains("HDAUDIO", StringComparison.OrdinalIgnoreCase))
            {
                // Prefer the display controller function (ends with 0008 or first PCI\VEN_10DE display node).
                if (IsDisplayClassDevice(id))
                {
                    _cachedNvidiaInstanceId = id;
                    return id;
                }
            }
        }

        return null;
    }

    private static bool IsDisplayClassDevice(string instanceId)
    {
        // DEVPKEY_Device_Class = {A45C254E-DF1C-4EFD-8020-67D146A850E0}, pid 9
        var classKey = new DevPropKey { FmtId = DevPKeyDevicePowerData.FmtId, Pid = 9 };
        if (CM_Locate_DevNodeW(out uint devInst, instanceId, CmLocateDevNodeNormal) != CrSuccess)
        {
            return false;
        }

        uint size = 64;
        byte[] buf = new byte[size];
        if (CM_Get_DevNode_PropertyW(devInst, in classKey, out _, buf, ref size, 0) != CrSuccess || size < 2)
        {
            return false;
        }

        string className = System.Text.Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
        return className.Equals("Display", StringComparison.OrdinalIgnoreCase);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey
    {
        public Guid FmtId;
        public uint Pid;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint pulLen, string pszFilter, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_ListW(string pszFilter, [Out] char[] buffer, uint bufferLen, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        in DevPropKey propertyKey,
        out uint propertyType,
        [Out] byte[] propertyBuffer,
        ref uint propertyBufferSize,
        uint ulFlags);
}
