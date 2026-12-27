using ClevoCore.Dchu;
using ClevoCore.Models;
using ClevoCore.Safety;
using Xunit;

namespace ClevoCore.Tests;

public sealed class FanSafetyGuardTests
{
    [Theory]
    [InlineData(88, 0, 100)]
    [InlineData(92, 30, 100)]
    [InlineData(100, 50, 100)]
    public void EvaluateSafeDuty_ForcesFullDutyAtOrAbove88C(int tempC, int requested, int expected)
    {
        Assert.Equal(expected, FanSafetyGuard.EvaluateSafeDuty(tempC, requested));
    }

    [Theory]
    [InlineData(60, 0, 30)]
    [InlineData(75, 10, 30)]
    [InlineData(75, 55, 55)]
    [InlineData(59, 0, 0)]
    [InlineData(45, 25, 25)]
    public void EvaluateSafeDuty_EnforcesNonZeroFloorAtOrAbove60C(int tempC, int requested, int expected)
    {
        Assert.Equal(expected, FanSafetyGuard.EvaluateSafeDuty(tempC, requested));
    }

    [Fact]
    public void ShouldForceThermalOverride_AppliesHysteresisOf3C()
    {
        // Below 88°C when not overridden -> false
        Assert.False(FanSafetyGuard.ShouldForceThermalOverride(87, 80, currentlyOverridden: false));

        // Triggers at >= 88°C on either CPU or GPU
        Assert.True(FanSafetyGuard.ShouldForceThermalOverride(88, 65, currentlyOverridden: false));
        Assert.True(FanSafetyGuard.ShouldForceThermalOverride(65, 89, currentlyOverridden: false));

        // Holds at 87, 86, 85°C while already overridden
        Assert.True(FanSafetyGuard.ShouldForceThermalOverride(87, 60, currentlyOverridden: true));
        Assert.True(FanSafetyGuard.ShouldForceThermalOverride(85, 60, currentlyOverridden: true));

        // Releases once both CPU and GPU drop below 85°C
        Assert.False(FanSafetyGuard.ShouldForceThermalOverride(84, 84, currentlyOverridden: true));
    }

    [Fact]
    public void SanitizeCurve_EnforcesSafetyFloorsMonotonicityAnd100PercentTop()
    {
        FanCurvePoint[] unsafeCurve =
        [
            new(45, 0),
            new(65, 0),   // Violates >=60°C floor (0% -> must become >=30%)
            new(88, 40),  // Violates >=88°C override (40% -> must become >=85%)
            new(95, 50),  // Top anchor must become 100%
        ];

        FanCurvePoint[] safe = FanSafetyGuard.SanitizeCurve(unsafeCurve);

        Assert.Equal(4, safe.Length);
        Assert.True(safe[1].TempC >= 60 && safe[1].DutyPercent >= FanSafetyGuard.MinimumFloorDutyPercent);
        Assert.True(safe[2].TempC >= 88 && safe[2].DutyPercent >= FanSafetyGuard.ThermalOverrideMinDutyPercent);
        Assert.Equal(100, safe[3].DutyPercent);

        for (int i = 1; i < safe.Length; i++)
        {
            Assert.True(safe[i].TempC > safe[i - 1].TempC);
            Assert.True(safe[i].DutyPercent >= safe[i - 1].DutyPercent);
        }
    }

    [Fact]
    public void TryRevertToAuto_RevertsOnExitCrashAndNeverThrows()
    {
        var fake = new FakeBackend { IsAvailable = true };
        Assert.True(FanSafetyGuard.TryRevertToAuto(fake));
        Assert.Equal(FanMode.Auto, fake.LastFanMode);
        Assert.Equal(0, fake.LastFanOffset);

        // Unavailable or throwing backend must never throw during shutdown/crash hooks.
        Assert.False(FanSafetyGuard.TryRevertToAuto(null));
        Assert.False(FanSafetyGuard.TryRevertToAuto(new FakeBackend { IsAvailable = false }));
        Assert.False(FanSafetyGuard.TryRevertToAuto(new FakeBackend { IsAvailable = true, ThrowOnSetFan = true }));
    }

    [Fact]
    public void GetPresetCurves_ReturnsValidOrderedSafeCurves()
    {
        var (sCpu, sGpu) = FanSafetyGuard.GetPresetCurves(FanCurvePreset.Silent);
        var (bCpu, bGpu) = FanSafetyGuard.GetPresetCurves(FanCurvePreset.Balanced);
        var (cCpu, cGpu) = FanSafetyGuard.GetPresetCurves(FanCurvePreset.Cool);

        foreach (FanCurvePoint[] curve in new[] { sCpu, sGpu, bCpu, bGpu, cCpu, cGpu })
        {
            Assert.Equal(4, curve.Length);
            Assert.Equal(100, curve[3].DutyPercent);
            Assert.True(curve[1].DutyPercent >= FanSafetyGuard.MinimumFloorDutyPercent);
            for (int i = 1; i < curve.Length; i++)
            {
                Assert.True(curve[i].TempC > curve[i - 1].TempC);
                Assert.True(curve[i].DutyPercent >= curve[i - 1].DutyPercent);
            }
        }

        Assert.True(sCpu[1].DutyPercent < bCpu[1].DutyPercent && bCpu[1].DutyPercent < cCpu[1].DutyPercent);
        Assert.True(sGpu[1].DutyPercent < bGpu[1].DutyPercent && bGpu[1].DutyPercent < cGpu[1].DutyPercent);
    }

    private sealed class FakeBackend : IDchuBackend
    {
        public bool IsAvailable { get; init; }
        public bool ThrowOnSetFan { get; init; }
        public FanMode? LastFanMode { get; private set; }
        public int? LastFanOffset { get; private set; }
        public DeviceCommandMap CommandMap => DeviceCommandMap.AspireA715_59G;

        public void SetFanMode(FanMode mode)
        {
            if (ThrowOnSetFan) throw new InvalidOperationException("Simulated EC failure");
            LastFanMode = mode;
        }

        public int ReadFanOffsetPercent() => LastFanOffset ?? 0;
        public void SetFanOffsetPercent(int offsetPercent) => LastFanOffset = offsetPercent;

        public EcTelemetry ReadTelemetry() => default;
        public PowerProfileId? ReadPowerMode() => null;
        public void SetPowerMode(PowerProfileId profile) { }
        public EcFanCurves ReadFanCurves() => new([], []);
        public byte ReadEcThermalFlag() => 0;
        public void SetCustomFanCurves(FanCurvePoint[] cpuCurve, FanCurvePoint[] gpuCurve) { }
        public FlexiChargerMode? ReadFlexiCharger() => null;
        public void SetFlexiCharger(FlexiChargerMode mode, int customStartPercent = 70, int customStopPercent = 80) { }
        public KeyboardBacklightState ReadKeyboardBacklight() => default;
        public void SetKeyboardBacklight(bool enabled, int brightnessLevel, byte r, byte g, byte b) { }
        public void SetKeyboardColorLive(byte r, byte g, byte b) { }
        public void SetKeyboardSleepTimer(int timeoutSeconds) { }
        public void SetKeyboardBootEnabled(bool enabled) { }
        public int EnableHotkeyEvents() => 0x2100;
        public bool? ReadCameraHardwarePower() => true;
        public void SetCameraHardwarePower(bool enabled) { }
        public void Dispose() { }
    }
}
