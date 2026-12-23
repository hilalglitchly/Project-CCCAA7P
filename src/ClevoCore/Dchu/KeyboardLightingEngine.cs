using System.Diagnostics;
using System.Runtime.InteropServices;
using ClevoCore.Models;

namespace ClevoCore.Dchu;

/// <summary>
/// Lightweight software lighting engine for Clevo single-zone RGB keyboards (Kb_Type = 0x06).
/// Supports Static (0% CPU, timer stopped), Breathe, Rainbow (HSV cycle), and Ambient (screen color sync).
/// Never writes AppSettings per frame, never invokes NVAPI (anti-wake dGPU safe), and never captures the cursor.
/// </summary>
public sealed class KeyboardLightingEngine : IDisposable
{
    private const int SampleWidth = 32;
    private const int SampleHeight = 18;
    private const uint SrcCopy = 0x00CC0020; // Deliberately omits CAPTUREBLT so hardware cursor never flickers.
    private const int Halftone = 4;
    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;

    private readonly IDchuBackend _backend;
    private readonly object _sync = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private System.Threading.Timer? _timer;
    private int _tickInProgress;
    private bool _disposed;

    private KeyboardLightingMode _mode = KeyboardLightingMode.Static;
    private KeyboardEffectSpeed _speed = KeyboardEffectSpeed.Medium;
    private bool _pauseOnBattery = true;
    private bool _isOnAc = true;
    private bool _backlightEnabled;
    private bool _sessionLocked;
    private bool _suspended;

    private byte _baseR = 127;
    private byte _baseG;
    private byte _baseB = 200;

    private int _lastSentR = -1;
    private int _lastSentG = -1;
    private int _lastSentB = -1;

    private double _smoothR;
    private double _smoothG;
    private double _smoothB;
    private bool _ambientInitialized;

    // Reusable GDI resources for Ambient 32x18 downscale sampling (allocated lazily only while Ambient runs).
    private nint _memDc;
    private nint _dibBitmap;
    private nint _oldBitmap;
    private nint _dibBits;
    private readonly byte[] _pixelBuffer = new byte[SampleWidth * SampleHeight * 4];

    public KeyboardLightingEngine(IDchuBackend backend)
    {
        _backend = backend;
    }

    public bool IsAnimating
    {
        get
        {
            lock (_sync)
            {
                return _timer is not null;
            }
        }
    }

    public void Configure(
        KeyboardLightingMode mode,
        KeyboardEffectSpeed speed,
        bool pauseOnBattery,
        bool isOnAc,
        bool backlightEnabled,
        byte baseR,
        byte baseG,
        byte baseB)
    {
        lock (_sync)
        {
            if (_disposed) return;

            bool modeChanged = _mode != mode;
            _mode = mode;
            _speed = speed;
            _pauseOnBattery = pauseOnBattery;
            _isOnAc = isOnAc;
            _backlightEnabled = backlightEnabled;
            _baseR = baseR;
            _baseG = baseG;
            _baseB = baseB;

            if (modeChanged)
            {
                _ambientInitialized = false;
                _lastSentR = _lastSentG = _lastSentB = -1;
            }

            UpdateTimerLocked(restoreBaseIfStopping: true);
        }
    }

    public void SetBaseColor(byte r, byte g, byte b, bool backlightEnabled)
    {
        lock (_sync)
        {
            if (_disposed) return;
            _baseR = r;
            _baseG = g;
            _baseB = b;
            _backlightEnabled = backlightEnabled;
            _lastSentR = _lastSentG = _lastSentB = -1;
            UpdateTimerLocked(restoreBaseIfStopping: false);
        }
    }

    public void SetBacklightEnabled(bool enabled)
    {
        lock (_sync)
        {
            if (_disposed) return;
            _backlightEnabled = enabled;
            if (!enabled)
            {
                _ambientInitialized = false;
            }
            UpdateTimerLocked(restoreBaseIfStopping: false);
        }
    }

    public void SetPowerState(bool isOnAc)
    {
        lock (_sync)
        {
            if (_disposed || _isOnAc == isOnAc) return;
            _isOnAc = isOnAc;
            UpdateTimerLocked(restoreBaseIfStopping: true);
        }
    }

    public void SetSessionLocked(bool locked)
    {
        lock (_sync)
        {
            if (_disposed || _sessionLocked == locked) return;
            _sessionLocked = locked;
            UpdateTimerLocked(restoreBaseIfStopping: false);
        }
    }

    public void SetSuspended(bool suspended)
    {
        lock (_sync)
        {
            if (_disposed || _suspended == suspended) return;
            _suspended = suspended;
            UpdateTimerLocked(restoreBaseIfStopping: false);
        }
    }

    private bool ShouldAnimateLocked() =>
        !_disposed
        && _backend.IsAvailable
        && _mode != KeyboardLightingMode.Static
        && _backlightEnabled
        && !_sessionLocked
        && !_suspended
        && !(_pauseOnBattery && !_isOnAc);

    private void UpdateTimerLocked(bool restoreBaseIfStopping)
    {
        if (ShouldAnimateLocked())
        {
            int intervalMs = _mode == KeyboardLightingMode.Ambient ? 140 : 80;
            if (_mode != KeyboardLightingMode.Ambient)
            {
                ReleaseAmbientGdiLocked();
            }

            if (_timer is null)
            {
                _timer = new System.Threading.Timer(OnTick, null, 0, intervalMs);
            }
            else
            {
                _timer.Change(0, intervalMs);
            }
        }
        else
        {
            bool wasRunning = _timer is not null;
            _timer?.Dispose();
            _timer = null;
            ReleaseAmbientGdiLocked();

            if (wasRunning && restoreBaseIfStopping && _backlightEnabled && _backend.IsAvailable)
            {
                TrySendLiveColorLocked(_baseR, _baseG, _baseB, force: true);
            }
        }
    }

    private void OnTick(object? _)
    {
        if (Interlocked.Exchange(ref _tickInProgress, 1) == 1)
        {
            return;
        }

        try
        {
            KeyboardLightingMode mode;
            KeyboardEffectSpeed speed;
            byte baseR, baseG, baseB;
            double elapsedSec;

            lock (_sync)
            {
                if (!ShouldAnimateLocked())
                {
                    return;
                }
                mode = _mode;
                speed = _speed;
                baseR = _baseR;
                baseG = _baseG;
                baseB = _baseB;
                elapsedSec = _clock.Elapsed.TotalSeconds;
            }

            (byte r, byte g, byte b) next;
            switch (mode)
            {
                case KeyboardLightingMode.Breathe:
                {
                    double periodSec = speed switch
                    {
                        KeyboardEffectSpeed.Slow => 6.0,
                        KeyboardEffectSpeed.Fast => 1.8,
                        _ => 3.5,
                    };
                    double phase = (elapsedSec % periodSec) / periodSec;
                    next = ComputeBreatheColor(baseR, baseG, baseB, phase);
                    break;
                }
                case KeyboardLightingMode.Rainbow:
                {
                    double periodSec = speed switch
                    {
                        KeyboardEffectSpeed.Slow => 14.0,
                        KeyboardEffectSpeed.Fast => 4.0,
                        _ => 8.0,
                    };
                    double phase = (elapsedSec % periodSec) / periodSec;
                    next = ComputeRainbowColor(phase);
                    break;
                }
                case KeyboardLightingMode.Ambient:
                {
                    lock (_sync)
                    {
                        if (!ShouldAnimateLocked()) return;
                        if (!TrySamplePrimaryScreenLocked(out byte avgR, out byte avgG, out byte avgB))
                        {
                            return;
                        }
                        next = ProcessAmbientSample(
                            avgR, avgG, avgB,
                            ref _smoothR, ref _smoothG, ref _smoothB,
                            _ambientInitialized);
                        _ambientInitialized = true;
                        TrySendLiveColorLocked(next.r, next.g, next.b, force: false);
                        return;
                    }
                }
                default:
                    return;
            }

            lock (_sync)
            {
                if (!ShouldAnimateLocked()) return;
                TrySendLiveColorLocked(next.r, next.g, next.b, force: false);
            }
        }
        catch
        {
            // Keep background lighting timer resilient on transient EC or display transitions.
        }
        finally
        {
            Interlocked.Exchange(ref _tickInProgress, 0);
        }
    }

    private void TrySendLiveColorLocked(byte r, byte g, byte b, bool force)
    {
        if (!force && _lastSentR >= 0)
        {
            int diff = Math.Abs(r - _lastSentR) + Math.Abs(g - _lastSentG) + Math.Abs(b - _lastSentB);
            if (diff < 3)
            {
                return;
            }
        }

        _backend.SetKeyboardColorLive(r, g, b);
        _lastSentR = r;
        _lastSentG = g;
        _lastSentB = b;
    }

    private bool TrySamplePrimaryScreenLocked(out byte avgR, out byte avgG, out byte avgB)
    {
        avgR = avgG = avgB = 0;
        int screenW = GetSystemMetrics(SmCxScreen);
        int screenH = GetSystemMetrics(SmCyScreen);
        if (screenW <= 0 || screenH <= 0) return false;

        if (!EnsureAmbientGdiLocked()) return false;

        nint screenDc = GetDC(0);
        if (screenDc == 0) return false;
        try
        {
            if (!StretchBlt(_memDc, 0, 0, SampleWidth, SampleHeight, screenDc, 0, 0, screenW, screenH, SrcCopy))
            {
                return false;
            }
        }
        finally
        {
            ReleaseDC(0, screenDc);
        }

        Marshal.Copy(_dibBits, _pixelBuffer, 0, _pixelBuffer.Length);
        long sumR = 0, sumG = 0, sumB = 0;
        const int pixelCount = SampleWidth * SampleHeight;
        for (int i = 0; i < _pixelBuffer.Length; i += 4)
        {
            sumB += _pixelBuffer[i];
            sumG += _pixelBuffer[i + 1];
            sumR += _pixelBuffer[i + 2];
        }

        avgR = (byte)(sumR / pixelCount);
        avgG = (byte)(sumG / pixelCount);
        avgB = (byte)(sumB / pixelCount);
        return true;
    }

    private bool EnsureAmbientGdiLocked()
    {
        if (_memDc != 0 && _dibBitmap != 0 && _dibBits != 0)
        {
            return true;
        }

        nint screenDc = GetDC(0);
        if (screenDc == 0) return false;
        try
        {
            _memDc = CreateCompatibleDC(screenDc);
            if (_memDc == 0) return false;

            SetStretchBltMode(_memDc, Halftone);
            SetBrushOrgEx(_memDc, 0, 0, 0);

            var bmi = new BitmapInfoHeader
            {
                BiSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                BiWidth = SampleWidth,
                BiHeight = -SampleHeight, // Top-down DIB
                BiPlanes = 1,
                BiBitCount = 32,
                BiCompression = 0, // BI_RGB
            };

            _dibBitmap = CreateDIBSection(_memDc, in bmi, 0, out _dibBits, 0, 0);
            if (_dibBitmap == 0 || _dibBits == 0)
            {
                ReleaseAmbientGdiLocked();
                return false;
            }

            _oldBitmap = SelectObject(_memDc, _dibBitmap);
            return true;
        }
        finally
        {
            ReleaseDC(0, screenDc);
        }
    }

    private void ReleaseAmbientGdiLocked()
    {
        if (_memDc != 0 && _oldBitmap != 0)
        {
            SelectObject(_memDc, _oldBitmap);
            _oldBitmap = 0;
        }
        if (_dibBitmap != 0)
        {
            DeleteObject(_dibBitmap);
            _dibBitmap = 0;
        }
        if (_memDc != 0)
        {
            DeleteDC(_memDc);
            _memDc = 0;
        }
        _dibBits = 0;
    }

    /// <summary>
    /// Smooth cosine breathing curve scaling base RGB between 8% and 100%.
    /// </summary>
    public static (byte R, byte G, byte B) ComputeBreatheColor(byte baseR, byte baseG, byte baseB, double phase01)
    {
        double clampedPhase = phase01 - Math.Floor(phase01);
        double wave = 0.5 - 0.5 * Math.Cos(clampedPhase * 2.0 * Math.PI);
        double scale = 0.08 + 0.92 * wave;
        return (
            (byte)Math.Clamp((int)Math.Round(baseR * scale), 0, 255),
            (byte)Math.Clamp((int)Math.Round(baseG * scale), 0, 255),
            (byte)Math.Clamp((int)Math.Round(baseB * scale), 0, 255));
    }

    /// <summary>
    /// Smooth full-saturation HSV rainbow cycle across [0, 1).
    /// </summary>
    public static (byte R, byte G, byte B) ComputeRainbowColor(double phase01)
    {
        double clampedPhase = phase01 - Math.Floor(phase01);
        return HsvToRgb(clampedPhase * 360.0, 1.0, 1.0);
    }

    /// <summary>
    /// Enhances raw average screen RGB with mild saturation boost (~1.35x) and EMA smoothing for natural Ambient sync.
    /// </summary>
    public static (byte R, byte G, byte B) ProcessAmbientSample(
        byte avgR,
        byte avgG,
        byte avgB,
        ref double smoothR,
        ref double smoothG,
        ref double smoothB,
        bool initialized,
        double saturationBoost = 1.35,
        double emaAlpha = 0.35)
    {
        var (h, s, v) = RgbToHsv(avgR, avgG, avgB);
        double boostedS = Math.Clamp(s * saturationBoost, 0.0, 1.0);
        // Gentle gamma lift on midtones while letting very dark scenes dim naturally.
        double adjustedV = v <= 0.01 ? 0.0 : Math.Clamp(Math.Pow(v, 0.85), 0.0, 1.0);
        var (tr, tg, tb) = HsvToRgb(h, boostedS, adjustedV);

        if (!initialized)
        {
            smoothR = tr;
            smoothG = tg;
            smoothB = tb;
        }
        else
        {
            double a = Math.Clamp(emaAlpha, 0.05, 1.0);
            smoothR += (tr - smoothR) * a;
            smoothG += (tg - smoothG) * a;
            smoothB += (tb - smoothB) * a;
        }

        return (
            (byte)Math.Clamp((int)Math.Round(smoothR), 0, 255),
            (byte)Math.Clamp((int)Math.Round(smoothG), 0, 255),
            (byte)Math.Clamp((int)Math.Round(smoothB), 0, 255));
    }

    public static (byte R, byte G, byte B) HsvToRgb(double hueDeg, double sat, double val)
    {
        double h = ((hueDeg % 360.0) + 360.0) % 360.0;
        double s = Math.Clamp(sat, 0.0, 1.0);
        double v = Math.Clamp(val, 0.0, 1.0);

        double c = v * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = v - c;

        (double r1, double g1, double b1) = h switch
        {
            < 60.0 => (c, x, 0.0),
            < 120.0 => (x, c, 0.0),
            < 180.0 => (0.0, c, x),
            < 240.0 => (0.0, x, c),
            < 300.0 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };

        return (
            (byte)Math.Clamp((int)Math.Round((r1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp((int)Math.Round((g1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp((int)Math.Round((b1 + m) * 255.0), 0, 255));
    }

    public static (double HueDeg, double Sat, double Val) RgbToHsv(byte r, byte g, byte b)
    {
        double rf = r / 255.0;
        double gf = g / 255.0;
        double bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf));
        double min = Math.Min(rf, Math.Min(gf, bf));
        double delta = max - min;

        double h = 0.0;
        if (delta > 1e-6)
        {
            if (max == rf) h = 60.0 * (((gf - bf) / delta) % 6.0);
            else if (max == gf) h = 60.0 * (((bf - rf) / delta) + 2.0);
            else h = 60.0 * (((rf - gf) / delta) + 4.0);
            if (h < 0.0) h += 360.0;
        }

        double s = max <= 1e-6 ? 0.0 : delta / max;
        return (h, s, max);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            bool wasRunning = _timer is not null;
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
            ReleaseAmbientGdiLocked();

            if (wasRunning && _backlightEnabled && _backend.IsAvailable)
            {
                try
                {
                    _backend.SetKeyboardColorLive(_baseR, _baseG, _baseB);
                }
                catch
                {
                    // Never throw during app shutdown.
                }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint BiSize;
        public int BiWidth;
        public int BiHeight;
        public ushort BiPlanes;
        public ushort BiBitCount;
        public uint BiCompression;
        public uint BiSizeImage;
        public int BiXPelsPerMeter;
        public int BiYPelsPerMeter;
        public uint BiClrUsed;
        public uint BiClrImportant;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hWnd, nint hDc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(nint hdc, int mode);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetBrushOrgEx(nint hdc, int x, int y, nint lppt);

    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(
        nint hdc, in BitmapInfoHeader pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint hdc, nint h);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint ho);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StretchBlt(
        nint hdcDest, int xDest, int yDest, int wDest, int hDest,
        nint hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, uint rop);
}
