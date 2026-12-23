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

        string uniqueEvent = $"Local\\ProjectCCCAA7P_QuitTest_{Guid.NewGuid():N}";
        Assert.False(StartupManager.TrySignalQuit(uniqueEvent));
        using var listener = new EventWaitHandle(false, EventResetMode.ManualReset, uniqueEvent);
        Assert.True(StartupManager.TrySignalQuit(uniqueEvent));
        Assert.True(listener.WaitOne(0));
    }

    [Fact]
    public void AppConfig_CyclesAllFourProfiles()
    {
        Assert.Equal(ClevoCore.Models.PowerProfileId.Quiet, ClevoCore.Models.AppConfig.GetNextProfile(ClevoCore.Models.PowerProfileId.PowerSaving));
        Assert.Equal(ClevoCore.Models.PowerProfileId.Entertainment, ClevoCore.Models.AppConfig.GetNextProfile(ClevoCore.Models.PowerProfileId.Quiet));
        Assert.Equal(ClevoCore.Models.PowerProfileId.Performance, ClevoCore.Models.AppConfig.GetNextProfile(ClevoCore.Models.PowerProfileId.Entertainment));
        Assert.Equal(ClevoCore.Models.PowerProfileId.PowerSaving, ClevoCore.Models.AppConfig.GetNextProfile(ClevoCore.Models.PowerProfileId.Performance));
    }

    [Fact]
    public void SystemTelemetry_ComputesCpuBatteryHealthAndEtaCleanly()
    {
        // Kernel=100, Idle=75, User=0 => 25% busy
        Assert.Equal(25, SystemTelemetry.ComputeCpuUsagePercent(deltaIdle: 75, deltaKernel: 100, deltaUser: 0));
        Assert.Equal(50, SystemTelemetry.ComputeCpuUsagePercent(deltaIdle: 100, deltaKernel: 150, deltaUser: 50));
        Assert.Equal(-1, SystemTelemetry.ComputeCpuUsagePercent(0, 0, 0));

        Assert.Equal(68.2, SystemTelemetry.ComputeBatteryHealthPercent(35790, 52514));
        Assert.Null(SystemTelemetry.ComputeBatteryHealthPercent(35790, 0));

        Assert.Equal("2h 25m", SystemTelemetry.FormatRemainingTime(145));
        Assert.Equal("45m", SystemTelemetry.FormatRemainingTime(45));
        Assert.Equal(string.Empty, SystemTelemetry.FormatRemainingTime(-1));

        // Live non-elevated read check on Windows host
        var sys = new SystemTelemetry();
        BatteryTelemetry bat = sys.ReadBatteryTelemetry();
        Assert.True(!bat.Present || bat.Percent is >= -1 and <= 100);
    }

    [Fact]
    public void AppConfig_ValidatesAndFormatsCustomHotkeys()
    {
        uint ctrlAlt = ClevoCore.Models.AppConfig.HotkeyModCtrl | ClevoCore.Models.AppConfig.HotkeyModAlt;
        uint ctrlShift = ClevoCore.Models.AppConfig.HotkeyModCtrl | ClevoCore.Models.AppConfig.HotkeyModShift;

        Assert.True(ClevoCore.Models.AppConfig.IsValidHotkey(ctrlAlt, 0x50));    // Ctrl+Alt+P
        Assert.True(ClevoCore.Models.AppConfig.IsValidHotkey(ctrlShift, 0x78));  // Ctrl+Shift+F9
        Assert.False(ClevoCore.Models.AppConfig.IsValidHotkey(0, 0x50));         // Bare 'P' rejected
        Assert.False(ClevoCore.Models.AppConfig.IsValidHotkey(ctrlAlt, 0x20));   // Space rejected

        Assert.Equal("Ctrl+Alt+P", ClevoCore.Models.AppConfig.FormatHotkey(ctrlAlt, 0x50));
        Assert.Equal("Ctrl+Shift+F9", ClevoCore.Models.AppConfig.FormatHotkey(ctrlShift, 0x78));
    }

    [Fact]
    public void PreferenceManager_ReadsLockStatesAndHandlesMissingDllSafely()
    {
        using var missing = new PreferenceManager(@"C:\does-not-exist\HKFltrLib.dll");
        Assert.False(missing.IsWinKeyLockSupported);
        Assert.False(missing.SetWinKeyLock(true));

        KeyboardLockStates states = missing.ReadStates();
        Assert.False(states.WinKeyLocked);
        Assert.False(states.WinKeyLockSupported);

        // Verified Windows 11 TOUCHPAD_PARAMETERS_V1 flags1 bit positions: bit 0 = present, bit 3 = enabled.
        Assert.Equal((true, false), PreferenceManager.DecodeTouchpadFlags(0x00000015u));
        Assert.Equal((true, true), PreferenceManager.DecodeTouchpadFlags(0x0000001Du));
        Assert.Equal((false, false), PreferenceManager.DecodeTouchpadFlags(0x00000000u));

        // Hardware-aware Camera state evaluation (Fn+F10 USB power + Windows ConsentStore privacy).
        Assert.True(PreferenceManager.EvaluateCameraState(hardwarePresent: true, consentValue: "Allow").IsActive);
        Assert.True(PreferenceManager.EvaluateCameraState(hardwarePresent: true, consentValue: null).IsActive);
        Assert.False(PreferenceManager.EvaluateCameraState(hardwarePresent: true, consentValue: "Deny").IsActive);
        Assert.False(PreferenceManager.EvaluateCameraState(hardwarePresent: false, consentValue: "Allow").IsActive);
    }

    [Fact]
    public void AppConfig_FormatsFanStatusBadgeAndTrayTooltipWithinWindowsLimit()
    {
        Assert.Equal(string.Empty, ClevoCore.Models.AppConfig.FormatFanStatusBadge(ClevoCore.Dchu.FanMode.Auto, 0));
        Assert.Equal("Fan +25%", ClevoCore.Models.AppConfig.FormatFanStatusBadge(ClevoCore.Dchu.FanMode.Auto, 25));
        Assert.Equal("Fan Max", ClevoCore.Models.AppConfig.FormatFanStatusBadge(ClevoCore.Dchu.FanMode.Max, 0));
        Assert.Equal("Custom +15%", ClevoCore.Models.AppConfig.FormatFanStatusBadge(ClevoCore.Dchu.FanMode.Custom, 15));

        string basic = ClevoCore.Models.AppConfig.FormatTrayTooltip(
            ClevoCore.Models.PowerProfileId.Quiet, isOnAc: true, currentHz: 144,
            ClevoCore.Dchu.FanMode.Auto, fanOffsetPercent: 0, cpuTempC: null);
        Assert.Equal("CCCAA7P • Quiet (AC, 144Hz)", basic);

        string longest = ClevoCore.Models.AppConfig.FormatTrayTooltip(
            ClevoCore.Models.PowerProfileId.Entertainment, isOnAc: false, currentHz: 144,
            ClevoCore.Dchu.FanMode.Custom, fanOffsetPercent: 100, cpuTempC: 99);
        Assert.InRange(longest.Length, 1, 63);
        Assert.Contains("99°C", longest);
        Assert.Contains("Custom +100%", longest);

        // Hex color parsing and My Colors slot management
        Assert.True(ClevoCore.Models.AppConfig.TryParseHexColor("#7f00c8", out byte r, out byte g, out byte b));
        Assert.Equal((127, 0, 200), (r, g, b));
        Assert.True(ClevoCore.Models.AppConfig.TryParseHexColor("00C8FF", out r, out g, out b));
        Assert.Equal((0, 200, 255), (r, g, b));
        Assert.False(ClevoCore.Models.AppConfig.TryParseHexColor("#ZZZZZZ", out _, out _, out _));

        string[] saved = ClevoCore.Models.AppConfig.SaveCustomColor(
            ["#111111", "#222222", "#333333", "#444444", "#555555", "#666666"],
            "#abcdef",
            maxSlots: 6);
        Assert.Equal(6, saved.Length);
        Assert.Equal("#ABCDEF", saved[0]);
        Assert.DoesNotContain("#666666", saved);
    }
}
