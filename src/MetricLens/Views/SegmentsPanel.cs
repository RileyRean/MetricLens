using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // Compare page, under the runs' results: the tests inside the benchmark (3DMark's graphics tests, its CPU test, ...),
    // found in the sensors (Segments) and compared run by run (SegmentComparison). On top a sentence per run, then a time
    // line per run with its tests, then the numbers of each test and in words what changed. A click on a test lines the
    // runs up at its start and shows it on the graphs. Hidden when the user compares manually, and when run A has no tests
    // that can be found (with the graphs hidden too, a line says so instead).
    public sealed class SegmentsPanel : StackPanel
    {
        // Narrower than this the table leaves the power columns out.
        const double NarrowBelow = 780;
        readonly Workspace _ws;
        readonly List<SegmentStrip> _strips = new List<SegmentStrip>();
        SegmentComparison _shown;
        bool _narrow;

        public SegmentsPanel(Workspace ws)
        {
            _ws = ws;
            Margin = new Thickness(28, 12, 14, 0);
            Visibility = Visibility.Collapsed;
            ws.Rebuild += Build;
            ws.Redraw += () => { foreach (var s in _strips) s.InvalidateVisual(); };
            RunMetaCache.Changed += path => { if (_ws.RunOf(path) != null) Build(); };
            SizeChanged += (s, a) => { if (a.WidthChanged && _shown != null && (ActualWidth < NarrowBelow) != _narrow) Build(); };
        }

        // The comparison on the card, for the Export menu; null when there is none.
        public ResultTable Table() { return _shown != null ? _shown.Table() : null; }

        static RunMeta Notes(Run r) { return RunMetaCache.Get(r.Rec.Path) ?? r.Meta; }

        public static SegmentComparison Compare(Workspace ws)
        {
            return SegmentComparison.Of(ws.Runs.Select(r => new SegmentInput
            {
                Letter = r.Letter, Rec = r.Rec, Parts = r.Parts, Summary = r.Summary, Limits = ws.AnalysisOf(r).Limits, Score = Notes(r).Score, ScoreUnit = Notes(r).ScoreUnit
            }).ToList());
        }

        void Build()
        {
            Children.Clear();
            _strips.Clear();
            _shown = null;
            _narrow = ActualWidth > 0 && ActualWidth < NarrowBelow;
            bool graphs = _ws.S.ShowsGraphs();
            var c = _ws.Runs.Count > 0 && _ws.S.ShowsSummary() ? Compare(_ws) : null;
            bool none = c != null && !c.Any;
            Visibility = c != null && (c.Any || !graphs) ? Visibility.Visible : Visibility.Collapsed;
            if (none && !graphs)
                Children.Add(Ui.Card(Ui.Stack(Ui.Title(Loc.T("Test by test")),
                    Ui.Note(Loc.F("No tests could be found in run {0}, so there is no summary. Its averages are above; choose Manual or Both on the toolbar to see the graphs.", _ws.Runs[0].Letter))), 0));
            if (c == null || none) return;
            _shown = c;
            var runs = c.Runs.Select(x => _ws.Runs.First(r => ReferenceEquals(r.Rec, x.Rec))).ToList();

            var whole = Ui.Button(Loc.T("Whole benchmark"), Loc.T("Lines the runs up at their first test again and shows the whole benchmark."));
            whole.Click += (s, a) => _ws.ShowPart(null);
            var box = new StackPanel();
            box.Children.Add(graphs ? Ui.Title(Loc.T("Test by test"), whole) : Ui.Title(Loc.T("Test by test")));
            foreach (var line in c.Headlines)
                box.Children.Add(new TextBlock { Text = line, FontSize = 16, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
            // Without the graphs there is nothing a click could show.
            if (graphs) box.Children.Add(Ui.Note(c.Runs.Count > 1 ? Loc.T("Click a test to line the runs up at its start and see it on the graphs.")
                : _ws.Runs.Count > 1 ? Loc.T("Click a test to see it on the graphs.")
                : Loc.T("Click a test to see it on the graphs. Choose a second run of the same benchmark above to compare them test by test.")));
            else if (_ws.Runs.Count == 1) box.Children.Add(Ui.Note(Loc.T("Choose a second run of the same benchmark above to compare them test by test.")));
            foreach (var x in c.Skipped)
                box.Children.Add(Ui.Note(_ws.Runs.Any(r => ReferenceEquals(r.Rec, x.Rec) && r.Live) ? Loc.F("Run {0} is still being recorded, so it is not in this summary.", x.Letter)
                    : Segments.SameTest(c.Runs[0].Rec, x.Rec) ? Loc.F("No tests could be found in run {0}, so it is not in this summary.", x.Letter)
                    : Loc.F("Run {0} is of another benchmark than run {1}, so it is not in this summary.", x.Letter, c.Runs[0].Letter)));

            // The time lines, one under the other on the same scale.
            var lines = new StackPanel { Margin = new Thickness(0, 8, 0, 10) };
            for (int i = 0; i < runs.Count; i++)
            {
                var strip = new SegmentStrip(runs, i) { Height = 26 };
                int run = i;
                if (graphs) strip.Clicked += part => Show(Row(run, part));
                else strip.Cursor = Cursors.Arrow;
                _strips.Add(strip);
                var line = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var badge = Ui.RunBadge(runs[i].Letter);
                badge.Margin = new Thickness(0, 0, 10, 0);
                DockPanel.SetDock(badge, Dock.Left);
                line.Children.Add(badge);
                line.Children.Add(strip);
                lines.Children.Add(line);
            }
            box.Children.Add(lines);
            box.Children.Add(Numbers(c));
            box.Children.Add(Ui.More(Loc.T("Benchmarks do not say when their tests start, so MetricLens reads it from the sensors: a test keeps the GPU or the CPU busy, and both rest while the next one loads. 3DMark's tests are named by their order (a graphics part before the usual ones is the demo); other benchmarks get numbered parts. Averages leave out the first and the last second of a test. Differences of a percent or so also happen between two runs without any change.")));
            Children.Add(Ui.Card(box, 0));
        }

        // The table's row for a part of a run, or -1 (a test run A does not have).
        int Row(int run, Segment part) { return _shown == null ? -1 : _shown.Rows.FindIndex(r => r.Cells[run] != null && ReferenceEquals(r.Cells[run].Part, part)); }

        void Show(int row)
        {
            if (_shown == null) return;
            if (row < 0) { _ws.Say(Loc.F("Run {0} does not have this test.", _shown.Runs[0].Letter)); return; }
            var cells = _shown.Rows[row].Cells;
            // One entry per open run: runs of another benchmark have none and stay where they are.
            _ws.ShowPart(_ws.Runs.Select(r =>
            {
                int i = _shown.Runs.FindIndex(x => ReferenceEquals(x.Rec, r.Rec));
                return i >= 0 && cells[i] != null ? cells[i].Part : null;
            }).ToList());
        }

        Grid Numbers(SegmentComparison c)
        {
            var cols = c.Columns.Where(k => !_narrow || !k.Key.EndsWith(".power", StringComparison.Ordinal)).ToList();
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star), MinWidth = 130 });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            foreach (var k in cols) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int row = 0;
            Func<int> next = () => { g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); return row++; };
            Action<FrameworkElement, int, int, int> put = (e, y, x, span) => { Grid.SetRow(e, y); Grid.SetColumn(e, x); Grid.SetColumnSpan(e, span); g.Children.Add(e); };

            int head = next();
            for (int k = 0; k < cols.Count; k++)
                put(new TextBlock { Text = cols[k].Label + "\n" + cols[k].Unit, Foreground = Ui.Muted, FontSize = 13, Margin = new Thickness(6, 0, 0, 4), TextTrimming = TextTrimming.CharacterEllipsis }, head, k + 2, 1);

            for (int r = 0; r < c.Rows.Count; r++)
            {
                var data = c.Rows[r];
                int at = r, top = next();
                put(new Border { Height = 1, Background = Ui.Br("#434953"), Margin = new Thickness(0, 4, 0, 6) }, top, 0, cols.Count + 2);
                int start = row;
                for (int i = 0; i < c.Runs.Count; i++)
                {
                    int y = next();
                    var x = data.Cells[i];
                    var badge = Ui.RunBadge(c.Runs[i].Letter);
                    badge.Margin = new Thickness(6, 2, 6, 2);
                    put(badge, y, 1, 1);
                    for (int k = 0; k < cols.Count; k++)
                    {
                        double v = x != null ? x.Get(cols[k].Key) : double.NaN, a = i > 0 ? data.Cells[0].Get(cols[k].Key) : double.NaN;
                        var t = Fmt.Tabular(new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 1, 0, 1), TextTrimming = TextTrimming.CharacterEllipsis });
                        t.Inlines.Add(new System.Windows.Documents.Run(Fmt.Value(v, cols[k].Type)) { FontWeight = FontWeights.SemiBold });
                        if (!double.IsNaN(v) && !double.IsNaN(a))
                        {
                            t.Inlines.Add(new System.Windows.Documents.Run("  " + Fmt.Delta(v - a, cols[k].Type)) { Foreground = Ui.Muted, FontSize = 13 });
                            t.ToolTip = Loc.F("{0}, {1}: run {2} {3} {4}, run {5} {6} {4} ({7})", data.Name, cols[k].Label, c.Runs[i].Letter, Fmt.Value(v, cols[k].Type), cols[k].Unit, c.Runs[0].Letter, Fmt.Value(a, cols[k].Type), Fmt.Percent(v - a, a));
                        }
                        put(t, y, k + 2, 1);
                    }
                    if (data.Findings[i].Length > 0)
                        put(new TextBlock { Text = data.Findings[i], TextWrapping = TextWrapping.Wrap, Foreground = Ui.Muted, Margin = new Thickness(6, 0, 0, 4) }, next(), 2, Math.Max(1, cols.Count));
                }
                // The test's name on the left opens it on the graphs; its length in each run under it.
                var name = new Button
                {
                    Style = (Style)Application.Current.FindResource("Tool"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(4, 1, 6, 1), Margin = new Thickness(-4, 0, 0, 0),
                    Content = new TextBlock { Text = data.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                    ToolTip = c.Runs.Count > 1 ? Loc.T("Line the runs up at the start of this test and show it on the graphs") : Loc.T("Show this test on the graphs")
                };
                AutomationProperties.SetName(name, data.Name);
                name.Click += (s, a) => Show(at);
                var plain = new TextBlock { Text = data.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 2) };
                var left = Ui.Stack(_ws.S.ShowsGraphs() ? (UIElement)name : plain, new TextBlock
                {
                    Text = string.Join("  ·  ", c.Runs.Select((x, i) => data.Cells[i] == null ? null : (c.Runs.Count > 1 ? x.Letter + " " : "") + ResultFormat.Duration(data.Cells[i].Part.Seconds)).Where(x => x != null)),
                    Foreground = Ui.Muted, FontSize = 13, TextWrapping = TextWrapping.Wrap
                });
                Grid.SetRowSpan(left, Math.Max(1, row - start));
                put(left, start, 0, 1);
            }
            return g;
        }
    }

    // One run's benchmark as a bar with its tests as blocks: blue the graphics tests, orange the CPU tests. All bars of the
    // card share one time scale (the runs' view time), so tests that are lined up stand under each other.
    public sealed class SegmentStrip : FrameworkElement
    {
        readonly List<Run> _runs;
        readonly int _at;
        public event Action<Segment> Clicked;

        public SegmentStrip(List<Run> runs, int at)
        {
            _runs = runs;
            _at = at;
            Cursor = Cursors.Hand;
            ToolTip = "";
            ToolTipOpening += (s, a) =>
            {
                var p = Under(Mouse.GetPosition(this).X);
                if (p == null) { a.Handled = true; return; }
                ToolTip = p.Name + "\n" + Loc.F("Run {0}: {1} to {2} of the recording, {3}", Run.Letter, Ui.Dur(p.From), Ui.Dur(p.To), ResultFormat.Duration(p.Seconds));
            };
        }

        Run Run { get { return _runs[_at]; } }

        // From the earliest benchmark start (or first test) to the latest end, in view time.
        void Scale(out double lo, out double hi)
        {
            lo = _runs.Min(r => r.ToView(Math.Min(r.Summary.From, r.Parts.Count > 0 ? r.Parts[0].From : r.Summary.From)));
            hi = _runs.Max(r => r.ToView(Math.Max(r.Summary.To, r.Parts.Count > 0 ? r.Parts[r.Parts.Count - 1].To : r.Summary.To)));
            if (!(hi > lo)) hi = lo + 1;
        }

        Segment Under(double x)
        {
            double lo, hi;
            Scale(out lo, out hi);
            double t = Run.ToRec(lo + x / Math.Max(1, ActualWidth) * (hi - lo));
            return Run.Parts.FirstOrDefault(p => t >= p.From && t <= p.To);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            var p = Under(e.GetPosition(this).X);
            var h = Clicked;
            if (p == null || h == null) return;
            e.Handled = true;
            h(p);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight, lo, hi;
            if (w < 10 || h < 4) return;
            dc.DrawRoundedRectangle(Ui.Inset, null, new Rect(0, 0, w, h), 4, 4);
            Scale(out lo, out hi);
            double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            foreach (var p in Run.Parts)
            {
                double a = Math.Max(0, (Run.ToView(p.From) - lo) / (hi - lo) * w), b = Math.Min(w, (Run.ToView(p.To) - lo) / (hi - lo) * w);
                if (b - a < 1) continue;
                var colour = Ui.Slots[p.Kind == SegmentKind.Graphics ? 0 : 1];
                var box = new Rect(a, 1, b - a, h - 2);
                dc.PushOpacity(0.3);
                dc.DrawRoundedRectangle(colour, null, box, 3, 3);
                dc.Pop();
                dc.DrawRectangle(colour, null, new Rect(a, 1, Math.Min(3, b - a), h - 2));
                if (b - a < 34) continue;
                var text = new FormattedText(p.Name, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(Ui.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 13, Ui.Text, dip)
                {
                    MaxTextWidth = b - a - 12, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
                };
                dc.DrawText(text, new Point(a + 9, (h - text.Height) / 2));
            }
        }
    }
}
