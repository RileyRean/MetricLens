using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // A small chart for the History page: one point per run over the date it ran, joined by a thin line, in the Compare
    // charts' style (same grid, fonts and colour slots; one unit per chart, so at most a CPU and a GPU line of the same
    // unit). Labels and notes are written next to their points. Point at a point for its numbers; click it to open the run.
    public sealed class HistoryChart : FrameworkElement
    {
        public sealed class Line
        {
            public string Name = "";
            public Brush Color = Ui.Slots[0];
            public Func<HistoryPoint, double> Value;
        }

        static Pen GridPen;
        static HistoryChart() { Theme.Use(() => GridPen = Frozen(new Pen(Ui.Br("#434953"), 1))); }
        static readonly Typeface Face = new Typeface(Ui.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        const double Left = 64, Right = 16, Top = 22, Bottom = 22;

        readonly List<HistoryPoint> _points;
        readonly List<Line> _lines;
        readonly string _unit;
        readonly Func<double, string> _format;
        int _hover = -1;
        string _hoverLine;

        // A run's point was clicked (its recording's path).
        public event Action<string> PointClicked;

        public HistoryChart(List<HistoryPoint> points, List<Line> lines, string unit, Func<double, string> format, double height = 200)
        {
            _points = points ?? new List<HistoryPoint>();
            _lines = lines ?? new List<Line>();
            _unit = unit ?? "";
            _format = format ?? (v => Ui.Num(v));
            Height = height;
            ClipToBounds = true;
            Cursor = Cursors.Arrow;
            System.Windows.Controls.ToolTipService.SetInitialShowDelay(this, 0);
        }

        static Pen Frozen(Pen p) { p.Freeze(); return p; }

        FormattedText Text(string s, double size, Brush b)
        {
            return new FormattedText(s ?? "", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        // x of each run: by date, but runs on the same day stay apart (evenly spaced when the dates are too close).
        double[] Xs(double width)
        {
            int n = _points.Count;
            var xs = new double[n];
            if (n == 0) return xs;
            double w = Math.Max(1, width - Left - Right);
            if (n == 1) { xs[0] = Left + w / 2; return xs; }
            double t0 = _points[0].Time.Ticks, t1 = _points[n - 1].Time.Ticks;
            double minGap = w / (n - 1) * 0.35;
            for (int i = 0; i < n; i++) xs[i] = t1 > t0 ? Left + (_points[i].Time.Ticks - t0) / (t1 - t0) * w : Left + w * i / (n - 1);
            // Points closer than minGap: by order instead of by date.
            for (int i = 1; i < n; i++) if (xs[i] - xs[i - 1] < minGap) { for (int k = 0; k < n; k++) xs[k] = Left + w * k / (n - 1); break; }
            return xs;
        }

        void Range(out double lo, out double hi)
        {
            lo = double.MaxValue; hi = double.MinValue;
            foreach (var l in _lines)
                foreach (var p in _points)
                {
                    double v = l.Value(p);
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    lo = Math.Min(lo, v); hi = Math.Max(hi, v);
                }
            if (lo == double.MaxValue) { lo = 0; hi = 1; return; }
            double pad = Math.Max((hi - lo) * 0.15, Math.Max(Math.Abs(hi) * 0.02, 0.5));
            lo -= pad; hi += pad;
        }

        internal static double NiceStep(double span)
        {
            double raw = span / 4, mag = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(raw, 1e-9))));
            foreach (var m in new[] { 1, 2, 2.5, 5, 10 }) if (raw <= m * mag) return m * mag;
            return 10 * mag;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            if (w < Left + Right + 10 || h < Top + Bottom + 10) return;
            double lo, hi;
            Range(out lo, out hi);
            double plotH = h - Top - Bottom;
            Func<double, double> Y = v => Top + (hi - v) / (hi - lo) * plotH;
            double step = NiceStep(hi - lo);
            for (double v = Math.Ceiling(lo / step) * step; v <= hi; v += step)
            {
                double y = Math.Round(Y(v)) + 0.5;
                dc.DrawLine(GridPen, new Point(Left, y), new Point(w - Right, y));
                // Math.Ceiling(-0.4) is -0, which would print as "-0".
                if (Math.Abs(v) < step * 1e-9) v = 0;
                var t = Text(_format(v), 11, Ui.Muted);
                dc.DrawText(t, new Point(Left - 8 - t.Width, y - t.Height / 2));
            }
            if (_unit.Length > 0) dc.DrawText(Text(_unit, 11, Ui.Muted), new Point(4, 2));
            var xs = Xs(w);
            // Dates under the points (as many as fit).
            double lastRight = double.MinValue;
            for (int i = 0; i < _points.Count; i++)
            {
                var t = Text(_points[i].Time.ToString(_points[0].Time.Year == _points[_points.Count - 1].Time.Year ? "d MMM" : "d MMM yy", CultureInfo.CurrentCulture), 10.5, Ui.Muted);
                double x = Math.Max(Left, Math.Min(w - Right - t.Width, xs[i] - t.Width / 2));
                if (x < lastRight + 6) continue;
                dc.DrawText(t, new Point(x, h - Bottom + 4));
                lastRight = x + t.Width;
            }
            // Lines, then points, then the captions of the first line's points.
            foreach (var l in _lines)
            {
                var pen = new Pen(l.Color, 1.5);
                pen.Freeze();
                Point? prev = null;
                for (int i = 0; i < _points.Count; i++)
                {
                    double v = l.Value(_points[i]);
                    if (double.IsNaN(v)) { prev = null; continue; }
                    var pt = new Point(xs[i], Y(v));
                    if (prev.HasValue) dc.DrawLine(pen, prev.Value, pt);
                    prev = pt;
                }
                for (int i = 0; i < _points.Count; i++)
                {
                    double v = l.Value(_points[i]);
                    if (double.IsNaN(v)) continue;
                    bool hot = i == _hover && l.Name == _hoverLine;
                    dc.DrawEllipse(hot ? Ui.Text : l.Color, new Pen(Ui.Surface, 1.5), new Point(xs[i], Y(v)), hot ? 5.5 : 4, hot ? 5.5 : 4);
                }
            }
            if (_lines.Count > 0)
            {
                var first = _lines[0];
                double capRight = double.MinValue;
                for (int i = 0; i < _points.Count; i++)
                {
                    string cap = _points[i].Caption;
                    double v = first.Value(_points[i]);
                    if (cap.Length == 0 || double.IsNaN(v)) continue;
                    var t = Text(cap, 11, Ui.Text);
                    // Inside the plot: left of Left are the y-axis labels, which a caption must not cover.
                    double x = Math.Max(Left + 2, Math.Min(w - Right - t.Width, xs[i] - t.Width / 2));
                    if (x < capRight + 4 || x + t.Width > w - Right + 0.5) continue;
                    double y = Y(v) - 8 - t.Height;
                    if (y < 0) y = Y(v) + 8;
                    dc.DrawText(t, new Point(x, y));
                    capRight = x + t.Width;
                }
            }
            // Legend, top right.
            double lx = w - Right;
            for (int k = _lines.Count - 1; k >= 0 && _lines.Count > 1; k--)
            {
                var t = Text(_lines[k].Name, 11, Ui.Muted);
                lx -= t.Width;
                dc.DrawText(t, new Point(lx, 2));
                lx -= 12;
                dc.DrawEllipse(_lines[k].Color, null, new Point(lx + 5, 2 + t.Height / 2), 3.5, 3.5);
                lx -= 10;
            }
        }

        // The point nearest the mouse within 12 px, its index and line, or -1.
        int Hit(Point m, out string line)
        {
            line = null;
            if (_points.Count == 0) return -1;
            double lo, hi;
            Range(out lo, out hi);
            double plotH = ActualHeight - Top - Bottom;
            var xs = Xs(ActualWidth);
            int best = -1;
            double bd = 12 * 12;
            foreach (var l in _lines)
                for (int i = 0; i < _points.Count; i++)
                {
                    double v = l.Value(_points[i]);
                    if (double.IsNaN(v)) continue;
                    double dx = xs[i] - m.X, dy = Top + (hi - v) / (hi - lo) * plotH - m.Y;
                    if (dx * dx + dy * dy < bd) { bd = dx * dx + dy * dy; best = i; line = l.Name; }
                }
            return best;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            string line;
            int i = Hit(e.GetPosition(this), out line);
            if (i == _hover && line == _hoverLine) return;
            _hover = i;
            _hoverLine = line;
            Cursor = i >= 0 ? Cursors.Hand : Cursors.Arrow;
            ToolTip = i >= 0 ? Tip(_points[i]) : null;
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            if (_hover < 0) return;
            _hover = -1;
            ToolTip = null;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            string line;
            int i = Hit(e.GetPosition(this), out line);
            var h = PointClicked;
            if (i >= 0 && h != null) { e.Handled = true; h(_points[i].Path); }
        }

        string Tip(HistoryPoint p)
        {
            var lines = new List<string> { p.Time.ToString("f", CultureInfo.CurrentCulture) };
            if (p.Label.Length > 0) lines.Add(p.Label);
            foreach (var l in _lines) { double v = l.Value(p); if (!double.IsNaN(v)) lines.Add(l.Name + ": " + _format(v) + (_unit.Length > 0 ? " " + _unit : "")); }
            if (!double.IsNaN(p.Score)) lines.Add(Loc.F("Score {0} {1}", Scores.Format(p.Score), p.ScoreUnit) + (double.IsNaN(p.PerWatt) ? "" : "  ·  " + Scores.Format(p.PerWatt) + " " + Scores.PerWattUnit(p.ScoreUnit)));
            if (p.Tags.Count > 0) lines.Add(string.Join(" ", p.Tags.Select(t => "#" + t)));
            if (p.Note.Length > 0) lines.Add(p.Note.Length > 300 ? p.Note.Substring(0, 300) + "…" : p.Note);
            lines.Add(Loc.T("Click to open this run on the Compare page."));
            return string.Join("\n", lines);
        }
    }
}
