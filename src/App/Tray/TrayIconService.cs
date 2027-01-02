using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using ClevoCore.Dchu;
using ClevoCore.Models;
using Forms = System.Windows.Forms;

namespace ProjectCCCAA7P.Tray;

internal sealed class TrayIconService : IDisposable
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRoundSmall = 3;

    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Dictionary<PowerProfileId, Forms.ToolStripMenuItem> _profileItems = new();
    private readonly Forms.ToolStripMenuItem _fanMenu;
    private readonly Dictionary<FanMode, Forms.ToolStripMenuItem> _fanItems = new();
    private readonly Font _menuFont = new("Segoe UI", 9.5f, FontStyle.Regular);
    private readonly Font _menuBoldFont = new("Segoe UI", 9.5f, FontStyle.Bold);
    private AppTheme _theme = AppTheme.Dark;
    private Icon? _currentIcon;
    private PowerProfileId? _lastIconProfile;
    private bool _disposed;

    public event Action? TogglePopupRequested;
    public event Action<PowerProfileId>? ProfileSelected;
    public event Action<FanMode>? FanModeSelected;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _menu = new Forms.ContextMenuStrip
        {
            ShowImageMargin = true,
            ShowCheckMargin = false,
            Font = _menuFont,
            Padding = new Forms.Padding(4, 5, 4, 5),
        };
        _menu.Opening += (_, _) => ApplyDwmStyle(_menu);

        var openItem = CreateItem("Open CCCAA7P", bold: true);
        openItem.Click += (_, _) => TogglePopupRequested?.Invoke();
        _menu.Items.Add(openItem);
        _menu.Items.Add(new Forms.ToolStripSeparator());

        foreach (PowerProfileId id in Enum.GetValues<PowerProfileId>())
        {
            var item = CreateItem(AppConfig.GetDisplayName(id));
            item.Tag = id;
            item.Click += (_, _) => ProfileSelected?.Invoke(id);
            _profileItems[id] = item;
            _menu.Items.Add(item);
        }

        _menu.Items.Add(new Forms.ToolStripSeparator());
        _fanMenu = CreateItem("Fan");
        if (_fanMenu.DropDown is Forms.ToolStripDropDownMenu fanDrop)
        {
            fanDrop.ShowImageMargin = true;
            fanDrop.ShowCheckMargin = false;
            fanDrop.Font = _menuFont;
            fanDrop.Padding = new Forms.Padding(4, 5, 4, 5);
            fanDrop.Opening += (_, _) => ApplyDwmStyle(fanDrop);
        }
        foreach (FanMode mode in Enum.GetValues<FanMode>())
        {
            var fanItem = CreateItem(mode.ToString());
            fanItem.Click += (_, _) => FanModeSelected?.Invoke(mode);
            _fanItems[mode] = fanItem;
            _fanMenu.DropDownItems.Add(fanItem);
        }
        _menu.Items.Add(_fanMenu);

        _menu.Items.Add(new Forms.ToolStripSeparator());
        var exitItem = CreateItem("Quit");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();
        _menu.Items.Add(exitItem);

        SetTheme(AppTheme.Dark);

        _notifyIcon = new Forms.NotifyIcon
        {
            Visible = true,
            ContextMenuStrip = _menu,
            Text = "CCCAA7P",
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

    public void SetTheme(AppTheme theme)
    {
        if (_disposed) return;
        _theme = theme;
        var renderer = new ThemedMenuRenderer(theme);
        _menu.Renderer = renderer;
        _menu.BackColor = renderer.BgRoot;
        _menu.ForeColor = renderer.TextPrimary;
        if (_fanMenu.DropDown is Forms.ToolStripDropDownMenu fanDrop)
        {
            fanDrop.Renderer = renderer;
            fanDrop.BackColor = renderer.BgRoot;
            fanDrop.ForeColor = renderer.TextPrimary;
            ApplyDwmStyle(fanDrop);
        }
        ApplyDwmStyle(_menu);
    }

    public void SetFanMenuEnabled(bool enabled)
    {
        if (_disposed) return;
        _fanMenu.Enabled = enabled;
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

        foreach (var (mode, item) in _fanItems)
        {
            item.Checked = mode == fanMode;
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

    private Forms.ToolStripMenuItem CreateItem(string text, bool bold = false) => new(text)
    {
        Font = bold ? _menuBoldFont : _menuFont,
        Padding = new Forms.Padding(2, 4, 12, 4),
    };

    private void ApplyDwmStyle(Forms.ToolStripDropDown dropDown)
    {
        if (!dropDown.IsHandleCreated) return;
        try
        {
            nint hwnd = dropDown.Handle;
            int dark = _theme == AppTheme.Dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
            int corner = DwmwcpRoundSmall;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
        }
        catch
        {
            // Ignore on older Windows builds that do not expose Win11 DWM corner attributes.
        }
    }

    private static Color GetProfileAccent(PowerProfileId profile, bool light) => profile switch
    {
        PowerProfileId.PowerSaving => light ? Color.FromArgb(5, 150, 105) : Color.FromArgb(52, 211, 153),
        PowerProfileId.Quiet => light ? Color.FromArgb(37, 99, 235) : Color.FromArgb(76, 154, 255),
        PowerProfileId.Entertainment => light ? Color.FromArgb(217, 119, 6) : Color.FromArgb(245, 158, 11),
        PowerProfileId.Performance => light ? Color.FromArgb(220, 38, 38) : Color.FromArgb(248, 113, 113),
        _ => light ? Color.FromArgb(37, 99, 235) : Color.FromArgb(76, 154, 255),
    };

    private static Icon CreateProfileIcon(PowerProfileId profile)
    {
        Color accent = GetProfileAccent(profile, light: false);

        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgBrush = new SolidBrush(Color.FromArgb(20, 25, 34));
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
        _menuFont.Dispose();
        _menuBoldFont.Dispose();
        _currentIcon?.Dispose();
    }

    private sealed class ThemedMenuRenderer : Forms.ToolStripProfessionalRenderer
    {
        private readonly bool _light;

        public Color BgRoot { get; }
        public Color BgHover { get; }
        public Color Border { get; }
        public Color Separator { get; }
        public Color TextPrimary { get; }
        public Color TextMuted { get; }
        public Color Accent { get; }

        public ThemedMenuRenderer(AppTheme theme)
        {
            _light = theme == AppTheme.Light;
            RoundedEdges = false;
            BgRoot = _light ? Color.FromArgb(0xF8, 0xFA, 0xFC) : Color.FromArgb(0x0E, 0x11, 0x16);
            BgHover = _light ? Color.FromArgb(0xE2, 0xE8, 0xF0) : Color.FromArgb(0x1C, 0x23, 0x2E);
            Border = _light ? Color.FromArgb(0xCB, 0xD5, 0xE1) : Color.FromArgb(0x2A, 0x33, 0x42);
            Separator = _light ? Color.FromArgb(0xDC, 0xE3, 0xEC) : Color.FromArgb(0x22, 0x2A, 0x37);
            TextPrimary = _light ? Color.FromArgb(0x0F, 0x17, 0x2A) : Color.FromArgb(0xF1, 0xF5, 0xF9);
            TextMuted = _light ? Color.FromArgb(0x64, 0x74, 0x8B) : Color.FromArgb(0x7D, 0x8B, 0x9F);
            Accent = _light ? Color.FromArgb(0x25, 0x63, 0xEB) : Color.FromArgb(0x4C, 0x9A, 0xFF);
        }

        protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e)
        {
            using var bg = new SolidBrush(BgRoot);
            e.Graphics.FillRectangle(bg, e.AffectedBounds);
        }

        protected override void OnRenderImageMargin(Forms.ToolStripRenderEventArgs e)
        {
            using var bg = new SolidBrush(BgRoot);
            e.Graphics.FillRectangle(bg, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
        {
            var rect = new Rectangle(0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
            using var pen = new Pen(Border, 1f);
            e.Graphics.DrawRectangle(pen, rect);
        }

        protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Enabled || !e.Item.Selected) return;

            var rect = new Rectangle(3, 1, e.Item.Bounds.Width - 6, e.Item.Bounds.Height - 2);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = RoundedRect(rect, 5);
            using var fill = new SolidBrush(BgHover);
            e.Graphics.FillPath(fill, path);
        }

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? TextPrimary : TextMuted;
            e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
        {
            Color dotColor = e.Item.Tag is PowerProfileId profile
                ? GetProfileAccent(profile, _light)
                : Accent;

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int cx = e.ImageRectangle.Left + e.ImageRectangle.Width / 2;
            int cy = e.ImageRectangle.Top + e.ImageRectangle.Height / 2;
            using var halo = new SolidBrush(Color.FromArgb(42, dotColor));
            using var dot = new SolidBrush(dotColor);
            e.Graphics.FillEllipse(halo, cx - 6, cy - 6, 12, 12);
            e.Graphics.FillEllipse(dot, cx - 3, cy - 3, 6, 6);
        }

        protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using var pen = new Pen(Separator, 1f);
            e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
        }

        protected override void OnRenderArrow(Forms.ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item?.Enabled == true ? TextMuted : Separator;
            base.OnRenderArrow(e);
        }

        private static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(nint hIcon);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);
}
