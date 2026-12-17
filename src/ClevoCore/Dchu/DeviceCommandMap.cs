using ClevoCore.Models;

namespace ClevoCore.Dchu;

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
    public int CmdReadTelemetry { get; init; } = 0x0C;
    public int CmdReadFanTable { get; init; } = 0x0D;

    // WMI Write command IDs
    public int CmdWriteCustomFanTable { get; init; } = 0x0E;
    public int CmdMasterControl { get; init; } = 0x79;
    public int CmdKeyboardLed { get; init; } = 0x67;
    public int CmdFlexiChargerEx { get; init; } = 0x04;

    // Master control (0x79) subcommands
    public byte SubCmdFanMode { get; init; } = 0x01;
    public byte SubCmdPowerMode { get; init; } = 0x19;
    public byte SubCmdKeyboardEnabled { get; init; } = 0x1E;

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
    public int AppOffsetKbBrightness { get; init; } = 0x23;
    public int AppOffsetKbEnabled { get; init; } = 0x50;
    public int AppOffsetKbGrb { get; init; } = 0x51;

    public int AppPageFan { get; init; } = 4;
    public int AppOffsetFanMode { get; init; } = 0x05;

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

    public byte[] EncodeKeyboardEnabledPayload(bool enabled) =>
        [(byte)(enabled ? 0x01 : 0x00), 0x00, 0x00, SubCmdKeyboardEnabled];

    public byte[] EncodeKeyboardBrightnessPayload(int level)
    {
        int clamped = Math.Clamp(level, 0, BrightnessMap.Length - 1);
        return [BrightnessMap[clamped], 0x00, 0x00, SubCmdKeyboardBrightness];
    }

    public byte[] EncodeKeyboardColorPayload(byte r, byte g, byte b) =>
        [g, r, b, KeyboardZoneAll]; // Verified G, R, B, zone byte order (CC40.exe 0x06000159).

    public byte[] EncodeFlexiChargerPayload(FlexiChargerMode mode) => mode switch
    {
        FlexiChargerMode.Maximum100 => [SubCmdFlexiCharger, 0x00, 95, 100],
        FlexiChargerMode.Recommended80 => [SubCmdFlexiCharger, 0x01, 70, 80],
        _ => [SubCmdFlexiCharger, 0x01, 70, 80],
    };

    public byte ToAppFlexiChargerByte(FlexiChargerMode mode) => mode switch
    {
        FlexiChargerMode.Maximum100 => 0x00,
        FlexiChargerMode.Recommended80 => 0x01,
        _ => 0x01,
    };

    public FlexiChargerMode? DecodeFlexiChargerByte(byte value) => value switch
    {
        0x00 => FlexiChargerMode.Maximum100,
        0x01 => FlexiChargerMode.Recommended80,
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
