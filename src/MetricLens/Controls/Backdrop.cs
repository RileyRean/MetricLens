using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MetricLens.Viewer
{
    // From RogControl (Views/Backdrop.cs), so both programs look alike.
    // The window background: a halftone dot pattern in greys with a slight red tint in places, darker towards the lower
    // corners. Drawn at the screen's real pixel size (sharp dots at any scaling) on a background thread, again after the
    // window was resized or moved to a display with other scaling. Dot and cloud size follow the window size, so the look
    // stays the same from a small window to a maximised 2560 x 1600 screen. Tune it with the constants below.
    public sealed class Backdrop : Image
    {
        // Sizes for a window of about 1100 x 740 DIP. They grow and shrink with the window (and so with the display it is
        // maximised on), between 0.8x and 1.7x, so the picture keeps the same look on a small window and a big screen.
        const double BasePitch = 5.0;        // DIP between dot centres
        const double BaseNoiseScale = 900.0; // DIP per noise unit (size of the clouds)
        const double BaseDiagonal = 1330.0;  // DIP diagonal the base sizes are made for
        static readonly double[] Base = { 0x10, 0x10, 0x12 };
        static readonly double[] GreyLow = { 0x22, 0x22, 0x26 };
        static readonly double[] GreyHigh = { 0x5C, 0x5C, 0x64 };
        static readonly double[] Red = { 0x8C, 0x2A, 0x32 };
        // The light theme: the same pattern as soft grey dots on an off-white page, with a faint rose tint.
        static readonly double[] LightBase = { 0xF2, 0xF2, 0xF4 };
        static readonly double[] LightGreyLow = { 0xE8, 0xE8, 0xEC };
        static readonly double[] LightGreyHigh = { 0xC2, 0xC3, 0xCB };
        static readonly double[] LightRed = { 0xE6, 0xB4, 0xB9 };

        readonly DispatcherTimer _wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        int _generation;

        public Backdrop()
        {
            Stretch = Stretch.Fill;
            IsHitTestVisible = false;
            Focusable = false;
            _wait.Tick += (s, a) => { _wait.Stop(); Render(); };
            SizeChanged += (s, a) => { _wait.Stop(); _wait.Start(); };
            DpiChanged += (s, a) => { _wait.Stop(); _wait.Start(); };
            // Only while shown: a static event would keep a closed window (and its runs) in memory.
            Loaded += (s, a) => { SystemParameters.StaticPropertyChanged -= OnSystem; SystemParameters.StaticPropertyChanged += OnSystem; };
            Unloaded += (s, a) => SystemParameters.StaticPropertyChanged -= OnSystem;
        }

        void OnSystem(object sender, System.ComponentModel.PropertyChangedEventArgs a)
        {
            if (a.PropertyName == "HighContrast") Dispatcher.BeginInvoke(new Action(Render));
        }

        // The colour behind the dots, for the window's own background.
        public static Color BaseColor { get { var b = Theme.IsLight ? LightBase : Base; return Color.FromRgb((byte)b[0], (byte)b[1], (byte)b[2]); } }

        void Render()
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 1 || h < 1) return;
            var dpi = VisualTreeHelper.GetDpi(this);
            double scale = Math.Max(0.5, dpi.DpiScaleX);
            int pw = Math.Min(8192, (int)Math.Ceiling(w * scale)), ph = Math.Min(8192, (int)Math.Ceiling(h * scale));
            // Plain background for Windows' high-contrast themes.
            if (SystemParameters.HighContrast) { Source = null; return; }
            double k = Math.Max(0.8, Math.Min(1.7, Math.Sqrt(w * w + h * h) / BaseDiagonal));
            double pitch = BasePitch * k, noiseScale = BaseNoiseScale * k;
            int gen = Interlocked.Increment(ref _generation);
            bool lightTheme = Theme.IsLight;
            Task.Run(() => Pixels(pw, ph, scale, pitch, noiseScale, lightTheme)).ContinueWith(t =>
            {
                if (t.IsFaulted || gen != Volatile.Read(ref _generation)) return;
                try
                {
                    var bmp = new WriteableBitmap(pw, ph, 96 * scale, 96 * scale, PixelFormats.Bgr32, null);
                    bmp.WritePixels(new Int32Rect(0, 0, pw, ph), t.Result, pw * 4, 0);
                    bmp.Freeze();
                    Source = bmp;
                }
                catch (Exception ex) { Log.Info("Background not drawn: " + ex.Message); }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        // ---------- the pattern ----------

        static double Hash(uint ix, uint iy, uint seed)
        {
            unchecked
            {
                uint h = ix * 374761393u + iy * 668265263u + seed * 2246822519u;
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return h / 4294967296.0;
            }
        }

        static double Smooth(double t) { return t * t * (3 - 2 * t); }

        static double ValueNoise(double x, double y, uint seed)
        {
            double fx0 = Math.Floor(x), fy0 = Math.Floor(y);
            uint ix = (uint)(long)fx0, iy = (uint)(long)fy0;
            double fx = Smooth(x - fx0), fy = Smooth(y - fy0);
            double a = Hash(ix, iy, seed), b = Hash(ix + 1, iy, seed), c = Hash(ix, iy + 1, seed), d = Hash(ix + 1, iy + 1, seed);
            double top = a + (b - a) * fx, bottom = c + (d - c) * fx;
            return top + (bottom - top) * fy;
        }

        static double Fbm(double x, double y, uint seed)
        {
            double sum = 0, amp = 0.5, total = 0;
            for (uint o = 0; o < 4; o++)
            {
                sum += ValueNoise(x, y, seed + o * 101) * amp;
                total += amp;
                x *= 2; y *= 2; amp *= 0.5;
            }
            return sum / total;
        }

        static double Clamp01(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }

        static double SmoothStep(double a, double b, double v) { double t = Clamp01((v - a) / (b - a)); return t * t * (3 - 2 * t); }

        static int[] Pixels(int pw, int ph, double scale, double pitch, double noiseScale, bool lightTheme)
        {
            double[] Base = lightTheme ? LightBase : Backdrop.Base, GreyLow = lightTheme ? LightGreyLow : Backdrop.GreyLow,
                GreyHigh = lightTheme ? LightGreyHigh : Backdrop.GreyHigh, Red = lightTheme ? LightRed : Backdrop.Red;
            double wd = pw / scale, hd = ph / scale;
            int cols = (int)(wd / pitch) + 2, rows = (int)(hd / pitch) + 2;
            double maxRadius = pitch * 0.5;
            var radius = new double[cols * rows];
            var colour = new int[cols * rows];
            for (int j = 0; j < rows; j++)
                for (int i = 0; i < cols; i++)
                {
                    double x = (i + 0.5) * pitch, y = (j + 0.5) * pitch;
                    double u = x / noiseScale, v = y / noiseScale;
                    double n = Fbm(u * 1.6, v * 1.6, 17);
                    // Light falls off from the upper middle towards the lower corners.
                    double dx = (x / Math.Max(wd, 1) - 0.55) / 0.75, dy = (y / Math.Max(hd, 1) - 0.30) / 0.95;
                    double light = Clamp01(1 - Math.Sqrt(dx * dx + dy * dy));
                    double d = Clamp01((n - 0.34) * 3.0) * (0.3 + 0.7 * light);
                    double red = SmoothStep(0.44, 0.66, Fbm(u * 1.1 + 7.3, v * 1.1 + 3.1, 59)) * 0.65;
                    int k = j * cols + i;
                    radius[k] = maxRadius * Math.Sqrt(d) * scale;
                    int packed = 0;
                    for (int ch = 0; ch < 3; ch++)
                    {
                        double grey = GreyLow[ch] + (GreyHigh[ch] - GreyLow[ch]) * d;
                        double tint = Red[ch] * (0.55 + 0.45 * d);
                        double c = grey + (tint - grey) * red;
                        packed = (packed << 8) | (int)Math.Max(0, Math.Min(255, c));
                    }
                    colour[k] = packed;   // 0xRRGGBB
                }

            var px = new int[pw * ph];
            int baseR = (int)Base[0], baseG = (int)Base[1], baseB = (int)Base[2];
            double pitchPx = pitch * scale;
            for (int y = 0; y < ph; y++)
            {
                double fy = y + 0.5;
                int cj = (int)(fy / pitchPx);
                double cy = (cj + 0.5) * pitchPx;
                int row = y * pw;
                for (int x = 0; x < pw; x++)
                {
                    double fx = x + 0.5;
                    int ci = (int)(fx / pitchPx);
                    int k = cj * cols + ci;
                    double r = radius[k];
                    double cov = 0;
                    if (r >= 0.35)
                    {
                        double ddx = fx - (ci + 0.5) * pitchPx, ddy = fy - cy;
                        cov = Clamp01(r - Math.Sqrt(ddx * ddx + ddy * ddy) + 0.5);
                    }
                    if (cov <= 0) { px[row + x] = (baseR << 16) | (baseG << 8) | baseB; continue; }
                    int c = colour[k];
                    int pr = baseR + (int)(((c >> 16) & 255) - baseR) * (int)(cov * 256) / 256;
                    int pg = baseG + (int)(((c >> 8) & 255) - baseG) * (int)(cov * 256) / 256;
                    int pb = baseB + (int)((c & 255) - baseB) * (int)(cov * 256) / 256;
                    px[row + x] = (pr << 16) | (pg << 8) | pb;
                }
            }
            return px;
        }
    }
}
