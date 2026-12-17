using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ClevoCore.Models;
using ClevoCore.Windows;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace ProjectCCCAA7P.Views;

public partial class PopupWindow : Window
{
    private readonly App _app;
    private readonly Dictionary<PowerProfileId, (Button Tile, TextBlock Meta)> _tiles;
    private bool _isBinding = true;
    private long _lastDeactivatedTick;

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

        foreach (CpuBoostMode mode in Enum.GetValues<CpuBoostMode>())
        {
            BoostCombo.Items.Add(new BoostChoice(mode, AppConfig.GetBoostDisplayName(mode)));
        }
        _isBinding = false;
    }

    public bool WasJustDeactivated => Environment.TickCount64 - _lastDeactivatedTick < 250;

    public void ShowNearTray()
    {
        RefreshView();

        // Measure first so WorkArea anchoring is accurate before becoming visible.
        if (!IsVisible)
        {
            Opacity = 0;
            Show();
            UpdateLayout();
        }

        Rect workArea = SystemParameters.WorkArea;
        Left = workArea.Right - ActualWidth - 8;
        Top = workArea.Bottom - ActualHeight - 8;
        Opacity = 1;
        Activate();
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

            string pct = power.BatteryPercent >= 0 ? $" {power.BatteryPercent}%" : "";
            PowerSourceBadge.Text = power.IsOnAc ? $"AC{pct}" : $"Battery{pct}";
            RefreshBadge.Text = display.CurrentHz > 0 ? $"{display.CurrentHz} Hz" : "— Hz";

            foreach (var (id, (tile, meta)) in _tiles)
            {
                tile.Tag = id == activeId ? "Active" : null;
                ProfileSettings s = config.GetProfile(id);
                meta.Text = $"{ShortBoost(s.BoostMode)} • {s.MaxCpuPercent}% • {s.RefreshRateHz}Hz";
            }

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

            AutoSwitchCheckBox.IsChecked = config.AutoSwitchAcDc;
            AcDcSummaryText.Text = $"AC: {ShortName(config.LastAcProfile)} | DC: {ShortName(config.LastDcProfile)}";

            if (!string.IsNullOrEmpty(statusMessage))
            {
                StatusText.Text = statusMessage;
            }
        }
        finally
        {
            _isBinding = false;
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

    private void Quit_Click(object sender, RoutedEventArgs e) => _app.ShutdownApp();

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        _lastDeactivatedTick = Environment.TickCount64;
        Hide();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Hide();
        }
    }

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
