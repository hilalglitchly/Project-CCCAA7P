using System.Runtime.InteropServices;

namespace ClevoCore.Windows;

public enum DisplaySwitchStatus
{
    Switched,
    AlreadyActive,
    UnsupportedRate,
    Failed,
}

public readonly record struct DisplaySwitchResult(DisplaySwitchStatus Status, int AppliedHz, int NativeCode = 0);

public readonly record struct DisplayInfo(int Width, int Height, int CurrentHz, IReadOnlyList<int> SupportedRates);

/// <summary>
/// Enumerates and switches the primary display's refresh rate via user32.dll without altering resolution or scaling.
/// </summary>
public sealed class DisplayManager
{
    private const int EnumCurrentSettings = -1;
    private const uint DmDisplayFrequency = 0x00400000;
    private const uint CdsUpdateRegistry = 0x00000001;
    private const int DispChangeSuccessful = 0;

    public DisplayInfo GetPrimaryDisplayInfo()
    {
        if (!TryGetCurrentMode(out DevModeW current))
        {
            return new DisplayInfo(0, 0, 0, Array.Empty<int>());
        }

        var rates = new SortedSet<int>();
        if (current.dmDisplayFrequency > 0)
        {
            rates.Add((int)current.dmDisplayFrequency);
        }

        var mode = CreateDevMode();
        for (int i = 0; EnumDisplaySettingsExW(null, i, ref mode, 0); i++)
        {
            if (mode.dmPelsWidth == current.dmPelsWidth
                && mode.dmPelsHeight == current.dmPelsHeight
                && mode.dmBitsPerPel == current.dmBitsPerPel
                && mode.dmDisplayOrientation == current.dmDisplayOrientation
                && mode.dmDisplayFrequency > 0)
            {
                rates.Add((int)mode.dmDisplayFrequency);
            }
            mode = CreateDevMode();
        }

        return new DisplayInfo(
            (int)current.dmPelsWidth,
            (int)current.dmPelsHeight,
            (int)current.dmDisplayFrequency,
            rates.ToArray());
    }

    public DisplaySwitchResult SetRefreshRate(int targetHz)
    {
        if (targetHz <= 0 || !TryGetCurrentMode(out DevModeW current))
        {
            return new DisplaySwitchResult(DisplaySwitchStatus.Failed, 0, -1);
        }

        int currentHz = (int)current.dmDisplayFrequency;
        if (currentHz == targetHz)
        {
            return new DisplaySwitchResult(DisplaySwitchStatus.AlreadyActive, currentHz);
        }

        // Verify the requested refresh rate is supported at the current resolution before applying.
        var info = GetPrimaryDisplayInfo();
        if (!info.SupportedRates.Contains(targetHz))
        {
            return new DisplaySwitchResult(DisplaySwitchStatus.UnsupportedRate, currentHz);
        }

        current.dmFields = DmDisplayFrequency;
        current.dmDisplayFrequency = (uint)targetHz;

        int res = ChangeDisplaySettingsExW(null, ref current, 0, CdsUpdateRegistry, 0);
        return res == DispChangeSuccessful
            ? new DisplaySwitchResult(DisplaySwitchStatus.Switched, targetHz, res)
            : new DisplaySwitchResult(DisplaySwitchStatus.Failed, currentHz, res);
    }

    public static int SelectBestSupportedRate(int requestedHz, IReadOnlyList<int> supportedRates)
    {
        if (supportedRates.Count == 0) return requestedHz;
        if (supportedRates.Contains(requestedHz)) return requestedHz;

        // Choose closest available rate (preferring lower rate if equidistant to stay safe on power saving).
        int best = supportedRates[0];
        int bestDiff = Math.Abs(best - requestedHz);
        for (int i = 1; i < supportedRates.Count; i++)
        {
            int diff = Math.Abs(supportedRates[i] - requestedHz);
            if (diff < bestDiff)
            {
                best = supportedRates[i];
                bestDiff = diff;
            }
        }
        return best;
    }

    private static bool TryGetCurrentMode(out DevModeW mode)
    {
        mode = CreateDevMode();
        return EnumDisplaySettingsExW(null, EnumCurrentSettings, ref mode, 0);
    }

    private static DevModeW CreateDevMode() => new()
    {
        dmSize = (ushort)Marshal.SizeOf<DevModeW>(),
    };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevModeW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsExW(
        string? lpszDeviceName,
        int iModeNum,
        ref DevModeW lpDevMode,
        uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(
        string? lpszDeviceName,
        ref DevModeW lpDevMode,
        nint hwnd,
        uint dwFlags,
        nint lParam);
}
