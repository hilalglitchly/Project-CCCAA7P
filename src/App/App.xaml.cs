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
using Color = System.Windows.Media.Color;

namespace ProjectCCCAA7P;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\ProjectCCCAA7P_SingleInstance";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _quitEvent;
    private RegisteredWaitHandle? _quitWaitHandle;
    private TrayIconService? _tray;
    private GlobalHotkeyService? _hotkey;
    private AcpiEventListener? _acpiEvents;
    private KeyboardLightingEngine? _kbLighting;
    private PopupWindow? _popup;
    private OsdWindow? _osd;
    private DispatcherTimer? _telemetryTimer;
    private int _lastKbNonZeroLevel = 2;
    private bool _kbEnabled;
    private byte _kbBaseR = 127;
    private byte _kbBaseG;
    private byte _kbBaseB = 200;

    public AppConfig Config { get; private set; } = AppConfig.CreateDefault();
    public PowerManager PowerManager { get; } = new();
    public DisplayManager DisplayManager { get; } = new();
    public GpuTelemetry GpuTelemetry { get; } = new();
    public SystemTelemetry SystemTelemetry { get; } = new();
    public PreferenceManager PreferenceManager { get; } = new();
    public IDchuBackend? DchuBackend { get; private set; }
    public string? DchuInitError { get; private set; }

    public PowerProfileId ActiveProfile { get; private set; } = PowerProfileId.Quiet;
    public FanMode ActiveFanMode { get; private set; } = FanMode.Auto;
    public int ActiveFanOffsetPercent { get; private set; }
    public int LastRefreshRateHz { get; private set; } = 144;
    public bool IsThermalOverrideActive { get; private set; }
    public PowerSourceInfo LastPowerSource { get; private set; } = new(true, -1, false);
    public EcTelemetry? LastTelemetry { get; private set; }
    public GpuPowerState LastGpuPowerState { get; private set; } = GpuPowerState.Unknown;
    public int LastCpuUsagePercent { get; private set; } = -1;
    public BatteryTelemetry? LastBatteryTelemetry { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(a => a.Equals("--quit", StringComparison.OrdinalIgnoreCase)))
        {
            StartupManager.TrySignalQuit();
            Shutdown(0);
            return;
        }

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            if (!startMinimized)
            {
                System.Windows.MessageBox.Show(
                    "Another instance of Project CCCAA7P is already running in the system tray.\n\nRight-click its tray icon and select Quit before starting a different build.",
                    "Project CCCAA7P",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            Shutdown(0);
            return;
        }

        // Zero-polling named event so install.ps1 or `--quit` triggers full OnExit fan/WinKey fail-safes.
        _quitEvent = new EventWaitHandle(initialState: false, EventResetMode.ManualReset, StartupManager.QuitEventName);
        _quitWaitHandle = ThreadPool.RegisterWaitForSingleObject(
            _quitEvent,
            static (state, _) =>
            {
                if (state is App app)
                {
                    app.Dispatcher.BeginInvoke(app.ShutdownApp);
                }
            },
            this,
            Timeout.Infinite,
            executeOnlyOnce: true);

        // Non-negotiable crash/exit/shutdown fan auto-revert hooks.
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        SystemEvents.SessionEnding += OnSessionEnding;
        SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        Config = AppConfig.Load();
        LastPowerSource = SafeGetPowerSource();
        ActiveProfile = Config.GetProfileForPowerSource(LastPowerSource.IsOnAc);

        DchuBackend = InsydeDchuBackend.TryLoad(out string? dchuErr);
        DchuInitError = dchuErr;

        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _telemetryTimer.Tick += (_, _) => PollTelemetryAndGuard();

        _tray = new TrayIconService();
        _tray.SetFanMenuEnabled(DchuBackend is { IsAvailable: true });
        _tray.TogglePopupRequested += TogglePopup;
        _tray.ProfileSelected += id => SelectProfile(id, rememberForCurrentPowerSource: true, showOsd: Config.ShowOsd);
        _tray.FanModeSelected += mode =>
        {
            SetFanMode(mode, saveConfig: true);
            Color dot = mode switch
            {
                FanMode.Max => Color.FromRgb(255, 92, 92),
                FanMode.Custom => Color.FromRgb(61, 214, 140),
                _ => Color.FromRgb(76, 154, 255),
            };
            ShowStatusOsd($"Fan {mode}", "Tray menu", dot);
        };
        _tray.ExitRequested += ShutdownApp;

        _hotkey = new GlobalHotkeyService();
        _hotkey.HotkeyPressed += OnCycleProfileHotkey;
        _hotkey.Configure(Config.EnableGlobalHotkey, Config.HotkeyModifiers, Config.HotkeyVirtualKey);

        SelectProfile(ActiveProfile, rememberForCurrentPowerSource: false);
        if (DchuBackend is { IsAvailable: true })
        {
            // Required after cold boot without FnKey.exe so Clevo EC emits ACPI Fn notify events.
            try
            {
                DchuBackend.EnableHotkeyEvents();
            }
            catch
            {
                // Keep startup resilient if GetAP fails on another chassis.
            }

            if (Config.FanMode != FanMode.Auto)
            {
                SetFanMode(Config.FanMode, saveConfig: false);
            }
            if (Config.FanOffsetPercent > 0)
            {
                SetFanOffsetPercent(Config.FanOffsetPercent, saveConfig: false);
            }
            try
            {
                KeyboardBacklightState kb = DchuBackend.ReadKeyboardBacklight();
                _kbEnabled = kb.Enabled;
                if (kb.BrightnessLevel > 0)
                {
                    _lastKbNonZeroLevel = Math.Clamp(kb.BrightnessLevel, 1, 4);
                }
                if (kb.R != 0 || kb.G != 0 || kb.B != 0)
                {
                    _kbBaseR = kb.R;
                    _kbBaseG = kb.G;
                    _kbBaseB = kb.B;
                }
            }
            catch
            {
                // Ignore transient EC readback hiccup at startup.
            }

            _kbLighting = new KeyboardLightingEngine(DchuBackend);
            SyncKeyboardLightingEngine();
        }

        _acpiEvents = AcpiEventListener.TryStart();
        if (_acpiEvents is not null)
        {
            _acpiEvents.EventReceived += OnAcpiEventReceived;
        }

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
            OnPopupHidden();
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

    public void SetShowOsd(bool enabled)
    {
        Config.ShowOsd = enabled;
        TrySaveConfig();
        _popup?.RefreshView(enabled ? "Profile OSD enabled." : "Profile OSD disabled.");
    }

    public void PauseGlobalHotkey(bool paused)
    {
        if (paused)
        {
            _hotkey?.Configure(false, Config.HotkeyModifiers, Config.HotkeyVirtualKey);
        }
        else
        {
            _hotkey?.Configure(Config.EnableGlobalHotkey, Config.HotkeyModifiers, Config.HotkeyVirtualKey);
        }
    }

    public bool SetHotkeyConfig(bool enabled, uint modifiers, uint virtualKey)
    {
        if (enabled && !AppConfig.IsValidHotkey(modifiers, virtualKey))
        {
            _popup?.RefreshView("Invalid shortcut: require Ctrl/Alt/Shift + A-Z, 0-9, or F1-F12.");
            return false;
        }

        Config.EnableGlobalHotkey = enabled;
        Config.HotkeyModifiers = modifiers;
        Config.HotkeyVirtualKey = virtualKey;
        TrySaveConfig();

        bool ok = _hotkey?.Configure(enabled, modifiers, virtualKey) ?? true;
        string combo = AppConfig.FormatHotkey(modifiers, virtualKey);
        string msg = enabled
            ? (ok ? $"Hotkey active: {combo}" : $"{combo} is already registered by another app.")
            : "Global hotkey disabled.";
        _popup?.RefreshView(msg);
        return ok;
    }

    public void SetAutoStart(bool enabled)
    {
        var (ok, message) = StartupManager.SetAutoStart(enabled, Environment.ProcessPath, highestPrivileges: true);
        _popup?.RefreshView(ok ? message : $"Auto-start: {message}");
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
            RefreshTrayState();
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

    public void SetFanOffsetPercent(int offsetPercent, bool saveConfig = true)
    {
        if (DchuBackend is null || !DchuBackend.IsAvailable)
        {
            _popup?.RefreshView("EC unavailable: cannot change fan offset.");
            return;
        }

        int clamped = Math.Clamp(offsetPercent, 0, 100);
        try
        {
            DchuBackend.SetFanOffsetPercent(clamped);
            ActiveFanOffsetPercent = clamped;
            if (saveConfig)
            {
                Config.FanOffsetPercent = clamped;
                TrySaveConfig();
            }
            RefreshTrayState();
            _popup?.RefreshView(clamped > 0 ? $"Fan increment set to +{clamped}%." : "Fan increment reset to 0%.");
        }
        catch (Exception ex)
        {
            _popup?.RefreshView($"Fan offset error: {ex.Message}");
        }
    }

    public void SetKeyboardBootEnabled(bool enabled)
    {
        if (DchuBackend is null || !DchuBackend.IsAvailable) return;
        try
        {
            Config.KeyboardBootEnabled = enabled;
            TrySaveConfig();
            DchuBackend.SetKeyboardBootEnabled(enabled);
            _popup?.RefreshView(enabled ? "KB backlight on boot: Enabled." : "KB backlight on boot: Disabled.");
        }
        catch (Exception ex)
        {
            _popup?.RefreshView($"KB boot error: {ex.Message}");
        }
    }

    public void ToggleWinKeyLock()
    {
        if (!PreferenceManager.IsWinKeyLockSupported)
        {
            _popup?.RefreshView("Win Key Lock unavailable (HKKbdFltr driver missing).");
            return;
        }

        bool ok = PreferenceManager.ToggleWinKeyLock();
        string msg = ok
            ? (PreferenceManager.IsWinKeyLocked ? "Win Key locked (HKKbdFltr)." : "Win Key unlocked.")
            : "Failed to toggle Win Key Lock.";
        _popup?.RefreshView(msg);
    }

    public void ToggleTouchpad()
    {
        bool sent = PreferenceManager.ToggleTouchpad();
        if (!sent)
        {
            _popup?.RefreshView("Failed to send Touchpad toggle shortcut.");
            return;
        }

        // Windows updates Precision Touchpad status asynchronously (~50-150 ms after Ctrl+Win+F24).
        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(180);
            var (_, enabled) = PreferenceManager.ReadTouchpadState();
            _popup?.RefreshView(enabled ? "Touchpad enabled." : "Touchpad disabled.");
        });
    }

    public void ToggleCamera()
    {
        if (DchuBackend is { IsAvailable: true })
        {
            try
            {
                bool currentlyOn = DchuBackend.ReadCameraHardwarePower()
                    ?? PreferenceManager.ReadCameraState().HardwarePresent;
                bool nextOn = !currentlyOn;
                DchuBackend.SetCameraHardwarePower(nextOn);
                _popup?.RefreshView(nextOn ? "Camera powering on..." : "Camera powered off.");

                // USB webcam PnP connect/disconnect settles in ~500-700 ms.
                _ = Dispatcher.InvokeAsync(async () =>
                {
                    await Task.Delay(700);
                    CameraState cam = PreferenceManager.ReadCameraState();
                    string msg = nextOn
                        ? (cam.PrivacyAllowed ? "Camera enabled." : "Camera on (Windows privacy blocked).")
                        : "Camera disabled.";
                    _popup?.RefreshView(msg);
                });
                return;
            }
            catch (Exception ex)
            {
                _popup?.RefreshView($"Camera error: {ex.Message}");
                return;
            }
        }

        var (changed, state) = PreferenceManager.ToggleCameraPrivacy();
        if (!state.HardwarePresent)
        {
            _popup?.RefreshView("Hardware camera off — press Fn+F10.");
            ShowStatusOsd("Camera Off (HW)", "Press Fn+F10 to power on", Color.FromRgb(138, 148, 166));
            return;
        }

        string fallbackMsg = changed
            ? (state.PrivacyAllowed ? "Camera access allowed." : "Camera access blocked (privacy).")
            : "Failed to toggle camera privacy.";
        _popup?.RefreshView(fallbackMsg);
    }

    public void ToggleKeyboardLock(string lockName)
    {
        switch (lockName)
        {
            case "Caps": PreferenceManager.ToggleCapsLock(); break;
            case "Num": PreferenceManager.ToggleNumLock(); break;
            case "Scr": PreferenceManager.ToggleScrollLock(); break;
        }
        _popup?.RefreshTelemetryOnly();
    }

    public void SetFlexiCharger(FlexiChargerMode mode, int? customStart = null, int? customStop = null)
    {
        if (DchuBackend is null || !DchuBackend.IsAvailable) return;
        try
        {
            if (customStart.HasValue && customStop.HasValue)
            {
                var (start, stop) = DeviceCommandMap.NormalizeFlexiThresholds(customStart.Value, customStop.Value);
                Config.FlexiCustomStartPercent = start;
                Config.FlexiCustomStopPercent = stop;
                TrySaveConfig();
            }

            DchuBackend.SetFlexiCharger(mode, Config.FlexiCustomStartPercent, Config.FlexiCustomStopPercent);
            string label = mode switch
            {
                FlexiChargerMode.Maximum100 => "Maximum (100%)",
                FlexiChargerMode.Custom => $"Custom ({Config.FlexiCustomStartPercent}-{Config.FlexiCustomStopPercent}%)",
                _ => "Recommended (70-80%)",
            };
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
            _kbEnabled = enabled;
            if (enabled && level > 0)
            {
                _lastKbNonZeroLevel = Math.Clamp(level, 1, 4);
            }
            _kbBaseR = r;
            _kbBaseG = g;
            _kbBaseB = b;

            DchuBackend.SetKeyboardBacklight(enabled, level, r, g, b);
            _kbLighting?.SetBaseColor(r, g, b, enabled);
            _popup?.RefreshView(enabled ? $"KB Backlight: Lv {level} (#{r:X2}{g:X2}{b:X2})." : "KB Backlight: Off.");
        }
        catch (Exception ex)
        {
            _popup?.RefreshView($"Backlight error: {ex.Message}");
        }
    }

    public void PreviewKeyboardColorLive(byte r, byte g, byte b)
    {
        if (DchuBackend is not { IsAvailable: true }) return;
        try
        {
            _kbBaseR = r;
            _kbBaseG = g;
            _kbBaseB = b;
            if (_kbEnabled && Config.KeyboardMode == KeyboardLightingMode.Static)
            {
                DchuBackend.SetKeyboardColorLive(r, g, b);
            }
            else if (_kbEnabled)
            {
                _kbLighting?.SetBaseColor(r, g, b, backlightEnabled: true);
            }
        }
        catch
        {
            // Ignore transient live-preview EC hiccups while dragging.
        }
    }

    public void SaveCustomKeyboardColor(byte r, byte g, byte b)
    {
        string hex = AppConfig.FormatHexColor(r, g, b);
        Config.CustomKeyboardColors = AppConfig.SaveCustomColor(Config.CustomKeyboardColors, hex, maxSlots: 6);
        TrySaveConfig();
        _popup?.RefreshView($"Saved {hex} to My Colors.");
    }

    public void SetKeyboardLightingMode(KeyboardLightingMode mode, bool showOsd = false)
    {
        Config.KeyboardMode = mode;
        TrySaveConfig();

        if (DchuBackend is { IsAvailable: true })
        {
            try
            {
                if (!_kbEnabled)
                {
                    int lvl = Math.Clamp(_lastKbNonZeroLevel, 1, 4);
                    _kbEnabled = true;
                    DchuBackend.SetKeyboardBacklight(true, lvl, _kbBaseR, _kbBaseG, _kbBaseB);
                }
                else if (mode == KeyboardLightingMode.Static)
                {
                    DchuBackend.SetKeyboardColorLive(_kbBaseR, _kbBaseG, _kbBaseB);
                }
            }
            catch
            {
                // Ignore transient EC write error; engine will still stay consistent.
            }
        }

        SyncKeyboardLightingEngine();
        string detail = FormatKeyboardModeDetail(mode);
        _popup?.RefreshView($"KB Mode: {detail}.");

        if (showOsd)
        {
            Color dot = mode switch
            {
                KeyboardLightingMode.Rainbow => Color.FromRgb(245, 166, 35),
                KeyboardLightingMode.Ambient => Color.FromRgb(61, 214, 140),
                _ => Color.FromRgb(_kbBaseR, _kbBaseG, _kbBaseB),
            };
            ShowStatusOsd($"KB {mode}", detail, dot);
        }
    }

    public void SetKeyboardEffectSpeed(KeyboardEffectSpeed speed)
    {
        Config.KeyboardSpeed = speed;
        TrySaveConfig();
        SyncKeyboardLightingEngine();
        _popup?.RefreshView($"KB effect speed: {speed}.");
    }

    public void SetPauseRgbOnBattery(bool pauseOnBattery)
    {
        Config.PauseRgbOnBattery = pauseOnBattery;
        TrySaveConfig();
        SyncKeyboardLightingEngine();
        _popup?.RefreshView(pauseOnBattery ? "RGB effects pause on battery." : "RGB effects active on battery.");
    }

    private void SyncKeyboardLightingEngine() =>
        _kbLighting?.Configure(
            Config.KeyboardMode,
            Config.KeyboardSpeed,
            Config.PauseRgbOnBattery,
            LastPowerSource.IsOnAc,
            _kbEnabled,
            _kbBaseR,
            _kbBaseG,
            _kbBaseB);

    private string FormatKeyboardModeDetail(KeyboardLightingMode mode) => mode switch
    {
        KeyboardLightingMode.Static => $"Static #{_kbBaseR:X2}{_kbBaseG:X2}{_kbBaseB:X2}",
        KeyboardLightingMode.Breathe => $"Breathe • {Config.KeyboardSpeed}",
        KeyboardLightingMode.Rainbow => $"Rainbow • {Config.KeyboardSpeed}",
        KeyboardLightingMode.Ambient => Config.PauseRgbOnBattery && !LastPowerSource.IsOnAc
            ? "Ambient (paused on battery)"
            : "Ambient • Screen Sync",
        _ => mode.ToString(),
    };

    public void SetKeyboardSleepTimer(int timeoutSeconds)
    {
        if (DchuBackend is null || !DchuBackend.IsAvailable) return;
        try
        {
            Config.KeyboardSleepSeconds = timeoutSeconds <= 0 ? 0 : Math.Clamp(timeoutSeconds, 5, 3600);
            TrySaveConfig();
            DchuBackend.SetKeyboardSleepTimer(Config.KeyboardSleepSeconds);
            string label = Config.KeyboardSleepSeconds <= 0 ? "Never" : $"{Config.KeyboardSleepSeconds}s";
            _popup?.RefreshView($"KB sleep timer: {label}.");
        }
        catch (Exception ex)
        {
            _popup?.RefreshView($"KB timer error: {ex.Message}");
        }
    }

    public void ShutdownApp() => Shutdown(0);

    private void OnCycleProfileHotkey()
    {
        PowerProfileId next = AppConfig.GetNextProfile(ActiveProfile);
        SelectProfile(next, rememberForCurrentPowerSource: true, showOsd: true);
    }

    private void OnAcpiEventReceived(uint notifyCode)
    {
        Dispatcher.BeginInvoke(() => HandleEcHotkey(notifyCode));
    }

    private void HandleEcHotkey(uint notifyCode)
    {
        DeviceCommandMap map = DchuBackend?.CommandMap ?? DeviceCommandMap.AspireA715_59G;
        EcHotkeyEvent action = map.DecodeHotkeyEvent(notifyCode);

        switch (action)
        {
            case EcHotkeyEvent.OpenControlCenter:
                TogglePopup();
                return;

            case EcHotkeyEvent.KbBacklightToggle:
            case EcHotkeyEvent.KbBacklightDim:
            case EcHotkeyEvent.KbBacklightBrighten:
            case EcHotkeyEvent.KbBacklightCycleColor:
                HandleKeyboardBacklightHotkey(action);
                return;

            case EcHotkeyEvent.FanMaxToggled:
                if (DchuBackend is { IsAvailable: true })
                {
                    try
                    {
                        bool isMax = DchuBackend.ReadEcThermalFlag() == map.EcFlagMaxFan;
                        ActiveFanMode = isMax ? FanMode.Max : FanMode.Auto;
                        IsThermalOverrideActive = false;
                        UpdatePollingTimerState();
                        RefreshTrayState();
                        _popup?.RefreshView(isMax ? "Fan mode: Max (Fn+1)." : "Fan mode: Auto (Fn+1).");
                        ShowStatusOsd(
                            isMax ? "Fan Max" : "Fan Auto",
                            "Hardware Fn+1",
                            isMax ? Color.FromRgb(255, 92, 92) : Color.FromRgb(76, 154, 255));
                    }
                    catch
                    {
                        // Ignore transient EC read failure.
                    }
                }
                return;

            case EcHotkeyEvent.TouchpadOn:
            case EcHotkeyEvent.TouchpadOff:
                HandleTouchpadHotkey(desiredEnabled: action == EcHotkeyEvent.TouchpadOn);
                return;

            case EcHotkeyEvent.CameraOn:
            case EcHotkeyEvent.CameraOff:
                HandleCameraHotkey(desiredOn: action == EcHotkeyEvent.CameraOn);
                return;
        }
    }

    private void HandleTouchpadHotkey(bool desiredEnabled)
    {
        // Idempotent sync: only send Ctrl+Win+F24 if OS/firmware did not already match the EC state.
        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(80);
            var (_, enabled) = PreferenceManager.ReadTouchpadState();
            if (enabled != desiredEnabled)
            {
                PreferenceManager.ToggleTouchpad();
                await Task.Delay(150);
                (_, enabled) = PreferenceManager.ReadTouchpadState();
            }

            _popup?.RefreshTelemetryOnly();
            ShowStatusOsd(
                enabled ? "Touchpad On" : "Touchpad Off",
                "Hardware Fn+F1",
                enabled ? Color.FromRgb(61, 214, 140) : Color.FromRgb(138, 148, 166));
        });
    }

    private void HandleCameraHotkey(bool desiredOn)
    {
        if (DchuBackend is { IsAvailable: true })
        {
            try
            {
                DchuBackend.SetCameraHardwarePower(desiredOn);
            }
            catch
            {
                // Keep OSD and UI refresh resilient on transient EC failure.
            }
        }

        CameraState preState = PreferenceManager.ReadCameraState();
        string title = desiredOn
            ? (preState.PrivacyAllowed ? "Camera On" : "Camera On (Privacy Off)")
            : "Camera Off";
        Color dot = desiredOn
            ? (preState.PrivacyAllowed ? Color.FromRgb(61, 214, 140) : Color.FromRgb(245, 166, 35))
            : Color.FromRgb(138, 148, 166);
        ShowStatusOsd(title, "Hardware Fn+F10", dot);

        // Wait briefly for USB PnP connect/disconnect before refreshing the PREFERENCE tile.
        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(700);
            _popup?.RefreshTelemetryOnly();
        });
    }

    private void HandleKeyboardBacklightHotkey(EcHotkeyEvent action)
    {
        if (DchuBackend is not { IsAvailable: true }) return;
        try
        {
            if (action == EcHotkeyEvent.KbBacklightCycleColor)
            {
                // Fn + / cycles RGB lighting mode (Static -> Breathe -> Rainbow -> Ambient -> Static).
                KeyboardLightingMode nextMode = AppConfig.GetNextKeyboardMode(Config.KeyboardMode);
                SetKeyboardLightingMode(nextMode, showOsd: true);
                return;
            }

            KeyboardBacklightState cur = DchuBackend.ReadKeyboardBacklight();
            var (next, _) = DeviceCommandMap.StepKeyboardBacklight(cur, action, ref _lastKbNonZeroLevel);
            _kbEnabled = next.Enabled;
            _kbBaseR = next.R;
            _kbBaseG = next.G;
            _kbBaseB = next.B;

            DchuBackend.SetKeyboardBacklight(next.Enabled, next.BrightnessLevel, next.R, next.G, next.B);
            _kbLighting?.SetBaseColor(next.R, next.G, next.B, next.Enabled);

            string detail = next.Enabled ? $"Level {next.BrightnessLevel} / 4" : "Off";
            _popup?.RefreshView($"KB Backlight: {detail}.");

            Color dot = next.Enabled
                ? Color.FromRgb(next.R, next.G, next.B)
                : Color.FromRgb(138, 148, 166);
            ShowStatusOsd("KB Backlight", detail, dot);
        }
        catch
        {
            // Keep tray app resilient on transient EC hiccups.
        }
    }

    private void ShowStatusOsd(string title, string detail, Color accent)
    {
        if (!Config.ShowOsd) return;
        (_osd ??= new OsdWindow()).ShowMessage(title, detail, accent);
    }

    private string ApplyCurrentProfileSettings()
    {
        ProfileSettings settings = Config.GetProfile(ActiveProfile);
        var parts = new List<string>(3);

        if (DchuBackend is { IsAvailable: true })
        {
            try
            {
                DchuBackend.SetPowerMode(ActiveProfile);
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

        LastRefreshRateHz = appliedHz;
        RefreshTrayState();
        return $"{AppConfig.GetDisplayName(ActiveProfile)} ({string.Join(" • ", parts)})";
    }

    private void RefreshTrayState() =>
        _tray?.UpdateState(
            ActiveProfile,
            LastPowerSource.IsOnAc,
            LastRefreshRateHz,
            ActiveFanMode,
            ActiveFanOffsetPercent,
            LastTelemetry?.CpuTempC);

    private void UpdatePollingTimerState()
    {
        if (_telemetryTimer is null) return;

        // Lazy polling rule: poll ONLY while popup is visible or Custom fan thermal watchdog is active.
        bool shouldPoll = _popup?.IsVisible == true
            || (DchuBackend is { IsAvailable: true } && ActiveFanMode == FanMode.Custom);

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
        try
        {
            LastCpuUsagePercent = SystemTelemetry.ReadCpuUsagePercent();
            LastBatteryTelemetry = SystemTelemetry.ReadBatteryTelemetry();

            if (DchuBackend is { IsAvailable: true })
            {
                // Anti-wake: check dGPU D-state via cfgmgr32.dll without calling NVAPI.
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
            }

            if (refreshUi && _popup?.IsVisible == true)
            {
                LastPowerSource = SafeGetPowerSource();
                RefreshTrayState();
                _popup.RefreshTelemetryOnly();
            }
        }
        catch
        {
            // Keep UI loop resilient on transient EC/OS telemetry hiccups.
        }
    }

    private void OnSystemPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            _kbLighting?.SetSuspended(true);
            FanSafetyGuard.TryRevertToAuto(DchuBackend);
            ActiveFanMode = FanMode.Auto;
            ActiveFanOffsetPercent = 0;
            IsThermalOverrideActive = false;
            RefreshTrayState();
            return;
        }

        if (e.Mode == PowerModes.Resume)
        {
            try
            {
                DchuBackend?.EnableHotkeyEvents();
            }
            catch
            {
                // Best-effort EC hotkey notification re-enable after S3/Modern Standby resume.
            }
            _acpiEvents?.Rearm();
            _kbLighting?.SetSuspended(false);
            Dispatcher.BeginInvoke(() =>
            {
                LastPowerSource = SafeGetPowerSource();
                _kbLighting?.SetPowerState(LastPowerSource.IsOnAc);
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
            _kbLighting?.SetPowerState(LastPowerSource.IsOnAc);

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

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
        {
            _kbLighting?.SetSessionLocked(true);
        }
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            _kbLighting?.SetSessionLocked(false);
        }
    }

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        FanSafetyGuard.TryRevertToAuto(DchuBackend);
        PreferenceManager.SetWinKeyLock(false);
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        FanSafetyGuard.TryRevertToAuto(DchuBackend);
        PreferenceManager.SetWinKeyLock(false);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        FanSafetyGuard.TryRevertToAuto(DchuBackend);
        PreferenceManager.SetWinKeyLock(false);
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
            // Keep UI responsive if %APPDATA% is temporarily unavailable.
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _telemetryTimer?.Stop();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged;
        SystemEvents.SessionEnding -= OnSessionEnding;
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        DispatcherUnhandledException -= OnDispatcherUnhandledException;

        _kbLighting?.Dispose();
        FanSafetyGuard.TryRevertToAuto(DchuBackend);
        DchuBackend?.Dispose();
        PreferenceManager.Dispose();

        _acpiEvents?.Dispose();
        _hotkey?.Dispose();
        _tray?.Dispose();
        _osd?.Close();
        _popup?.Close();
        _quitWaitHandle?.Unregister(null);
        _quitEvent?.Dispose();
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
