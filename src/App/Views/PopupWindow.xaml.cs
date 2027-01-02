using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ClevoCore.Dchu;
using ClevoCore.Models;
using ClevoCore.Safety;
using ClevoCore.Windows;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace ProjectCCCAA7P.Views;

public partial class PopupWindow : Window
{
    private enum DrawerTab { None, Fans, Power, Keyboard, Settings }

    private static readonly Color DarkCpuAccent = Color.FromRgb(76, 154, 255);
    private static readonly Color DarkGpuAccent = Color.FromRgb(52, 211, 153);
    private static readonly Color LightCpuAccent = Color.FromRgb(37, 99, 235);
    private static readonly Color LightGpuAccent = Color.FromRgb(5, 150, 105);

    private static readonly Brush DarkTempNormalBrush = Freeze(new SolidColorBrush(Color.FromRgb(241, 245, 249)));
    private static readonly Brush LightTempNormalBrush = Freeze(new SolidColorBrush(Color.FromRgb(15, 23, 42)));
    private static readonly Brush DarkTempWarmBrush = Freeze(new SolidColorBrush(Color.FromRgb(245, 158, 11)));
    private static readonly Brush LightTempWarmBrush = Freeze(new SolidColorBrush(Color.FromRgb(217, 119, 6)));
    private static readonly Brush DarkTempHotBrush = Freeze(new SolidColorBrush(Color.FromRgb(248, 113, 113)));
    private static readonly Brush LightTempHotBrush = Freeze(new SolidColorBrush(Color.FromRgb(220, 38, 38)));
    private static readonly Brush DarkSleepBrush = Freeze(new SolidColorBrush(Color.FromRgb(125, 139, 159)));
    private static readonly Brush LightSleepBrush = Freeze(new SolidColorBrush(Color.FromRgb(100, 116, 139)));
    private static readonly Brush DarkEcOkBrush = Freeze(new SolidColorBrush(Color.FromRgb(52, 211, 153)));
    private static readonly Brush LightEcOkBrush = Freeze(new SolidColorBrush(Color.FromRgb(5, 150, 105)));
    private static readonly Brush DarkCpuBarBrush = Freeze(new SolidColorBrush(Color.FromRgb(76, 154, 255)));
    private static readonly Brush LightCpuBarBrush = Freeze(new SolidColorBrush(Color.FromRgb(37, 99, 235)));
    private static readonly CubicEase EaseOut = Freeze(new CubicEase { EasingMode = EasingMode.EaseOut });

    private bool IsDarkTheme => _app.EffectiveTheme != AppTheme.Light;
    private Color CpuAccentColor => IsDarkTheme ? DarkCpuAccent : LightCpuAccent;
    private Color GpuAccentColor => IsDarkTheme ? DarkGpuAccent : LightGpuAccent;
    private Brush TempNormalBrush => IsDarkTheme ? DarkTempNormalBrush : LightTempNormalBrush;
    private Brush TempWarmBrush => IsDarkTheme ? DarkTempWarmBrush : LightTempWarmBrush;
    private Brush TempHotBrush => IsDarkTheme ? DarkTempHotBrush : LightTempHotBrush;
    private Brush SleepBrush => IsDarkTheme ? DarkSleepBrush : LightSleepBrush;
    private Brush EcOkBrush => IsDarkTheme ? DarkEcOkBrush : LightEcOkBrush;
    private Brush EcOfflineBrush => SleepBrush;
    private Brush CpuBarBrush => IsDarkTheme ? DarkCpuBarBrush : LightCpuBarBrush;
    private Brush GpuBarBrush => EcOkBrush;

    private readonly App _app;
    private readonly Dictionary<PowerProfileId, Button> _tiles;
    private readonly Button[] _kbLevelButtons;
    private readonly (Button Button, int Seconds)[] _kbSleepButtons;

    private DrawerTab _activeDrawer = DrawerTab.None;
    private bool _editingGpuCurve;
    private FanCurvePoint[] _draftCpuCurve;
    private FanCurvePoint[] _draftGpuCurve;

    private bool _isBinding = true;
    private bool _autoStartEnabled;
    private bool _isRecordingHotkey;
    private string? _pendingUpdateUrl;
    private long _lastDeactivatedTick;

    private int _kbLevel = 1;
    private byte _kbR = 0x7F;
    private byte _kbG = 0x00;
    private byte _kbB = 0xC8;
    private int _kbSleepSeconds;
    private long _lastKbPreviewTick;

    public PopupWindow(App app)
    {
        _app = app;
        _draftCpuCurve = FanSafetyGuard.SanitizeCurve(app.Config.CustomCpuCurve);
        _draftGpuCurve = FanSafetyGuard.SanitizeCurve(app.Config.CustomGpuCurve);

        InitializeComponent();

        _tiles = new Dictionary<PowerProfileId, Button>
        {
            [PowerProfileId.PowerSaving] = BtnPowerSaving,
            [PowerProfileId.Quiet] = BtnQuiet,
            [PowerProfileId.Entertainment] = BtnEntertainment,
            [PowerProfileId.Performance] = BtnPerformance,
        };

        _kbLevelButtons = [BtnKb0, BtnKb1, BtnKb2, BtnKb3, BtnKb4];
        _kbSleepButtons =
        [
            (BtnSleep0, 0),
            (BtnSleep15, 15),
            (BtnSleep30, 30),
            (BtnSleep60, 60),
            (BtnSleep300, 300),
        ];

        foreach (CpuBoostMode mode in Enum.GetValues<CpuBoostMode>())
        {
            BoostCombo.Items.Add(new BoostChoice(mode, AppConfig.GetBoostDisplayName(mode)));
        }

        FanCurveChart.CurveChanged += OnFanCurveChartChanged;
        KbSpectrumPicker.ColorPreviewChanged += OnKbSpectrumPreview;
        KbSpectrumPicker.ColorCommitted += OnKbSpectrumCommitted;
        ApplyTheme(app.EffectiveTheme);
        VersionText.Text = $"v{GetAppVersion().ToString(3)}";
        _isBinding = false;
    }

    public void ApplyTheme(AppTheme theme)
    {
        bool isDark = theme != AppTheme.Light;
        FanCurveChart.SetDarkTheme(isDark);
        KbSpectrumPicker.SetDarkTheme(isDark);
    }

    public bool WasJustDeactivated => Environment.TickCount64 - _lastDeactivatedTick < 250;

    public void ShowNearTray()
    {
        _autoStartEnabled = StartupManager.IsAutoStartEnabled();
        _draftCpuCurve = FanSafetyGuard.SanitizeCurve(_app.Config.CustomCpuCurve);
        _draftGpuCurve = FanSafetyGuard.SanitizeCurve(_app.Config.CustomGpuCurve);
        RefreshView();

        bool wasVisible = IsVisible;
        if (!wasVisible)
        {
            Opacity = 0;
            Show();
            UpdateLayout();
        }

        PositionNearTray();
        if (!wasVisible)
        {
            AnimateFadeIn(this, 130);
        }
        Activate();
    }

    private void PositionNearTray()
    {
        UpdateLayout();
        Rect workArea = SystemParameters.WorkArea;
        // Compensate for the 14px/16px drop-shadow margin so the visible shell anchors cleanly near the taskbar.
        Left = Math.Max(workArea.Left - 4, workArea.Right - ActualWidth + 4);
        Top = Math.Max(workArea.Top - 4, workArea.Bottom - ActualHeight + 6);
    }

    public void RefreshView(string? statusMessage = null)
    {
        _isBinding = true;
        try
        {
            AppConfig config = _app.Config;
            PowerProfileId activeId = _app.ActiveProfile;
            ProfileSettings activeSettings = config.GetProfile(activeId);
            DisplayInfo display = _app.DisplayManager.GetPrimaryDisplayInfo();
            bool ecAvailable = _app.DchuBackend is { IsAvailable: true };

            EcStatusDot.Fill = ecAvailable ? EcOkBrush : EcOfflineBrush;
            EcStatusDot.ToolTip = ecAvailable ? "Aspire A715-59G • EC Connected" : (_app.DchuInitError ?? "EC Unavailable");
            RefreshBadge.Text = display.CurrentHz > 0 ? $"{display.CurrentHz} Hz" : "— Hz";

            FanQuickRow.Visibility = ecAvailable ? Visibility.Visible : Visibility.Collapsed;
            BtnNavFans.Visibility = ecAvailable ? Visibility.Visible : Visibility.Collapsed;
            BtnNavKeyboard.Visibility = (ecAvailable && config.EnableKeyboardBacklight) ? Visibility.Visible : Visibility.Collapsed;

            bool showFlexi = ecAvailable && config.EnableFlexiCharger;
            FlexiChargerRow.Visibility = showFlexi ? Visibility.Visible : Visibility.Collapsed;
            FlexiCustomCard.Visibility = showFlexi ? Visibility.Visible : Visibility.Collapsed;

            foreach (var (id, tile) in _tiles)
            {
                tile.Tag = id == activeId ? GetActiveProfileTag(id) : null;
                ProfileSettings s = config.GetProfile(id);
                tile.ToolTip = FormatProfileMeta(s);
            }

            // Quick Fan mode buttons & Fan Increment offset
            BtnFanAuto.Tag = _app.ActiveFanMode == FanMode.Auto ? "Active" : null;
            BtnFanMax.Tag = _app.ActiveFanMode == FanMode.Max ? "Active" : null;
            BtnFanCustom.Tag = _app.ActiveFanMode == FanMode.Custom ? "Active" : null;

            FanOffsetSlider.Value = _app.ActiveFanOffsetPercent;
            FanOffsetValueText.Text = $"+{_app.ActiveFanOffsetPercent}%";

            // Quick Refresh Rate pills
            RebuildRefreshButtons(display.SupportedRates, activeSettings.RefreshRateHz);

            // Drawer: Power overrides & Custom FlexiCharger
            OverridesHeader.Text = $"{AppConfig.GetDisplayName(activeId)} · CPU";
            for (int i = 0; i < BoostCombo.Items.Count; i++)
            {
                if (BoostCombo.Items[i] is BoostChoice c && c.Mode == activeSettings.BoostMode)
                {
                    BoostCombo.SelectedIndex = i;
                    break;
                }
            }
            MinCpuSlider.Value = activeSettings.MinCpuPercent;
            MaxCpuSlider.Value = activeSettings.MaxCpuPercent;
            MinCpuValueText.Text = $"{activeSettings.MinCpuPercent}%";
            MaxCpuValueText.Text = $"{activeSettings.MaxCpuPercent}%";

            FlexiStartSlider.Value = config.FlexiCustomStartPercent;
            FlexiStopSlider.Value = config.FlexiCustomStopPercent;
            FlexiStartText.Text = $"{config.FlexiCustomStartPercent}%";
            FlexiStopText.Text = $"{config.FlexiCustomStopPercent}%";
            BtnBatteryCustom.Content = $"{config.FlexiCustomStartPercent}-{config.FlexiCustomStopPercent}%";
            BtnBatteryCustom.ToolTip = $"Custom charge limit ({config.FlexiCustomStartPercent}–{config.FlexiCustomStopPercent}%)";

            // Drawer: Settings & Custom Hotkey
            BtnThemeDark.Tag = config.Theme == AppTheme.Dark ? "Active" : null;
            BtnThemeLight.Tag = config.Theme == AppTheme.Light ? "Active" : null;
            BtnThemeAuto.Tag = config.Theme == AppTheme.System ? "Active" : null;
            AutoSwitchCheckBox.IsChecked = config.AutoSwitchAcDc;
            AcDcSummaryText.Text = $"{ShortName(config.LastAcProfile)} / {ShortName(config.LastDcProfile)}";
            ShowOsdCheckBox.IsChecked = config.ShowOsd;
            AutoStartCheckBox.IsChecked = _autoStartEnabled;
            HotkeyEnabledCheckBox.IsChecked = config.EnableGlobalHotkey;
            if (!_isRecordingHotkey)
            {
                BtnRecordHotkey.Content = AppConfig.FormatHotkey(config.HotkeyModifiers, config.HotkeyVirtualKey);
                BtnRecordHotkey.Tag = config.EnableGlobalHotkey ? "Active" : null;
            }

            if (ecAvailable)
            {
                RefreshEcHardwareControls(showFlexi, config.EnableKeyboardBacklight);
            }

            RefreshFanChartView();
            ApplyDrawerVisibility();
            RefreshTelemetryOnly();

            if (statusMessage is not null)
            {
                StatusText.Text = statusMessage;
                StatusText.Visibility = string.IsNullOrWhiteSpace(statusMessage)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            }

            if (IsVisible)
            {
                PositionNearTray();
            }
        }
        finally
        {
            _isBinding = false;
        }
    }

    public void RefreshTelemetryOnly()
    {
        // Header Fan Status Pill: shown only when Fan Mode is non-Auto or Fan Offset > 0%.
        string fanBadge = AppConfig.FormatFanStatusBadge(_app.ActiveFanMode, _app.ActiveFanOffsetPercent);
        PowerSourceInfo power = _app.LastPowerSource;
        string pct = power.BatteryPercent >= 0 ? $" {power.BatteryPercent}%" : "";
        string batLabel = string.IsNullOrEmpty(fanBadge) ? "Battery" : "Bat";
        PowerSourceBadge.Text = power.IsOnAc ? $"AC{pct}" : $"{batLabel}{pct}";
        ThermalOverrideBadge.Visibility = _app.IsThermalOverrideActive ? Visibility.Visible : Visibility.Collapsed;

        if (string.IsNullOrEmpty(fanBadge))
        {
            FanStatusBadge.Visibility = Visibility.Collapsed;
        }
        else
        {
            FanStatusBadge.Visibility = Visibility.Visible;
            FanStatusBadgeText.Text = fanBadge;
            FanStatusBadgeText.Foreground = _app.ActiveFanMode switch
            {
                FanMode.Max => TempHotBrush,
                FanMode.Custom => EcOkBrush,
                _ => TempWarmBrush,
            };
        }

        // Live Preference lock & hardware states (updates immediately even if toggled via physical Fn/keys)
        KeyboardLockStates locks = _app.PreferenceManager.ReadStates();
        BtnPrefWinLock.IsEnabled = locks.WinKeyLockSupported;
        BtnPrefWinLock.Tag = locks.WinKeyLocked ? "Active" : null;
        BtnPrefTouchpad.IsEnabled = locks.TouchpadSupported;
        BtnPrefTouchpad.Tag = locks.TouchpadEnabled ? "Active" : null;
        BtnPrefCamera.Tag = locks.Camera.IsActive ? "Active" : null;
        BtnPrefCamera.ToolTip = locks.Camera.HardwarePresent
            ? (locks.Camera.PrivacyAllowed ? "Camera (Fn + F10)" : "Camera · Privacy Off (Fn + F10)")
            : "Camera (Fn + F10)";
        BtnPrefCaps.Tag = locks.CapsLockOn ? "Active" : null;
        BtnPrefNum.Tag = locks.NumLockOn ? "Active" : null;
        BtnPrefScr.Tag = locks.ScrollLockOn ? "Active" : null;

        CpuHeaderText.Text = _app.LastCpuUsagePercent >= 0 ? $"CPU · {_app.LastCpuUsagePercent}%" : "CPU";

        // Battery wattage, ETA, & health bar
        if (_app.LastBatteryTelemetry is BatteryTelemetry bat && bat.Present)
        {
            string rateStr;
            if (bat.IsDischarging)
            {
                string eta = SystemTelemetry.FormatRemainingTime(bat.RemainingMinutes);
                double draw = Math.Abs(bat.RateWatts);
                rateStr = string.IsNullOrEmpty(eta)
                    ? $"-{draw:0.0} W"
                    : $"-{draw:0.0} W · {eta}";
            }
            else if (bat.IsCharging && bat.RateWatts > 0.1)
            {
                rateStr = $"Charging · +{bat.RateWatts:0.0} W";
            }
            else if (bat.IsOnAc)
            {
                rateStr = $"AC · {Math.Abs(bat.RateWatts):0.0} W";
            }
            else
            {
                rateStr = $"{bat.Percent}%";
            }

            BatteryPowerText.Text = rateStr;
            BatteryHealthText.Text = bat.HealthPercent is double h ? $"Health {h:0}%" : "";
        }
        else
        {
            BatteryPowerText.Text = power.IsOnAc ? "AC" : "Battery";
            BatteryHealthText.Text = "";
        }

        if (_app.LastTelemetry is not EcTelemetry ec)
        {
            return;
        }

        CpuTempText.Text = $"{ec.CpuTempC}°C";
        CpuTempText.Foreground = GetTempBrush(ec.CpuTempC);
        CpuFanText.Text = $"{ec.CpuFanRpm} RPM · {ec.CpuFanDutyPercent}%";
        UpdateThermalBar(CpuLoadBar, ec.CpuTempC, CpuBarBrush);

        int? safeGpuTemp = GpuTelemetry.GetSafeGpuTempC(ec, _app.LastGpuPowerState);
        if (_app.LastGpuPowerState == GpuPowerState.AsleepD3)
        {
            GpuTempText.Text = "Sleep";
            GpuTempText.Foreground = SleepBrush;
            GpuFanText.Text = ec.GpuFanRpm > 0 ? $"D3 · {ec.GpuFanRpm} RPM" : "D3";
            GpuLoadBar.Width = 0;
        }
        else if (safeGpuTemp is int gpuC)
        {
            GpuTempText.Text = $"{gpuC}°C";
            GpuTempText.Foreground = GetTempBrush(gpuC);
            GpuFanText.Text = $"{ec.GpuFanRpm} RPM · {ec.GpuFanDutyPercent}%";
            UpdateThermalBar(GpuLoadBar, gpuC, GpuBarBrush);
        }
        else
        {
            GpuTempText.Text = "Idle";
            GpuTempText.Foreground = SleepBrush;
            GpuFanText.Text = $"{ec.GpuFanRpm} RPM · {ec.GpuFanDutyPercent}%";
            GpuLoadBar.Width = 0;
        }

        if (_activeDrawer == DrawerTab.Fans)
        {
            int liveTemp = _editingGpuCurve ? (safeGpuTemp ?? 0) : ec.CpuTempC;
            FanCurveChart.SetLiveTemp(liveTemp);
            CurveLiveTempLabel.Text = liveTemp > 0 ? $"{liveTemp}°C" : "Sleep";
        }
    }

    private void RefreshEcHardwareControls(bool showFlexi, bool showKb)
    {
        IDchuBackend? dchu = _app.DchuBackend;
        if (dchu is null) return;

        if (showFlexi)
        {
            try
            {
                FlexiChargerMode? mode = dchu.ReadFlexiCharger();
                BtnBattery80.Tag = mode == FlexiChargerMode.Recommended80 ? "Active" : null;
                BtnBattery100.Tag = mode == FlexiChargerMode.Maximum100 ? "Active" : null;
                BtnBatteryCustom.Tag = mode == FlexiChargerMode.Custom ? "Active" : null;
            }
            catch { }
        }

        if (showKb)
        {
            try
            {
                KeyboardBacklightState kb = dchu.ReadKeyboardBacklight();
                _kbLevel = kb.BrightnessLevel;
                _kbSleepSeconds = kb.SleepTimerSeconds;
                if (kb.R != 0 || kb.G != 0 || kb.B != 0)
                {
                    _kbR = kb.R;
                    _kbG = kb.G;
                    _kbB = kb.B;
                }

                for (int i = 0; i < _kbLevelButtons.Length; i++)
                {
                    _kbLevelButtons[i].Tag = i == _kbLevel ? "Active" : null;
                }

                UpdateKbRgbUi(_kbR, _kbG, _kbB);
                UpdateKbSleepButtons(_kbSleepSeconds);
                KbBootCheckBox.IsChecked = kb.BootEnabled;
                UpdateKbModeUi(_app.Config.KeyboardMode, _app.Config.KeyboardSpeed, _app.Config.PauseRgbOnBattery);
                RebuildMyColorsGrid();
            }
            catch { }
        }
    }

    private void RebuildMyColorsGrid()
    {
        MyColorsGrid.Children.Clear();
        var swatchStyle = (Style)FindResource("ColorSwatchButtonStyle");
        foreach (string hex in _app.Config.CustomKeyboardColors)
        {
            if (!AppConfig.TryParseHexColor(hex, out byte r, out byte g, out byte b)) continue;
            var fill = new SolidColorBrush(Color.FromRgb(r, g, b));
            fill.Freeze();
            var swatch = new Button
            {
                Style = swatchStyle,
                Margin = new Thickness(2, 0, 2, 0),
                Background = fill,
                ToolTip = $"Saved: {hex}",
                Tag = hex,
            };
            swatch.Click += KbColorPreset_Click;
            MyColorsGrid.Children.Add(swatch);
        }
    }

    private void UpdateKbModeUi(KeyboardLightingMode mode, KeyboardEffectSpeed speed, bool pauseOnBattery)
    {
        BtnKbModeStatic.Tag = mode == KeyboardLightingMode.Static ? "Active" : null;
        BtnKbModeBreathe.Tag = mode == KeyboardLightingMode.Breathe ? "Active" : null;
        BtnKbModeRainbow.Tag = mode == KeyboardLightingMode.Rainbow ? "Active" : null;
        BtnKbModeAmbient.Tag = mode == KeyboardLightingMode.Ambient ? "Active" : null;

        bool showSpeed = mode is KeyboardLightingMode.Breathe or KeyboardLightingMode.Rainbow;
        KbSpeedRow.Visibility = showSpeed ? Visibility.Visible : Visibility.Collapsed;
        BtnKbSpeedSlow.Tag = speed == KeyboardEffectSpeed.Slow ? "Active" : null;
        BtnKbSpeedMed.Tag = speed == KeyboardEffectSpeed.Medium ? "Active" : null;
        BtnKbSpeedFast.Tag = speed == KeyboardEffectSpeed.Fast ? "Active" : null;
        KbPauseBatteryCheckBox.IsChecked = pauseOnBattery;
        BatteryBacklightBehavior batBehavior = _app.Config.BatteryBacklight;
        BtnKbBatKeep.Tag = batBehavior == BatteryBacklightBehavior.Keep ? "Active" : null;
        BtnKbBatDim.Tag = batBehavior == BatteryBacklightBehavior.DimToLevel1 ? "Active" : null;
        BtnKbBatOff.Tag = batBehavior == BatteryBacklightBehavior.TurnOff ? "Active" : null;
    }

    private void UpdateKbRgbUi(byte r, byte g, byte b, bool updateSpectrum = true)
    {
        KbColorPreview.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
        if (!KbHexInput.IsKeyboardFocused)
        {
            KbHexInput.Text = AppConfig.FormatHexColor(r, g, b);
        }
        if (updateSpectrum)
        {
            KbSpectrumPicker.SetColor(r, g, b);
        }
    }

    private void UpdateKbSleepButtons(int activeSeconds)
    {
        foreach (var (btn, seconds) in _kbSleepButtons)
        {
            btn.Tag = seconds == activeSeconds ? "Active" : null;
        }
    }

    private void RefreshFanChartView()
    {
        BtnCurveCpu.Tag = !_editingGpuCurve ? "Active" : null;
        BtnCurveGpu.Tag = _editingGpuCurve ? "Active" : null;

        FanCurvePoint[] activeCurve = _editingGpuCurve ? _draftGpuCurve : _draftCpuCurve;
        FanCurveChart.SetCurve(activeCurve, _editingGpuCurve ? GpuAccentColor : CpuAccentColor);
        UpdateCurveSummaryText(activeCurve);
        UpdateFanPresetHighlights();
    }

    private void UpdateFanPresetHighlights()
    {
        BtnFanPresetSilent.Tag = MatchesPreset(FanCurvePreset.Silent) ? "Active" : null;
        BtnFanPresetBalanced.Tag = MatchesPreset(FanCurvePreset.Balanced) ? "Active" : null;
        BtnFanPresetCool.Tag = MatchesPreset(FanCurvePreset.Cool) ? "Active" : null;
    }

    private bool MatchesPreset(FanCurvePreset preset)
    {
        var (cpu, gpu) = FanSafetyGuard.GetPresetCurves(preset);
        return _draftCpuCurve.SequenceEqual(cpu) && _draftGpuCurve.SequenceEqual(gpu);
    }

    private void UpdateCurveSummaryText(FanCurvePoint[] curve)
    {
        CurveSummaryText.Text = $"{curve[1].TempC}°/{curve[1].DutyPercent}% · {curve[2].TempC}°/{curve[2].DutyPercent}%";
    }

    private void OnFanCurveChartChanged(FanCurvePoint[] updated)
    {
        if (_editingGpuCurve) _draftGpuCurve = updated;
        else _draftCpuCurve = updated;
        UpdateCurveSummaryText(updated);
        UpdateFanPresetHighlights();
    }

    private void SetDrawerTab(DrawerTab tab)
    {
        if (_isRecordingHotkey) CancelHotkeyRecording();

        DrawerTab previous = _activeDrawer;
        _activeDrawer = _activeDrawer == tab ? DrawerTab.None : tab;
        ApplyDrawerVisibility();
        if (_activeDrawer != DrawerTab.None && previous == DrawerTab.None)
        {
            AnimateFadeIn(DrawerBorder, 140);
        }
        if (_activeDrawer == DrawerTab.Fans)
        {
            RefreshFanChartView();
            RefreshTelemetryOnly();
        }
        PositionNearTray();
    }

    private void ApplyDrawerVisibility()
    {
        DrawerBorder.Visibility = _activeDrawer != DrawerTab.None ? Visibility.Visible : Visibility.Collapsed;
        DrawerFansPanel.Visibility = _activeDrawer == DrawerTab.Fans ? Visibility.Visible : Visibility.Collapsed;
        DrawerPowerPanel.Visibility = _activeDrawer == DrawerTab.Power ? Visibility.Visible : Visibility.Collapsed;
        DrawerKeyboardPanel.Visibility = _activeDrawer == DrawerTab.Keyboard ? Visibility.Visible : Visibility.Collapsed;
        DrawerSettingsPanel.Visibility = _activeDrawer == DrawerTab.Settings ? Visibility.Visible : Visibility.Collapsed;

        BtnNavFans.Tag = _activeDrawer == DrawerTab.Fans ? "Active" : null;
        BtnNavPower.Tag = _activeDrawer == DrawerTab.Power ? "Active" : null;
        BtnNavKeyboard.Tag = _activeDrawer == DrawerTab.Keyboard ? "Active" : null;
        BtnNavSettings.Tag = _activeDrawer == DrawerTab.Settings ? "Active" : null;

        DrawerTitleText.Text = _activeDrawer switch
        {
            DrawerTab.Fans => "Fans",
            DrawerTab.Power => "Power",
            DrawerTab.Keyboard => "Lighting",
            DrawerTab.Settings => "Settings",
            _ => string.Empty,
        };
    }

    private void DrawerNav_Click(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, BtnNavFans)) SetDrawerTab(DrawerTab.Fans);
        else if (ReferenceEquals(sender, BtnNavPower)) SetDrawerTab(DrawerTab.Power);
        else if (ReferenceEquals(sender, BtnNavKeyboard)) SetDrawerTab(DrawerTab.Keyboard);
        else if (ReferenceEquals(sender, BtnNavSettings)) SetDrawerTab(DrawerTab.Settings);
    }

    private void CloseDrawer_Click(object sender, RoutedEventArgs e) => SetDrawerTab(DrawerTab.None);

    private void RebuildRefreshButtons(IReadOnlyList<int> supportedRates, int selectedHz)
    {
        RefreshRatesPanel.Children.Clear();
        IReadOnlyList<int> rates = supportedRates.Count > 0 ? supportedRates : [60, 144];
        var itemStyle = (Style)FindResource("SegmentedItemStyle");
        foreach (int hz in rates)
        {
            var btn = new Button
            {
                Content = $"{hz} Hz",
                Style = itemStyle,
                Tag = hz == selectedHz ? "Active" : null,
            };
            System.Windows.Automation.AutomationProperties.SetName(btn, $"Set refresh rate to {hz} Hz");
            Typography.SetNumeralAlignment(btn, FontNumeralAlignment.Tabular);
            int capturedHz = hz;
            btn.Click += (_, _) =>
            {
                if (_isBinding) return;
                _app.UpdateActiveProfileOverrides(s => s.RefreshRateHz = capturedHz);
            };
            RefreshRatesPanel.Children.Add(btn);
        }
    }

    private void ProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        foreach (var (id, tile) in _tiles)
        {
            if (ReferenceEquals(tile, btn))
            {
                _app.SelectProfile(id, rememberForCurrentPowerSource: true);
                return;
            }
        }
    }

    private void FanMode_Click(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, BtnFanAuto)) _app.SetFanMode(FanMode.Auto);
        else if (ReferenceEquals(sender, BtnFanMax)) _app.SetFanMode(FanMode.Max);
        else if (ReferenceEquals(sender, BtnFanCustom))
        {
            _app.SetFanMode(FanMode.Custom);
            if (_activeDrawer != DrawerTab.Fans) SetDrawerTab(DrawerTab.Fans);
        }
    }

    private void CurveTarget_Click(object sender, RoutedEventArgs e)
    {
        _editingGpuCurve = ReferenceEquals(sender, BtnCurveGpu);
        RefreshFanChartView();
        RefreshTelemetryOnly();
    }

    private void FanPreset_Click(object sender, RoutedEventArgs e)
    {
        FanCurvePreset preset = ReferenceEquals(sender, BtnFanPresetSilent)
            ? FanCurvePreset.Silent
            : ReferenceEquals(sender, BtnFanPresetCool)
                ? FanCurvePreset.Cool
                : FanCurvePreset.Balanced;

        var (cpu, gpu) = FanSafetyGuard.GetPresetCurves(preset);
        _draftCpuCurve = cpu;
        _draftGpuCurve = gpu;
        RefreshFanChartView();
        StatusText.Text = $"{preset} preset loaded";
        StatusText.Visibility = Visibility.Visible;
    }

    private void ResetCurve_Click(object sender, RoutedEventArgs e)
    {
        if (_editingGpuCurve) _draftGpuCurve = FanSafetyGuard.DefaultGpuCurve;
        else _draftCpuCurve = FanSafetyGuard.DefaultCpuCurve;
        RefreshFanChartView();
    }

    private void ApplyCurve_Click(object sender, RoutedEventArgs e) =>
        _app.ApplyCustomFanCurves(_draftCpuCurve, _draftGpuCurve);

    private void FanOffsetSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isBinding) return;
        int pct = (int)Math.Round(FanOffsetSlider.Value);
        FanOffsetValueText.Text = $"+{pct}%";
    }

    private void FanOffsetSlider_Commit(object sender, DragCompletedEventArgs e) => CommitFanOffset();
    private void FanOffsetSlider_MouseUp(object sender, MouseButtonEventArgs e) => CommitFanOffset();
    private void FanOffsetSlider_KeyUp(object sender, KeyEventArgs e) => CommitFanOffset();

    private void CommitFanOffset()
    {
        if (_isBinding) return;
        int pct = (int)Math.Round(FanOffsetSlider.Value);
        if (pct == _app.ActiveFanOffsetPercent) return;
        _app.SetFanOffsetPercent(pct);
    }

    private void FanOffsetStep_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string deltaStr || !int.TryParse(deltaStr, out int delta)) return;
        int next = Math.Clamp(_app.ActiveFanOffsetPercent + delta, 0, 100);
        _app.SetFanOffsetPercent(next);
    }

    private void KbBootCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isBinding) return;
        _app.SetKeyboardBootEnabled(KbBootCheckBox.IsChecked == true);
    }

    private void KbPauseBatteryCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isBinding) return;
        _app.SetPauseRgbOnBattery(KbPauseBatteryCheckBox.IsChecked == true);
    }

    private void KbBatteryBehavior_Click(object sender, RoutedEventArgs e)
    {
        BatteryBacklightBehavior behavior = ReferenceEquals(sender, BtnKbBatDim)
            ? BatteryBacklightBehavior.DimToLevel1
            : ReferenceEquals(sender, BtnKbBatOff)
                ? BatteryBacklightBehavior.TurnOff
                : BatteryBacklightBehavior.Keep;
        _app.SetBatteryBacklightBehavior(behavior);
    }

    private void KbMode_Click(object sender, RoutedEventArgs e)
    {
        KeyboardLightingMode mode = ReferenceEquals(sender, BtnKbModeBreathe) ? KeyboardLightingMode.Breathe
            : ReferenceEquals(sender, BtnKbModeRainbow) ? KeyboardLightingMode.Rainbow
            : ReferenceEquals(sender, BtnKbModeAmbient) ? KeyboardLightingMode.Ambient
            : KeyboardLightingMode.Static;
        _app.SetKeyboardLightingMode(mode);
    }

    private void KbSpeed_Click(object sender, RoutedEventArgs e)
    {
        KeyboardEffectSpeed speed = ReferenceEquals(sender, BtnKbSpeedSlow) ? KeyboardEffectSpeed.Slow
            : ReferenceEquals(sender, BtnKbSpeedFast) ? KeyboardEffectSpeed.Fast
            : KeyboardEffectSpeed.Medium;
        _app.SetKeyboardEffectSpeed(speed);
    }

    private void PrefWinLock_Click(object sender, RoutedEventArgs e) => _app.ToggleWinKeyLock();

    private void PrefTouchpad_Click(object sender, RoutedEventArgs e) => _app.ToggleTouchpad();

    private void PrefCamera_Click(object sender, RoutedEventArgs e) => _app.ToggleCamera();

    private void PrefKeyLock_Click(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, BtnPrefCaps)) _app.ToggleKeyboardLock("Caps");
        else if (ReferenceEquals(sender, BtnPrefNum)) _app.ToggleKeyboardLock("Num");
        else if (ReferenceEquals(sender, BtnPrefScr)) _app.ToggleKeyboardLock("Scr");
    }

    private void FlexiCharger_Click(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, BtnBattery100))
        {
            _app.SetFlexiCharger(FlexiChargerMode.Maximum100);
        }
        else if (ReferenceEquals(sender, BtnBattery80))
        {
            _app.SetFlexiCharger(FlexiChargerMode.Recommended80);
        }
        else if (ReferenceEquals(sender, BtnBatteryCustom))
        {
            _app.SetFlexiCharger(FlexiChargerMode.Custom, _app.Config.FlexiCustomStartPercent, _app.Config.FlexiCustomStopPercent);
            if (_activeDrawer != DrawerTab.Power) SetDrawerTab(DrawerTab.Power);
        }
    }

    private void FlexiSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isBinding) return;
        int start = (int)Math.Round(FlexiStartSlider.Value);
        int stop = (int)Math.Round(FlexiStopSlider.Value);
        if (ReferenceEquals(sender, FlexiStartSlider) && start > stop - 5)
        {
            stop = Math.Min(100, start + 5);
            FlexiStopSlider.Value = stop;
            start = Math.Min(start, stop - 5);
            FlexiStartSlider.Value = start;
        }
        else if (ReferenceEquals(sender, FlexiStopSlider) && stop < start + 5)
        {
            start = Math.Max(40, stop - 5);
            FlexiStartSlider.Value = start;
        }
        FlexiStartText.Text = $"{start}%";
        FlexiStopText.Text = $"{stop}%";
    }

    private void ApplyCustomFlexi_Click(object sender, RoutedEventArgs e)
    {
        int start = (int)Math.Round(FlexiStartSlider.Value);
        int stop = (int)Math.Round(FlexiStopSlider.Value);
        _app.SetFlexiCharger(FlexiChargerMode.Custom, start, stop);
    }

    private void KbLevel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        int level = Array.IndexOf(_kbLevelButtons, btn);
        if (level < 0) return;

        _kbLevel = level;
        _app.SetKeyboardBacklight(level > 0, level, _kbR, _kbG, _kbB);
    }

    private void KbColorPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string hex) return;
        if (!AppConfig.TryParseHexColor(hex, out byte r, out byte g, out byte b)) return;
        ApplySelectedKbColor(r, g, b);
    }

    private void OnKbSpectrumPreview(byte r, byte g, byte b)
    {
        _kbR = r; _kbG = g; _kbB = b;
        KbColorPreview.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
        KbHexInput.Text = AppConfig.FormatHexColor(r, g, b);

        // Throttle live EC color preview during drag to ~20 Hz for smooth hardware feedback.
        long now = Environment.TickCount64;
        if (now - _lastKbPreviewTick >= 45)
        {
            _lastKbPreviewTick = now;
            _app.PreviewKeyboardColorLive(r, g, b);
        }
    }

    private void OnKbSpectrumCommitted(byte r, byte g, byte b) => ApplySelectedKbColor(r, g, b, updateSpectrum: false);

    private void KbHexInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        CommitHexInput();
        Keyboard.ClearFocus();
    }

    private void KbHexInput_LostFocus(object sender, RoutedEventArgs e) => CommitHexInput();

    private void CommitHexInput()
    {
        if (_isBinding) return;
        if (AppConfig.TryParseHexColor(KbHexInput.Text, out byte r, out byte g, out byte b))
        {
            if (r != _kbR || g != _kbG || b != _kbB)
            {
                ApplySelectedKbColor(r, g, b);
            }
            else
            {
                KbHexInput.Text = AppConfig.FormatHexColor(r, g, b);
            }
        }
        else
        {
            KbHexInput.Text = AppConfig.FormatHexColor(_kbR, _kbG, _kbB);
        }
    }

    private void SaveCustomColor_Click(object sender, RoutedEventArgs e) =>
        _app.SaveCustomKeyboardColor(_kbR, _kbG, _kbB);

    private void ApplySelectedKbColor(byte r, byte g, byte b, bool updateSpectrum = true)
    {
        _kbR = r; _kbG = g; _kbB = b;
        _isBinding = true;
        UpdateKbRgbUi(r, g, b, updateSpectrum);
        _isBinding = false;

        int level = _kbLevel > 0 ? _kbLevel : 2;
        _kbLevel = level;
        _app.SetKeyboardBacklight(true, level, _kbR, _kbG, _kbB);
    }

    private void KbSleep_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        int sec = btn.Name switch
        {
            nameof(BtnSleep15) => 15,
            nameof(BtnSleep30) => 30,
            nameof(BtnSleep60) => 60,
            nameof(BtnSleep300) => 300,
            _ => 0,
        };
        _kbSleepSeconds = sec;
        _app.SetKeyboardSleepTimer(sec);
    }

    private void BoostCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isBinding || BoostCombo.SelectedItem is not BoostChoice choice) return;
        _app.UpdateActiveProfileOverrides(s => s.BoostMode = choice.Mode);
    }

    private void CpuSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isBinding) return;
        int min = (int)Math.Round(MinCpuSlider.Value);
        int max = (int)Math.Round(MaxCpuSlider.Value);
        if (ReferenceEquals(sender, MinCpuSlider) && min > max)
        {
            max = min;
            MaxCpuSlider.Value = max;
        }
        else if (ReferenceEquals(sender, MaxCpuSlider) && max < min)
        {
            min = max;
            MinCpuSlider.Value = min;
        }

        MinCpuValueText.Text = $"{min}%";
        MaxCpuValueText.Text = $"{max}%";
    }

    private void CpuSlider_DragCompleted(object sender, DragCompletedEventArgs e) => CommitCpuSliders();
    private void CpuSlider_Commit(object sender, MouseButtonEventArgs e) => CommitCpuSliders();
    private void CpuSlider_KeyUp(object sender, KeyEventArgs e) => CommitCpuSliders();

    private void CommitCpuSliders()
    {
        if (_isBinding) return;
        int min = (int)Math.Round(MinCpuSlider.Value);
        int max = (int)Math.Round(MaxCpuSlider.Value);
        ProfileSettings current = _app.Config.GetProfile(_app.ActiveProfile);
        if (current.MinCpuPercent == min && current.MaxCpuPercent == max) return;

        _app.UpdateActiveProfileOverrides(s =>
        {
            s.MinCpuPercent = min;
            s.MaxCpuPercent = max;
        });
    }

    private void ResetProfile_Click(object sender, RoutedEventArgs e)
    {
        ProfileSettings def = AppConfig.CreateDefaultProfiles()[_app.ActiveProfile];
        _app.UpdateActiveProfileOverrides(s =>
        {
            s.BoostMode = def.BoostMode;
            s.MinCpuPercent = def.MinCpuPercent;
            s.MaxCpuPercent = def.MaxCpuPercent;
            s.RefreshRateHz = def.RefreshRateHz;
        });
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        if (_isBinding) return;
        AppTheme selected = ReferenceEquals(sender, BtnThemeLight)
            ? AppTheme.Light
            : ReferenceEquals(sender, BtnThemeAuto)
                ? AppTheme.System
                : AppTheme.Dark;
        _app.SetTheme(selected);
    }

    private void AutoSwitchCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isBinding) return;
        _app.SetAutoSwitchAcDc(AutoSwitchCheckBox.IsChecked == true);
    }

    private void ShowOsdCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isBinding) return;
        _app.SetShowOsd(ShowOsdCheckBox.IsChecked == true);
    }

    private void HotkeyEnabledCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isBinding) return;
        _app.SetHotkeyConfig(
            HotkeyEnabledCheckBox.IsChecked == true,
            _app.Config.HotkeyModifiers,
            _app.Config.HotkeyVirtualKey);
    }

    private void RecordHotkey_Click(object sender, RoutedEventArgs e)
    {
        if (_isRecordingHotkey)
        {
            CancelHotkeyRecording();
            return;
        }

        _isRecordingHotkey = true;
        _app.PauseGlobalHotkey(true);
        BtnRecordHotkey.Content = "Press shortcut… (Esc cancels)";
        BtnRecordHotkey.Tag = "Active";
        HotkeyHintText.Visibility = Visibility.Collapsed;
    }

    private void ResetHotkey_Click(object sender, RoutedEventArgs e)
    {
        if (_isRecordingHotkey) CancelHotkeyRecording();
        _app.SetHotkeyConfig(true, AppConfig.HotkeyModCtrl | AppConfig.HotkeyModAlt, 0x50);
    }

    private void CancelHotkeyRecording()
    {
        _isRecordingHotkey = false;
        _app.PauseGlobalHotkey(false);
        BtnRecordHotkey.Content = AppConfig.FormatHotkey(_app.Config.HotkeyModifiers, _app.Config.HotkeyVirtualKey);
        BtnRecordHotkey.Tag = _app.Config.EnableGlobalHotkey ? "Active" : null;
        HotkeyHintText.Text = "";
        HotkeyHintText.Visibility = Visibility.Collapsed;
    }

    private void AutoStartCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isBinding) return;
        _app.SetAutoStart(AutoStartCheckBox.IsChecked == true);
        _autoStartEnabled = StartupManager.IsAutoStartEnabled();
        RefreshView();
    }

    private void Quit_Click(object sender, RoutedEventArgs e) => _app.ShutdownApp();

    private void OpenConfigFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? dir = Path.GetDirectoryName(AppConfig.DefaultConfigPath);
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch
        {
            StatusText.Text = "Could not open config folder";
            StatusText.Visibility = Visibility.Visible;
        }
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        BtnCheckUpdate.IsEnabled = false;
        BtnUpdateLink.Visibility = Visibility.Collapsed;
        _pendingUpdateUrl = null;
        Version current = GetAppVersion();
        VersionText.Text = $"v{current.ToString(3)} · checking…";

        try
        {
            UpdateCheckResult res = await UpdateChecker.CheckLatestAsync(current);
            if (!res.Succeeded)
            {
                VersionText.Text = $"v{current.ToString(3)} · {res.ErrorMessage ?? "failed"}";
            }
            else if (res.UpdateAvailable)
            {
                VersionText.Text = $"v{current.ToString(3)}";
                _pendingUpdateUrl = res.ReleaseUrl;
                BtnUpdateLink.Content = $"{res.LatestTag} ↗";
                BtnUpdateLink.Visibility = Visibility.Visible;
            }
            else
            {
                VersionText.Text = $"v{current.ToString(3)} · up to date";
            }
        }
        finally
        {
            BtnCheckUpdate.IsEnabled = true;
        }
    }

    private void OpenUpdateUrl_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_pendingUpdateUrl)) return;
        try
        {
            Process.Start(new ProcessStartInfo(_pendingUpdateUrl) { UseShellExecute = true });
        }
        catch
        {
            // Ignore shell launch errors.
        }
    }

    private static Version GetAppVersion() =>
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 3, 0);

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (_isRecordingHotkey) CancelHotkeyRecording();
        _lastDeactivatedTick = Environment.TickCount64;
        Hide();
        _app.OnPopupHidden();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isRecordingHotkey)
        {
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (key == Key.Escape)
            {
                CancelHotkeyRecording();
                return;
            }

            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            {
                return;
            }

            uint mods = 0;
            if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) mods |= AppConfig.HotkeyModAlt;
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) mods |= AppConfig.HotkeyModCtrl;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) mods |= AppConfig.HotkeyModShift;

            uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
            if (!AppConfig.IsValidHotkey(mods, vk))
            {
                HotkeyHintText.Text = "Use Ctrl, Alt, or Shift + A–Z, 0–9, or F1–F12.";
                HotkeyHintText.Visibility = Visibility.Visible;
                return;
            }

            _isRecordingHotkey = false;
            HotkeyHintText.Text = "";
            HotkeyHintText.Visibility = Visibility.Collapsed;
            _app.SetHotkeyConfig(true, mods, vk);
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (_activeDrawer != DrawerTab.None)
            {
                SetDrawerTab(DrawerTab.None);
            }
            else
            {
                Hide();
                _app.OnPopupHidden();
            }
            e.Handled = true;
        }
    }

    private Brush GetTempBrush(int tempC) => tempC switch
    {
        >= FanSafetyGuard.ThermalOverrideTempC => TempHotBrush,
        >= 75 => TempWarmBrush,
        _ => TempNormalBrush,
    };

    private static string GetActiveProfileTag(PowerProfileId id) => id switch
    {
        PowerProfileId.PowerSaving => "ActivePowerSaving",
        PowerProfileId.Quiet => "ActiveQuiet",
        PowerProfileId.Entertainment => "ActiveEntertainment",
        PowerProfileId.Performance => "ActivePerformance",
        _ => "ActiveQuiet",
    };

    private void UpdateThermalBar(Border bar, int tempC, Brush normalBrush)
    {
        double trackWidth = bar.Parent is FrameworkElement parent && parent.ActualWidth > 0 ? parent.ActualWidth : 148.0;
        double ratio = Math.Clamp((tempC - 30.0) / 70.0, 0.08, 1.0);
        bar.Width = Math.Round(trackWidth * ratio);
        bar.Background = tempC switch
        {
            >= FanSafetyGuard.ThermalOverrideTempC => TempHotBrush,
            >= 75 => TempWarmBrush,
            _ => normalBrush,
        };
    }

    private static void AnimateFadeIn(UIElement element, int durationMs)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            element.BeginAnimation(OpacityProperty, null);
            element.Opacity = 1;
            return;
        }

        var anim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = EaseOut,
        };
        element.BeginAnimation(OpacityProperty, anim, HandoffBehavior.SnapshotAndReplace);
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    private static string FormatProfileMeta(ProfileSettings s)
    {
        string boost = ShortBoost(s.BoostMode);
        return s.MaxCpuPercent < 100
            ? $"{boost} · {s.MaxCpuPercent}% · {s.RefreshRateHz}Hz"
            : $"{boost} · {s.RefreshRateHz}Hz";
    }

    private static string ShortBoost(CpuBoostMode mode) => mode switch
    {
        CpuBoostMode.Disabled => "No boost",
        CpuBoostMode.Enabled => "Boost",
        CpuBoostMode.Aggressive => "Aggr.",
        CpuBoostMode.EfficientEnabled => "Eff. boost",
        CpuBoostMode.EfficientAggressive => "Eff. aggr.",
        _ => $"B{(int)mode}",
    };

    private static string ShortName(PowerProfileId id) => id switch
    {
        PowerProfileId.PowerSaving => "Saving",
        PowerProfileId.Quiet => "Quiet",
        PowerProfileId.Entertainment => "Ent.",
        PowerProfileId.Performance => "Perf.",
        _ => id.ToString(),
    };

    private sealed record BoostChoice(CpuBoostMode Mode, string Label)
    {
        public override string ToString() => Label;
    }
}
