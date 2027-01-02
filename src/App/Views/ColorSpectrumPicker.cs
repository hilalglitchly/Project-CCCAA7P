using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClevoCore.Dchu;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace ProjectCCCAA7P.Views;

/// <summary>
/// Compact native WPF Hue/Saturation spectrum box + Brightness (Value) bar for single-zone RGB keyboard lighting.
/// Zero third-party dependencies; caches its 180x60 spectrum bitmap so dragging is smooth and allocation-free.
/// </summary>
public sealed class ColorSpectrumPicker : FrameworkElement
{
    private const double ValueBarHeight = 14;
    private const double SectionGap = 7;
    private const double MinValue = 0.15;

    private static readonly WriteableBitmap CachedSpectrum = BuildSpectrumBitmap(180, 60);
    private static readonly Pen DarkBorderPen = FreezePen(Color.FromRgb(34, 42, 55), 1.0);
    private static readonly Pen LightBorderPen = FreezePen(Color.FromRgb(203, 213, 225), 1.0);
    private static readonly Pen ReticleOuterPen = FreezePen(Color.FromRgb(11, 14, 19), 2.4);
    private static readonly Pen ReticleInnerPen = FreezePen(Colors.White, 1.5);

    private double _hueDeg = 278.0;
    private double _sat = 1.0;
    private double _val = 0.78;
    private bool _isDark = true;
    private DragMode _drag = DragMode.None;

    private Pen BorderPen => _isDark ? DarkBorderPen : LightBorderPen;

    public void SetDarkTheme(bool isDark)
    {
        if (_isDark == isDark) return;
        _isDark = isDark;
        InvalidateVisual();
    }

    private enum DragMode { None, Spectrum, ValueBar }

    public event Action<byte, byte, byte>? ColorPreviewChanged;
    public event Action<byte, byte, byte>? ColorCommitted;

    public ColorSpectrumPicker()
    {
        Cursor = System.Windows.Input.Cursors.Cross;
        ClipToBounds = true;
    }

    public void SetColor(byte r, byte g, byte b)
    {
        var (h, s, v) = KeyboardLightingEngine.RgbToHsv(r, g, b);
        if (s > 0.01) _hueDeg = h;
        _sat = s;
        _val = Math.Clamp(v, MinValue, 1.0);
        InvalidateVisual();
    }

    private Rect GetSpectrumRect()
    {
        double w = Math.Max(1, ActualWidth);
        double specH = Math.Max(20, ActualHeight - ValueBarHeight - SectionGap);
        return new Rect(0, 0, w, specH);
    }

    private Rect GetValueBarRect()
    {
        double w = Math.Max(1, ActualWidth);
        double y = Math.Max(24, ActualHeight - ValueBarHeight);
        return new Rect(0, y, w, ValueBarHeight);
    }

    protected override void OnRender(DrawingContext dc)
    {
        Rect spec = GetSpectrumRect();
        Rect valBar = GetValueBarRect();

        // 1. Hue x Saturation spectrum box (modulated slightly by current Value for honest preview)
        dc.PushClip(new RectangleGeometry(spec, 5, 5));
        dc.DrawImage(CachedSpectrum, spec);
        if (_val < 0.99)
        {
            byte dimAlpha = (byte)Math.Clamp((int)Math.Round((1.0 - _val) * 215.0), 0, 215);
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(dimAlpha, 0, 0, 0)), null, spec);
        }
        dc.Pop();
        dc.DrawRoundedRectangle(null, BorderPen, spec, 5, 5);

        // Crosshair indicator on spectrum
        double cx = spec.Left + (_hueDeg / 360.0) * spec.Width;
        double cy = spec.Top + (1.0 - _sat) * spec.Height;
        dc.DrawEllipse(null, ReticleOuterPen, new Point(cx, cy), 5.5, 5.5);
        dc.DrawEllipse(null, ReticleInnerPen, new Point(cx, cy), 4.5, 4.5);

        // 2. Brightness / Tone bar (MinValue -> 1.0 of current Hue/Sat)
        var (dr, dg, db) = KeyboardLightingEngine.HsvToRgb(_hueDeg, _sat, MinValue);
        var (fr, fg, fb) = KeyboardLightingEngine.HsvToRgb(_hueDeg, _sat, 1.0);
        var valBrush = new LinearGradientBrush(
            Color.FromRgb(dr, dg, db),
            Color.FromRgb(fr, fg, fb),
            new Point(0, 0.5),
            new Point(1, 0.5));
        dc.DrawRoundedRectangle(valBrush, BorderPen, valBar, 4, 4);

        double valNorm = (_val - MinValue) / (1.0 - MinValue);
        double vx = valBar.Left + Math.Clamp(valNorm, 0, 1) * valBar.Width;
        double vy = valBar.Top + valBar.Height * 0.5;
        dc.DrawEllipse(null, ReticleOuterPen, new Point(vx, vy), 5.0, 5.0);
        dc.DrawEllipse(null, ReticleInnerPen, new Point(vx, vy), 4.0, 4.0);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Point pos = e.GetPosition(this);
        Rect valBar = GetValueBarRect();
        _drag = pos.Y >= valBar.Top - 3 ? DragMode.ValueBar : DragMode.Spectrum;
        CaptureMouse();
        UpdateFromPoint(pos, commit: false);
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag == DragMode.None || e.LeftButton != MouseButtonState.Pressed) return;
        UpdateFromPoint(e.GetPosition(this), commit: false);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_drag == DragMode.None) return;
        UpdateFromPoint(e.GetPosition(this), commit: true);
        _drag = DragMode.None;
        ReleaseMouseCapture();
    }

    private void UpdateFromPoint(Point pos, bool commit)
    {
        if (_drag == DragMode.Spectrum)
        {
            Rect spec = GetSpectrumRect();
            double nx = Math.Clamp((pos.X - spec.Left) / spec.Width, 0.0, 1.0);
            double ny = Math.Clamp((pos.Y - spec.Top) / spec.Height, 0.0, 1.0);
            _hueDeg = nx * 360.0;
            _sat = 1.0 - ny;
        }
        else if (_drag == DragMode.ValueBar)
        {
            Rect valBar = GetValueBarRect();
            double nx = Math.Clamp((pos.X - valBar.Left) / valBar.Width, 0.0, 1.0);
            _val = MinValue + nx * (1.0 - MinValue);
        }

        InvalidateVisual();
        var (r, g, b) = KeyboardLightingEngine.HsvToRgb(_hueDeg, _sat, _val);
        if (commit)
        {
            ColorCommitted?.Invoke(r, g, b);
        }
        else
        {
            ColorPreviewChanged?.Invoke(r, g, b);
        }
    }

    private static WriteableBitmap BuildSpectrumBitmap(int width, int height)
    {
        var wb = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        byte[] pixels = new byte[width * height * 4];

        for (int y = 0; y < height; y++)
        {
            double sat = 1.0 - (double)y / Math.Max(1, height - 1);
            for (int x = 0; x < width; x++)
            {
                double hue = (double)x / Math.Max(1, width - 1) * 360.0;
                var (r, g, b) = KeyboardLightingEngine.HsvToRgb(hue, sat, 1.0);
                int idx = (y * width + x) * 4;
                pixels[idx] = b;
                pixels[idx + 1] = g;
                pixels[idx + 2] = r;
                pixels[idx + 3] = 255;
            }
        }

        wb.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
        wb.Freeze();
        return wb;
    }

    private static Pen FreezePen(Color color, double thickness)
    {
        Brush brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }
}
