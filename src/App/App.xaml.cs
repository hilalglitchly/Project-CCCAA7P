using System.Windows;
using ClevoCore.Models;
using ClevoCore.Windows;
using Microsoft.Win32;
using ProjectCCCAA7P.Tray;
using ProjectCCCAA7P.Views;

namespace ProjectCCCAA7P;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\ProjectCCCAA7P_SingleInstance";

    private Mutex? _instanceMutex;
    private TrayIconService? _tray;
    private PopupWindow? _popup;

    public AppConfig Config { get; private set; } = AppConfig.CreateDefault();
    public PowerManager PowerManager { get; } = new();
    public DisplayManager DisplayManager { get; } = new();
    public PowerProfileId ActiveProfile { get; private set; } = PowerProfileId.Quiet;
    public PowerSourceInfo LastPowerSource { get; private set; } = new(true, -1, false);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            Shutdown(0);
            return;
        }

        Config = AppConfig.Load();
        LastPowerSource = SafeGetPowerSource();
        ActiveProfile = Config.GetProfileForPowerSource(LastPowerSource.IsOnAc);

        _tray = new TrayIconService();
        _tray.TogglePopupRequested += TogglePopup;
        _tray.ProfileSelected += id => SelectProfile(id, rememberForCurrentPowerSource: true);
        _tray.ExitRequested += ShutdownApp;

        SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;

        // Apply the remembered profile for the current AC/DC power source on startup.
        SelectProfile(ActiveProfile, rememberForCurrentPowerSource: false);

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (!startMinimized)
        {
            GetOrCreatePopup().ShowNearTray();
        }
    }

    public void TogglePopup()
    {
        if (_popup is not null && _popup.IsVisible)
        {
            _popup.Hide();
            return;
        }

        if (_popup is not null && _popup.WasJustDeactivated)
        {
            return;
        }

        LastPowerSource = SafeGetPowerSource();
        GetOrCreatePopup().ShowNearTray();
    }

    private PopupWindow GetOrCreatePopup() => _popup ??= new PopupWindow(this);

    public void SelectProfile(PowerProfileId id, bool rememberForCurrentPowerSource)
    {
        LastPowerSource = SafeGetPowerSource();
        ActiveProfile = id;

        if (rememberForCurrentPowerSource)
        {
            Config.RememberProfileForPowerSource(LastPowerSource.IsOnAc, id);
            TrySaveConfig();
        }

        string status = ApplyCurrentProfileSettings();
        _popup?.RefreshView(status);
    }

    public void UpdateActiveProfileOverrides(Action<ProfileSettings> mutate)
    {
        ProfileSettings profile = Config.GetProfile(ActiveProfile);
        mutate(profile);
        profile.Normalize();
        TrySaveConfig();

        string status = ApplyCurrentProfileSettings();
        _popup?.RefreshView(status);
    }

    public void SetAutoSwitchAcDc(bool enabled)
    {
        Config.AutoSwitchAcDc = enabled;
        TrySaveConfig();
        _popup?.RefreshView(enabled ? "AC/DC auto-switch enabled." : "AC/DC auto-switch disabled.");
    }

    public void ShutdownApp() => Shutdown(0);

    private string ApplyCurrentProfileSettings()
    {
        ProfileSettings settings = Config.GetProfile(ActiveProfile);
        var parts = new List<string>(2);

        try
        {
            CpuPowerState cpu = PowerManager.ApplyProfile(settings, forceAc: LastPowerSource.IsOnAc);
            parts.Add($"CPU {(int)cpu.BoostMode}/{cpu.MinCpuPercent}-{cpu.MaxCpuPercent}%");
        }
        catch (Exception ex)
        {
            parts.Add($"Power err: {ex.Message}");
        }

        DisplayInfo display = DisplayManager.GetPrimaryDisplayInfo();
        int appliedHz = display.CurrentHz;
        try
        {
            int targetHz = DisplayManager.SelectBestSupportedRate(settings.RefreshRateHz, display.SupportedRates);
            DisplaySwitchResult res = DisplayManager.SetRefreshRate(targetHz);
            appliedHz = res.AppliedHz > 0 ? res.AppliedHz : display.CurrentHz;
            parts.Add(res.Status switch
            {
                DisplaySwitchStatus.Switched => $"{appliedHz}Hz",
                DisplaySwitchStatus.AlreadyActive => $"{appliedHz}Hz",
                DisplaySwitchStatus.UnsupportedRate => $"Hz {settings.RefreshRateHz} unsupported",
                _ => $"Display err ({res.NativeCode})",
            });
        }
        catch (Exception ex)
        {
            parts.Add($"Display err: {ex.Message}");
        }

        _tray?.UpdateState(ActiveProfile, LastPowerSource.IsOnAc, appliedHz);
        return $"{AppConfig.GetDisplayName(ActiveProfile)} applied ({string.Join(" • ", parts)})";
    }

    private void OnSystemPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.StatusChange) return;

        Dispatcher.BeginInvoke(() =>
        {
            bool previousAc = LastPowerSource.IsOnAc;
            LastPowerSource = SafeGetPowerSource();

            if (LastPowerSource.IsOnAc != previousAc && Config.AutoSwitchAcDc)
            {
                PowerProfileId target = Config.GetProfileForPowerSource(LastPowerSource.IsOnAc);
                SelectProfile(target, rememberForCurrentPowerSource: false);
            }
            else if (_popup?.IsVisible == true)
            {
                _popup.RefreshView();
            }
        });
    }

    private PowerSourceInfo SafeGetPowerSource()
    {
        try
        {
            return PowerManager.GetPowerSource();
        }
        catch
        {
            return LastPowerSource;
        }
    }

    private void TrySaveConfig()
    {
        try
        {
            Config.Save();
        }
        catch
        {
            // Keep UI responsive even if %APPDATA% is temporarily unavailable.
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged;
        _tray?.Dispose();
        _popup?.Close();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
