using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using ClevoCore.Dchu;
using ClevoCore.Models;
using Forms = System.Windows.Forms;

namespace ProjectCCCAA7P.Tray;

internal sealed class TrayIconService : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Dictionary<PowerProfileId, Forms.ToolStripMenuItem> _profileItems = new();
    private Icon? _currentIcon;
    private PowerProfileId? _lastIconProfile;
    private bool _disposed;

    public event Action? TogglePopupRequested;
    public event Action<PowerProfileId>? ProfileSelected;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _menu = new Forms.ContextMenuStrip();
        _menu.Items.Add("Open CCCAA7P", null, (_, _) => TogglePopupRequested?.Invoke());
        _menu.Items.Add(new Forms.ToolStripSeparator());

        foreach (PowerProfileId id in Enum.GetValues<PowerProfileId>())
        {
            var item = new Forms.ToolStripMenuItem(AppConfig.GetDisplayName(id));
            item.Click += (_, _) => ProfileSelected?.Invoke(id);
            _profileItems[id] = item;
            _menu.Items.Add(item);
        }

        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("Exit", null, (_, _) => ExitRequested?.Invoke());

        _notifyIcon = new Forms.NotifyIcon
        {
            Visible = true,
            ContextMenuStrip = _menu,
            Text = "Project CCCAA7P",
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                TogglePopupRequested?.Invoke();
            }
        };

        UpdateState(PowerProfileId.Quiet, isOnAc: true, currentHz: 144, FanMode.Auto, fanOffsetPercent: 0, cpuTempC: null);
    }

    public void UpdateState(
        PowerProfileId activeProfile,
        bool isOnAc,
        int currentHz,
        FanMode fanMode,
        int fanOffsetPercent,
        int? cpuTempC = null)
    {
        if (_disposed) return;

        foreach (var (id, item) in _profileItems)
        {
            item.Checked = id == activeProfile;
        }

        _notifyIcon.Text = AppConfig.FormatTrayTooltip(activeProfile, isOnAc, currentHz, fanMode, fanOffsetPercent, cpuTempC);

        // Only redraw the HICON when profile color actually changes to avoid GDI churn on telemetry ticks.
        if (_lastIconProfile != activeProfile)
        {
            var nextIcon = CreateProfileIcon(activeProfile);
            _notifyIcon.Icon = nextIcon;
            _currentIcon?.Dispose();
            _currentIcon = nextIcon;
            _lastIconProfile = activeProfile;
        }
    }

    private static Icon CreateProfileIcon(PowerProfileId profile)
    {
        Color accent = profile switch
        {
            PowerProfileId.PowerSaving => Color.FromArgb(61, 214, 140),
            PowerProfileId.Quiet => Color.FromArgb(76, 154, 255),
            PowerProfileId.Entertainment => Color.FromArgb(245, 166, 35),
            PowerProfileId.Performance => Color.FromArgb(255, 92, 92),
            _ => Color.FromArgb(76, 154, 255),
        };

        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgBrush = new SolidBrush(Color.FromArgb(24, 29, 38));
            using var ringPen = new Pen(accent, 3.2f);
            g.FillEllipse(bgBrush, 2, 2, 28, 28);
            g.DrawArc(ringPen, 5, 5, 22, 22, 40, 280);

            using var dotBrush = new SolidBrush(accent);
            g.FillEllipse(dotBrush, 12, 12, 8, 8);
        }

        nint hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _currentIcon?.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(nint hIcon);
}
