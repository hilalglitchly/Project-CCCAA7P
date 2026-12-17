using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using ClevoCore.Dchu;
using ClevoCore.Models;
using ClevoCore.Safety;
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
    private GlobalHotkeyService? _hotkey;
    private PopupWindow? _popup;
    private OsdWindow? _osd;
    private DispatcherTimer? _telemetryTimer;

    public AppConfig Config { get; private set; } = AppConfig.CreateDefault();
    public PowerManager PowerManager { get; } = new();
    public DisplayManager DisplayManager { get; } = new();
    public GpuTelemetry GpuTelemetry { get; } = new();
    public IDchuBackend? DchuBackend { get; private set; }
    public string? DchuInitError { get; private set; }

    public PowerProfileId ActiveProfile { get; private set; } = PowerProfileId.Quiet;
    public FanMode ActiveFanMode { get; private set; } = FanMode.Auto;
    public bool IsThermalOverrideActive { get; private set; }
    public PowerSourceInfo LastPowerSource { get; private set; } = new(true, -1, false);
    public EcTelemetry? LastTelemetry { get; private set; }
    public GpuPowerState LastGpuPowerState { get; private set; } = GpuPowerState.Unknown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            Shutdown(0);
            return;
        }

        // Non-negotiable crash/exit/shutdown fan auto-revert hooks.
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        SystemEvents.SessionEnding += OnSessionEnding;
        SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;

        Config = AppConfig.Load();
        LastPowerSource = SafeGetPowerSource();
        ActiveProfile = Config.GetProfileForPowerSource(LastPowerSource.IsOnAc);

        DchuBackend = InsydeDchuBackend.TryLoad(out string? dchuErr);
        DchuInitError = dchuErr;

        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _telemetryTimer.Tick += (_, _) => PollTelemetryAndGuard();

        _tray = new TrayIconService();
        _tray.TogglePopupRequested += TogglePopup;
        _tray.ProfileSelected += id => SelectProfile(id, rememberForCurrentPowerSource: true, showOsd: Config.ShowOsd);
        _tray.ExitRequested += ShutdownApp;

        _hotkey = new GlobalHotkeyService();
        _hotkey.HotkeyPressed += OnCycleProfileHotkey;
        _hotkey.SetEnabled(Config.EnableGlobalHotkey);

        // Apply remembered profile for current AC/DC state; keep fan safe in Auto on startup unless user saved Custom/Max.
        SelectProfile(ActiveProfile, rememberForCurrentPowerSource: false);
        if (DchuBackend is { IsAvailable: true } && Config.FanMode != FanMode.Auto)
        {
            SetFanMode(Config.FanMode, saveConfig: false);
        }

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (!startMinimized)
        {
            ShowPopup();
        }
        else
        {
            UpdatePollingTimerState();
            TrimWorkingSet();
        }
    }

    public void TogglePopup()
    {
        if (_popup is not null && _popup.IsVisible)
        {
            _popup.Hide();
            UpdatePollingTimerState();
            return;
        }

        if (_popup is not null && _popup.WasJustDeactivated)
        {
            return;
        }

        ShowPopup();
    }

    private void ShowPopup()
    {
        LastPowerSource = SafeGetPowerSource();
        PollTelemetryAndGuard(refreshUi: false);
        GetOrCreatePopup().ShowNearTray();
        UpdatePollingTimerState();
    }

    public void OnPopupHidden()
    {
        UpdatePollingTimerState();
        TrimWorkingSet();
    }

    private PopupWindow GetOrCreatePopup() => _popup ??= new PopupWindow(this);

    public void SelectProfile(PowerProfileId id, bool rememberForCurrentPowerSource, bool showOsd = false)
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

        if (showOsd && Config.ShowOsd)
        {
            ProfileSettings s = Config.GetProfile(id);
            string detail = $"{AppConfig.GetBoostDisplayName(s.BoostMode)} • {s.RefreshRateHz}Hz";
            (_osd ??= new OsdWindow()).ShowProfile(id, detail);
        }
    }

    public void SetHotkeyAndOsd(bool enabled)
    {
        Config.EnableGlobalHotkey = enabled;
        Config.ShowOsd = enabled;
        TrySaveConfig();

        bool ok = _hotkey?.SetEnabled(enabled) ?? true;
        string msg = enabled
            ? (ok ? "Global hotkey Ctrl+Alt+P & OSD enabled." : "Ctrl+Alt+P is already used by another app.")
            : "Global hotkey & OSD disabled.";
        _popup?.RefreshView(msg);
    }

    public void SetAutoStart(bool enabled)
    {
        var (ok, message) = StartupManager.SetAutoStart(enabled, Environment.ProcessPath, highestPrivileges: true);
        _popup?.RefreshView(ok ? message : $"Auto-start: {message}");
    }

    private void OnCycleProfileHotkey()
    {
        PowerProfileId next = AppConfig.GetNextProfile(ActiveProfile);
        SelectProfile(next, rememberForCurrentPowerSource: true, showOsd: true);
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

    public void SetFanMode(FanMode mode, bool saveConfig = true)
    {
        if (DchuBackend is null || !DchuBackend.IsAvailable)
        {
            _popup?.RefreshView("EC unavailable: cannot change fan mode.");
            return;
        }

        try
        {
            IsThermalOverrideActive = false;
            if (mode == FanMode.Custom)
            {
                FanCurvePoint[] cpu = FanSafetyGuard.SanitizeCurve(Config.CustomCpuCurve);
                FanCurvePoint[] gpu = FanSafetyGuard.SanitizeCurve(Config.CustomGpuCurve);
                Config.CustomCpuCurve = cpu;
                Config.CustomGpuCurve = gpu;
                DchuBackend.SetCustomFanCurves(cpu, gpu);
            }
            else
            {
                DchuBackend.SetFanMode(mode);
            }

            ActiveFanMode = mode;
            if (saveConfig)
            {
                Config.FanMode = mode;
                TrySaveConfig();
            }

            UpdatePollingTimerState();
            _popup?.RefreshView($"Fan mode set to {mode}.");
        }
        catch (Exception ex)
        {
            _popup?.RefreshView($"Fan error: {ex.Message}");
        }
    }

    public void ApplyCustomFanCurves(FanCurvePoint[] cpu, FanCurvePoint[] gpu)
    {
        Config.CustomCpuCurve = FanSafetyGuard.SanitizeCurve(cpu);
        Config.CustomGpuCurve = FanSafetyGuard.SanitizeCurve(gpu);
        TrySaveConfig();
        SetFanMode(FanMode.Custom, saveConfig: true);
    }

    public void SetFlexiCharger(FlexiChargerMode mode)
    {
        if (DchuBackend is null || !DchuBackend.IsAvailable) return;
        try
        {
            DchuBackend.SetFlexiCharger(mode);
            string label = mode == FlexiChargerMode.Recommended80 ? "Recommended (70-80%)" : "Maximum (100%)";
            _popup?.RefreshView($"Battery limit: {label}.");
        }
        catch (Exception ex)
        {
            _popup?.RefreshView($"FlexiCharger error: {ex.Message}");
        }
    }

    public void SetKeyboardBacklight(bool enabled, int level, byte r, byte g, byte b)
    {
        if (DchuBackend is null || !DchuBackend.IsAvailable) return;
        try
        {
            DchuBackend.SetKeyboardBacklight(enabled, level, r, g, b);
            _popup?.RefreshView(enabled ? $"Keyboard backlight: Lv {level}." : "Keyboard backlight: Off.");
        }
        catch (Exception ex)
        {
            _popup?.RefreshView($"Backlight error: {ex.Message}");
        }
    }

    public void ShutdownApp() => Shutdown(0);

    private string ApplyCurrentProfileSettings()
    {
        ProfileSettings settings = Config.GetProfile(ActiveProfile);
        var parts = new List<string>(3);

        if (DchuBackend is { IsAvailable: true })
        {
            try
            {
                DchuBackend.SetPowerMode(ActiveProfile);
                // EC power mode switch resets firmware fan policy to Auto unless we re-apply Max/Custom.
                if (ActiveFanMode == FanMode.Max)
                {
                    DchuBackend.SetFanMode(FanMode.Max);
                }
                else if (ActiveFanMode == FanMode.Custom && !IsThermalOverrideActive)
                {
                    DchuBackend.SetCustomFanCurves(
                        FanSafetyGuard.SanitizeCurve(Config.CustomCpuCurve),
                        FanSafetyGuard.SanitizeCurve(Config.CustomGpuCurve));
                }
                parts.Add("EC");
            }
            catch (Exception ex)
            {
                parts.Add($"EC err: {ex.Message}");
            }
        }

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
            parts.Add(res.Status is DisplaySwitchStatus.Switched or DisplaySwitchStatus.AlreadyActive
                ? $"{appliedHz}Hz"
                : $"Hz {settings.RefreshRateHz} skipped");
        }
        catch (Exception ex)
        {
            parts.Add($"Display err: {ex.Message}");
        }

        _tray?.UpdateState(ActiveProfile, LastPowerSource.IsOnAc, appliedHz);
        return $"{AppConfig.GetDisplayName(ActiveProfile)} ({string.Join(" • ", parts)})";
    }

    private void UpdatePollingTimerState()
    {
        if (_telemetryTimer is null) return;

        // Lazy polling rule: poll ONLY while popup is visible or Custom fan thermal watchdog is active.
        bool shouldPoll = DchuBackend is { IsAvailable: true }
            && (_popup?.IsVisible == true || ActiveFanMode == FanMode.Custom);

        if (shouldPoll && !_telemetryTimer.IsEnabled)
        {
            _telemetryTimer.Start();
        }
        else if (!shouldPoll && _telemetryTimer.IsEnabled)
        {
            _telemetryTimer.Stop();
        }
    }

    private void PollTelemetryAndGuard(bool refreshUi = true)
    {
        if (DchuBackend is null || !DchuBackend.IsAvailable) return;

        try
        {
            // Check dGPU D-state via cfgmgr32.dll first (never calls NVAPI, never wakes RTX 3050).
            LastGpuPowerState = GpuTelemetry.GetDiscreteGpuPowerState();
            EcTelemetry ec = DchuBackend.ReadTelemetry();
            LastTelemetry = ec;

            int effectiveGpuTemp = GpuTelemetry.GetSafeGpuTempC(ec, LastGpuPowerState) ?? 0;

            if (ActiveFanMode == FanMode.Custom)
            {
                bool shouldOverride = FanSafetyGuard.ShouldForceThermalOverride(
                    ec.CpuTempC,
                    effectiveGpuTemp,
                    IsThermalOverrideActive);

                if (shouldOverride && !IsThermalOverrideActive)
                {
                    IsThermalOverrideActive = true;
                    DchuBackend.SetFanMode(FanMode.Max);
                }
                else if (!shouldOverride && IsThermalOverrideActive)
                {
                    IsThermalOverrideActive = false;
                    DchuBackend.SetCustomFanCurves(
                        FanSafetyGuard.SanitizeCurve(Config.CustomCpuCurve),
                        FanSafetyGuard.SanitizeCurve(Config.CustomGpuCurve));
                }
            }

            if (refreshUi && _popup?.IsVisible == true)
            {
                LastPowerSource = SafeGetPowerSource();
                _popup.RefreshTelemetryOnly();
            }
        }
        catch
        {
            // Avoid crashing the UI loop on transient EC read hiccups.
        }
    }

    private void OnSystemPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            // Non-negotiable fail-safe: always revert EC fan control to Auto before suspend.
            FanSafetyGuard.TryRevertToAuto(DchuBackend);
            ActiveFanMode = FanMode.Auto;
            IsThermalOverrideActive = false;
            return;
        }

        if (e.Mode == PowerModes.Resume)
        {
            Dispatcher.BeginInvoke(() =>
            {
                LastPowerSource = SafeGetPowerSource();
                PowerProfileId target = Config.AutoSwitchAcDc
                    ? Config.GetProfileForPowerSource(LastPowerSource.IsOnAc)
                    : ActiveProfile;
                SelectProfile(target, rememberForCurrentPowerSource: false);
            });
            return;
        }

        if (e.Mode != PowerModes.StatusChange) return;

        Dispatcher.BeginInvoke(() =>
        {
            bool previousAc = LastPowerSource.IsOnAc;
            LastPowerSource = SafeGetPowerSource();

            if (LastPowerSource.IsOnAc != previousAc && Config.AutoSwitchAcDc)
            {
                PowerProfileId target = Config.GetProfileForPowerSource(LastPowerSource.IsOnAc);
                SelectProfile(target, rememberForCurrentPowerSource: false, showOsd: Config.ShowOsd);
            }
            else if (_popup?.IsVisible == true)
            {
                _popup.RefreshView();
            }
        });
    }

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e) =>
        FanSafetyGuard.TryRevertToAuto(DchuBackend);

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e) =>
        FanSafetyGuard.TryRevertToAuto(DchuBackend);

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e) =>
        FanSafetyGuard.TryRevertToAuto(DchuBackend);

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
            // Keep UI responsive if %APPDATA% is temporarily unavailable.
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _telemetryTimer?.Stop();
        SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged;
        SystemEvents.SessionEnding -= OnSessionEnding;
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        DispatcherUnhandledException -= OnDispatcherUnhandledException;

        // Non-negotiable fail-safe: always restore EC fan mode to Auto before releasing DCHU backend.
        FanSafetyGuard.TryRevertToAuto(DchuBackend);
        DchuBackend?.Dispose();

        _hotkey?.Dispose();
        _tray?.Dispose();
        _osd?.Close();
        _popup?.Close();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    private static void TrimWorkingSet()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
            EmptyWorkingSet(Process.GetCurrentProcess().Handle);
        }
        catch
        {
            // Best-effort idle memory trim only.
        }
    }

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(nint hProcess);
}
