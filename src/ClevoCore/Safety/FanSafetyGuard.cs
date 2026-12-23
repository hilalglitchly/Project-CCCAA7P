using ClevoCore.Dchu;

namespace ClevoCore.Safety;

public enum FanCurvePreset
{
    Silent = 0,
    Balanced = 1,
    Cool = 2,
}

/// <summary>
/// Non-negotiable thermal safety rules for EC fan control:
/// 1. Temp >= 88°C forces 85-100% duty (thermal override) with >= 3°C release hysteresis.
/// 2. Temp >= 60°C enforces a non-zero minimum duty floor (>= 30%).
/// 3. App exit, crash, suspend, and shutdown always revert EC fan mode to Auto.
/// </summary>
public static class FanSafetyGuard
{
    public const int ThermalOverrideTempC = 88;
    public const int ThermalOverrideReleaseTempC = 85; // 3°C hysteresis to prevent rapid oscillation.
    public const int ThermalOverrideMinDutyPercent = 85;
    public const int ThermalOverrideForceDutyPercent = 100;

    public const int MinimumFloorTempC = 60;
    public const int MinimumFloorDutyPercent = 30;

    public static FanCurvePoint[] DefaultCpuCurve =>
    [
        new(45, 28),
        new(60, 50),
        new(80, 66),
        new(95, 100),
    ];

    public static FanCurvePoint[] DefaultGpuCurve =>
    [
        new(45, 28),
        new(60, 58),
        new(80, 66),
        new(95, 100),
    ];

    public static (FanCurvePoint[] Cpu, FanCurvePoint[] Gpu) GetPresetCurves(FanCurvePreset preset) => preset switch
    {
        FanCurvePreset.Silent => (
            SanitizeCurve([new(45, 22), new(62, 35), new(80, 55), new(95, 100)]),
            SanitizeCurve([new(45, 22), new(62, 40), new(80, 58), new(95, 100)])),
        FanCurvePreset.Cool => (
            SanitizeCurve([new(45, 35), new(60, 65), new(78, 85), new(92, 100)]),
            SanitizeCurve([new(45, 35), new(60, 70), new(78, 88), new(92, 100)])),
        _ => (SanitizeCurve(DefaultCpuCurve), SanitizeCurve(DefaultGpuCurve)),
    };

    public static int EvaluateSafeDuty(int tempC, int requestedDutyPercent)
    {
        int duty = Math.Clamp(requestedDutyPercent, 0, 100);

        if (tempC >= ThermalOverrideTempC)
        {
            return Math.Max(duty, ThermalOverrideForceDutyPercent);
        }

        if (tempC >= MinimumFloorTempC)
        {
            return Math.Max(duty, MinimumFloorDutyPercent);
        }

        return duty;
    }

    /// <summary>
    /// Evaluates whether the software thermal watchdog should force EC Fan Max.
    /// Triggers at >= 88°C on either CPU or GPU; releases only once both drop below 85°C.
    /// </summary>
    public static bool ShouldForceThermalOverride(int cpuTempC, int gpuTempC, bool currentlyOverridden)
    {
        int peak = Math.Max(cpuTempC, gpuTempC);
        if (peak >= ThermalOverrideTempC)
        {
            return true;
        }

        if (currentlyOverridden && peak >= ThermalOverrideReleaseTempC)
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Sanitizes a 4-point custom fan curve before writing to EC:
    /// guarantees strictly increasing temperatures, non-decreasing duties,
    /// >= 30% duty at >= 60°C, >= 85% duty at >= 88°C, and a 100% top anchor.
    /// </summary>
    public static FanCurvePoint[] SanitizeCurve(IReadOnlyList<FanCurvePoint>? points)
    {
        var src = points is { Count: 4 } ? points : DefaultCpuCurve;
        var result = new FanCurvePoint[4];

        int prevTemp = 35;
        int prevDuty = 0;

        for (int i = 0; i < 4; i++)
        {
            int minTemp = i == 0 ? 40 : prevTemp + 5;
            int maxTemp = i switch
            {
                0 => 55,
                1 => 75,
                2 => 90,
                _ => 98,
            };

            int temp = Math.Clamp(src[i].TempC, minTemp, maxTemp);
            int duty = Math.Clamp(src[i].DutyPercent, prevDuty, 100);

            if (temp >= ThermalOverrideTempC)
            {
                duty = Math.Max(duty, ThermalOverrideMinDutyPercent);
            }
            else if (temp >= MinimumFloorTempC)
            {
                duty = Math.Max(duty, MinimumFloorDutyPercent);
            }

            // Top anchor always reaches full 100% protection.
            if (i == 3)
            {
                temp = Math.Max(temp, ThermalOverrideTempC);
                duty = ThermalOverrideForceDutyPercent;
            }

            result[i] = new FanCurvePoint(temp, duty);
            prevTemp = temp;
            prevDuty = duty;
        }

        return result;
    }

    /// <summary>
    /// Guaranteed fail-safe revert to EC Auto fan mode. Never throws so shutdown/crash hooks complete cleanly.
    /// </summary>
    public static bool TryRevertToAuto(IDchuBackend? backend)
    {
        if (backend is null || !backend.IsAvailable)
        {
            return false;
        }

        try
        {
            backend.SetFanOffsetPercent(0);
            backend.SetFanMode(FanMode.Auto);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
