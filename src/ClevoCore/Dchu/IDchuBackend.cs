using ClevoCore.Models;

namespace ClevoCore.Dchu;

public enum FanMode
{
    Auto = 0,
    Max = 1,
    Custom = 2,
}

public enum FlexiChargerMode
{
    Maximum100 = 0,
    Recommended80 = 1,
}

public readonly record struct FanCurvePoint(int TempC, int DutyPercent);

public readonly record struct EcFanCurves(FanCurvePoint[] Cpu, FanCurvePoint[] Gpu);

public readonly record struct EcTelemetry(
    int CpuTempC,
    int CpuFanRpm,
    int CpuFanDutyPercent,
    int GpuTempC,
    int GpuFanRpm,
    int GpuFanDutyPercent);

public readonly record struct KeyboardBacklightState(
    bool Enabled,
    int BrightnessLevel,
    byte R,
    byte G,
    byte B);

/// <summary>
/// Hardware abstraction over Clevo EC communication (InsydeDCHU.dll in v1, swappable for IOCTL in v2).
/// </summary>
public interface IDchuBackend : IDisposable
{
    bool IsAvailable { get; }
    DeviceCommandMap CommandMap { get; }

    EcTelemetry ReadTelemetry();
    PowerProfileId? ReadPowerMode();
    void SetPowerMode(PowerProfileId profile);

    EcFanCurves ReadFanCurves();
    byte ReadEcThermalFlag();
    void SetFanMode(FanMode mode);
    void SetCustomFanCurves(FanCurvePoint[] cpuCurve, FanCurvePoint[] gpuCurve);

    FlexiChargerMode? ReadFlexiCharger();
    void SetFlexiCharger(FlexiChargerMode mode);

    KeyboardBacklightState ReadKeyboardBacklight();
    void SetKeyboardBacklight(bool enabled, int brightnessLevel, byte r, byte g, byte b);
}
