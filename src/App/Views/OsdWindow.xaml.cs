using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ClevoCore.Models;
using Color = System.Windows.Media.Color;

namespace ProjectCCCAA7P.Views;

/// <summary>
/// Click-through, non-activating minimal OSD pill so profile/Fn hotkeys never steal focus from games.
/// </summary>
public partial class OsdWindow : Window
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExNoActivate = 0x08000000L;

    private static readonly CubicEase EaseOut = CreateEase(EasingMode.EaseOut);
    private static readonly CubicEase EaseIn = CreateEase(EasingMode.EaseIn);

    private readonly DispatcherTimer _hideTimer;
    private int _showSequence;

    public OsdWindow()
    {
        InitializeComponent();
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            FadeOutAndHide(_showSequence);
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
            PowerProfileId.PowerSaving => Color.FromRgb(52, 211, 153),
            PowerProfileId.Quiet => Color.FromRgb(76, 154, 255),
            PowerProfileId.Entertainment => Color.FromRgb(245, 158, 11),
            PowerProfileId.Performance => Color.FromRgb(248, 113, 113),
            _ => Color.FromRgb(76, 154, 255),
        };
        ShowMessage(AppConfig.GetDisplayName(profile), detail, accent);
    }

    public void ShowMessage(string title, string detail, Color accent)
    {
        int seq = ++_showSequence;
        TitleText.Text = title;
        DetailText.Text = detail;

        var dotBrush = new SolidColorBrush(accent);
        dotBrush.Freeze();
        var ringBg = new SolidColorBrush(Color.FromArgb(38, accent.R, accent.G, accent.B));
        ringBg.Freeze();
        var ringBorder = new SolidColorBrush(Color.FromArgb(110, accent.R, accent.G, accent.B));
        ringBorder.Freeze();
        AccentDot.Fill = dotBrush;
        AccentRing.Background = ringBg;
        AccentRing.BorderBrush = ringBorder;

        if (!IsVisible)
        {
            Opacity = 0;
            Show();
        }
        UpdateLayout();

        Rect wa = SystemParameters.WorkArea;
        Left = wa.Left + (wa.Width - ActualWidth) / 2.0;
        Top = wa.Bottom - ActualHeight - 34;

        if (SystemParameters.ClientAreaAnimation)
        {
            var fadeIn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120)) { EasingFunction = EaseOut };
            BeginAnimation(OpacityProperty, fadeIn, HandoffBehavior.SnapshotAndReplace);
        }
        else
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = 1.0;
        }

        _hideTimer.Stop();
        _hideTimer.Start();
        _ = seq;
    }

    private void FadeOutAndHide(int expectedSeq)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            if (_showSequence == expectedSeq) Hide();
            return;
        }

        var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(95)) { EasingFunction = EaseIn };
        fadeOut.Completed += (_, _) =>
        {
            if (_showSequence == expectedSeq)
            {
                Hide();
            }
        };
        BeginAnimation(OpacityProperty, fadeOut, HandoffBehavior.SnapshotAndReplace);
    }

    private static CubicEase CreateEase(EasingMode mode)
    {
        var ease = new CubicEase { EasingMode = mode };
        ease.Freeze();
        return ease;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);
}
