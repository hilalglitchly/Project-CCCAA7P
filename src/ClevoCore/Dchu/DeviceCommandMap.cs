using ClevoCore.Models;

namespace ClevoCore.Dchu;

/// <summary>
/// Verified Clevo ACPI\CLV0001 / OutLog notify events captured on Acer Aspire A715-59G.
/// </summary>
public enum EcHotkeyEvent
{
    Unknown = 0,
    OpenControlCenter,     // 0x95 (Fn + Esc)
    TouchpadOn,            // 0xFC (Fn + F1 -> enable Precision Touchpad)
    TouchpadOff,           // 0xFD (Fn + F1 -> disable Precision Touchpad)
    CameraOn,              // 0xF7 (Fn + F10 -> power on hardware camera via SetCamera 0x22)
    CameraOff,             // 0xF6 (Fn + F10 -> power off hardware camera via SetCamera 0x22)
    FanMaxToggled,         // 0x8F (Fn + 1; EC toggles buf0D[0E] 0x10, sync/OSD only)
    KbBacklightCycleColor, // 0x83 (Fn + /)
    KbBacklightToggle,     // 0x9F (Fn + *)
    KbBacklightDim,        // 0x81 (Fn + -)
    KbBacklightBrighten,   // 0x82 (Fn + +)
}

public readonly record struct KeyboardColorPreset(string Name, byte R, byte G, byte B);

/// <summary>
/// Model-specific Clevo DCHU command IDs, AppSettings offsets, and verified byte payload codecs.
/// All defaults verified against Acer Aspire A715-59G (see docs/dchu-commands.md).
/// </summary>
public sealed class DeviceCommandMap
{
    public static DeviceCommandMap AspireA715_59G { get; } = new();

    public string ModelName { get; init; } = "Acer Aspire A715-59G";
    public int BufferSize { get; init; } = 256;

    // WMI Read command IDs
    public int CmdGetCameraPower { get; init; } = 0x06;
    public int CmdReadTelemetry { get; init; } = 0x0C;
    public int CmdReadFanTable { get; init; } = 0x0D;
    public int CmdGetAp { get; init; } = 0x46;

    // WMI Write command IDs
    public int CmdWriteCustomFanTable { get; init; } = 0x0E;
    public int CmdSetCameraPower { get; init; } = 0x22;
    public int CmdMasterControl { get; init; } = 0x79;
    public int CmdKeyboardLed { get; init; } = 0x67;
    public int CmdFlexiChargerEx { get; init; } = 0x04;

    // Master control (0x79) subcommands
    public byte SubCmdFanMode { get; init; } = 0x01;
    public byte SubCmdFanOffset { get; init; } = 0x0E;
    public byte SubCmdKeyboardSleepTimer { get; init; } = 0x18;
    public byte SubCmdPowerMode { get; init; } = 0x19;
    public byte SubCmdKeyboardBoot { get; init; } = 0x1E;

    // Keyboard LED (0x67) subcommands / zones
    public byte SubCmdKeyboardBrightness { get; init; } = 0xF4;
    public byte KeyboardZoneAll { get; init; } = 0xF0;

    // FlexiCharger (0x04) subcommand
    public byte SubCmdFlexiCharger { get; init; } = 0x1F;

    // AppSettings (page, offset) mirrors for CC 3.0 state compatibility
    public int AppPageState { get; init; } = 1;
    public int AppOffsetPowerMode { get; init; } = 0x01;
    public int AppOffsetPowerModeMirror { get; init; } = 0x10;
    public int AppOffsetFlexiCharger { get; init; } = 0x2E;

    public int AppPageKeyboard { get; init; } = 2;
    public int AppOffsetKbSleepEnabled { get; init; } = 0x08;
    public int AppOffsetKbBrightness { get; init; } = 0x23;
    public int AppOffsetKbBootEnabled { get; init; } = 0x24;
    public int AppOffsetKbSleepSeconds { get; init; } = 0x27;
    public int AppOffsetKbEnabled { get; init; } = 0x50;
    public int AppOffsetKbGrb { get; init; } = 0x51;

    public int AppPageFan { get; init; } = 4;
    public int AppOffsetFanMode { get; init; } = 0x05;
    public int AppOffsetFanOffset { get; init; } = 0x07;

    // Verified ACPI\CLV0001 / OutLog notify event codes on Aspire A715-59G (captured via DchuProbe + OutLog)
    public uint EventOpenControlCenter { get; init; } = 0x95;
    public uint EventTouchpadOn { get; init; } = 0xFC;
    public uint EventTouchpadOff { get; init; } = 0xFD;
    public uint EventCameraOn { get; init; } = 0xF7;
    public uint EventCameraOff { get; init; } = 0xF6;
    public uint EventFanMaxToggled { get; init; } = 0x8F;
    public uint EventKbBacklightCycleColor { get; init; } = 0x83;
    public uint EventKbBacklightToggle { get; init; } = 0x9F;
    public uint EventKbBacklightDim { get; init; } = 0x81;
    public uint EventKbBacklightBrighten { get; init; } = 0x82;
    public byte EcFlagMaxFan { get; init; } = 0x10;

    public static readonly KeyboardColorPreset[] KeyboardPresets =
    [
        new("White", 255, 255, 255),
        new("Ice Blue", 76, 154, 255),
        new("Cyan", 0, 200, 255),
        new("Emerald", 61, 214, 140),
        new("Amber", 245, 166, 35),
        new("Coral Red", 255, 77, 77),
        new("Purple", 127, 0, 200),
    ];

    public EcHotkeyEvent DecodeHotkeyEvent(uint notifyCode)
    {
        if (notifyCode == EventOpenControlCenter) return EcHotkeyEvent.OpenControlCenter;
        if (notifyCode == EventTouchpadOn) return EcHotkeyEvent.TouchpadOn;
        if (notifyCode == EventTouchpadOff) return EcHotkeyEvent.TouchpadOff;
        if (notifyCode == EventCameraOn) return EcHotkeyEvent.CameraOn;
        if (notifyCode == EventCameraOff) return EcHotkeyEvent.CameraOff;
        if (notifyCode == EventFanMaxToggled) return EcHotkeyEvent.FanMaxToggled;
        if (notifyCode == EventKbBacklightCycleColor) return EcHotkeyEvent.KbBacklightCycleColor;
        if (notifyCode == EventKbBacklightToggle) return EcHotkeyEvent.KbBacklightToggle;
        if (notifyCode == EventKbBacklightDim) return EcHotkeyEvent.KbBacklightDim;
        if (notifyCode == EventKbBacklightBrighten) return EcHotkeyEvent.KbBacklightBrighten;
        return EcHotkeyEvent.Unknown;
    }

    /// <summary>
    /// Computes the next keyboard backlight state for Fn + (*, -, +, /) hotkeys.
    /// </summary>
    public static (KeyboardBacklightState Next, string? ColorName) StepKeyboardBacklight(
        KeyboardBacklightState current,
        EcHotkeyEvent action,
        ref int lastNonZeroLevel)
    {
        int curLevel = current.Enabled ? Math.Clamp(current.BrightnessLevel, 1, 4) : 0;
        if (curLevel > 0)
        {
            lastNonZeroLevel = curLevel;
        }
        int restoreLevel = Math.Clamp(lastNonZeroLevel > 0 ? lastNonZeroLevel : 2, 1, 4);

        byte r = current.R;
        byte g = current.G;
        byte b = current.B;
        if (r == 0 && g == 0 && b == 0)
        {
            r = 0; g = 200; b = 255; // Default Cyan if EC color bytes were zeroed.
        }

        switch (action)
        {
            case EcHotkeyEvent.KbBacklightToggle:
            {
                bool nextOn = curLevel == 0;
                int nextLvl = nextOn ? restoreLevel : 0;
                return (current with { Enabled = nextOn, BrightnessLevel = nextLvl, R = r, G = g, B = b }, null);
            }
            case EcHotkeyEvent.KbBacklightDim:
            {
                int nextLvl = Math.Max(0, curLevel - 1);
                if (nextLvl > 0) lastNonZeroLevel = nextLvl;
                return (current with { Enabled = nextLvl > 0, BrightnessLevel = nextLvl, R = r, G = g, B = b }, null);
            }
            case EcHotkeyEvent.KbBacklightBrighten:
            {
                int nextLvl = Math.Min(4, curLevel + 1);
                lastNonZeroLevel = nextLvl;
                return (current with { Enabled = true, BrightnessLevel = nextLvl, R = r, G = g, B = b }, null);
            }
            case EcHotkeyEvent.KbBacklightCycleColor:
            {
                int idx = -1;
                for (int i = 0; i < KeyboardPresets.Length; i++)
                {
                    if (KeyboardPresets[i].R == r && KeyboardPresets[i].G == g && KeyboardPresets[i].B == b)
                    {
                        idx = i;
                        break;
                    }
                }
                KeyboardColorPreset next = KeyboardPresets[(idx + 1) % KeyboardPresets.Length];
                int nextLvl = curLevel > 0 ? curLevel : restoreLevel;
                lastNonZeroLevel = nextLvl;
                return (current with { Enabled = true, BrightnessLevel = nextLvl, R = next.R, G = next.G, B = next.B }, next.Name);
            }
            default:
                return (current, null);
        }
    }

    // Verified keyboard brightness levels (CC40.exe 0x06000157): levels 0..4
    private static readonly byte[] BrightnessMap = [0x00, 0x2F, 0x5F, 0x8F, 0xBF];

    // Verified RPM clock period (CC40.exe 0x06000918): (60 / (5.56521739130435e-5 * raw)) * 2
    private const double RpmClockPeriod = 5.56521739130435e-5;

    public byte ToEcPowerModeByte(PowerProfileId profile) => profile switch
    {
        PowerProfileId.Quiet => 0x00,
        PowerProfileId.PowerSaving => 0x01,
        PowerProfileId.Performance => 0x02,
        PowerProfileId.Entertainment => 0x03,
        _ => 0x00,
    };

    public PowerProfileId? DecodePowerModeByte(byte value) => value switch
    {
        0x00 => PowerProfileId.Quiet,
        0x01 => PowerProfileId.PowerSaving,
        0x02 => PowerProfileId.Performance,
        0x03 => PowerProfileId.Entertainment,
        _ => null,
    };

    public byte[] EncodePowerModePayload(PowerProfileId profile) =>
        [ToEcPowerModeByte(profile), 0x00, 0x00, SubCmdPowerMode];

    public byte ToEcFanModeByte(FanMode mode) => mode switch
    {
        FanMode.Auto => 0x00,
        FanMode.Max => 0x01,
        FanMode.Custom => 0x06,
        _ => 0x00,
    };

    public byte[] EncodeFanModePayload(FanMode mode) =>
        [ToEcFanModeByte(mode), 0x00, 0x00, SubCmdFanMode];

    /// <summary>
    /// Encodes EC fan speed increment/offset (%) matching CC40.exe 0x060001B4:
    /// duty255 = Math.Round(255.0 * (offsetPercent / 100.0)), subcmd 0x0E.
    /// </summary>
    public byte[] EncodeFanOffsetPayload(int offsetPercent)
    {
        byte duty255 = PercentToDutyByte(Math.Clamp(offsetPercent, 0, 100));
        return [duty255, 0x00, 0x00, SubCmdFanOffset];
    }

    public byte[] EncodeKeyboardBootPayload(bool enabled) =>
        [(byte)(enabled ? 0x01 : 0x00), 0x00, 0x00, SubCmdKeyboardBoot];

    /// <summary>
    /// Encodes verified SetCamera (cmd 0x22 / 34) payload matching FnKey.exe OutLog & DCHUService.exe.
    /// </summary>
    public byte[] EncodeCameraPowerPayload(bool enabled) =>
        [(byte)(enabled ? 0x01 : 0x00), 0x00, 0x00, 0x00];

    public byte[] EncodeKeyboardBrightnessPayload(int level)
    {
        int clamped = Math.Clamp(level, 0, BrightnessMap.Length - 1);
        return [BrightnessMap[clamped], 0x00, 0x00, SubCmdKeyboardBrightness];
    }

    public byte[] EncodeKeyboardColorPayload(byte r, byte g, byte b) =>
        [g, r, b, KeyboardZoneAll]; // Verified G, R, B, zone byte order (CC40.exe 0x06000159).

    /// <summary>
    /// Encodes keyboard LED sleep timer (CC40.exe 0x06000042/0x06000043):
    /// 0 disables sleep timer; positive seconds encodes (seconds &lt;&lt; 8) + 0xFF with subcmd 0x18.
    /// </summary>
    public byte[] EncodeKeyboardSleepTimerPayload(int timeoutSeconds)
    {
        if (timeoutSeconds <= 0)
        {
            return [0x00, 0x00, 0x00, SubCmdKeyboardSleepTimer];
        }

        uint clamped = (uint)Math.Clamp(timeoutSeconds, 5, 3600);
        uint packed = (clamped << 8) + 0xFF;
        return
        [
            (byte)(packed & 0xFF),
            (byte)((packed >> 8) & 0xFF),
            (byte)((packed >> 16) & 0xFF),
            SubCmdKeyboardSleepTimer,
        ];
    }

    public static (int StartPercent, int StopPercent) NormalizeFlexiThresholds(int startPercent, int stopPercent)
    {
        int stop = Math.Clamp(stopPercent, 50, 100);
        int start = Math.Clamp(startPercent, 40, Math.Max(40, stop - 5));
        return (start, stop);
    }

    public byte[] EncodeFlexiChargerPayload(FlexiChargerMode mode, int customStartPercent = 70, int customStopPercent = 80)
    {
        if (mode == FlexiChargerMode.Maximum100)
        {
            return [SubCmdFlexiCharger, 0x00, 95, 100];
        }

        if (mode == FlexiChargerMode.Custom)
        {
            var (start, stop) = NormalizeFlexiThresholds(customStartPercent, customStopPercent);
            return [SubCmdFlexiCharger, 0x01, (byte)start, (byte)stop];
        }

        return [SubCmdFlexiCharger, 0x01, 70, 80];
    }

    public byte ToAppFlexiChargerByte(FlexiChargerMode mode) => mode switch
    {
        FlexiChargerMode.Maximum100 => 0x00,
        FlexiChargerMode.Recommended80 => 0x01,
        FlexiChargerMode.Custom => 0x02,
        _ => 0x01,
    };

    public FlexiChargerMode? DecodeFlexiChargerByte(byte value) => value switch
    {
        0x00 => FlexiChargerMode.Maximum100,
        0x01 => FlexiChargerMode.Recommended80,
        0x02 => FlexiChargerMode.Custom,
        _ => null,
    };

    public EcTelemetry DecodeTelemetry(byte[] buf0C)
    {
        if (buf0C.Length < 0x16)
        {
            throw new ArgumentException("Telemetry buffer (0x0C) must be at least 22 bytes.", nameof(buf0C));
        }

        int cpuRawRpm = (buf0C[0x02] << 8) | buf0C[0x03];
        int gpuRawRpm = (buf0C[0x04] << 8) | buf0C[0x05];

        return new EcTelemetry(
            CpuTempC: buf0C[0x12],
            CpuFanRpm: RawToRpm(cpuRawRpm),
            CpuFanDutyPercent: DutyByteToPercent(buf0C[0x10]),
            GpuTempC: buf0C[0x15],
            GpuFanRpm: RawToRpm(gpuRawRpm),
            GpuFanDutyPercent: DutyByteToPercent(buf0C[0x13]));
    }

    public EcFanCurves DecodeFanCurves(byte[] buf0D)
    {
        if (buf0D.Length < 0x20)
        {
            throw new ArgumentException("Fan table buffer (0x0D) must be at least 32 bytes.", nameof(buf0D));
        }

        return new EcFanCurves(
            Cpu: DecodeSingleCurve(buf0D, 0x10),
            Gpu: DecodeSingleCurve(buf0D, 0x18));
    }

    /// <summary>
    /// Encodes a 256-byte SetDCHU_Data(0x0E) payload matching CC40.exe 0x060001AF & 0x060001B1.
    /// Points [1] and [2] are written with 8.4 fixed-point slopes computed across all 4 curve points.
    /// </summary>
    public byte[] EncodeCustomFanCurveBuffer(FanCurvePoint[] cpu, FanCurvePoint[] gpu)
    {
        if (cpu.Length != 4) throw new ArgumentException("CPU fan curve must have exactly 4 points.", nameof(cpu));
        if (gpu.Length != 4) throw new ArgumentException("GPU fan curve must have exactly 4 points.", nameof(gpu));

        byte[] buf = new byte[BufferSize];

        buf[0x02] = (byte)Math.Clamp(cpu[1].TempC, 30, 100);
        buf[0x03] = PercentToDutyByte(cpu[1].DutyPercent);
        buf[0x04] = (byte)Math.Clamp(cpu[2].TempC, 35, 100);
        buf[0x05] = PercentToDutyByte(cpu[2].DutyPercent);

        buf[0x06] = (byte)Math.Clamp(gpu[1].TempC, 30, 100);
        buf[0x07] = PercentToDutyByte(gpu[1].DutyPercent);
        buf[0x08] = (byte)Math.Clamp(gpu[2].TempC, 35, 100);
        buf[0x09] = PercentToDutyByte(gpu[2].DutyPercent);

        WriteSlopes(buf, 0x0E, cpu);
        WriteSlopes(buf, 0x14, gpu);

        return buf;
    }

    public static int RawToRpm(int raw) =>
        raw <= 0 ? 0 : (int)Math.Round((60.0 / (RpmClockPeriod * raw)) * 2.0);

    public static int DutyByteToPercent(byte dutyByte) =>
        (int)Math.Round(dutyByte * 100.0 / 255.0);

    public static byte PercentToDutyByte(int percent) =>
        (byte)Math.Round(Math.Clamp(percent, 0, 100) * 2.55);

    public static ushort ComputeEcSlope(FanCurvePoint p0, FanCurvePoint p1)
    {
        int dt = Math.Max(1, p1.TempC - p0.TempC);
        int dd = Math.Max(0, p1.DutyPercent - p0.DutyPercent);
        double scaled = Math.Round(((double)dd / dt) * 2.55 * 16.0);
        return (ushort)Math.Clamp((int)scaled, 0, ushort.MaxValue);
    }

    private static void WriteSlopes(byte[] buf, int offset, FanCurvePoint[] pts)
    {
        for (int i = 0; i < 3; i++)
        {
            ushort slope = ComputeEcSlope(pts[i], pts[i + 1]);
            buf[offset + i * 2] = (byte)(slope >> 8);
            buf[offset + i * 2 + 1] = (byte)(slope & 0xFF);
        }
    }

    private static FanCurvePoint[] DecodeSingleCurve(byte[] buf, int offset)
    {
        var pts = new FanCurvePoint[4];
        for (int i = 0; i < 4; i++)
        {
            pts[i] = new FanCurvePoint(buf[offset + i * 2], DutyByteToPercent(buf[offset + i * 2 + 1]));
        }
        return pts;
    }
}
