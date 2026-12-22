using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // Compare page, under the runs' results: how the frame times of each run are spread, from the frames side files
    // (FrameLog) of the runs that have one. Percentiles: frame time (ms) at each percentile, so the right end shows the
    // slow frames that make stutter; Histogram: the share of frames per frame time. Runs differ by line style, as in the
    // overlay graphs. The side files are read and summed up on a worker when the runs change, never on the UI thread.
    public sealed class FramesPanel : StackPanel
    {
        readonly Workspace _ws;
        readonly DistributionChart _chart = new DistributionChart { Height = 220, Margin = new Thickness(0, 6, 0, 0) };
        readonly StackPanel _legend = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        readonly RadioButton _pct = new RadioButton { Content = Loc.T("Percentiles"), ToolTip = Loc.T("Frame time at each percentile: P99 = 99% of the frames were this fast or faster.") };
        readonly RadioButton _hist = new RadioButton { Content = Loc.T("Histogram"), ToolTip = Loc.T("Share of the frames per frame time.") };
        readonly TextBlock _status = Ui.Status();
        // Summaries by file, kept while the file does not change.
        readonly Dictionary<string, Tuple<long, FrameStats>> _cache = new Dictionary<string, Tuple<long, FrameStats>>(StringComparer.OrdinalIgnoreCase);
        int _loadId;

        public FramesPanel(Workspace ws)
        {
            _ws = ws;
            Margin = new Thickness(14, 12, 14, 0);
            Visibility = Visibility.Collapsed;
            _pct.IsChecked = true;
            _pct.Checked += (s, a) => { _chart.Histogram = false; _chart.InvalidateVisual(); };
            _hist.Checked += (s, a) => { _chart.Histogram = true; _chart.InvalidateVisual(); };
            Children.Add(Ui.Card(Ui.Stack(Ui.Title(Loc.T("Frame times"), Ui.Segmented("framesview", _pct, _hist)), _chart, _legend, _status), 12));
            ws.Rebuild += Load;
        }

        sealed class Item
        {
            public string Path, Letter;
            public double[] Dash;
            // The summary the collector wrote into the recording when the capture closed ("# frames.avg_fps,..."): shown
            // in place of the numbers worked out from the side file, so this legend and the compare header (RunsBar)
            // always agree.
            public Dictionary<string, string> Meta;
        }

        // A summary value of the recording, else the one from the side file.
        static double Summary(Item it, string key, double fromFile)
        {
            string v;
            double d;
            return it.Meta != null && it.Meta.TryGetValue(key, out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d) && !double.IsNaN(d) && !double.IsInfinity(d) ? d : fromFile;
        }

        async void Load()
        {
            int id = ++_loadId;
            var items = _ws.Runs.Select(r => new Item
            {
                Path = r.Rec.Path ?? "", Letter = r.Letter, Dash = r.Dash,
                Meta = r.Rec.Meta.Where(kv => kv.Key.StartsWith("frames.", StringComparison.OrdinalIgnoreCase)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase)
            }).Where(x => x.Path.Length > 0).ToList();
            if (items.Count == 0) { Visibility = Visibility.Collapsed; return; }
            List<Tuple<Item, FrameStats>> found;
            try { found = await Task.Run(() => Read(items)); }
            catch (Exception ex) { Log.Warn("Frame times not shown: " + ex.Message); found = new List<Tuple<Item, FrameStats>>(); }
            if (id != _loadId) return;
            if (found.Count == 0) { Visibility = Visibility.Collapsed; return; }
            Visibility = Visibility.Visible;
            _chart.Runs = found.Select(f => Tuple.Create(f.Item1.Dash, f.Item2)).ToList();
            _chart.InvalidateVisual();
            _legend.Children.Clear();
            foreach (var f in found) _legend.Children.Add(Legend(f.Item1, f.Item2));
            int without = items.Count - found.Count;
            _status.Text = without == 0 ? "" : without == 1 ? Loc.T("1 run has no frame times (recorded only during captures with PresentMon).") : Loc.F("{0} runs have no frame times (recorded only during captures with PresentMon).", without);
        }

        List<Tuple<Item, FrameStats>> Read(List<Item> items)
        {
            var list = new List<Tuple<Item, FrameStats>>();
            foreach (var it in items)
            {
                if (!FrameLog.Exists(it.Path)) continue;
                long len;
                try { len = new System.IO.FileInfo(FrameLog.PathFor(it.Path)).Length; } catch { continue; }
                Tuple<long, FrameStats> c;
                lock (_cache)
                    if (_cache.TryGetValue(it.Path, out c) && c.Item1 == len) { list.Add(Tuple.Create(it, c.Item2)); continue; }
                var d = FrameLog.Read(it.Path);
                var st = FrameStats.Of(d.FrameTimes);
                if (!st.Ok) continue;
                lock (_cache) _cache[it.Path] = Tuple.Create(len, st);
                list.Add(Tuple.Create(it, st));
            }
            return list;
        }

        static FrameworkElement Legend(Item it, FrameStats st)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
            var badge = Ui.RunBadge(it.Letter);
            badge.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(badge);
            var dash = new System.Windows.Shapes.Line { X1 = 0, X2 = 22, Y1 = 1.5, Y2 = 1.5, Stroke = Ui.Slots[0], StrokeThickness = 2, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            if (it.Dash != null) dash.StrokeDashArray = new DoubleCollection(it.Dash);
            row.Children.Add(dash);
            var c = CultureInfo.CurrentCulture;
            row.Children.Add(Fmt.Tabular(new TextBlock
            {
                Foreground = Ui.Muted, FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
                Text = Loc.F("{0} FPS average  ·  1% low {1}  ·  0.1% low {2}", Summary(it, "frames.avg_fps", st.AvgFps).ToString("0.0", c), Summary(it, "frames.low1", st.Low1).ToString("0.0", c), Summary(it, "frames.low01", st.Low01).ToString("0.0", c))
                    + "  ·  P50 " + st.Percentile(50).ToString("0.0", c) + " ms  ·  P99 " + st.Percentile(99).ToString("0.0", c) + " ms  ·  " + Loc.F("{0} frames", Summary(it, "frames.count", st.Count).ToString("N0", c))
            }));
            return row;
        }
    }

    // Draws the frame time distribution of up to four runs (percentile curve or histogram outline), one line style each.
    public sealed class DistributionChart : FrameworkElement
    {
        public List<Tuple<double[], FrameStats>> Runs = new List<Tuple<double[], FrameStats>>();
        public bool Histogram;
        const double Left = 46, Bottom = 22, Top = 6, Right = 10;
        static Pen Grid;
        static Brush Label;
        static DistributionChart() { Theme.Use(() => { Grid = Freeze(new Pen(Ui.Br("#434953"), 1)); Label = Ui.Muted; }); }

        static Pen Freeze(Pen p) { p.Freeze(); return p; }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            if (Runs.Count == 0 || w < Left + Right + 40 || h < Top + Bottom + 40) return;
            double pw = w - Left - Right, ph = h - Top - Bottom;
            double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            // The slow end decides the scale, but not one freak frame: up to the slowest P99.9.
            double tail = Runs.Max(r => r.Item2.Percentile(99.9));
            if (!(tail > 0)) return;
            if (!Histogram) Curves(dc, pw, ph, tail, dip);
            else Histograms(dc, pw, ph, tail, dip);
        }

        void Curves(DrawingContext dc, double pw, double ph, double tail, double dip)
        {
            double yMax = Nice(tail * 1.1);
            YAxis(dc, ph, yMax, "ms", dip);
            foreach (var p in new[] { 0, 25, 50, 75, 90, 99, 100 })
            {
                double x = Left + pw * p / 100.0;
                dc.DrawLine(Grid, new Point(x, Top), new Point(x, Top + ph));
                Text(dc, "P" + p, x, Top + ph + 4, dip, true);
            }
            foreach (var r in Runs)
            {
                var curve = r.Item2.Curve(201);
                var g = new StreamGeometry();
                using (var c = g.Open())
                    for (int i = 0; i < curve.Length; i++)
                    {
                        var pt = new Point(Left + pw * i / (curve.Length - 1), Top + ph - Math.Min(1, curve[i] / yMax) * ph);
                        if (i == 0) c.BeginFigure(pt, false, false); else c.LineTo(pt, true, false);
                    }
                g.Freeze();
                dc.DrawGeometry(null, Line(r.Item1), g);
            }
        }

        void Histograms(DrawingContext dc, double pw, double ph, double tail, double dip)
        {
            double xMax = Nice(tail * 1.05);
            double bin = Math.Max(0.25, Nice(xMax / 60));
            int bins = (int)Math.Ceiling(xMax / bin);
            var shares = Runs.Select(r => r.Item2.Histogram(bin, bins).Select(n => 100.0 * n / Math.Max(1, r.Item2.Count)).ToArray()).ToList();
            double yMax = Nice(Math.Max(1, shares.SelectMany(s => s).DefaultIfEmpty(1).Max() * 1.1));
            YAxis(dc, ph, yMax, "%", dip);
            for (int k = 0; k <= 5; k++)
            {
                double v = xMax * k / 5, x = Left + pw * k / 5;
                dc.DrawLine(Grid, new Point(x, Top), new Point(x, Top + ph));
                Text(dc, Loc.F("{0} ms", v.ToString("0.#", CultureInfo.CurrentCulture)), x, Top + ph + 4, dip, true);
            }
            for (int r = 0; r < Runs.Count; r++)
            {
                var s = shares[r];
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(new Point(Left, Top + ph), false, false);
                    for (int i = 0; i < s.Length; i++)
                    {
                        // The last bin also holds every slower frame: drawn as it is, at the right edge.
                        double x0 = Left + pw * Math.Min(1, i * bin / xMax), x1 = Left + pw * Math.Min(1, (i + 1) * bin / xMax);
                        double y = Top + ph - Math.Min(1, s[i] / yMax) * ph;
                        c.LineTo(new Point(x0, y), true, false);
                        c.LineTo(new Point(x1, y), true, false);
                    }
                    c.LineTo(new Point(Left + pw, Top + ph), true, false);
                }
                g.Freeze();
                dc.DrawGeometry(null, Line(Runs[r].Item1), g);
            }
        }

        static Pen Line(double[] dash)
        {
            var p = new Pen(Ui.Slots[0], 1.6);
            if (dash != null) p.DashStyle = new DashStyle(dash, 0);
            p.Freeze();
            return p;
        }

        void YAxis(DrawingContext dc, double ph, double max, string unit, double dip)
        {
            for (int k = 0; k <= 4; k++)
            {
                double y = Top + ph - ph * k / 4;
                dc.DrawLine(Grid, new Point(Left, y), new Point(ActualWidth - Right, y));
                Text(dc, (max * k / 4).ToString(max >= 20 ? "0.#" : "0.##", CultureInfo.CurrentCulture) + (k == 4 ? " " + unit : ""), Left - 6, y - 7, dip, false, true);
            }
        }

        static void Text(DrawingContext dc, string s, double x, double y, double dip, bool center, bool right = false)
        {
            var ft = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(Ui.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 11, Label, dip);
            double at = center ? x - ft.Width / 2 : right ? x - ft.Width : x;
            dc.DrawText(ft, new Point(at, y));
        }

        // 1, 2, 2.5, 5 times a power of ten, at least v.
        static double Nice(double v)
        {
            if (!(v > 0)) return 1;
            double p = Math.Pow(10, Math.Floor(Math.Log10(v)));
            foreach (var m in new[] { 1, 2, 2.5, 5, 10 }) if (m * p >= v) return m * p;
            return 10 * p;
        }
    }
}
