using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ClevoCore.Dchu;
using ClevoCore.Models;
using ClevoCore.Safety;
using ClevoCore.Windows;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace ProjectCCCAA7P.Views;

public partial class PopupWindow : Window
{
    private static readonly Brush TempNormalBrush = new SolidColorBrush(Color.FromRgb(242, 245, 250));
    private static readonly Brush TempWarmBrush = new SolidColorBrush(Color.FromRgb(245, 166, 35));
    private static readonly Brush TempHotBrush = new SolidColorBrush(Color.FromRgb(255, 92, 92));
    private static readonly Brush SleepBrush = new SolidColorBrush(Color.FromRgb(111, 122, 140));
    private static readonly Brush EcOkBrush = new SolidColorBrush(Color.FromRgb(61, 214, 140));
    private static readonly Brush EcOfflineBrush = new SolidColorBrush(Color.FromRgb(111, 122, 140));

    private readonly App _app;
    private readonly Dictionary<PowerProfileId, (Button Tile, TextBlock Meta)> _tiles;
    private readonly Button[] _kbLevelButtons;
    private bool _isBinding = true;
    private bool _autoStartEnabled;
    private long _lastDeactivatedTick;

    private int _kbLevel = 1;
    private byte _kbR = 0x7F;
    private byte _kbG = 0x00;
    private byte _kbB = 0xC8;

    public PopupWindow(App app)
    {
        _app = app;
        InitializeComponent();

        _tiles = new Dictionary<PowerProfileId, (Button, TextBlock)>
        {
            [PowerProfileId.PowerSaving] = (BtnPowerSaving, MetaPowerSaving),
            [PowerProfileId.Quiet] = (BtnQuiet, MetaQuiet),
            [PowerProfileId.Entertainment] = (BtnEntertainment, MetaEntertainment),
            [PowerProfileId.Performance] = (BtnPerformance, MetaPerformance),
        };

        _kbLevelButtons = [BtnKb0, BtnKb1, BtnKb2, BtnKb3, BtnKb4];

        foreach (CpuBoostMode mode in Enum.GetValues<CpuBoostMode>())
        {
            BoostCombo.Items.Add(new BoostChoice(mode, AppConfig.GetBoostDisplayName(mode)));
        }

        _isBinding = false;
    }

    public bool WasJustDeactivated => Environment.TickCount64 - _lastDeactivatedTick < 250;

    public void ShowNearTray()
    {
        _autoStartEnabled = StartupManager.IsAutoStartEnabled();
        RefreshView();

        if (!IsVisible)
        {
            Opacity = 0;
            Show();
            UpdateLayout();
        }

        PositionNearTray();
        Opacity = 1;
        Activate();
    }

    private void PositionNearTray()
    {
        UpdateLayout();
        Rect workArea = SystemParameters.WorkArea;
        Left = workArea.Right - ActualWidth - 8;
        Top = Math.Max(workArea.Top + 8, workArea.Bottom - ActualHeight - 8);
    }

    public void RefreshView(string? statusMessage = null)
    {
        _isBinding = true;
        try
        {
            AppConfig config = _app.Config;
            PowerProfileId activeId = _app.ActiveProfile;
            ProfileSettings activeSettings = config.GetProfile(activeId);
            PowerSourceInfo power = _app.LastPowerSource;
            DisplayInfo display = _app.DisplayManager.GetPrimaryDisplayInfo();
            bool ecAvailable = _app.DchuBackend is { IsAvailable: true };

            EcStatusDot.Fill = ecAvailable ? EcOkBrush : EcOfflineBrush;
            EcStatusDot.ToolTip = ecAvailable ? "EC DCHU Connected" : (_app.DchuInitError ?? "EC Unavailable");
            SubtitleText.Text = ecAvailable ? "Aspire A715-59G • EC Connected" : "Windows Mode (EC Unavailable)";

            string pct = power.BatteryPercent >= 0 ? $" {power.BatteryPercent}%" : "";
            PowerSourceBadge.Text = power.IsOnAc ? $"AC{pct}" : $"Battery{pct}";
            RefreshBadge.Text = display.CurrentHz > 0 ? $"{display.CurrentHz} Hz" : "— Hz";

            TelemetryPanel.Visibility = ecAvailable ? Visibility.Visible : Visibility.Collapsed;
            FanCard.Visibility = ecAvailable ? Visibility.Visible : Visibility.Collapsed;

            foreach (var (id, (tile, meta)) in _tiles)
            {
                tile.Tag = id == activeId ? "Active" : null;
                ProfileSettings s = config.GetProfile(id);
                meta.Text = $"{ShortBoost(s.BoostMode)} • {s.MaxCpuPercent}% • {s.RefreshRateHz}Hz";
            }

            // Fan mode & custom curve state
            BtnFanAuto.Tag = _app.ActiveFanMode == FanMode.Auto ? "Active" : null;
            BtnFanMax.Tag = _app.ActiveFanMode == FanMode.Max ? "Active" : null;
            BtnFanCustom.Tag = _app.ActiveFanMode == FanMode.Custom ? "Active" : null;
            CustomCurvePanel.Visibility = _app.ActiveFanMode == FanMode.Custom ? Visibility.Visible : Visibility.Collapsed;
            ThermalOverrideBadge.Visibility = _app.IsThermalOverrideActive ? Visibility.Visible : Visibility.Collapsed;

            FanCurvePoint[] cpuCurve = FanSafetyGuard.SanitizeCurve(config.CustomCpuCurve);
            FanCurvePoint[] gpuCurve = FanSafetyGuard.SanitizeCurve(config.CustomGpuCurve);
            CpuMid1Slider.Value = cpuCurve[1].DutyPercent;
            CpuMid2Slider.Value = cpuCurve[2].DutyPercent;
            GpuMid1Slider.Value = gpuCurve[1].DutyPercent;
            GpuMid2Slider.Value = gpuCurve[2].DutyPercent;
            CpuMid1Text.Text = $"{cpuCurve[1].DutyPercent}%";
            CpuMid2Text.Text = $"{cpuCurve[2].DutyPercent}%";
            GpuMid1Text.Text = $"{gpuCurve[1].DutyPercent}%";
            GpuMid2Text.Text = $"{gpuCurve[2].DutyPercent}%";

            // Active profile overrides
            OverridesHeader.Text = $"{AppConfig.GetDisplayName(activeId).ToUpperInvariant()} OVERRIDES";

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

            RebuildRefreshButtons(display.SupportedRates, activeSettings.RefreshRateHz);

            // Feature-flagged hardware controls
            bool showFlexi = ecAvailable && config.EnableFlexiCharger;
            bool showKb = ecAvailable && config.EnableKeyboardBacklight;
            FlexiChargerRow.Visibility = showFlexi ? Visibility.Visible : Visibility.Collapsed;
            BacklightSection.Visibility = showKb ? Visibility.Visible : Visibility.Collapsed;
            HardwareExtrasCard.Visibility = (showFlexi || showKb) ? Visibility.Visible : Visibility.Collapsed;

            if (ecAvailable)
            {
                RefreshEcHardwareControls(showFlexi, showKb);
            }

            AutoSwitchCheckBox.IsChecked = config.AutoSwitchAcDc;
            AcDcSummaryText.Text = $"AC: {ShortName(config.LastAcProfile)} | DC: {ShortName(config.LastDcProfile)}";
            HotkeyOsdCheckBox.IsChecked = config.EnableGlobalHotkey;
            AutoStartCheckBox.IsChecked = _autoStartEnabled;

            RefreshTelemetryOnly();

            if (!string.IsNullOrEmpty(statusMessage))
            {
                StatusText.Text = statusMessage;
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
        PowerSourceInfo power = _app.LastPowerSource;
        string pct = power.BatteryPercent >= 0 ? $" {power.BatteryPercent}%" : "";
        PowerSourceBadge.Text = power.IsOnAc ? $"AC{pct}" : $"Battery{pct}";
        ThermalOverrideBadge.Visibility = _app.IsThermalOverrideActive ? Visibility.Visible : Visibility.Collapsed;

        if (_app.LastTelemetry is not EcTelemetry ec)
        {
            return;
        }

        CpuTempText.Text = $"{ec.CpuTempC}°C";
        CpuTempText.Foreground = GetTempBrush(ec.CpuTempC);
        CpuFanText.Text = $"Fan {ec.CpuFanRpm} RPM ({ec.CpuFanDutyPercent}%)";

        int? safeGpuTemp = GpuTelemetry.GetSafeGpuTempC(ec, _app.LastGpuPowerState);
        if (_app.LastGpuPowerState == GpuPowerState.AsleepD3)
        {
            GpuTempText.Text = "Sleep";
            GpuTempText.Foreground = SleepBrush;
            GpuFanText.Text = $"Fan {ec.GpuFanRpm} RPM • D3";
        }
        else if (safeGpuTemp is int gpuC)
        {
            GpuTempText.Text = $"{gpuC}°C";
            GpuTempText.Foreground = GetTempBrush(gpuC);
            GpuFanText.Text = $"Fan {ec.GpuFanRpm} RPM ({ec.GpuFanDutyPercent}%)";
        }
        else
        {
            GpuTempText.Text = "Idle";
            GpuTempText.Foreground = SleepBrush;
            GpuFanText.Text = $"Fan {ec.GpuFanRpm} RPM ({ec.GpuFanDutyPercent}%)";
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
            }
            catch { }
        }

        if (showKb)
        {
            try
            {
                KeyboardBacklightState kb = dchu.ReadKeyboardBacklight();
                _kbLevel = kb.BrightnessLevel;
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
            }
            catch { }
        }
    }

    private void RebuildRefreshButtons(IReadOnlyList<int> supportedRates, int selectedHz)
    {
        RefreshRatesPanel.Children.Clear();
        IReadOnlyList<int> rates = supportedRates.Count > 0 ? supportedRates : [60, 144];
        foreach (int hz in rates)
        {
            var btn = new Button
            {
                Content = $"{hz} Hz",
                Style = (Style)FindResource("PillButtonStyle"),
                Padding = new Thickness(9, 3.5, 9, 3.5),
                FontSize = 11,
                Margin = new Thickness(0, 0, 6, 0),
                Tag = hz == selectedHz ? "Active" : null,
            };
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
        foreach (var (id, (tile, _)) in _tiles)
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
        else if (ReferenceEquals(sender, BtnFanCustom)) _app.SetFanMode(FanMode.Custom);
    }

    private void CurveSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isBinding) return;

        int c1 = (int)Math.Round(CpuMid1Slider.Value);
        int c2 = (int)Math.Round(CpuMid2Slider.Value);
        if (ReferenceEquals(sender, CpuMid1Slider) && c1 > c2) CpuMid2Slider.Value = c2 = c1;
        else if (ReferenceEquals(sender, CpuMid2Slider) && c2 < c1) CpuMid1Slider.Value = c1 = c2;

        int g1 = (int)Math.Round(GpuMid1Slider.Value);
        int g2 = (int)Math.Round(GpuMid2Slider.Value);
        if (ReferenceEquals(sender, GpuMid1Slider) && g1 > g2) GpuMid2Slider.Value = g2 = g1;
        else if (ReferenceEquals(sender, GpuMid2Slider) && g2 < g1) GpuMid1Slider.Value = g1 = g2;

        CpuMid1Text.Text = $"{c1}%";
        CpuMid2Text.Text = $"{c2}%";
        GpuMid1Text.Text = $"{g1}%";
        GpuMid2Text.Text = $"{g2}%";
    }

    private void ApplyCurve_Click(object sender, RoutedEventArgs e)
    {
        var cpu = new FanCurvePoint[]
        {
            new(45, 28),
            new(60, (int)Math.Round(CpuMid1Slider.Value)),
            new(80, (int)Math.Round(CpuMid2Slider.Value)),
            new(95, 100),
        };
        var gpu = new FanCurvePoint[]
        {
            new(45, 28),
            new(60, (int)Math.Round(GpuMid1Slider.Value)),
            new(80, (int)Math.Round(GpuMid2Slider.Value)),
            new(95, 100),
        };
        _app.ApplyCustomFanCurves(cpu, gpu);
    }

    private void FlexiCharger_Click(object sender, RoutedEventArgs e)
    {
        FlexiChargerMode mode = ReferenceEquals(sender, BtnBattery100)
            ? FlexiChargerMode.Maximum100
            : FlexiChargerMode.Recommended80;
        _app.SetFlexiCharger(mode);
    }

    private void KbLevel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        int level = Array.IndexOf(_kbLevelButtons, btn);
        if (level < 0) return;

        _kbLevel = level;
        _app.SetKeyboardBacklight(level > 0, level, _kbR, _kbG, _kbB);
    }

    private void KbColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string rgbText) return;
        string[] parts = rgbText.Split(',');
        if (parts.Length != 3
            || !byte.TryParse(parts[0], out byte r)
            || !byte.TryParse(parts[1], out byte g)
            || !byte.TryParse(parts[2], out byte b))
        {
            return;
        }

        _kbR = r;
        _kbG = g;
        _kbB = b;
        int level = _kbLevel > 0 ? _kbLevel : 2;
        _kbLevel = level;
        _app.SetKeyboardBacklight(true, level, _kbR, _kbG, _kbB);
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

    private void AutoSwitchCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isBinding) return;
        _app.SetAutoSwitchAcDc(AutoSwitchCheckBox.IsChecked == true);
    }

    private void HotkeyOsdCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isBinding) return;
        _app.SetHotkeyAndOsd(HotkeyOsdCheckBox.IsChecked == true);
    }

    private void AutoStartCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isBinding) return;
        _app.SetAutoStart(AutoStartCheckBox.IsChecked == true);
        _autoStartEnabled = StartupManager.IsAutoStartEnabled();
        RefreshView();
    }

    private void Quit_Click(object sender, RoutedEventArgs e) => _app.ShutdownApp();

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        _lastDeactivatedTick = Environment.TickCount64;
        Hide();
        _app.OnPopupHidden();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Hide();
            _app.OnPopupHidden();
        }
    }

    private static Brush GetTempBrush(int tempC) => tempC switch
    {
        >= FanSafetyGuard.ThermalOverrideTempC => TempHotBrush,
        >= 75 => TempWarmBrush,
        _ => TempNormalBrush,
    };

    private static string ShortBoost(CpuBoostMode mode) => mode switch
    {
        CpuBoostMode.Disabled => "Boost Off",
        CpuBoostMode.Enabled => "Boost On",
        CpuBoostMode.Aggressive => "Aggr.",
        CpuBoostMode.EfficientEnabled => "Eff. On",
        CpuBoostMode.EfficientAggressive => "Eff. Aggr.",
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
