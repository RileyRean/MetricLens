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
    // One line chart: the series of one group (one type and unit, so one y axis), for all runs (overlay, runs told apart
    // by line style) or for one run (stacked lanes). The y scale is shared by every lane of a group, so lanes compare fairly.
    // Drawing comes from RogControl's Statistics chart: 2 px lines, gaps break the line, and with more samples than
    // pixels each pixel column keeps its lowest and highest value so short peaks stay visible.
    //
    // Mouse: point = cursor in every chart, with a tooltip of every run's values in the chart under the pointer;
    // wheel = zoom in or out at the pointer (Shift + wheel scrolls the page); click = pin the cursor (right click or Esc
    // frees it); drag = zoom to the dragged range; right drag = move in time; double click = show everything.
    public sealed class Chart : FrameworkElement
    {
        static readonly Brush Grid = Ui.Br("#34353C");
        static readonly Pen GridPen = Frozen(new Pen(Grid, 1));
        static readonly Pen CursorPen = Frozen(new Pen(Ui.Br("#9C9C9C"), 1));
        static readonly Pen PinPen = Frozen(new Pen(Ui.Br("#E6E6E6"), 1.5));
        static readonly Pen MarkerPen = Frozen(new Pen(Ui.Br("#7A7A7A"), 1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) });
        static readonly Pen RingPen = Frozen(new Pen(Ui.Surface, 2));
        static readonly Brush SelBrush = Ui.Br("#303A5FCD");
        static readonly Typeface Face = new Typeface("Segoe UI");
        const double Left = 56, Right = 12, Top = 8, Bottom = 20;
        static readonly double[] TimeSteps = { 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 10800, 21600, 43200, 86400 };

        readonly Workspace _ws;
        readonly Group _g;
        readonly Run _only;
        readonly Dictionary<string, Pen> _pens = new Dictionary<string, Pen>();

        double _downX;
        bool _selecting, _panning, _down, _hovered;
        double _panLast;

        public Chart(Workspace ws, Group g, Run only, double height)
        {
            _ws = ws;
            _g = g;
            _only = only;
            Height = height;
            ClipToBounds = true;
            Cursor = Cursors.Cross;
            Focusable = true;
        }

        static Pen Frozen(Pen p) { p.Freeze(); return p; }

        FormattedText Text(string s, Brush b, double size = 11)
        {
            return new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        double PlotWidth { get { return Math.Max(1, ActualWidth - Left - Right); } }
        double X(double t) { return Left + (t - _ws.XMin) / (_ws.XMax - _ws.XMin) * PlotWidth; }
        double TimeAt(double x) { return _ws.XMin + (x - Left) / PlotWidth * (_ws.XMax - _ws.XMin); }

        IEnumerable<Run> DrawRuns { get { return _only != null ? new[] { _only } : (IEnumerable<Run>)_ws.Runs; } }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            double pw = w - Left - Right, ph = h - Top - Bottom;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            if (pw < 20 || ph < 20 || _ws.XMax <= _ws.XMin) return;

            // y range over every run of the group in the window (also the runs of other lanes).
            double lo = double.MaxValue, hi = double.MinValue;
            foreach (var r in _ws.Runs)
            {
                int i0, i1;
                Window(r, out i0, out i1);
                foreach (var s in _g.Series)
                {
                    if (!_ws.Visible(s)) continue;
                    var d = r.Rec.Get(s.Id);
                    if (d == null) continue;
                    for (int i = i0; i <= i1 && i < d.Values.Count; i++)
                    {
                        float v = d.Values[i];
                        if (float.IsNaN(v) || float.IsInfinity(v)) continue;
                        if (v < lo) lo = v;
                        if (v > hi) hi = v;
                    }
                }
            }
            DrawTimes(dc, pw, h);
            if (lo == double.MaxValue)
            {
                var t = Text(_only != null && _only.Rec.Series.All(x => _g.Series.All(y => y.Id != x.Info.Id)) ? "This run has none of these sensors" : "No data in this time span", Ui.Muted);
                dc.DrawText(t, new Point(Left + (pw - t.Width) / 2, Top + (ph - t.Height) / 2));
                DrawOverlay(dc, pw, ph, h, null);
                return;
            }
            bool percent = _g.Unit == "%";
            if (hi - lo < 1e-9 * Math.Max(1, Math.Abs(hi))) { double pad = Math.Max(1, Math.Abs(hi) * 1e-3); lo -= pad; hi += pad; }
            if (percent) { lo = Math.Min(0, lo); hi = Math.Max(100, hi); }
            double step = Nice((hi - lo) / 3);
            double ymin = Math.Floor(lo / step) * step, ymax = Math.Ceiling(hi / step) * step;
            if (ymax - ymin < step) ymax = ymin + step;
            if (lo >= 0 && ymin < 0) ymin = 0;
            Func<double, double> Y = v => Top + ph - (v - ymin) / (ymax - ymin) * ph;

            int lines = (int)Math.Min(50, Math.Round((ymax - ymin) / step));
            for (int k = 0; k <= lines; k++)
            {
                double g = ymin + k * step;
                double y = Math.Round(Y(g)) + 0.5;
                dc.DrawLine(GridPen, new Point(Left, y), new Point(Left + pw, y));
                var t = Text(g.ToString(step < 1 ? "0.##" : "0", CultureInfo.CurrentCulture), Ui.Muted);
                dc.DrawText(t, new Point(Left - 6 - t.Width, y - t.Height / 2));
            }

            dc.PushClip(new RectangleGeometry(new Rect(Left, 0, pw, h)));
            DrawMarkers(dc, ph);
            bool overlay = _only == null && _ws.Runs.Count > 1;
            // Highlighted series last, on top.
            foreach (var r in DrawRuns)
                foreach (var s in _g.Series.Where(_ws.Visible).OrderBy(x => x.Id == _ws.Highlight ? 1 : 0))
                    DrawLine(dc, r, s, Y, overlay);
            dc.Pop();
            DrawOverlay(dc, pw, ph, h, Y);
            DrawTooltip(dc, h);
        }

        static readonly Brush TipBack = Ui.Br("#F02B2B2F");
        static readonly Pen TipEdge = Frozen(new Pen(Ui.Br("#4A4B55"), 1));

        // Next to the cursor in the chart under the pointer: this chart's sensors, a column per run with its value at the
        // cursor, and a column per run B-D with its difference to A. As many lines as fit; the rest are in the table.
        void DrawTooltip(DrawingContext dc, double h)
        {
            var cur = _ws.Cursor;
            if (!_hovered || _selecting || _panning || !cur.HasValue || cur.Value < _ws.XMin || cur.Value > _ws.XMax) return;
            var runs = _ws.Runs;
            int n = runs.Count;
            var list = _g.Series.Where(_ws.Visible).ToList();
            if (n == 0 || list.Count == 0) return;
            double t = cur.Value;
            const double pad = 7, gap = 12, lineH = 15, sw = 9;

            // Columns: name | A..D | B−A..D−A
            int cols = 1 + n + Math.Max(0, n - 1);
            var header = new FormattedText[cols];
            header[0] = Text(Ui.Dur(t, true) + (_ws.Pinned ? "  pinned" : ""), Ui.Muted, 11);
            if (n > 1)
            {
                for (int i = 0; i < n; i++) header[1 + i] = Text(runs[i].Letter, Ui.Muted, 11);
                for (int i = 1; i < n; i++) header[n + i] = Text(runs[i].Letter + "−" + runs[0].Letter, Ui.Muted, 11);
            }
            int fit = Math.Max(1, (int)((h - 4 - pad * 2) / lineH) - 1);
            var shown = list.Take(list.Count > fit ? fit - 1 : fit).ToList();
            int more = list.Count - shown.Count;
            var rows = new List<FormattedText[]>();
            foreach (var s in shown)
            {
                var cells = new FormattedText[cols];
                var name = Text(_g.Label(s), Ui.Text, 11);
                name.MaxTextWidth = 150;
                name.MaxLineCount = 1;
                name.Trimming = TextTrimming.CharacterEllipsis;
                cells[0] = name;
                double a = double.NaN;
                for (int i = 0; i < n; i++)
                {
                    int idx;
                    double v = Workspace.ValueAt(runs[i], s, t, out idx);
                    if (i == 0) a = v;
                    cells[1 + i] = Text(Fmt.Value(v, _g.Type), Ui.Text, 11);
                    if (i > 0) cells[n + i] = Text(Fmt.Delta(v - a, _g.Type), Ui.Muted, 11);
                }
                rows.Add(cells);
            }
            var widths = new double[cols];
            for (int c = 0; c < cols; c++)
            {
                if (header[c] != null && c > 0) widths[c] = header[c].Width;
                foreach (var r in rows) if (r[c] != null) widths[c] = Math.Max(widths[c], c == 0 ? r[c].Width + sw + 5 : r[c].Width);
            }
            var moreText = more > 0 ? Text("+" + more + " more in the table", Ui.Muted, 11) : null;
            double w = widths.Sum() + gap * (cols - 1);
            w = Math.Max(w, header[0].Width);
            if (moreText != null) w = Math.Max(w, moreText.Width);
            w += pad * 2;
            double boxH = pad * 2 + lineH * (1 + rows.Count + (moreText != null ? 1 : 0));

            double cx = X(t);
            double x0 = cx + 14;
            if (x0 + w > ActualWidth - 2) x0 = cx - 14 - w;
            x0 = Math.Max(2, x0);
            double y0 = Top + 2;
            if (y0 + boxH > h - 2) y0 = Math.Max(0, h - 2 - boxH);
            dc.DrawRoundedRectangle(TipBack, TipEdge, new Rect(x0, y0, w, boxH), 5, 5);

            double y = y0 + pad;
            dc.DrawText(header[0], new Point(x0 + pad, y));
            double colX = x0 + pad + widths[0] + gap;
            for (int c = 1; c < cols; c++)
            {
                if (header[c] != null) dc.DrawText(header[c], new Point(colX + widths[c] - header[c].Width, y));
                colX += widths[c] + gap;
            }
            for (int k = 0; k < rows.Count; k++)
            {
                y += lineH;
                var r = rows[k];
                dc.DrawRoundedRectangle(_ws.ColorOf(shown[k].Id), null, new Rect(x0 + pad, y + (lineH - sw) / 2 - 1, sw, sw), 2, 2);
                dc.DrawText(r[0], new Point(x0 + pad + sw + 5, y));
                colX = x0 + pad + widths[0] + gap;
                for (int c = 1; c < cols; c++)
                {
                    if (r[c] != null) dc.DrawText(r[c], new Point(colX + widths[c] - r[c].Width, y));
                    colX += widths[c] + gap;
                }
            }
            if (moreText != null) dc.DrawText(moreText, new Point(x0 + pad, y + lineH));
        }

        // Sample indexes of a run inside the window, one more on each side so lines reach the edges.
        void Window(Run r, out int i0, out int i1)
        {
            i0 = Math.Max(0, r.Rec.LowerBound(r.ToRec(_ws.XMin)) - 1);
            i1 = Math.Min(r.Rec.Count - 1, r.Rec.LowerBound(r.ToRec(_ws.XMax)));
        }

        // Selection band and cursor (with a dot on every line), drawn over the lines.
        void DrawOverlay(DrawingContext dc, double pw, double ph, double h, Func<double, double> Y)
        {
            if (_ws.SelA.HasValue && _ws.SelB.HasValue)
            {
                double a = Math.Max(Left, Math.Min(X(_ws.SelA.Value), X(_ws.SelB.Value)));
                double b = Math.Min(Left + pw, Math.Max(X(_ws.SelA.Value), X(_ws.SelB.Value)));
                if (b > a) dc.DrawRectangle(SelBrush, null, new Rect(a, Top, b - a, ph));
            }
            var cur = _ws.Cursor;
            if (!cur.HasValue || cur.Value < _ws.XMin || cur.Value > _ws.XMax) return;
            double x = Math.Round(X(cur.Value)) + 0.5;
            dc.DrawLine(_ws.Pinned ? PinPen : CursorPen, new Point(x, Top), new Point(x, Top + ph));
            if (Y == null) return;
            foreach (var r in DrawRuns)
                foreach (var s in _g.Series)
                {
                    if (!_ws.Visible(s)) continue;
                    int i;
                    double v = Workspace.ValueAt(r, s, cur.Value, out i);
                    if (double.IsNaN(v)) continue;
                    var p = new Point(X(r.ToView(r.Rec.T[i])), Y(v));
                    if (p.X < Left - 1 || p.X > Left + pw + 1) continue;
                    dc.DrawEllipse(_ws.ColorOf(s.Id), RingPen, p, 4, 4);
                }
        }

        void DrawTimes(DrawingContext dc, double pw, double h)
        {
            double span = _ws.XMax - _ws.XMin;
            double want = Math.Max(2, pw / 110);
            double step = TimeSteps.FirstOrDefault(s => span / s <= want, TimeSteps[TimeSteps.Length - 1] * Math.Ceiling(span / want / TimeSteps[TimeSteps.Length - 1]));
            var clock = ClockRun();
            double first = Math.Ceiling(_ws.XMin / step) * step;
            double lastRight = double.MinValue;
            for (double t = first; t <= _ws.XMax + 1e-9; t += step)
            {
                double x = Math.Round(X(t)) + 0.5;
                dc.DrawLine(GridPen, new Point(x, h - Bottom), new Point(x, h - Bottom + 3));
                string label = clock != null
                    ? clock.Rec.TimeAt(clock.ToRec(t)).ToString(step < 60 ? "HH:mm:ss" : "HH:mm", CultureInfo.CurrentCulture)
                    : Ui.Dur(t, step < 1);
                var ft = Text(label, Ui.Muted);
                double lx = Math.Max(0, Math.Min(ActualWidth - ft.Width, x - ft.Width / 2));
                if (lx < lastRight + 6) continue;
                dc.DrawText(ft, new Point(lx, h - Bottom + 3));
                lastRight = lx + ft.Width;
            }
        }

        // With one run aligned at its start, the time axis shows the clock time; otherwise time from the anchor.
        Run ClockRun()
        {
            if (_ws.Runs.Count != 1) return null;
            var r = _ws.Runs[0];
            return r.Anchor == 0 && r.Offset == 0 && r.Rec.Start.Year > 2000 ? r : null;
        }

        void DrawMarkers(DrawingContext dc, double ph)
        {
            var rows = new double[3] { double.MinValue, double.MinValue, double.MinValue };
            bool letters = _only == null && _ws.Runs.Count > 1;
            foreach (var r in DrawRuns)
                foreach (var m in r.Rec.Markers)
                {
                    double t = r.ToView(m.T);
                    if (t < _ws.XMin || t > _ws.XMax) continue;
                    double x = Math.Round(X(t)) + 0.5;
                    dc.DrawLine(MarkerPen, new Point(x, Top), new Point(x, Top + ph));
                    var ft = Text((letters ? r.Letter + ": " : "") + Short(m.Text), Ui.Muted, 10);
                    for (int row = 0; row < rows.Length; row++)
                    {
                        if (x + 3 < rows[row] + 6) continue;
                        dc.DrawText(ft, new Point(x + 3, Top + row * (ft.Height + 1)));
                        rows[row] = x + 3 + ft.Width;
                        break;
                    }
                }
        }

        static string Short(string s) { return s.Length > 40 ? s.Substring(0, 39) + "…" : s; }

        Pen PenFor(Brush color, double[] dash, bool faded, bool thick)
        {
            string key = color.ToString() + "|" + (dash == null ? "" : string.Join(",", dash)) + "|" + faded + "|" + thick;
            Pen p;
            if (_pens.TryGetValue(key, out p)) return p;
            Brush b = color;
            if (faded) { b = color.Clone(); b.Opacity = 0.22; b.Freeze(); }
            p = new Pen(b, thick ? 3 : 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (dash != null) { p.DashStyle = new DashStyle(dash, 0); p.DashCap = PenLineCap.Flat; }
            p.Freeze();
            _pens[key] = p;
            return p;
        }

        void DrawLine(DrawingContext dc, Run r, SeriesInfo s, Func<double, double> Y, bool overlay)
        {
            var data = r.Rec.Get(s.Id);
            if (data == null) return;
            int i0, i1;
            Window(r, out i0, out i1);
            if (i1 < i0) return;
            double gap = Math.Max(5, r.Rec.TypicalStep() * 3);
            double pw = PlotWidth;
            bool dense = i1 - i0 > pw * 2;
            var T = r.Rec.T;
            var V = data.Values;
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                bool open = false;
                double prev = double.NaN;
                int lastCol = int.MinValue;
                double cMin = 0, cMax = 0, cMinT = 0, cMaxT = 0;
                Action flush = () =>
                {
                    if (lastCol == int.MinValue) return;
                    var a = cMinT <= cMaxT ? new Point(X(r.ToView(cMinT)), Y(cMin)) : new Point(X(r.ToView(cMaxT)), Y(cMax));
                    var b = cMinT <= cMaxT ? new Point(X(r.ToView(cMaxT)), Y(cMax)) : new Point(X(r.ToView(cMinT)), Y(cMin));
                    if (!open) { ctx.BeginFigure(a, false, false); open = true; } else ctx.LineTo(a, true, true);
                    if (cMin != cMax) ctx.LineTo(b, true, true);
                };
                for (int i = i0; i <= i1 && i < V.Count; i++)
                {
                    double v = V[i];
                    double t = T[i];
                    bool broken = double.IsNaN(v) || (!double.IsNaN(prev) && t - prev > gap);
                    if (broken)
                    {
                        if (dense) flush();
                        lastCol = int.MinValue;
                        open = false;
                        if (double.IsNaN(v)) { prev = double.NaN; continue; }
                    }
                    prev = t;
                    if (!dense)
                    {
                        var p = new Point(X(r.ToView(t)), Y(v));
                        if (!open) { ctx.BeginFigure(p, false, false); open = true; } else ctx.LineTo(p, true, true);
                        continue;
                    }
                    int col = (int)X(r.ToView(t));
                    if (col != lastCol)
                    {
                        flush();
                        lastCol = col;
                        cMin = cMax = v;
                        cMinT = cMaxT = t;
                    }
                    else
                    {
                        if (v < cMin) { cMin = v; cMinT = t; }
                        if (v > cMax) { cMax = v; cMaxT = t; }
                    }
                }
                if (dense) flush();
            }
            geo.Freeze();
            bool faded = _ws.Highlight != null && _ws.Highlight != s.Id;
            bool thick = _ws.Highlight == s.Id;
            dc.DrawGeometry(null, PenFor(_ws.ColorOf(s.Id), overlay ? r.Dash : null, faded, thick), geo);
        }

        static double Nice(double raw)
        {
            if (raw <= 0 || double.IsNaN(raw)) return 1;
            double mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            double n = raw / mag;
            return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * mag;
        }

        // ---------- mouse ----------

        protected override void OnMouseMove(MouseEventArgs e)
        {
            double x = e.GetPosition(this).X;
            if (_panning && e.RightButton == MouseButtonState.Pressed)
            {
                double dt = -(x - _panLast) / PlotWidth * (_ws.XMax - _ws.XMin);
                _panLast = x;
                if (Math.Abs(x - _downX) > 3) _ws.Pan(dt);
                return;
            }
            if (_down && e.LeftButton == MouseButtonState.Pressed && (Math.Abs(x - _downX) > 4 || _selecting))
            {
                _selecting = true;
                _ws.SelA = TimeAt(_downX);
                _ws.SelB = TimeAt(x);
                _ws.FireRedraw();
                return;
            }
            _hovered = true;
            if (_ws.Pinned) InvalidateVisual();
            _ws.SetCursor(TimeAt(x));
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            _hovered = false;
            if (!_selecting && !_panning) _ws.SetCursor(null);
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            Focus();
            if (e.ClickCount == 2) { _down = false; _ws.Fit(); e.Handled = true; return; }
            _downX = e.GetPosition(this).X;
            _down = true;
            _selecting = false;
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!_down) return;
            _down = false;
            ReleaseMouseCapture();
            double x = e.GetPosition(this).X;
            if (_selecting)
            {
                _selecting = false;
                double a = TimeAt(_downX), b = TimeAt(x);
                _ws.SelA = _ws.SelB = null;
                if (Math.Abs(x - _downX) > 6) _ws.ZoomTo(a, b); else _ws.FireRedraw();
            }
            else _ws.Pin(TimeAt(x));
            e.Handled = true;
        }

        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            Focus();
            _panning = true;
            _downX = _panLast = e.GetPosition(this).X;
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            if (!_panning) return;
            _panning = false;
            ReleaseMouseCapture();
            if (Math.Abs(e.GetPosition(this).X - _downX) <= 3) _ws.Unpin();
            e.Handled = true;
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            // Wheel up zooms in at the pointer, wheel down zooms out; the visible range (and its table) follows.
            // Shift + wheel is left to the page, so it still scrolls past the graphs. Fine-step wheels send small deltas.
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) return;
            double x = e.GetPosition(this).X;
            if (x < Left) x = Left;
            _ws.Zoom(TimeAt(x), Math.Pow(0.8, e.Delta / 120.0));
            _ws.SetCursor(TimeAt(e.GetPosition(this).X));
            e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Left) { _ws.Step(-1); e.Handled = true; }
            else if (e.Key == Key.Right) { _ws.Step(1); e.Handled = true; }
            else if (e.Key == Key.Escape) { _ws.Unpin(); e.Handled = true; }
        }
    }
}
