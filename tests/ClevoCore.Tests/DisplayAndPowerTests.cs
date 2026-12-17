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

    [Fact]
    public void StartupManager_BuildsQuotedSchtasksArgumentsAndValidatesExePath()
    {
        string args = StartupManager.BuildCreateArguments(@"C:\Tools\My App\ProjectCCCAA7P.exe", highestPrivileges: true);
        Assert.Contains("/SC ONLOGON", args);
        Assert.Contains("/RL HIGHEST", args);
        Assert.Contains("--minimized", args);
        Assert.Contains("ProjectCCCAA7P.exe", args);

        Assert.False(StartupManager.IsValidExecutablePath(""));
        Assert.False(StartupManager.IsValidExecutablePath(@"C:\does-not-exist\fake.exe"));
        Assert.False(StartupManager.IsValidExecutablePath(@"C:\bad""quote\app.exe"));
    }

    [Fact]
    public void AppConfig_CyclesAllFourProfiles()
    {
        Assert.Equal(ClevoCore.Models.PowerProfileId.Quiet, ClevoCore.Models.AppConfig.GetNextProfile(ClevoCore.Models.PowerProfileId.PowerSaving));
        Assert.Equal(ClevoCore.Models.PowerProfileId.Entertainment, ClevoCore.Models.AppConfig.GetNextProfile(ClevoCore.Models.PowerProfileId.Quiet));
        Assert.Equal(ClevoCore.Models.PowerProfileId.Performance, ClevoCore.Models.AppConfig.GetNextProfile(ClevoCore.Models.PowerProfileId.Entertainment));
        Assert.Equal(ClevoCore.Models.PowerProfileId.PowerSaving, ClevoCore.Models.AppConfig.GetNextProfile(ClevoCore.Models.PowerProfileId.Performance));
    }
}
