using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ClevoCore.Models;
using Color = System.Windows.Media.Color;

namespace ProjectCCCAA7P.Views;

/// <summary>
/// Click-through, non-activating minimal OSD pill so profile hotkeys never steal focus from games.
/// </summary>
public partial class OsdWindow : Window
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExNoActivate = 0x08000000L;

    private readonly DispatcherTimer _hideTimer;

    public OsdWindow()
    {
        InitializeComponent();
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            Hide();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint hwnd = new WindowInteropHelper(this).Handle;
        nint exStyle = GetWindowLongPtr(hwnd, GwlExStyle);
        SetWindowLongPtr(hwnd, GwlExStyle, new nint(exStyle.ToInt64() | WsExTransparent | WsExToolWindow | WsExNoActivate));
    }

    public void ShowProfile(PowerProfileId profile, string detail)
    {
        Color accent = profile switch
        {
            PowerProfileId.PowerSaving => Color.FromRgb(61, 214, 140),
            PowerProfileId.Quiet => Color.FromRgb(76, 154, 255),
            PowerProfileId.Entertainment => Color.FromRgb(245, 166, 35),
            PowerProfileId.Performance => Color.FromRgb(255, 92, 92),
            _ => Color.FromRgb(76, 154, 255),
        };
        ShowMessage(AppConfig.GetDisplayName(profile), detail, accent);
    }

    public void ShowMessage(string title, string detail, Color accent)
    {
        TitleText.Text = title;
        DetailText.Text = detail;
        AccentDot.Fill = new SolidColorBrush(accent);

        if (!IsVisible)
        {
            Show();
        }
        UpdateLayout();

        Rect wa = SystemParameters.WorkArea;
        Left = wa.Left + (wa.Width - ActualWidth) / 2.0;
        Top = wa.Bottom - ActualHeight - 44;

        _hideTimer.Stop();
        _hideTimer.Start();
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);
}
