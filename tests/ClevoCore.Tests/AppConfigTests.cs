using ClevoCore.Models;
using ClevoCore.Windows;
using Xunit;

namespace ClevoCore.Tests;

public sealed class AppConfigTests
{
    [Fact]
    public void Defaults_MatchPrdProfileTable()
    {
        var cfg = AppConfig.CreateDefault();

        Assert.Equal(PowerProfileId.Quiet, cfg.LastAcProfile);
        Assert.Equal(AppTheme.Dark, cfg.Theme);
        Assert.Equal(PowerProfileId.PowerSaving, cfg.LastDcProfile);
        Assert.True(cfg.AutoSwitchAcDc);

        var ps = cfg.GetProfile(PowerProfileId.PowerSaving);
        Assert.Equal(CpuBoostMode.Disabled, ps.BoostMode);
        Assert.Equal(5, ps.MinCpuPercent);
        Assert.Equal(75, ps.MaxCpuPercent);
        Assert.Equal(60, ps.RefreshRateHz);

        var quiet = cfg.GetProfile(PowerProfileId.Quiet);
        Assert.Equal(CpuBoostMode.Disabled, quiet.BoostMode);
        Assert.Equal(5, quiet.MinCpuPercent);
        Assert.Equal(100, quiet.MaxCpuPercent);
        Assert.Equal(144, quiet.RefreshRateHz);

        var ent = cfg.GetProfile(PowerProfileId.Entertainment);
        Assert.Equal(CpuBoostMode.EfficientEnabled, ent.BoostMode);
        Assert.Equal(144, ent.RefreshRateHz);

        var perf = cfg.GetProfile(PowerProfileId.Performance);
        Assert.Equal(CpuBoostMode.Enabled, perf.BoostMode);
        Assert.Equal(144, perf.RefreshRateHz);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsCustomOverridesAndPowerSourceMemory()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "cccaa7p-test-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(tempDir, "config.json");
        try
        {
            var cfg = AppConfig.CreateDefault();
            cfg.RememberProfileForPowerSource(isOnAc: true, PowerProfileId.Performance);
            cfg.RememberProfileForPowerSource(isOnAc: false, PowerProfileId.Quiet);
            cfg.AutoSwitchAcDc = false;
            cfg.Theme = AppTheme.Light;
            cfg.GetProfile(PowerProfileId.Performance).BoostMode = CpuBoostMode.EfficientEnabled;
            cfg.GetProfile(PowerProfileId.Performance).MaxCpuPercent = 90;
            cfg.Save(path);

            var loaded = AppConfig.Load(path);
            Assert.Equal(PowerProfileId.Performance, loaded.GetProfileForPowerSource(isOnAc: true));
            Assert.Equal(PowerProfileId.Quiet, loaded.GetProfileForPowerSource(isOnAc: false));
            Assert.False(loaded.AutoSwitchAcDc);
            Assert.Equal(AppTheme.Light, loaded.Theme);
            Assert.Equal(CpuBoostMode.EfficientEnabled, loaded.GetProfile(PowerProfileId.Performance).BoostMode);
            Assert.Equal(90, loaded.GetProfile(PowerProfileId.Performance).MaxCpuPercent);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Load_CorruptOrMissingFile_ReturnsCleanDefaults()
    {
        string missing = Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid().ToString("N") + ".json");
        var fromMissing = AppConfig.Load(missing);
        Assert.Equal(PowerProfileId.Quiet, fromMissing.LastAcProfile);

        string corrupt = Path.Combine(Path.GetTempPath(), "corrupt-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(corrupt, "{ not valid json");
            var fromCorrupt = AppConfig.Load(corrupt);
            Assert.Equal(4, fromCorrupt.Profiles.Count);
            Assert.Equal(75, fromCorrupt.GetProfile(PowerProfileId.PowerSaving).MaxCpuPercent);
        }
        finally
        {
            if (File.Exists(corrupt)) File.Delete(corrupt);
        }
    }

    [Fact]
    public void Normalize_ClampsInvalidCpuBoundsAndBackfillsMissingProfiles()
    {
        var cfg = new AppConfig
        {
            LastAcProfile = (PowerProfileId)99,
            Theme = (AppTheme)42,
            Profiles = new Dictionary<PowerProfileId, ProfileSettings>
            {
                [PowerProfileId.Quiet] = new()
                {
                    BoostMode = (CpuBoostMode)42,
                    MinCpuPercent = 85,
                    MaxCpuPercent = 40,
                    RefreshRateHz = 10,
                },
            },
        };

        cfg.Normalize();

        Assert.Equal(PowerProfileId.Quiet, cfg.LastAcProfile);
        Assert.Equal(AppTheme.Dark, cfg.Theme);
        Assert.Equal(4, cfg.Profiles.Count);

        var quiet = cfg.GetProfile(PowerProfileId.Quiet);
        Assert.Equal(CpuBoostMode.Disabled, quiet.BoostMode);
        Assert.Equal(85, quiet.MinCpuPercent);
        Assert.Equal(85, quiet.MaxCpuPercent);
        Assert.Equal(30, quiet.RefreshRateHz);
    }

    [Fact]
    public void ComputeBatteryBacklightTransition_DimsOrTurnsOffOnDcAndRestoresOnAc()
    {
        int? saved = null;

        var toDc = AppConfig.ComputeBatteryBacklightTransition(
            BatteryBacklightBehavior.DimToLevel1, isOnAc: false, currentEnabled: true, currentLevel: 3, ref saved);
        Assert.Equal((true, 1), toDc);
        Assert.Equal(3, saved);

        var toAc = AppConfig.ComputeBatteryBacklightTransition(
            BatteryBacklightBehavior.DimToLevel1, isOnAc: true, currentEnabled: true, currentLevel: 1, ref saved);
        Assert.Equal((true, 3), toAc);
        Assert.Null(saved);

        var offDc = AppConfig.ComputeBatteryBacklightTransition(
            BatteryBacklightBehavior.TurnOff, isOnAc: false, currentEnabled: true, currentLevel: 2, ref saved);
        Assert.Equal((false, 0), offDc);
        Assert.Equal(2, saved);

        var restoreAc = AppConfig.ComputeBatteryBacklightTransition(
            BatteryBacklightBehavior.TurnOff, isOnAc: true, currentEnabled: false, currentLevel: 0, ref saved);
        Assert.Equal((true, 2), restoreAc);
        Assert.Null(saved);

        Assert.Null(AppConfig.ComputeBatteryBacklightTransition(
            BatteryBacklightBehavior.Keep, isOnAc: false, currentEnabled: true, currentLevel: 4, ref saved));
    }

    [Fact]
    public void ResolveEffectiveTheme_FollowsWindowsOnlyWhenSetToSystem()
    {
        Assert.Equal(AppTheme.Dark, AppConfig.ResolveEffectiveTheme(AppTheme.Dark, windowsAppsUseLightTheme: true));
        Assert.Equal(AppTheme.Light, AppConfig.ResolveEffectiveTheme(AppTheme.Light, windowsAppsUseLightTheme: false));
        Assert.Equal(AppTheme.Light, AppConfig.ResolveEffectiveTheme(AppTheme.System, windowsAppsUseLightTheme: true));
        Assert.Equal(AppTheme.Dark, AppConfig.ResolveEffectiveTheme(AppTheme.System, windowsAppsUseLightTheme: false));
    }

    [Fact]
    public void UpdateChecker_ParsesReleasesAndValidatesOfficialUrl()
    {
        var cur = new Version(1, 3, 0);

        var newer = UpdateChecker.ParseLatestRelease(
            """{"tag_name":"v1.4.0","html_url":"https://github.com/hilalglitchly/Project-CCCAA7P/releases/tag/v1.4.0"}""",
            cur);
        Assert.True(newer.Succeeded);
        Assert.True(newer.UpdateAvailable);
        Assert.Equal("v1.4.0", newer.LatestTag);
        Assert.Equal("https://github.com/hilalglitchly/Project-CCCAA7P/releases/tag/v1.4.0", newer.ReleaseUrl);

        var same = UpdateChecker.ParseLatestRelease(
            """{"tag_name":"v1.3.0","html_url":"https://evil.example/fake"}""",
            cur);
        Assert.True(same.Succeeded);
        Assert.False(same.UpdateAvailable);
        Assert.Equal("https://github.com/hilalglitchly/Project-CCCAA7P/releases", same.ReleaseUrl);

        var bad = UpdateChecker.ParseLatestRelease("{not json", cur);
        Assert.False(bad.Succeeded);
    }
}
