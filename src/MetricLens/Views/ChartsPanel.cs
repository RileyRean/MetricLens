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
    // The graphs: a bar of quick time ranges and the runs, then one card per graph (CPU · Load, GPU · Temperatures, ...)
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
            Margin = new Thickness(14, 12, 14, 12);
            ws.Rebuild += Build;
            ws.LegendChanged += Build;
            ws.Redraw += () => { foreach (var c in _charts) c.Invalidate(true); };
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

        void Build()
        {
            Children.Clear();
            _charts.Clear();
            if (_ws.Runs.Count == 0)
            {
                var go = Ui.Button("Choose recordings", "The Recordings page lists everything the collector saved.");
                go.Click += (s, a) => { if (_toRecordings != null) _toRecordings(); };
                Children.Add(Ui.Card(Ui.Stack(
                    Ui.Title("Nothing open yet", go),
                    Ui.Note("Pick recordings on the Recordings page: double-click one, or select several (Ctrl+click) and press Compare. You can also drop log files on this window, press Open, or Live for what the collector records now."),
                    Ui.Note("MetricLens reads its own recordings, RogControl statistics recordings, HWiNFO CSV logs and CSV files whose first column is a time."),
                    Ui.Note("Comparing: each run lines up at its anchor (a capture at the benchmark start), so the same moment of every run sits at the same place. Point at a graph and every run's values show next to the cursor."))));
                return;
            }
            Children.Add(TopBar());
            if (_ws.Groups.Count == 0)
                Children.Add(Ui.Card(Ui.Note("No sensors chosen. Open the Sensors tab on the left and tick what to show, or press Essentials.")));
            bool stacked = _ws.S.Stacked && _ws.Runs.Count > 1;
            foreach (var g in _ws.Groups) Children.Add(GroupCard(g, stacked));
        }

        Chart Add(Chart c) { _charts.Add(c); return c; }

        // ---------- top bar: time ranges and runs ----------

        UIElement TopBar()
        {
            var ranges = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            double a, b;
            if (_ws.BenchmarkSpan(out a, out b)) ranges.Children.Add(RangeButton("Benchmark", "From the benchmark start to its end in every run", () => _ws.ShowBenchmark()));
            ranges.Children.Add(RangeButton("5 min", "The last 5 minutes", () => _ws.ShowLast(300)));
            ranges.Children.Add(RangeButton("30 min", "The last 30 minutes", () => _ws.ShowLast(1800)));
            ranges.Children.Add(RangeButton("2 h", "The last 2 hours", () => _ws.ShowLast(7200)));
            ranges.Children.Add(RangeButton("All", "Everything (or double-click a graph)", () => _ws.Fit()));

            var runs = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            foreach (var r in _ws.Runs)
            {
                var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 18, 2) };
                item.Children.Add(new TextBlock { Text = r.Letter, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
                if (!_ws.S.Stacked && _ws.Runs.Count > 1) item.Children.Add(DashSample(r));
                item.Children.Add(new TextBlock
                {
                    Text = r.Rec.Title + (r.Live ? "  ·  live" : ""),
                    ToolTip = "Time 0 = " + r.AnchorText + (r.Offset != 0 ? ", moved " + (r.Offset > 0 ? "+" : "") + Ui.Num(r.Offset) + " s" : ""),
                    Foreground = Ui.Muted,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 320
                });
                runs.Children.Add(item);
            }
            var dock = new DockPanel();
            var label = new TextBlock { Text = "Show", Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            left.Children.Add(label);
            left.Children.Add(ranges);
            DockPanel.SetDock(left, Dock.Left);
            dock.Children.Add(left);
            runs.Margin = new Thickness(18, 0, 0, 0);
            dock.Children.Add(runs);
            return Ui.Card(dock, 10);
        }

        static Button RangeButton(string text, string tip, Action click)
        {
            var b = new Button { Content = text, ToolTip = tip, Style = (Style)Application.Current.FindResource("Tool") };
            b.Click += (s, a) => click();
            return b;
        }

        static UIElement DashSample(Run r)
        {
            var line = new Line { X1 = 0, X2 = 28, Y1 = 1.5, Y2 = 1.5, Stroke = Ui.Text, StrokeThickness = 2, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            if (r.Dash != null) line.StrokeDashArray = new DoubleCollection(r.Dash);
            return line;
        }

        // ---------- one graph ----------

        UIElement GroupCard(Group g, bool stacked)
        {
            bool folded = _ws.S.Collapsed.Contains(g.Key);
            var body = new StackPanel();

            // Title: click folds the graph to this line (remembered).
            var chevron = new TextBlock { Text = folded ? "" : "", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 10, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var title = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = folded ? "Show this graph" : "Fold this graph" };
            title.Children.Add(chevron);
            title.Children.Add(new TextBlock { Text = g.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            int hidden = g.Series.Count(s => !_ws.Visible(s));
            title.Children.Add(new TextBlock
            {
                Text = "   " + g.Series.Count + (g.Series.Count == 1 ? " sensor" : " sensors") + (hidden > 0 ? ", " + hidden + " hidden" : ""),
                Foreground = Ui.Muted, FontSize = 11, VerticalAlignment = VerticalAlignment.Center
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
                foreach (var r in _ws.Runs)
                {
                    body.Children.Add(new TextBlock { Text = r.Letter + "  " + r.Rec.Title, Foreground = Ui.Muted, FontSize = 11, Margin = new Thickness(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
                    body.Children.Add(Add(new Chart(_ws, g, r, 120)));
                }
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
            if (extra.Count == 0) return box;

            bool open = _openLegends.Contains(g.Key);
            var more = new Button
            {
                Content = (open ? "Fewer" : "+" + extra.Count + " more (grey)") + "  " + (open ? "▴" : "▾"),
                Style = (Style)Application.Current.FindResource("Tool"),
                Foreground = Ui.Muted,
                HorizontalAlignment = HorizontalAlignment.Left,
                ToolTip = "Graphs use eight colours. Lines beyond them are grey: point at one, here or in the table, to highlight it."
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
                more.Content = (nowOpen ? "Fewer" : "+" + extra.Count + " more (grey)") + "  " + (nowOpen ? "▴" : "▾");
            };
            return box;
        }

        UIElement Entry(Group g, SeriesInfo s)
        {
            bool on = _ws.Visible(s);
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 16, 1), Background = Brushes.Transparent, Cursor = Cursors.Hand, Opacity = on ? 1 : 0.4 };
            item.ToolTip = s.FullName + (s.Unit.Length > 0 ? " [" + s.Unit + "]" : "") + "\nClick to " + (on ? "hide" : "show") + " this line.";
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
            double w = ActualWidth, h = ActualHeight;
            if (w < 10 || h < 10) return "Nothing to save.";
            // Graphs scrolled out of view skipped their last redraws: draw them now.
            foreach (var c in _charts) c.RefreshAll();
            UpdateLayout();
            const double scale = 2;
            var rtb = new RenderTargetBitmap((int)(w * scale), (int)(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Ui.Page, null, new Rect(0, 0, w, h));
                dc.DrawRectangle(new VisualBrush(this) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, w, h));
            }
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(path)) enc.Save(fs);
            return "Saved " + System.IO.Path.GetFileName(path) + ".";
        }
    }
}
