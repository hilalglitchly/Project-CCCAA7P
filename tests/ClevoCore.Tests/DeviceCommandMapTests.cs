using ClevoCore.Dchu;
using ClevoCore.Models;
using ClevoCore.Safety;
using ClevoCore.Windows;
using Xunit;

namespace ClevoCore.Tests;

public sealed class DeviceCommandMapTests
{
    private readonly DeviceCommandMap _map = DeviceCommandMap.AspireA715_59G;

    [Theory]
    [InlineData(PowerProfileId.Quiet, 0x00)]
    [InlineData(PowerProfileId.PowerSaving, 0x01)]
    [InlineData(PowerProfileId.Performance, 0x02)]
    [InlineData(PowerProfileId.Entertainment, 0x03)]
    public void PowerMode_EncodesAndDecodesVerifiedPayloads(PowerProfileId profile, byte expectedByte)
    {
        byte[] payload = _map.EncodePowerModePayload(profile);
        Assert.Equal([expectedByte, 0x00, 0x00, 0x19], payload);
        Assert.Equal(profile, _map.DecodePowerModeByte(expectedByte));
    }

    [Theory]
    [InlineData(FanMode.Auto, 0x00)]
    [InlineData(FanMode.Max, 0x01)]
    [InlineData(FanMode.Custom, 0x06)]
    public void FanMode_EncodesVerifiedPayloads(FanMode mode, byte expectedByte)
    {
        Assert.Equal([expectedByte, 0x00, 0x00, 0x01], _map.EncodeFanModePayload(mode));
    }

    [Fact]
    public void FanOffset_EncodesVerifiedSubCmd0EAndClamps()
    {
        Assert.Equal([0x00, 0x00, 0x00, 0x0E], _map.EncodeFanOffsetPayload(0));
        Assert.Equal([0x40, 0x00, 0x00, 0x0E], _map.EncodeFanOffsetPayload(25)); // Round(255 * 0.25) = 64 = 0x40
        Assert.Equal([0xFF, 0x00, 0x00, 0x0E], _map.EncodeFanOffsetPayload(150));
    }

    [Fact]
    public void KeyboardAndFlexiCharger_EncodeVerifiedPayloads()
    {
        Assert.Equal([0x00, 0x00, 0x00, 0xF4], _map.EncodeKeyboardBrightnessPayload(0));
        Assert.Equal([0x2F, 0x00, 0x00, 0xF4], _map.EncodeKeyboardBrightnessPayload(1));
        Assert.Equal([0xBF, 0x00, 0x00, 0xF4], _map.EncodeKeyboardBrightnessPayload(4));

        // Verified byte order: [G, R, B, 0xF0]
        Assert.Equal([0x00, 0x7F, 0xC8, 0xF0], _map.EncodeKeyboardColorPayload(r: 0x7F, g: 0x00, b: 0xC8));
        Assert.Equal([0x01, 0x00, 0x00, 0x1E], _map.EncodeKeyboardBootPayload(true));
        Assert.Equal([0x00, 0x00, 0x00, 0x1E], _map.EncodeKeyboardBootPayload(false));
        Assert.Equal([0x01, 0x00, 0x00, 0x00], _map.EncodeCameraPowerPayload(true));
        Assert.Equal([0x00, 0x00, 0x00, 0x00], _map.EncodeCameraPowerPayload(false));

        Assert.Equal([0x1F, 0x00, 95, 100], _map.EncodeFlexiChargerPayload(FlexiChargerMode.Maximum100));
        Assert.Equal([0x1F, 0x01, 70, 80], _map.EncodeFlexiChargerPayload(FlexiChargerMode.Recommended80));
        Assert.Equal([0x1F, 0x01, 60, 80], _map.EncodeFlexiChargerPayload(FlexiChargerMode.Custom, 60, 80));
        // Enforces minimum 5% start/stop hysteresis gap
        Assert.Equal([0x1F, 0x01, 75, 80], _map.EncodeFlexiChargerPayload(FlexiChargerMode.Custom, 90, 80));
        Assert.Equal(FlexiChargerMode.Custom, _map.DecodeFlexiChargerByte(0x02));

        // Keyboard LED sleep timer (CC40.exe 0x06000042/0x06000043)
        Assert.Equal([0x00, 0x00, 0x00, 0x18], _map.EncodeKeyboardSleepTimerPayload(0));
        Assert.Equal([0xFF, 0x1E, 0x00, 0x18], _map.EncodeKeyboardSleepTimerPayload(30));
        Assert.Equal([0xFF, 0x2C, 0x01, 0x18], _map.EncodeKeyboardSleepTimerPayload(300));
    }

    [Fact]
    public void DecodeTelemetry_MatchesCapturedAspireA715_59GSample()
    {
        byte[] buf0C = new byte[256];
        buf0C[0x02] = 0x03; buf0C[0x03] = 0xD5; // CPU raw 981 -> 2198 RPM
        buf0C[0x04] = 0x03; buf0C[0x05] = 0xF9; // GPU raw 1017 -> 2120 RPM
        buf0C[0x10] = 0x47; // CPU duty 28%
        buf0C[0x12] = 0x44; // CPU temp 68°C
        buf0C[0x13] = 0x47; // GPU duty 28%
        buf0C[0x15] = 0x3A; // GPU temp 58°C

        EcTelemetry t = _map.DecodeTelemetry(buf0C);
        Assert.Equal(68, t.CpuTempC);
        Assert.Equal(2198, t.CpuFanRpm);
        Assert.Equal(28, t.CpuFanDutyPercent);
        Assert.Equal(58, t.GpuTempC);
        Assert.Equal(2120, t.GpuFanRpm);
        Assert.Equal(28, t.GpuFanDutyPercent);
    }

    [Fact]
    public void DecodeAndEncodeCustomFanCurve_MatchesVerifiedLayoutAndSlopeMath()
    {
        byte[] buf0D = new byte[256];
        byte[] captured = [0x2D, 0x47, 0x3C, 0x80, 0x50, 0xA8, 0x64, 0xFF, 0x2D, 0x47, 0x3C, 0x94, 0x50, 0xA8, 0x63, 0xFF];
        Array.Copy(captured, 0, buf0D, 0x10, captured.Length);

        EcFanCurves curves = _map.DecodeFanCurves(buf0D);
        Assert.Equal(new FanCurvePoint(45, 28), curves.Cpu[0]);
        Assert.Equal(new FanCurvePoint(60, 50), curves.Cpu[1]);
        Assert.Equal(new FanCurvePoint(80, 66), curves.Cpu[2]);
        Assert.Equal(new FanCurvePoint(100, 100), curves.Cpu[3]);
        Assert.Equal(new FanCurvePoint(60, 58), curves.Gpu[1]);

        byte[] encoded0E = _map.EncodeCustomFanCurveBuffer(FanSafetyGuard.DefaultCpuCurve, FanSafetyGuard.DefaultGpuCurve);
        Assert.Equal(256, encoded0E.Length);
        Assert.Equal(60, encoded0E[0x02]);
        Assert.Equal(DeviceCommandMap.PercentToDutyByte(50), encoded0E[0x03]);
        Assert.Equal(80, encoded0E[0x04]);
        Assert.Equal(DeviceCommandMap.PercentToDutyByte(66), encoded0E[0x05]);

        // Verify slope0 = round(((50-28)/(60-45)) * 2.55 * 16) = round(59.84) = 60 = 0x003C
        ushort expectedSlope0 = DeviceCommandMap.ComputeEcSlope(new(45, 28), new(60, 50));
        Assert.Equal(60, expectedSlope0);
        Assert.Equal(0x00, encoded0E[0x0E]);
        Assert.Equal(0x3C, encoded0E[0x0F]);
    }

    [Fact]
    public void GpuTelemetry_AntiWakeDStateAndSafeTemp()
    {
        Assert.Equal(GpuPowerState.ActiveD0, GpuTelemetry.DecodeDevicePowerState(1));
        Assert.Equal(GpuPowerState.AsleepD3, GpuTelemetry.DecodeDevicePowerState(4));

        var ec = new EcTelemetry(60, 2200, 30, 55, 2100, 28);
        Assert.Null(GpuTelemetry.GetSafeGpuTempC(ec, GpuPowerState.AsleepD3));
        Assert.Equal(55, GpuTelemetry.GetSafeGpuTempC(ec, GpuPowerState.ActiveD0));
    }

    [Fact]
    public void DecodeHotkeyEvent_MapsAllVerifiedAspireA715_59GAcpiCodes()
    {
        Assert.Equal(EcHotkeyEvent.OpenControlCenter, _map.DecodeHotkeyEvent(0x95));
        Assert.Equal(EcHotkeyEvent.TouchpadOn, _map.DecodeHotkeyEvent(0xFC));
        Assert.Equal(EcHotkeyEvent.TouchpadOff, _map.DecodeHotkeyEvent(0xFD));
        Assert.Equal(EcHotkeyEvent.CameraOn, _map.DecodeHotkeyEvent(0xF7));
        Assert.Equal(EcHotkeyEvent.CameraOff, _map.DecodeHotkeyEvent(0xF6));
        Assert.Equal(EcHotkeyEvent.FanMaxToggled, _map.DecodeHotkeyEvent(0x8F));
        Assert.Equal(EcHotkeyEvent.KbBacklightCycleColor, _map.DecodeHotkeyEvent(0x83));
        Assert.Equal(EcHotkeyEvent.KbBacklightToggle, _map.DecodeHotkeyEvent(0x9F));
        Assert.Equal(EcHotkeyEvent.KbBacklightDim, _map.DecodeHotkeyEvent(0x81));
        Assert.Equal(EcHotkeyEvent.KbBacklightBrighten, _map.DecodeHotkeyEvent(0x82));
        Assert.Equal(EcHotkeyEvent.Unknown, _map.DecodeHotkeyEvent(0x00));
    }

    [Fact]
    public void TryParseOutLogNotifyCode_ParsesRawAndXmlAndRejectsNoise()
    {
        Assert.True(AcpiEventListener.TryParseOutLogNotifyCode("Arg001^252", out uint tpOn));
        Assert.Equal(0xFCu, tpOn);

        Assert.True(AcpiEventListener.TryParseOutLogNotifyCode(
            "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><EventData><Data>Arg001^247</Data></EventData></Event>",
            out uint camOn));
        Assert.Equal(0xF7u, camOn);

        Assert.True(AcpiEventListener.TryParseOutLogNotifyCode("<Event><EventData><Data>Arg001^131</Data></EventData></Event>", out uint kbCycle));
        Assert.Equal(0x83u, kbCycle);

        Assert.False(AcpiEventListener.TryParseOutLogNotifyCode("Arg001^0", out _));
        Assert.False(AcpiEventListener.TryParseOutLogNotifyCode("Arg001^abc", out _));
        Assert.False(AcpiEventListener.TryParseOutLogNotifyCode("dchu^110", out _));
        Assert.False(AcpiEventListener.TryParseOutLogNotifyCode("<Event><EventData><Data>AddFn.exe, close</Data></EventData></Event>", out _));
        Assert.False(AcpiEventListener.TryParseOutLogNotifyCode(null, out _));
        Assert.False(AcpiEventListener.TryParseOutLogNotifyCode("", out _));
    }

    [Fact]
    public void StepKeyboardBacklight_HandlesToggleDimBrightenAndColorCycle()
    {
        int lastLevel = 2;
        var state = new KeyboardBacklightState(Enabled: false, BrightnessLevel: 0, R: 0, G: 0, B: 0);

        // Brighten from Off with zeroed RGB turns on at Level 1 with non-black fallback color.
        (state, _) = DeviceCommandMap.StepKeyboardBacklight(state, EcHotkeyEvent.KbBacklightBrighten, ref lastLevel);
        Assert.True(state.Enabled);
        Assert.Equal(1, state.BrightnessLevel);
        Assert.NotEqual((0, 0, 0), (state.R, state.G, state.B));

        // Step up to 3, toggle off, toggle back on -> restores Level 3.
        (state, _) = DeviceCommandMap.StepKeyboardBacklight(state, EcHotkeyEvent.KbBacklightBrighten, ref lastLevel);
        (state, _) = DeviceCommandMap.StepKeyboardBacklight(state, EcHotkeyEvent.KbBacklightBrighten, ref lastLevel);
        Assert.Equal(3, state.BrightnessLevel);

        (state, _) = DeviceCommandMap.StepKeyboardBacklight(state, EcHotkeyEvent.KbBacklightToggle, ref lastLevel);
        Assert.False(state.Enabled);
        Assert.Equal(0, state.BrightnessLevel);

        (state, _) = DeviceCommandMap.StepKeyboardBacklight(state, EcHotkeyEvent.KbBacklightToggle, ref lastLevel);
        Assert.True(state.Enabled);
        Assert.Equal(3, state.BrightnessLevel);

        // Brighten clamps at 4; Dim steps down to 0.
        (state, _) = DeviceCommandMap.StepKeyboardBacklight(state, EcHotkeyEvent.KbBacklightBrighten, ref lastLevel);
        (state, _) = DeviceCommandMap.StepKeyboardBacklight(state, EcHotkeyEvent.KbBacklightBrighten, ref lastLevel);
        Assert.Equal(4, state.BrightnessLevel);

        for (int i = 0; i < 5; i++)
        {
            (state, _) = DeviceCommandMap.StepKeyboardBacklight(state, EcHotkeyEvent.KbBacklightDim, ref lastLevel);
        }
        Assert.False(state.Enabled);
        Assert.Equal(0, state.BrightnessLevel);

        // Cycle color from Off turns backlight on with next preset color.
        (state, string? name1) = DeviceCommandMap.StepKeyboardBacklight(state, EcHotkeyEvent.KbBacklightCycleColor, ref lastLevel);
        Assert.True(state.Enabled);
        Assert.NotNull(name1);
        (KeyboardBacklightState state2, string? name2) = DeviceCommandMap.StepKeyboardBacklight(state, EcHotkeyEvent.KbBacklightCycleColor, ref lastLevel);
        Assert.NotEqual(name1, name2);
        Assert.NotEqual((state.R, state.G, state.B), (state2.R, state2.G, state2.B));
    }

    [Fact]
    public void AcpiEventListener_DetectsDchuServiceClaimMessage()
    {
        Assert.True(AcpiEventListener.IsDchuServiceClaimMessage("dchu^110"));
        Assert.True(AcpiEventListener.IsDchuServiceClaimMessage(
            "<Event><EventData><Data>dchu^110</Data></EventData></Event>"));
        Assert.False(AcpiEventListener.IsDchuServiceClaimMessage("dchu^111"));
        Assert.False(AcpiEventListener.IsDchuServiceClaimMessage("Arg001^252"));
        Assert.False(AcpiEventListener.IsDchuServiceClaimMessage(null));
    }

    [Fact]
    public void KeyboardLightingEngine_ColorMathAndModeCycleWorkCorrectly()
    {
        // Mode cycle: Static -> Breathe -> Rainbow -> Ambient -> Static
        Assert.Equal(KeyboardLightingMode.Breathe, AppConfig.GetNextKeyboardMode(KeyboardLightingMode.Static));
        Assert.Equal(KeyboardLightingMode.Rainbow, AppConfig.GetNextKeyboardMode(KeyboardLightingMode.Breathe));
        Assert.Equal(KeyboardLightingMode.Ambient, AppConfig.GetNextKeyboardMode(KeyboardLightingMode.Rainbow));
        Assert.Equal(KeyboardLightingMode.Static, AppConfig.GetNextKeyboardMode(KeyboardLightingMode.Ambient));

        // HSV <-> RGB round-trip on primaries
        Assert.Equal((255, 0, 0), KeyboardLightingEngine.HsvToRgb(0, 1.0, 1.0));
        Assert.Equal((0, 255, 0), KeyboardLightingEngine.HsvToRgb(120, 1.0, 1.0));
        Assert.Equal((0, 0, 255), KeyboardLightingEngine.HsvToRgb(240, 1.0, 1.0));
        var (h, s, v) = KeyboardLightingEngine.RgbToHsv(0, 200, 255);
        Assert.InRange(h, 190, 195);
        Assert.InRange(s, 0.99, 1.0);
        Assert.InRange(v, 0.99, 1.0);

        // Breathe: phase 0 is trough (~8%), phase 0.5 is peak (100%)
        var trough = KeyboardLightingEngine.ComputeBreatheColor(200, 100, 50, 0.0);
        var peak = KeyboardLightingEngine.ComputeBreatheColor(200, 100, 50, 0.5);
        Assert.Equal((200, 100, 50), peak);
        Assert.True(trough.R > 0 && trough.R < 30);

        // Rainbow: distinct colors across cycle
        var r0 = KeyboardLightingEngine.ComputeRainbowColor(0.0);
        var r1 = KeyboardLightingEngine.ComputeRainbowColor(1.0 / 3.0);
        Assert.NotEqual(r0, r1);

        // Ambient: saturation boost + EMA smoothing + natural dark scene handling
        double sr = 0, sg = 0, sb = 0;
        var a1 = KeyboardLightingEngine.ProcessAmbientSample(160, 120, 120, ref sr, ref sg, ref sb, initialized: false);
        Assert.True(a1.R > a1.G); // Boosts red saturation over gray
        var a2 = KeyboardLightingEngine.ProcessAmbientSample(0, 0, 0, ref sr, ref sg, ref sb, initialized: true);
        Assert.True(a2.R < a1.R && a2.R > 0); // Smooth EMA roll-off, no sudden snap to zero
    }
}
