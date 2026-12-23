using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // The graphs: a row of quick time ranges, then one card per graph (CPU · Load, GPU · Temperatures, ...)
    // with a title that folds it, a legend whose entries switch lines on and off, and the chart (or one lane per run).
    public sealed class ChartsPanel : StackPanel
    {
        const int LegendColours = 8;
        readonly Workspace _ws;
        readonly List<Chart> _charts = new List<Chart>();
        // Graphs whose "+N more" legend is open (this session only).
        readonly HashSet<string> _openLegends = new HashSet<string>();

        readonly Action _toRecordings;

        public ChartsPanel(Workspace ws, Action toRecordings)
        {
            _ws = ws;
            _toRecordings = toRecordings;
            Margin = new Thickness(28, 12, 14, 12);
            ws.Rebuild += Build;
            ws.LegendChanged += Build;
            ws.Redraw += () => { foreach (var c in _charts) c.Invalidate(true); SyncRange(); };
            ws.CursorChanged += () => { foreach (var c in _charts) c.Invalidate(false); };
            // Charts out of view skip their redraws; scrolling them into view draws them.
            Loaded += (s, a) =>
            {
                if (_scroll != null) return;
                DependencyObject p = VisualTreeHelper.GetParent(this);
                while (p != null && !(p is ScrollViewer)) p = VisualTreeHelper.GetParent(p);
                _scroll = p as ScrollViewer;
                if (_scroll != null) _scroll.ScrollChanged += (o, e) => { foreach (var c in _charts) c.RefreshIfInView(); };
            };
            Build();
        }

        ScrollViewer _scroll;

        // "Reopen last comparison" on the empty page (set by the main window; LastCompare decides whether it shows).
        Action _reopenLast;
        public Action ReopenLast
        {
            get { return _reopenLast; }
            set { _reopenLast = value; if (_ws.Runs.Count == 0) Build(); }
        }

        void Build()
        {
            Children.Clear();
            _charts.Clear();
            _ranges.Clear();
            if (_ws.Runs.Count == 0)
            {
                var go = Ui.Button(Loc.T("Choose recordings"), Loc.T("The Recordings page lists everything the collector saved."));
                go.Click += (s, a) => { if (_toRecordings != null) _toRecordings(); };
                var head = new List<UIElement>();
                if (ReopenLast != null && LastCompare.Available(_ws))
                {
                    var re = Ui.Primary(Ui.Button(Loc.T("Reopen last comparison"), Loc.F("Open the runs of the last comparison again, lined up as they were:\n{0}", LastCompare.Describe(_ws))));
                    re.Click += (s, a) => ReopenLast();
                    head.Add(re);
                }
                head.Add(go);
                Children.Add(Ui.Card(Ui.Stack(
                    Ui.Title(Loc.T("Nothing open yet"), head.ToArray()),
                    Ui.Note(Loc.T("1. Press Choose recordings, click two to four runs, then Compare.")),
                    Ui.Note(Loc.T("2. The runs open next to each other, A on the left, each from the moment its benchmark started. The results on top show what changed.")),
                    Ui.Note(Loc.T("3. Point at a graph to read every run's values at that moment, or choose Summary on top for the difference in words.")),
                    Ui.More(Loc.T("Live opens what the collector records now. Open takes files from other places, and you can drop them on this window: MetricLens and RogControl recordings, HWiNFO CSV logs, and CSV files whose first column is a time. For more than four runs, use Many runs above.")))));
                return;
            }
            Children.Add(RangeRow());
            if (_ws.Groups.Count == 0)
                Children.Add(Ui.Card(Ui.Note(Loc.T("No sensors chosen. Open Shown sensors above and tick what to show, or press Essentials there."))));
            bool stacked = _ws.S.Stacked && _ws.Runs.Count > 1;
            foreach (var g in _ws.Groups) Children.Add(GroupCard(g, stacked));
        }

        Chart Add(Chart c) { _charts.Add(c); return c; }

        // ---------- quick time ranges ----------

        // The ranges of the row above the graphs; the one the window shows now is chosen.
        readonly List<Tuple<string, RadioButton>> _ranges = new List<Tuple<string, RadioButton>>();
        // The range picked last: preferred when several give the same window (a short run: 5 min, 30 min and All).
        string _range;

        UIElement RangeRow()
        {
            _ranges.Clear();
            double a, b;
            if (_ws.BenchmarkSpan(out a, out b)) RangeOption(Loc.K("Benchmark"), Loc.T("From the benchmark start to its end in every run"), () => _ws.ShowBenchmark());
            RangeOption(Loc.K("5 min"), Loc.T("The last 5 minutes"), () => _ws.ShowLast(300));
            RangeOption(Loc.K("30 min"), Loc.T("The last 30 minutes"), () => _ws.ShowLast(1800));
            RangeOption(Loc.K("2 h"), Loc.T("The last 2 hours"), () => _ws.ShowLast(7200));
            RangeOption(Loc.K("All"), Loc.T("Everything (or double-click a graph)"), () => _ws.Fit());
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            row.Children.Add(new TextBlock { Text = Loc.T("Show"), Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 10, 0) });
            row.Children.Add(Ui.Segmented("range", _ranges.Select(x => x.Item2).ToArray()));
            SyncRange();
            return row;
        }

        void RangeOption(string text, string tip, Action click)
        {
            // text is the range's key (English); the button shows its translation.
            var rb = new RadioButton { Content = Loc.Of(text), ToolTip = tip };
            // Click, not Checked: picking the chosen range again (after the live data moved on) applies it again.
            rb.Click += (s, a) => { _range = text; click(); SyncRange(); };
            _ranges.Add(Tuple.Create(text, rb));
        }

        // Marks the range the window shows now; none after a zoom or a move by hand.
        void SyncRange()
        {
            if (_ranges.Count == 0) return;
            var hits = _ranges.Where(x => Shows(x.Item1)).Select(x => x.Item1).ToList();
            string on = hits.Contains(_range) ? _range : hits.Contains("All") ? "All" : hits.FirstOrDefault();
            foreach (var x in _ranges) x.Item2.IsChecked = x.Item1 == on;
        }

        bool Shows(string range)
        {
            double lo, hi, a, b;
            _ws.DataRange(out lo, out hi);
            double eps = Math.Max(1e-3, (_ws.XMax - _ws.XMin) * 1e-6);
            switch (range)
            {
                case "Benchmark":
                    if (!_ws.BenchmarkSpan(out a, out b)) return false;
                    break;
                case "All": a = lo; b = hi; break;
                default:
                    double sec = range == "5 min" ? 300 : range == "30 min" ? 1800 : 7200;
                    a = Math.Max(lo, hi - sec); b = hi;
                    break;
            }
            return Math.Abs(_ws.XMin - a) < eps && Math.Abs(_ws.XMax - b) < eps;
        }

        // ---------- one graph ----------

        UIElement GroupCard(Group g, bool stacked)
        {
            bool folded = _ws.S.Collapsed.Contains(g.Key);
            var body = new StackPanel();

            // Title: click folds the graph to this line (remembered).
            var chevron = new TextBlock { Text = folded ? "" : "", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 10, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var title = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = folded ? Loc.T("Show this graph") : Loc.T("Fold this graph") };
            title.Children.Add(chevron);
            title.Children.Add(new TextBlock { Text = g.Title, FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            int hidden = g.Series.Count(s => !_ws.Visible(s));
            title.Children.Add(new TextBlock
            {
                Text = "   " + (g.Series.Count == 1 ? Loc.T("1 sensor") : Loc.F("{0} sensors", g.Series.Count)) + (hidden > 0 ? Loc.F(", {0} hidden", hidden) : ""),
                Foreground = Ui.Muted, FontSize = 13, VerticalAlignment = VerticalAlignment.Center
            });
            title.MouseLeftButtonUp += (s, a) =>
            {
                if (!_ws.S.Collapsed.Remove(g.Key)) _ws.S.Collapsed.Add(g.Key);
                _ws.S.Save();
                Build();
            };
            body.Children.Add(title);
            if (folded) return Ui.Card(body, 8);

            body.Children.Add(Legend(g));
            if (stacked)
            {
                // Side by side: one column per run, run A on the left, B to its right (and C, D after it), each with its
                // own lane of this graph. The lanes share the time window, the y scale and the cursor, so the same moment
                // sits at the same place in every column and each column shows its run's values there.
                var grid = new Grid { Margin = new Thickness(0, 2, 0, 0) };
                for (int i = 0; i < _ws.Runs.Count; i++)
                {
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var r = _ws.Runs[i];
                    string what = r.Rec.Benchmark.Length > 0 ? r.Rec.Benchmark : r.Rec.Title;
                    string when = r.Rec.Start.Year > 2000 ? "  ·  " + r.Rec.Start.ToString("d MMM HH:mm", System.Globalization.CultureInfo.CurrentCulture) : "";
                    string label = r.Label;
                    string text = r.Letter + (label.Length > 0 ? "  ·  " + label : "") + "  ·  " + what + when;
                    var col = new StackPanel { Margin = new Thickness(i == 0 ? 0 : 6, 0, i == _ws.Runs.Count - 1 ? 0 : 6, 0) };
                    col.Children.Add(new TextBlock { Text = text, ToolTip = text, Foreground = Ui.Muted, FontSize = 13, Margin = new Thickness(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
                    col.Children.Add(Add(new Chart(_ws, g, r, 180)));
                    Grid.SetColumn(col, i);
                    grid.Children.Add(col);
                }
                body.Children.Add(grid);
            }
            else body.Children.Add(Add(new Chart(_ws, g, null, 180)));
            return Ui.Card(body);
        }

        // The first eight lines with their colour; more lines are grey and listed under "+N more" (closed by default).
        // A click on an entry switches its line off and on; pointing at it highlights the line.
        UIElement Legend(Group g)
        {
            var box = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
            var main = new WrapPanel();
            var extra = g.Series.Where(s => _ws.ColorOf(s.Id) == Ui.Extra).ToList();
            foreach (var s in g.Series.Where(s => _ws.ColorOf(s.Id) != Ui.Extra)) main.Children.Add(Entry(g, s));
            box.Children.Add(main);
            if (!_ws.S.Stacked && _ws.Runs.Count > 1) box.Children.Add(RunsLegend());
            if (extra.Count == 0) return box;

            bool open = _openLegends.Contains(g.Key);
            var more = new Button
            {
                Content = (open ? Loc.T("Fewer  ▴") : Loc.F("+{0} more (grey)", extra.Count) + "  ▾"),
                Style = (Style)Application.Current.FindResource("Tool"),
                Foreground = Ui.Muted,
                HorizontalAlignment = HorizontalAlignment.Left,
                ToolTip = Loc.T("Graphs use eight colours. Lines beyond them are grey: point at one, here or in the table, to highlight it.")
            };
            main.Children.Add(more);
            var rest = new WrapPanel { Visibility = open ? Visibility.Visible : Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0) };
            foreach (var s in extra) rest.Children.Add(Entry(g, s));
            box.Children.Add(rest);
            more.Click += (s, a) =>
            {
                if (!_openLegends.Remove(g.Key)) _openLegends.Add(g.Key);
                bool nowOpen = _openLegends.Contains(g.Key);
                rest.Visibility = nowOpen ? Visibility.Visible : Visibility.Collapsed;
                more.Content = (nowOpen ? Loc.T("Fewer  ▴") : Loc.F("+{0} more (grey)", extra.Count) + "  ▾");
            };
            return box;
        }

        // In the overlay, runs differ by line style: one entry per run with its style, letter and label.
        UIElement RunsLegend()
        {
            var row = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            foreach (var r in _ws.Runs)
            {
                var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 16, 1), ToolTip = Loc.F("Run {0}: {1}", r.Heading, r.Rec.Title) };
                var dash = new Line { X1 = 0, X2 = 18, Y1 = 1.5, Y2 = 1.5, Stroke = Ui.Muted, StrokeThickness = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
                if (r.Dash != null) dash.StrokeDashArray = new DoubleCollection(r.Dash);
                item.Children.Add(dash);
                item.Children.Add(new TextBlock { Text = r.ShortHeading, Foreground = Ui.Muted, FontSize = 13 });
                row.Children.Add(item);
            }
            return row;
        }

        UIElement Entry(Group g, SeriesInfo s)
        {
            bool on = _ws.Visible(s);
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 16, 1), Background = Brushes.Transparent, Cursor = Cursors.Hand, Opacity = on ? 1 : 0.4 };
            item.ToolTip = s.FullName + (s.Unit.Length > 0 ? " [" + s.Unit + "]" : "") + "\n" + (on ? Loc.T("Click to hide this line.") : Loc.T("Click to show this line."));
            item.Children.Add(new Rectangle { Width = 14, Height = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = _ws.ColorOf(s.Id), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            var t = new TextBlock { Text = g.Label(s), Foreground = Ui.Text };
            if (!on) t.TextDecorations = TextDecorations.Strikethrough;
            item.Children.Add(t);
            string id = s.Id;
            item.MouseEnter += (a, b) => _ws.SetHighlight(id);
            item.MouseLeave += (a, b) => _ws.SetHighlight(null);
            item.MouseLeftButtonUp += (a, b) => { _ws.SetHighlight(null); _ws.ToggleHidden(id); };
            return item;
        }

        // Saves the graphs as a PNG at twice the screen resolution.
        public string SaveImage(string path)
        {
            var bmp = Render();
            if (bmp == null) return Loc.T("Nothing to save.");
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = File.Create(path)) enc.Save(fs);
            return Loc.F("Saved {0}.", System.IO.Path.GetFileName(path));
        }

        // Puts the graphs on the clipboard as a picture (for a chat or a forum post).
        public string CopyImage()
        {
            var bmp = Render();
            if (bmp == null) return Loc.T("Nothing to copy.");
            Clipboard.SetImage(bmp);
            return Loc.T("The graphs are on the clipboard as a picture.");
        }

        // The graphs at twice the screen resolution, with a line on top that names the runs (letter, label, benchmark,
        // date), so a picture shared alone still says what it shows. Null when there is nothing to draw.
        BitmapSource Render()
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 10 || h < 10) return null;
            // Graphs scrolled out of view skipped their last redraws: draw them now.
            foreach (var c in _charts) { c.RefreshAll(); c.NoTooltip = true; c.RefreshLayer(); }
            try
            {
                UpdateLayout();
                return RenderNow(w, h);
            }
            finally
            {
                foreach (var c in _charts) { c.NoTooltip = false; c.RefreshLayer(); }
            }
        }

        BitmapSource RenderNow(double w, double h)
        {
            var head = new FormattedText(RunsCaption(), System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(Ui.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 12, Ui.Text, 1.0)
            {
                MaxTextWidth = Math.Max(10, w - 28), MaxLineCount = 4, Trimming = TextTrimming.CharacterEllipsis
            };
            double top = Math.Ceiling(head.Height + 12);
            // Twice the size for sharp text, less for many graphs: a picture may be 16384 px high at most on many machines.
            double scale = Math.Min(2, 16000 / (h + top));
            var rtb = new RenderTargetBitmap((int)(w * scale), (int)((h + top) * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Ui.Page, null, new Rect(0, 0, w, h + top));
                dc.DrawText(head, new Point(14, 10));
                dc.DrawRectangle(new VisualBrush(this) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, top, w, h));
            }
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        // "A · CO -20: Cinebench R23, 14 Dec 20:15    B: Cinebench R23, 12 Dec 19:40"
        string RunsCaption()
        {
            return string.Join("     ", _ws.Runs.Select(r =>
            {
                string what = r.Rec.Benchmark.Length > 0 ? r.Rec.Benchmark : r.Rec.Title;
                string when = r.Rec.Start.Year > 2000 ? ", " + r.Rec.Start.ToString("d MMM HH:mm", System.Globalization.CultureInfo.CurrentCulture) : "";
                return r.Heading + ": " + what + when;
            }));
        }
    }
}
