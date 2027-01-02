using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ClevoCore.Dchu;
using ClevoCore.Safety;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using FlowDirection = System.Windows.FlowDirection;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace ProjectCCCAA7P.Views;

/// <summary>
/// Interactive native WPF 4-point fan curve editor.
/// P0 (45°C anchor) and P3 (95°C/100% safety anchor) stay locked; P1 and P2 are draggable in both temp and duty
/// while FanSafetyGuard constraints (>=60°C floor 30%, >=88°C override zone) are visualized and enforced live.
/// </summary>
public sealed class FanCurveCanvas : FrameworkElement
{
    private const double MinTemp = 40.0;
    private const double MaxTemp = 100.0;
    private const double PadLeft = 32.0;
    private const double PadRight = 12.0;
    private const double PadTop = 14.0;
    private const double PadBottom = 22.0;

    private static readonly Brush DarkPlotBgBrush = Freeze(new SolidColorBrush(Color.FromRgb(11, 14, 19)));
    private static readonly Brush LightPlotBgBrush = Freeze(new SolidColorBrush(Color.FromRgb(233, 238, 245)));
    private static readonly Pen DarkPlotBorderPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(34, 42, 55))), 1));
    private static readonly Pen LightPlotBorderPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(203, 213, 225))), 1));
    private static readonly Pen DarkGridPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(65, 92, 108, 134))), 1));
    private static readonly Pen LightGridPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(90, 148, 163, 184))), 1));
    private static readonly Brush DarkAxisTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(125, 139, 159)));
    private static readonly Brush LightAxisTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(71, 85, 105)));
    private static readonly Brush FloorZoneBrush = Freeze(new SolidColorBrush(Color.FromArgb(26, 245, 158, 11)));
    private static readonly Pen FloorLinePen = Freeze(CreateDashedPen(Color.FromArgb(145, 217, 119, 6), 1));
    private static readonly Brush HotZoneBrush = Freeze(new SolidColorBrush(Color.FromArgb(32, 248, 113, 113)));
    private static readonly Pen HotLinePen = Freeze(CreateDashedPen(Color.FromArgb(170, 220, 38, 38), 1));
    private static readonly Pen DarkLiveTempPen = Freeze(CreateDashedPen(Color.FromArgb(190, 241, 245, 249), 1.2));
    private static readonly Pen LightLiveTempPen = Freeze(CreateDashedPen(Color.FromArgb(190, 15, 23, 42), 1.2));
    private static readonly Brush DarkNodeHaloBrush = Freeze(new SolidColorBrush(Color.FromRgb(14, 17, 22)));
    private static readonly Brush LightNodeHaloBrush = Freeze(new SolidColorBrush(Color.FromRgb(248, 250, 252)));
    private static readonly Brush DarkLabelBgBrush = Freeze(new SolidColorBrush(Color.FromArgb(235, 17, 21, 28)));
    private static readonly Brush LightLabelBgBrush = Freeze(new SolidColorBrush(Color.FromArgb(240, 255, 255, 255)));
    private static readonly Pen DarkLabelBorderPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(51, 63, 82))), 1));
    private static readonly Pen LightLabelBorderPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(203, 213, 225))), 1));
    private static readonly Brush DarkLabelTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(241, 245, 249)));
    private static readonly Brush LightLabelTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(15, 23, 42)));
    private static readonly Typeface AxisTypeface = new("Segoe UI Variable Text, Segoe UI");

    private FanCurvePoint[] _points = FanSafetyGuard.DefaultCpuCurve;
    private Color _accentColor = Color.FromRgb(76, 154, 255);
    private bool _isDark = true;
    private int _liveTempC;
    private int _dragIndex = -1;
    private int _hoverIndex = -1;

    private Brush PlotBgBrush => _isDark ? DarkPlotBgBrush : LightPlotBgBrush;
    private Pen PlotBorderPen => _isDark ? DarkPlotBorderPen : LightPlotBorderPen;
    private Pen GridPen => _isDark ? DarkGridPen : LightGridPen;
    private Brush AxisTextBrush => _isDark ? DarkAxisTextBrush : LightAxisTextBrush;
    private Pen LiveTempPen => _isDark ? DarkLiveTempPen : LightLiveTempPen;
    private Brush NodeHaloBrush => _isDark ? DarkNodeHaloBrush : LightNodeHaloBrush;
    private Brush LabelBgBrush => _isDark ? DarkLabelBgBrush : LightLabelBgBrush;
    private Pen LabelBorderPen => _isDark ? DarkLabelBorderPen : LightLabelBorderPen;
    private Brush LabelTextBrush => _isDark ? DarkLabelTextBrush : LightLabelTextBrush;

    public event Action<FanCurvePoint[]>? CurveChanged;

    public FanCurveCanvas()
    {
        ClipToBounds = true;
        SnapsToDevicePixels = true;
    }

    public FanCurvePoint[] Points => (FanCurvePoint[])_points.Clone();

    public void SetCurve(FanCurvePoint[] points, Color accentColor)
    {
        _points = FanSafetyGuard.SanitizeCurve(points);
        _accentColor = accentColor;
        _dragIndex = -1;
        InvalidateVisual();
    }

    public void SetLiveTemp(int tempC)
    {
        if (_liveTempC == tempC) return;
        _liveTempC = tempC;
        InvalidateVisual();
    }

    public void SetDarkTheme(bool isDark)
    {
        if (_isDark == isDark) return;
        _isDark = isDark;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        Rect plot = GetPlotRect();
        if (plot.Width <= 20 || plot.Height <= 20) return;

        // Background
        dc.DrawRoundedRectangle(PlotBgBrush, PlotBorderPen, plot, 6, 6);

        // Safety Zones: >=60°C <30% floor band & >=88°C override band
        double x60 = TempToX(FanSafetyGuard.MinimumFloorTempC, plot);
        double y30 = DutyToY(FanSafetyGuard.MinimumFloorDutyPercent, plot);
        dc.DrawRectangle(FloorZoneBrush, null, new Rect(x60, y30, plot.Right - x60, plot.Bottom - y30));
        dc.DrawLine(FloorLinePen, new Point(x60, y30), new Point(plot.Right, y30));

        double x88 = TempToX(FanSafetyGuard.ThermalOverrideTempC, plot);
        dc.DrawRectangle(HotZoneBrush, null, new Rect(x88, plot.Top, plot.Right - x88, plot.Height));
        dc.DrawLine(HotLinePen, new Point(x88, plot.Top), new Point(x88, plot.Bottom));

        // Grid & axis labels
        foreach (int duty in new[] { 0, 30, 60, 100 })
        {
            double y = DutyToY(duty, plot);
            if (duty is > 0 and < 100)
            {
                dc.DrawLine(GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            }
            DrawLabel(dc, $"{duty}%", new Point(2, y - 6.5), AxisTextBrush, 9.5);
        }

        foreach (int temp in new[] { 40, 60, 80, 100 })
        {
            double x = TempToX(temp, plot);
            if (temp is > 40 and < 100)
            {
                dc.DrawLine(GridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            }
            DrawLabel(dc, $"{temp}°", new Point(x - 10, plot.Bottom + 4), AxisTextBrush, 9.5);
        }

        // Live temperature marker
        if (_liveTempC is >= 30 and <= 110)
        {
            double lx = TempToX(Math.Clamp(_liveTempC, MinTemp, MaxTemp), plot);
            dc.DrawLine(LiveTempPen, new Point(lx, plot.Top), new Point(lx, plot.Bottom));
        }

        // Compute screen points
        var screenPts = new Point[_points.Length];
        for (int i = 0; i < _points.Length; i++)
        {
            screenPts[i] = new Point(TempToX(_points[i].TempC, plot), DutyToY(_points[i].DutyPercent, plot));
        }

        // Filled smooth vertical gradient area under curve
        var area = new StreamGeometry();
        using (StreamGeometryContext ctx = area.Open())
        {
            ctx.BeginFigure(new Point(screenPts[0].X, plot.Bottom), isFilled: true, isClosed: true);
            ctx.PolyLineTo(screenPts, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(new Point(screenPts[^1].X, plot.Bottom), isStroked: false, isSmoothJoin: false);
        }
        area.Freeze();
        var areaBrush = Freeze(new LinearGradientBrush(
            Color.FromArgb(72, _accentColor.R, _accentColor.G, _accentColor.B),
            Color.FromArgb(6, _accentColor.R, _accentColor.G, _accentColor.B),
            new Point(0.5, 0),
            new Point(0.5, 1)));
        dc.DrawGeometry(areaBrush, null, area);

        // Curve polyline
        var accentBrush = Freeze(new SolidColorBrush(_accentColor));
        var curvePen = Freeze(new Pen(accentBrush, 2.2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        for (int i = 0; i < screenPts.Length - 1; i++)
        {
            dc.DrawLine(curvePen, screenPts[i], screenPts[i + 1]);
        }

        // Nodes: P0 & P3 locked anchors; P1 & P2 draggable
        var lockedPen = Freeze(new Pen(AxisTextBrush, 1.5));
        var activeRingPen = Freeze(new Pen(Brushes.White, 1.8));
        var idleRingPen = Freeze(new Pen(Brushes.White, 1.1));
        for (int i = 0; i < screenPts.Length; i++)
        {
            bool editable = i is 1 or 2;
            if (!editable)
            {
                dc.DrawEllipse(NodeHaloBrush, lockedPen, screenPts[i], 3.8, 3.8);
                continue;
            }

            bool active = i == _dragIndex || i == _hoverIndex;
            double r = active ? 6.8 : 5.4;
            dc.DrawEllipse(NodeHaloBrush, null, screenPts[i], r + 2, r + 2);
            dc.DrawEllipse(accentBrush, active ? activeRingPen : idleRingPen, screenPts[i], r, r);

            // Compact coordinate pill above editable nodes
            string tag = $"{_points[i].TempC}° / {_points[i].DutyPercent}%";
            double tx = Math.Clamp(screenPts[i].X - 27, plot.Left + 3, plot.Right - 60);
            double ty = Math.Max(plot.Top + 3, screenPts[i].Y - 24);
            dc.DrawRoundedRectangle(LabelBgBrush, LabelBorderPen, new Rect(tx - 4, ty - 1.5, 58, 16), 4, 4);
            DrawLabel(dc, tag, new Point(tx, ty), LabelTextBrush, 9.5);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        int hit = HitTestEditableNode(e.GetPosition(this));
        if (hit >= 0)
        {
            _dragIndex = hit;
            CaptureMouse();
            Cursor = Cursors.Hand;
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point pos = e.GetPosition(this);

        if (_dragIndex is 1 or 2 && IsMouseCaptured)
        {
            Rect plot = GetPlotRect();
            int rawTemp = (int)Math.Round(XToTemp(pos.X, plot));
            int rawDuty = (int)Math.Round(YToDuty(pos.Y, plot));

            var updated = (FanCurvePoint[])_points.Clone();
            if (_dragIndex == 1)
            {
                int t = Math.Clamp(rawTemp, updated[0].TempC + 5, updated[2].TempC - 5);
                int d = Math.Clamp(rawDuty, updated[0].DutyPercent, updated[2].DutyPercent);
                updated[1] = new FanCurvePoint(t, d);
            }
            else
            {
                int t = Math.Clamp(rawTemp, updated[1].TempC + 5, 90);
                int d = Math.Clamp(rawDuty, updated[1].DutyPercent, 100);
                updated[2] = new FanCurvePoint(t, d);
            }

            _points = FanSafetyGuard.SanitizeCurve(updated);
            InvalidateVisual();
            CurveChanged?.Invoke(Points);
            return;
        }

        int hover = HitTestEditableNode(pos);
        if (hover != _hoverIndex)
        {
            _hoverIndex = hover;
            Cursor = hover >= 0 ? Cursors.Hand : Cursors.Arrow;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragIndex >= 0)
        {
            _dragIndex = -1;
            ReleaseMouseCapture();
            Cursor = Cursors.Arrow;
            InvalidateVisual();
            e.Handled = true;
        }
    }

    private int HitTestEditableNode(Point pos)
    {
        Rect plot = GetPlotRect();
        for (int i = 1; i <= 2; i++)
        {
            var node = new Point(TempToX(_points[i].TempC, plot), DutyToY(_points[i].DutyPercent, plot));
            if ((pos - node).Length <= 14.0)
            {
                return i;
            }
        }
        return -1;
    }

    private Rect GetPlotRect() => new(
        PadLeft,
        PadTop,
        Math.Max(0, ActualWidth - PadLeft - PadRight),
        Math.Max(0, ActualHeight - PadTop - PadBottom));

    private static double TempToX(double temp, Rect plot) =>
        plot.Left + ((temp - MinTemp) / (MaxTemp - MinTemp)) * plot.Width;

    private static double DutyToY(double duty, Rect plot) =>
        plot.Bottom - (duty / 100.0) * plot.Height;

    private static double XToTemp(double x, Rect plot) =>
        MinTemp + Math.Clamp((x - plot.Left) / plot.Width, 0, 1) * (MaxTemp - MinTemp);

    private static double YToDuty(double y, Rect plot) =>
        Math.Clamp((plot.Bottom - y) / plot.Height, 0, 1) * 100.0;

    private void DrawLabel(DrawingContext dc, string text, Point origin, Brush brush, double fontSize)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, AxisTypeface, fontSize, brush, dpi);
        dc.DrawText(ft, origin);
    }

    private static Pen CreateDashedPen(Color color, double thickness)
    {
        var pen = new Pen(Freeze(new SolidColorBrush(color)), thickness)
        {
            DashStyle = new DashStyle([3, 3], 0),
        };
        return pen;
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
