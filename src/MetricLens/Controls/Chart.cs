using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // One line chart: the series of one group (one type and unit, so one y axis), for all runs (overlay, runs told apart
    // by line style) or for one run (stacked lanes). The y scale is shared by every lane of a group, so lanes compare fairly.
    // Drawing comes from RogControl's Statistics chart: 2 px lines, gaps break the line, and with more samples than
    // pixels each pixel column keeps its lowest and highest value so short peaks stay visible (Core's LineDecimator: the
    // sample positions are worked out once per run for all lines of a graph, then each line reads only its values).
    //
    // Mouse: point = cursor in every chart, with a tooltip of every run's values in the chart under the pointer;
    // wheel = zoom in or out at the pointer (Shift + wheel scrolls the page); click = pin the cursor (right click or Esc
    // frees it); drag = zoom to the dragged range; right drag = move in time; double click = show everything.
    //
    // Layers, from the back: the chart itself (grid, times), the lines (limit bands, markers, lines), the markers' labels,
    // and a light layer on top (cursor line, dots, tooltip, dragged range), so moving the mouse redraws only the light
    // layer. WPF keeps the lines' layer as a bitmap: whatever changes on top of a chart, or scrolls it, makes WPF paint all
    // of the chart's shapes there again, and without the bitmap it worked out every line's outline anew for each frame,
    // which stuttered with a CPU's many cores in view. The y scale and the line geometries are worked out again only when
    // the window, the size, the data, a run's alignment or the hidden lines change. A chart scrolled out of view is drawn
    // when it comes into view again.
    public sealed class Chart : FrameworkElement
    {
        static Brush Grid;
        static Pen GridPen;
        static Pen CursorPen;
        static Pen PinPen;
        static Pen MarkerPen;
        // Hardware errors (WHEA) and alerts stand out from start, end and notes: solid lines in the status colours.
        static Pen WheaPen;
        static Pen AlertPen;
        static Pen RingPen;
        static Brush SelBrush;
        static readonly Typeface Face = new Typeface(Ui.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        const double Left = 56, Right = 12, Top = 8, Bottom = 20;
        static readonly double[] TimeSteps = { 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 10800, 21600, 43200, 86400 };

        readonly Workspace _ws;
        readonly Group _g;
        readonly Run _only;
        readonly Dictionary<string, Pen> _pens = new Dictionary<string, Pen>();

        double _downX;
        bool _selecting, _panning, _down, _hovered;
        double _panLast;

        readonly Drawn _lines = new Drawn(), _labels = new Drawn();
        readonly Layer _layer;
        // Redraws skipped while the chart was out of view.
        bool _linesStale, _layerStale;
        ScrollViewer _scroll;

        // What the y scale and the lines were worked out for (window, size, hidden lines, each run's samples and alignment).
        readonly List<double> _key = new List<double>(), _keyNow = new List<double>();
        bool _scaled, _hasData;
        double _ymin, _ymax, _ystep;
        // The lines for _key, each with its series and dash (the run's line style in the overlay, else none); built
        // when the chart is drawn after the key changed.
        readonly List<Tuple<SeriesInfo, StreamGeometry, double[]>> _geos = new List<Tuple<SeriesInfo, StreamGeometry, double[]>>();
        bool _geosValid;

        public Chart(Workspace ws, Group g, Run only, double height)
        {
            _ws = ws;
            _g = g;
            _only = only;
            Height = height;
            ClipToBounds = true;
            Cursor = Cursors.Cross;
            Focusable = true;
            _layer = new Layer(this) { IsHitTestVisible = false };
            AddVisualChild(_lines);
            AddVisualChild(_labels);
            AddVisualChild(_layer);
            // Shown again (another page, a fold opened): draw what was skipped meanwhile.
            IsVisibleChanged += (s, a) => { if (IsVisible) RefreshIfInView(); };
        }

        // The light layer: cursor, dots, tooltip and the dragged range.
        sealed class Layer : FrameworkElement
        {
            readonly Chart _c;
            public Layer(Chart c) { _c = c; }
            protected override void OnRender(DrawingContext dc) { _c.RenderLayer(dc); }
        }

        protected override int VisualChildrenCount { get { return 3; } }

        protected override Visual GetVisualChild(int index)
        {
            switch (index)
            {
                case 0: return _lines;
                case 1: return _labels;
                case 2: return _layer;
                default: throw new ArgumentOutOfRangeException("index");
            }
        }

        // A layer the mouse goes through: WPF would compare the pointer with every line at each mouse move.
        sealed class Drawn : DrawingVisual
        {
            protected override HitTestResult HitTestCore(PointHitTestParameters p) { return null; }
        }

        // The mouse is the chart's own on its whole rectangle, whatever is drawn there.
        protected override HitTestResult HitTestCore(PointHitTestParameters p)
        {
            return new Rect(RenderSize).Contains(p.HitPoint) ? new PointHitTestResult(this, p.HitPoint) : null;
        }

        // The lines' bitmap has the screen's resolution, or they would look soft on a scaled display. None while the graphs
        // are saved as a picture, which is larger than the screen.
        void CacheLines()
        {
            if (_picture) { _lines.CacheMode = null; return; }
            double scale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var now = _lines.CacheMode as BitmapCache;
            if (now == null || now.RenderAtScale != scale) _lines.CacheMode = new BitmapCache(scale) { SnapsToDevicePixels = true };
        }

        // Moved to a screen with another scale.
        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            Invalidate(true);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            _layer.Measure(availableSize);
            return new Size(0, 0);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _layer.Arrange(new Rect(finalSize));
            return finalSize;
        }

        // The layer is arranged, and drawn, before this chart has its new width: drawn again now, or a pinned cursor would
        // stay where it was in the old width.
        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            _layer.InvalidateVisual();
        }

        // Called by the charts panel: lines = the window or the data changed (else only the cursor or the dragged range).
        public void Invalidate(bool lines)
        {
            if (lines) _linesStale = true;
            _layerStale = true;
            RefreshIfInView();
        }

        // Draws what was skipped while out of view, if the chart is in view now (also called when the page scrolls).
        public void RefreshIfInView()
        {
            if ((!_linesStale && !_layerStale) || !InView()) return;
            if (_linesStale) InvalidateVisual();
            if (_layerStale) _layer.InvalidateVisual();
        }

        // True while the graphs are saved as a picture: no values box, so a pinned cursor does not cover every graph, and
        // the lines as shapes, sharp at the picture's size.
        bool _picture;

        public void ForPicture(bool on)
        {
            _picture = on;
            CacheLines();
            _layer.InvalidateVisual();
        }

        // Draws what was skipped, in view or not (before the graphs are saved as a picture).
        public void RefreshAll()
        {
            if (_linesStale) InvalidateVisual();
            if (_layerStale) _layer.InvalidateVisual();
        }

        bool InView()
        {
            if (!IsVisible) return false;
            if (_scroll == null)
            {
                DependencyObject p = VisualTreeHelper.GetParent(this);
                while (p != null && !(p is ScrollViewer)) p = VisualTreeHelper.GetParent(p);
                _scroll = p as ScrollViewer;
                if (_scroll == null) return true;
            }
            try
            {
                var r = TransformToAncestor(_scroll).TransformBounds(new Rect(RenderSize));
                return r.IntersectsWith(new Rect(0, 0, _scroll.ActualWidth, _scroll.ActualHeight));
            }
            catch (InvalidOperationException) { return true; }
        }

        static Pen Frozen(Pen p) { p.Freeze(); return p; }
        // Theme colours: set now and again when the theme changes (Theme.Use).
        static Chart()
        {
            Theme.Use(() =>
            {
                Grid = Ui.Br("#434953");
                GridPen = Frozen(new Pen(Grid, 1));
                CursorPen = Frozen(new Pen(Ui.Br("#98A2B0"), 1));
                PinPen = Frozen(new Pen(Ui.Br("#F0F1F3"), 1.5));
                MarkerPen = Frozen(new Pen(Ui.Br("#8A93A1"), 1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) });
                WheaPen = Frozen(new Pen(Ui.Bad, 1.5));
                AlertPen = Frozen(new Pen(Ui.Warn, 1.5) { DashStyle = new DashStyle(new double[] { 6, 3 }, 0) });
                RingPen = Frozen(new Pen(Ui.Surface, 2));
                SelBrush = Ui.Br("#30F0F1F3");
                TipBack = Ui.Br("#F01B1E22");
                // A lane's compact box lets the lines show through a little (the same colour, see-through).
                var lane = TipBack.Clone();
                lane.Opacity = 0.92;
                lane.Freeze();
                LaneTipBack = lane;
                var plate = Ui.Surface.Clone();
                plate.Opacity = 0.8;
                plate.Freeze();
                LabelBack = plate;
                TipEdge = Frozen(new Pen(Ui.Br("#6B7380"), 1));
                ThermalBand = Ui.Br("#26FF6E6E");
                OtherBand = Ui.Br("#22FFB74D");
            });
        }


        FormattedText Text(string s, Brush b, double size = 12.5)
        {
            return new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        double PlotWidth { get { return Math.Max(1, ActualWidth - Left - Right); } }
        double X(double t) { return Left + (t - _ws.XMin) / (_ws.XMax - _ws.XMin) * PlotWidth; }
        double TimeAt(double x) { return _ws.XMin + (x - Left) / PlotWidth * (_ws.XMax - _ws.XMin); }

        IEnumerable<Run> DrawRuns { get { return _only != null ? new[] { _only } : (IEnumerable<Run>)_ws.Runs; } }

        double PlotHeight { get { return ActualHeight - Top - Bottom; } }
        double Y(double v) { return Top + PlotHeight - (v - _ymin) / (_ymax - _ymin) * PlotHeight; }

        bool CanDraw { get { return ActualWidth - Left - Right >= 20 && PlotHeight >= 20 && _ws.XMax > _ws.XMin; } }

        // The y scale over every run of the group in the window (also the runs of other lanes), worked out again only
        // when the window, the size, the hidden lines or a run's samples or alignment changed. False: no data to show.
        bool Scale()
        {
            _keyNow.Clear();
            _keyNow.Add(_ws.XMin); _keyNow.Add(_ws.XMax); _keyNow.Add(_ws.HiddenVersion);
            foreach (var r in _ws.Runs) { _keyNow.Add(r.Slot); _keyNow.Add(r.Rec.Count); _keyNow.Add(r.Anchor); _keyNow.Add(r.Offset); }
            // The group's part of the key ends here; the chart's own size comes last (the shared y scale leaves it out).
            int groupKey = _keyNow.Count;
            _keyNow.Add(ActualWidth); _keyNow.Add(ActualHeight);
            if (_scaled && SameKey()) return _hasData;
            _key.Clear();
            _key.AddRange(_keyNow);
            _scaled = true;
            _geosValid = false;
            _geos.Clear();
            _bandsValid = false;
            _bands.Clear();

            // The lanes of a graph (side by side) share one y scale over all runs: worked out by the first lane that
            // needs it, the others take it (it does not depend on the chart's size, so the key leaves that out).
            var shared = Ranges.GetValue(_g, g => new YRange());
            bool same = shared.Key.Count == groupKey;
            for (int i = 0; same && i < groupKey; i++) same = shared.Key[i].Equals(_key[i]);
            if (same)
            {
                _hasData = shared.HasData;
                _ymin = shared.Min; _ymax = shared.Max; _ystep = shared.Step;
                return _hasData;
            }
            shared.Key.Clear();
            for (int i = 0; i < groupKey; i++) shared.Key.Add(_key[i]);
            _hasData = YScale(out _ymin, out _ymax, out _ystep);
            shared.HasData = _hasData;
            shared.Min = _ymin; shared.Max = _ymax; shared.Step = _ystep;
            return _hasData;
        }

        // A group's y scale and what it was worked out for (the key of Scale without the chart's width and height).
        sealed class YRange
        {
            public readonly List<double> Key = new List<double>();
            public bool HasData;
            public double Min, Max, Step;
        }

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Group, YRange> Ranges = new System.Runtime.CompilerServices.ConditionalWeakTable<Group, YRange>();

        // The lowest and highest value of the group's visible lines in the window over every run, as a scale with about
        // three steps. False: no value there.
        bool YScale(out double ymin, out double ymax, out double ystep)
        {
            ymin = ymax = ystep = 0;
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
                    var vals = CollectionsMarshal.AsSpan(d.Values);
                    int end = Math.Min(i1, vals.Length - 1);
                    for (int i = i0; i <= end; i++)
                    {
                        float v = vals[i];
                        if (float.IsNaN(v) || float.IsInfinity(v)) continue;
                        if (v < lo) lo = v;
                        if (v > hi) hi = v;
                    }
                }
            }
            if (lo == double.MaxValue) return false;
            bool percent = _g.Unit == "%";
            if (hi - lo < 1e-9 * Math.Max(1, Math.Abs(hi))) { double pad = Math.Max(1, Math.Abs(hi) * 1e-3); lo -= pad; hi += pad; }
            if (percent) { lo = Math.Min(0, lo); hi = Math.Max(100, hi); }
            double step = Nice((hi - lo) / 3);
            ymin = Math.Floor(lo / step) * step;
            ymax = Math.Ceiling(hi / step) * step;
            if (ymax - ymin < step) ymax = ymin + step;
            if (lo >= 0 && ymin < 0) ymin = 0;
            ystep = step;
            return true;
        }

        bool SameKey()
        {
            if (_key.Count != _keyNow.Count) return false;
            for (int i = 0; i < _key.Count; i++) if (!_key[i].Equals(_keyNow[i])) return false;
            return true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            _linesStale = false;
            CacheLines();
            using (var lines = _lines.RenderOpen())
            using (var labels = _labels.RenderOpen())
                Draw(dc, lines, labels);
        }

        // dc: the chart itself; over and labelled: the layers of the lines and of the markers' labels (empty without data).
        void Draw(DrawingContext dc, DrawingContext over, DrawingContext labelled)
        {
            double w = ActualWidth, h = ActualHeight;
            double pw = w - Left - Right, ph = h - Top - Bottom;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            if (!CanDraw) return;

            bool data = Scale();
            DrawTimes(dc, pw, h);
            if (!data)
            {
                var t = Text(_only != null && _only.Rec.Series.All(x => _g.Series.All(y => y.Id != x.Info.Id)) ? Loc.T("This run has none of these sensors") : Loc.T("No data in this time span"), Ui.Muted);
                dc.DrawText(t, new Point(Left + (pw - t.Width) / 2, Top + (ph - t.Height) / 2));
                return;
            }

            int lines = (int)Math.Min(50, Math.Round((_ymax - _ymin) / _ystep));
            string format = StepFormat(_ystep);
            for (int k = 0; k <= lines; k++)
            {
                double g = _ymin + k * _ystep;
                double y = Math.Round(Y(g)) + 0.5;
                dc.DrawLine(GridPen, new Point(Left, y), new Point(Left + pw, y));
                var t = Text(g.ToString(format, CultureInfo.CurrentCulture), Ui.Muted);
                dc.DrawText(t, new Point(Left - 6 - t.Width, y - t.Height / 2));
            }

            over.PushClip(new RectangleGeometry(new Rect(Left, 0, pw, h)));
            DrawBands(over, pw, ph);
            var labels = DrawMarkers(over, pw, ph);
            if (!_geosValid)
            {
                bool overlay = _only == null && _ws.Runs.Count > 1;
                foreach (var r in DrawRuns)
                {
                    // The run's sample positions are worked out once for all of this graph's lines.
                    int i0, i1;
                    Window(r, out i0, out i1);
                    if (i1 < i0) continue;
                    bool prepared = false;
                    foreach (var s in _g.Series)
                    {
                        if (!_ws.Visible(s)) continue;
                        var values = r.Rec.Get(s.Id);
                        if (values == null) continue;
                        if (!prepared)
                        {
                            Lines.Prepare(r.Rec, i0, i1, Math.Max(5, r.Rec.TypicalStep() * 3), r.Anchor, r.Offset, _ws.XMin, _ws.XMax, Left, PlotWidth);
                            prepared = true;
                        }
                        _geos.Add(Tuple.Create(s, BuildLine(values), overlay ? r.Dash : null));
                    }
                }
                _geosValid = true;
            }
            // The highlighted series last, on top; the others faded while one is highlighted.
            string hl = _ws.Highlight;
            foreach (var l in _geos)
                if (l.Item1.Id != hl) over.DrawGeometry(null, PenFor(_ws.ColorOf(l.Item1.Id), l.Item3, hl != null, false), l.Item2);
            if (hl != null)
                foreach (var l in _geos)
                    if (l.Item1.Id == hl) over.DrawGeometry(null, PenFor(_ws.ColorOf(l.Item1.Id), l.Item3, false, true), l.Item2);
            // The markers' labels over the lines, each on a plate of the card's colour: under a busy line they were unreadable.
            labelled.PushClip(new RectangleGeometry(new Rect(Left, 0, pw, h)));
            foreach (var l in labels)
            {
                labelled.DrawRoundedRectangle(LabelBack, null, new Rect(l.Item2.X - 2, l.Item2.Y, l.Item1.Width + 4, l.Item1.Height), 2, 2);
                labelled.DrawText(l.Item1, l.Item2);
            }
            labelled.Pop();
            over.Pop();
        }

        // The light layer: dragged range, cursor line with a dot on every line, and the tooltip.
        void RenderLayer(DrawingContext dc)
        {
            _layerStale = false;
            if (!CanDraw) return;
            double pw = ActualWidth - Left - Right, ph = PlotHeight, h = ActualHeight;
            bool data = Scale();
            DrawOverlay(dc, pw, ph, data);
            if (data) DrawTooltip(dc, h);
        }

        static Brush TipBack, LaneTipBack, LabelBack;
        static Pen TipEdge;

        // Next to the cursor in every graph (the cursor is shared, so each graph shows its own values at the same moment):
        // this chart's sensors, a column per run with its value at the cursor, and a column per run B-D with its
        // difference to A. A lane of the side by side view shows only its own run. As many lines as fit; the rest are in
        // the table. Marker texts show only in the graph under the pointer. A lane is narrow, so its box is compact: a colour
        // swatch and the value per line (the legend names the colours), see-through, inside the plot on the side of the
        // cursor with more room.
        void DrawTooltip(DrawingContext dc, double h)
        {
            var cur = _ws.Cursor;
            if (_picture || _selecting || _panning || !cur.HasValue || cur.Value < _ws.XMin || cur.Value > _ws.XMax) return;
            var runs = DrawRuns.ToList();
            int n = runs.Count;
            var list = _g.Series.Where(_ws.Visible).ToList();
            if (n == 0 || list.Count == 0) return;
            double t = cur.Value;
            bool compact = _only != null;
            const double pad = 7, gap = 12, lineH = 15, sw = 9;

            // Columns: name | A..D | B−A..D−A
            int cols = 1 + n + Math.Max(0, n - 1);
            var header = new FormattedText[cols];
            header[0] = Text(Ui.Dur(t, true) + (_ws.Pinned ? Loc.T("  pinned") : ""), Ui.Muted, 12.5);
            if (n > 1)
            {
                for (int i = 0; i < n; i++) header[1 + i] = Text(runs[i].ShortHeading, Ui.Muted, 12.5);
                for (int i = 1; i < n; i++) header[n + i] = Text(runs[i].Letter + "−" + runs[0].Letter, Ui.Muted, 12.5);
            }
            int fit = Math.Max(1, (int)((h - 4 - pad * 2) / lineH) - 1);
            var shown = list.Take(list.Count > fit ? fit - 1 : fit).ToList();
            int more = list.Count - shown.Count;
            var rows = new List<FormattedText[]>();
            foreach (var s in shown)
            {
                var cells = new FormattedText[cols];
                if (!compact)
                {
                    var name = Text(_g.Label(s), Ui.Text, 12.5);
                    name.MaxTextWidth = 150;
                    name.MaxLineCount = 1;
                    name.Trimming = TextTrimming.CharacterEllipsis;
                    cells[0] = name;
                }
                double a = double.NaN;
                for (int i = 0; i < n; i++)
                {
                    int idx;
                    double v = Workspace.ValueAt(runs[i], s, t, out idx);
                    if (i == 0) a = v;
                    cells[1 + i] = Text(Fmt.Value(v, _g.Type), Ui.Text, 12.5);
                    if (i > 0) cells[n + i] = Text(Fmt.Delta(v - a, _g.Type), Ui.Muted, 12.5);
                }
                rows.Add(cells);
            }
            var widths = new double[cols];
            for (int c = 0; c < cols; c++)
            {
                if (header[c] != null && c > 0) widths[c] = header[c].Width;
                foreach (var r in rows) if (r[c] != null) widths[c] = Math.Max(widths[c], c == 0 ? r[c].Width + sw + 5 : r[c].Width);
            }
            if (compact) widths[0] = sw;
            var moreText = more > 0 ? Text(Loc.F("+{0} more in the table", more), Ui.Muted, 12.5) : null;
            // The full text of markers at the cursor (WHEA errors, alerts, notes), in their colour, under the time.
            var marks = _hovered ? MarkerTexts(t, _only == null && n > 1) : new List<FormattedText>();
            double w = widths.Sum() + gap * (cols - 1);
            w = Math.Max(w, header[0].Width);
            if (moreText != null) w = Math.Max(w, moreText.Width);
            foreach (var m in marks) w = Math.Max(w, m.Width);
            w += pad * 2;
            double marksH = marks.Sum(m => m.Height + 2);
            double boxH = pad * 2 + lineH * (1 + rows.Count + (moreText != null ? 1 : 0)) + marksH;

            double cx = X(t);
            double x0;
            if (compact)
            {
                // Inside the plot, on the side of the cursor with more room; never over the y axis labels.
                double right = Left + PlotWidth;
                x0 = right - cx >= cx - Left ? cx + 10 : cx - 10 - w;
                x0 = Math.Max(Left + 2, Math.Min(x0, right - 2 - w));
                x0 = Math.Max(Left, x0);
            }
            else
            {
                x0 = cx + 14;
                if (x0 + w > ActualWidth - 2) x0 = cx - 14 - w;
                x0 = Math.Max(2, x0);
            }
            double y0 = Top + 2;
            if (y0 + boxH > h - 2) y0 = Math.Max(0, h - 2 - boxH);
            dc.DrawRoundedRectangle(compact ? LaneTipBack : TipBack, TipEdge, new Rect(x0, y0, w, boxH), 5, 5);

            double y = y0 + pad;
            dc.DrawText(header[0], new Point(x0 + pad, y));
            double colX = x0 + pad + widths[0] + gap;
            for (int c = 1; c < cols; c++)
            {
                if (header[c] != null) dc.DrawText(header[c], new Point(colX + widths[c] - header[c].Width, y));
                colX += widths[c] + gap;
            }
            foreach (var m in marks)
            {
                dc.DrawText(m, new Point(x0 + pad, y + lineH));
                y += m.Height + 2;
            }
            for (int k = 0; k < rows.Count; k++)
            {
                y += lineH;
                var r = rows[k];
                dc.DrawRoundedRectangle(_ws.ColorOf(shown[k].Id), null, new Rect(x0 + pad, y + (lineH - sw) / 2 - 1, sw, sw), 2, 2);
                if (r[0] != null) dc.DrawText(r[0], new Point(x0 + pad + sw + 5, y));
                colX = x0 + pad + widths[0] + gap;
                for (int c = 1; c < cols; c++)
                {
                    if (r[c] != null) dc.DrawText(r[c], new Point(colX + widths[c] - r[c].Width, y));
                    colX += widths[c] + gap;
                }
            }
            if (moreText != null) dc.DrawText(moreText, new Point(x0 + pad, y + lineH));
        }

        // Markers within a few pixels of the cursor (at most three), as text in their colour; with several runs each starts
        // with its run's letter.
        List<FormattedText> MarkerTexts(double t, bool letters)
        {
            var list = new List<FormattedText>();
            double near = 5 * (_ws.XMax - _ws.XMin) / PlotWidth;
            foreach (var r in DrawRuns)
                foreach (var m in r.Rec.Markers)
                {
                    if (Math.Abs(r.ToView(m.T) - t) > near || list.Count >= 3) continue;
                    string text = m.Text.Length > 300 ? m.Text.Substring(0, 299) + "…" : m.Text;
                    var ft = Text((letters ? r.Letter + ": " : "") + text, MarkerBrush(m.Kind), 12.5);
                    ft.MaxTextWidth = 340;
                    ft.MaxLineCount = 3;
                    ft.Trimming = TextTrimming.CharacterEllipsis;
                    list.Add(ft);
                }
            return list;
        }

        // Sample indexes of a run inside the window, one more on each side so lines reach the edges.
        void Window(Run r, out int i0, out int i1)
        {
            i0 = Math.Max(0, r.Rec.LowerBound(r.ToRec(_ws.XMin)) - 1);
            i1 = Math.Min(r.Rec.Count - 1, r.Rec.LowerBound(r.ToRec(_ws.XMax)));
        }

        // Selection band and cursor (with a dot on every line), drawn over the lines.
        void DrawOverlay(DrawingContext dc, double pw, double ph, bool data)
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
            if (!data) return;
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
            // A window far beyond any recording (or not a number) gets no times: adding the step would not move t.
            if (!(span > 0) || double.IsInfinity(span) || Math.Abs(_ws.XMin) > 1e12 || Math.Abs(_ws.XMax) > 1e12) return;
            double want = Math.Max(2, pw / 110);
            double step = TimeSteps.FirstOrDefault(s => span / s <= want, TimeSteps[TimeSteps.Length - 1] * Math.Ceiling(span / want / TimeSteps[TimeSteps.Length - 1]));
            var clock = ClockRun();
            double first = Math.Ceiling(_ws.XMin / step) * step;
            double lastRight = double.MinValue;
            int ticks = 0;
            for (double t = first; t <= _ws.XMax + 1e-9 && ticks < 200; t += step, ticks++)
            {
                double x = Math.Round(X(t)) + 0.5;
                dc.DrawLine(GridPen, new Point(x, h - Bottom), new Point(x, h - Bottom + 3));
                string label = clock != null
                    ? ClockTime(clock, t).ToString(step < 60 ? "HH:mm:ss" : "HH:mm", CultureInfo.CurrentCulture)
                    : Ui.Dur(t, step < 1);
                var ft = Text(label, Ui.Muted);
                double lx = Math.Max(0, Math.Min(ActualWidth - ft.Width, x - ft.Width / 2));
                if (lx < lastRight + 6) continue;
                dc.DrawText(ft, new Point(lx, h - Bottom + 3));
                lastRight = lx + ft.Width;
            }
        }

        static DateTime ClockTime(Run r, double viewT)
        {
            try { return r.Rec.TimeAt(r.ToRec(viewT)); }
            catch (ArgumentOutOfRangeException) { return r.Rec.Start; }
        }

        // With one run aligned at its start, the time axis shows the clock time; otherwise time from the anchor.
        Run ClockRun()
        {
            if (_ws.Runs.Count != 1) return null;
            var r = _ws.Runs[0];
            return r.Anchor == 0 && r.Offset == 0 && r.Rec.Start.Year > 2000 ? r : null;
        }

        // ---------- limit bands ----------

        // Where a run was at a thermal (red) or power, current or other limit (amber): translucent bands behind the lines,
        // from the run's RunAnalysis (worked out once per run). The rectangles are made when the lines are (same key) and kept.
        static Brush ThermalBand, OtherBand;
        readonly List<Tuple<Brush, Geometry>> _bands = new List<Tuple<Brush, Geometry>>();
        bool _bandsValid;

        void DrawBands(DrawingContext dc, double pw, double ph)
        {
            if (!_bandsValid)
            {
                _bandsValid = true;
                var thermal = new StreamGeometry();
                var other = new StreamGeometry();
                bool anyThermal = false, anyOther = false;
                using (var ct = thermal.Open())
                using (var co = other.Open())
                    foreach (var r in DrawRuns)
                    {
                        var a = _ws.AnalysisOf(r);
                        if (a == null || a.Limits == null) continue;
                        foreach (var b in a.Limits.Bands)
                        {
                            double x0 = Math.Max(Left, X(r.ToView(b.From))), x1 = Math.Min(Left + pw, X(r.ToView(b.To)));
                            if (x1 < Left || x0 > Left + pw || x1 < x0) continue;
                            if (x1 - x0 < 1) x1 = x0 + 1;
                            var ctx = b.Reason == LimitReason.Thermal ? ct : co;
                            if (b.Reason == LimitReason.Thermal) anyThermal = true; else anyOther = true;
                            ctx.BeginFigure(new Point(x0, Top), true, true);
                            ctx.LineTo(new Point(x1, Top), false, false);
                            ctx.LineTo(new Point(x1, Top + ph), false, false);
                            ctx.LineTo(new Point(x0, Top + ph), false, false);
                        }
                    }
                thermal.Freeze();
                other.Freeze();
                if (anyOther) _bands.Add(Tuple.Create(OtherBand, (Geometry)other));
                if (anyThermal) _bands.Add(Tuple.Create(ThermalBand, (Geometry)thermal));
            }
            foreach (var b in _bands) dc.DrawGeometry(b.Item1, null, b.Item2);
        }

        // ---------- markers ----------


        // The colour of a marker's line and label: WHEA hardware errors red, alerts amber, benchmark start, end and notes grey.
        public static Brush MarkerBrush(MarkerKind kind)
        {
            switch (kind)
            {
                case MarkerKind.Whea: return Ui.Bad;
                case MarkerKind.Alert: return Ui.Warn;
                default: return Ui.Muted;
            }
        }

        static Pen MarkerPenOf(MarkerKind kind)
        {
            switch (kind)
            {
                case MarkerKind.Whea: return WheaPen;
                case MarkerKind.Alert: return AlertPen;
                default: return MarkerPen;
            }
        }

        // Each marker's label goes right of its line, or left of it where it would run past the plot's right edge; labels
        // that would overlap the one before go a row lower. Draws the lines and returns the labels with their places.
        List<Tuple<FormattedText, Point>> DrawMarkers(DrawingContext dc, double pw, double ph)
        {
            var labels = new List<Tuple<FormattedText, Point>>();
            var rows = new double[3] { double.MinValue, double.MinValue, double.MinValue };
            bool letters = _only == null && _ws.Runs.Count > 1;
            foreach (var r in DrawRuns)
                foreach (var m in r.Rec.Markers)
                {
                    double t = r.ToView(m.T);
                    if (t < _ws.XMin || t > _ws.XMax) continue;
                    double x = Math.Round(X(t)) + 0.5;
                    dc.DrawLine(MarkerPenOf(m.Kind), new Point(x, Top), new Point(x, Top + ph));
                    var ft = Text((letters ? r.Letter + ": " : "") + (m.Kind == MarkerKind.Whea ? Loc.T("Hardware error") : Short(m.Text)), MarkerBrush(m.Kind), 12);
                    double lx = x + 3 + ft.Width <= Left + pw ? x + 3 : Math.Max(Left + 2, x - 3 - ft.Width);
                    for (int row = 0; row < rows.Length; row++)
                    {
                        if (lx < rows[row] + 6) continue;
                        labels.Add(Tuple.Create(ft, new Point(lx, Top + row * (ft.Height + 1))));
                        rows[row] = lx + ft.Width;
                        break;
                    }
                }
            return labels;
        }

        static string Short(string s) { return s.Length > 40 ? s.Substring(0, 39) + "…" : s; }

        // The pen of a line: its series' colour, the run's dash in the overlay, faded while another line is highlighted,
        // thicker while it is highlighted. Made once per combination and kept.
        Pen PenFor(Brush color, double[] dash, bool faded, bool thick)
        {
            string key = color.ToString() + "|" + (dash == null ? "" : string.Join(",", dash)) + "|" + faded + "|" + thick;
            Pen p;
            if (_pens.TryGetValue(key, out p)) return p;
            Brush b = color;
            if (faded) { b = color.Clone(); b.Opacity = 0.22; b.Freeze(); }
            // Round corners only where they can be seen: they take most of the time of painting a line.
            p = new Pen(b, thick ? 3 : 2) { LineJoin = thick ? PenLineJoin.Round : PenLineJoin.Bevel, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (dash != null) { p.DashStyle = new DashStyle(dash, 0); p.DashCap = PenLineCap.Flat; }
            p.Freeze();
            _pens[key] = p;
            return p;
        }

        // Shared by every chart (all draw on the UI thread): the decimation and its point buffer are reused.
        static readonly LineDecimator Lines = new LineDecimator();
        static readonly List<LinePoint> LinePoints = new List<LinePoint>();

        // The line of one series of the run Lines was prepared for, in pixels of the current size and y scale: gaps break
        // it, and in a dense window each pixel column keeps its lowest and highest value (LineDecimator).
        StreamGeometry BuildLine(SeriesData data)
        {
            Lines.Build(data.Values, LinePoints);
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
                foreach (var p in LinePoints)
                {
                    var pt = new Point(p.X, Y(p.V));
                    if (p.Begin) ctx.BeginFigure(pt, false, false); else ctx.LineTo(pt, true, false);
                }
            geo.Freeze();
            return geo;
        }

        // As many decimals as the axis step needs, so two lines never show the same number (a voltage moving by 0.002 V).
        static string StepFormat(double step)
        {
            if (!(step < 1)) return "0";
            int decimals = (int)Math.Min(6, Math.Max(2, Math.Ceiling(-Math.Log10(step) - 1e-9)));
            return "0." + new string('#', decimals);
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
                _ws.FireCursor();
                return;
            }
            // A pinned cursor does not move; the chart under the pointer adds the marker texts to its values box.
            if (!_hovered) { _hovered = true; if (_ws.Pinned) _layer.InvalidateVisual(); }
            _ws.SetCursor(TimeAt(x));
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            _hovered = false;
            if (!_selecting && !_panning) _ws.SetCursor(null);
            _layer.InvalidateVisual();
        }

        // The mouse was taken away during a drag (Alt+Tab, a dialog, the graphs built again): end the drag, so no
        // range stays selected and the next click starts afresh.
        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (!_down && !_selecting && !_panning) return;
            _down = _selecting = _panning = false;
            if (_ws.SelA.HasValue || _ws.SelB.HasValue)
            {
                _ws.SelA = _ws.SelB = null;
                _ws.FireCursor();
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            Focus();
            if (e.ClickCount == 2)
            {
                // The first click of the double-click pinned the cursor: free it again (Fit's redraw shows that, one event;
                // the next mouse move puts the cursor back under the pointer).
                _down = false;
                _ws.Pinned = false;
                _ws.Cursor = null;
                _ws.Fit();
                e.Handled = true;
                return;
            }
            _downX = e.GetPosition(this).X;
            _down = true;
            _selecting = false;
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!_down) return;
            // Cleared before the capture is released, so OnLostMouseCapture sees no drag to cancel.
            bool selecting = _selecting;
            _down = _selecting = false;
            ReleaseMouseCapture();
            double x = e.GetPosition(this).X;
            if (selecting)
            {
                double a = TimeAt(_downX), b = TimeAt(x);
                _ws.SelA = _ws.SelB = null;
                if (Math.Abs(x - _downX) > 6) _ws.ZoomTo(a, b); else _ws.FireCursor();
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
            double px = e.GetPosition(this).X;
            double x = Math.Max(Left, px);
            _ws.Zoom(TimeAt(x), Math.Pow(0.8, e.Delta / 120.0), () => TimeAt(px));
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
