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
    public void KeyboardAndFlexiCharger_EncodeVerifiedPayloads()
    {
        Assert.Equal([0x00, 0x00, 0x00, 0xF4], _map.EncodeKeyboardBrightnessPayload(0));
        Assert.Equal([0x2F, 0x00, 0x00, 0xF4], _map.EncodeKeyboardBrightnessPayload(1));
        Assert.Equal([0xBF, 0x00, 0x00, 0xF4], _map.EncodeKeyboardBrightnessPayload(4));

        // Verified byte order: [G, R, B, 0xF0]
        Assert.Equal([0x00, 0x7F, 0xC8, 0xF0], _map.EncodeKeyboardColorPayload(r: 0x7F, g: 0x00, b: 0xC8));
        Assert.Equal([0x01, 0x00, 0x00, 0x1E], _map.EncodeKeyboardEnabledPayload(true));

        Assert.Equal([0x1F, 0x00, 95, 100], _map.EncodeFlexiChargerPayload(FlexiChargerMode.Maximum100));
        Assert.Equal([0x1F, 0x01, 70, 80], _map.EncodeFlexiChargerPayload(FlexiChargerMode.Recommended80));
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
}
