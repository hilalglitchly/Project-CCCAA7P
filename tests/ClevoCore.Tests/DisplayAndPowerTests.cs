using ClevoCore.Windows;
using Xunit;

namespace ClevoCore.Tests;

public sealed class DisplayAndPowerTests
{
    [Theory]
    [InlineData(60, new[] { 60, 144 }, 60)]
    [InlineData(144, new[] { 60, 144 }, 144)]
    [InlineData(144, new[] { 60, 120 }, 120)]
    [InlineData(90, new[] { 60, 120 }, 60)] // Tie prefers lower (safer for battery).
    public void SelectBestSupportedRate_PicksExactOrClosest(int requested, int[] supported, int expected)
    {
        Assert.Equal(expected, DisplayManager.SelectBestSupportedRate(requested, supported));
    }

    [Fact]
    public void WindowsReadApis_ReturnValidHardwareState()
    {
        var power = new PowerManager();
        PowerSourceInfo src = power.GetPowerSource();
        Assert.InRange(src.BatteryPercent, -1, 100);

        CpuPowerState cpu = power.ReadCurrentCpuState();
        Assert.NotEqual(Guid.Empty, cpu.ActiveSchemeGuid);
        Assert.InRange(cpu.MinCpuPercent, 0, 100);
        Assert.InRange(cpu.MaxCpuPercent, 0, 100);

        var display = new DisplayManager();
        DisplayInfo info = display.GetPrimaryDisplayInfo();
        Assert.True(info.Width > 0 && info.Height > 0);
        Assert.True(info.CurrentHz > 0);
        Assert.Contains(info.CurrentHz, info.SupportedRates);
    }
}
