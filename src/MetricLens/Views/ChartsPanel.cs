using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace MetricLens.Viewer
{
    // The graphs: a legend of the runs, then one block per group (title, series legend, the chart or one lane per run).
    public sealed class ChartsPanel : StackPanel
    {
        readonly Workspace _ws;
        readonly List<Chart> _charts = new List<Chart>();

        public ChartsPanel(Workspace ws)
        {
            _ws = ws;
            Margin = new Thickness(14, 12, 14, 12);
            ws.Rebuild += Build;
            ws.Redraw += () => { foreach (var c in _charts) c.InvalidateVisual(); };
            Build();
        }

        void Build()
        {
            Children.Clear();
            _charts.Clear();
            if (_ws.Runs.Count == 0)
            {
                Children.Add(Ui.Card(Ui.Stack(
                    Ui.Title("Nothing open yet"),
                    Ui.Note("Open a recording from the list on the left (double-click), drop log files on this window, or press 'Open file'. "
                        + "MetricLens reads its own recordings, RogControl statistics recordings, HWiNFO CSV logs and CSV files whose first column is a time."),
                    Ui.Note("To compare, open up to four runs. Each run lines up at its anchor (a capture at the benchmark start), so the same moment of "
                        + "every run sits at the same place. Point at a graph: the cursor and the values on the right follow in every run at once."))));
                return;
            }
            Children.Add(RunLegend());
            if (_ws.Groups.Count == 0)
                Children.Add(Ui.Note("No sensors chosen. Tick the sensors to show under 'Sensors' on the left."));
            bool stacked = _ws.S.Stacked && _ws.Runs.Count > 1;
            foreach (var g in _ws.Groups)
            {
                var body = new StackPanel();
                body.Children.Add(new TextBlock { Text = g.Title, FontSize = 14, FontWeight = FontWeights.SemiBold });
                body.Children.Add(SeriesLegend(g));
                if (stacked)
                {
                    foreach (var r in _ws.Runs)
                    {
                        body.Children.Add(new TextBlock { Text = r.Letter + "  " + r.Rec.Title, Foreground = Ui.Muted, FontSize = 11, Margin = new Thickness(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
                        body.Children.Add(Add(new Chart(_ws, g, r, 120)));
                    }
                }
                else body.Children.Add(Add(new Chart(_ws, g, null, 180)));
                Children.Add(Ui.Card(body));
            }
        }

        Chart Add(Chart c) { _charts.Add(c); return c; }

        UIElement RunLegend()
        {
            var wrap = new WrapPanel();
            foreach (var r in _ws.Runs)
            {
                var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 22, 2) };
                item.Children.Add(new TextBlock { Text = r.Letter, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
                if (!_ws.S.Stacked && _ws.Runs.Count > 1) item.Children.Add(DashSample(r));
                item.Children.Add(new TextBlock
                {
                    Text = r.Rec.Title + "  ·  0 = " + r.AnchorText + (r.Offset != 0 ? " " + (r.Offset > 0 ? "+" : "") + Ui.Num(r.Offset) + " s" : "") + (r.Live ? "  ·  live" : ""),
                    Foreground = Ui.Muted,
                    VerticalAlignment = VerticalAlignment.Center
                });
                wrap.Children.Add(item);
            }
            return Ui.Card(wrap);
        }

        static UIElement DashSample(Run r)
        {
            var line = new Line { X1 = 0, X2 = 28, Y1 = 1.5, Y2 = 1.5, Stroke = Ui.Text, StrokeThickness = 2, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            if (r.Dash != null) line.StrokeDashArray = new DoubleCollection(r.Dash);
            return line;
        }

        UIElement SeriesLegend(Group g)
        {
            var wrap = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
            // A hardware name is shown only when the names alone are ambiguous.
            var dup = new HashSet<string>(g.Series.GroupBy(s => s.Name).Where(x => x.Count() > 1).Select(x => x.Key));
            foreach (var s in g.Series)
            {
                var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 0), Background = Brushes.Transparent };
                item.Children.Add(new Rectangle { Width = 14, Height = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = _ws.ColorOf(s.Id), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
                item.Children.Add(new TextBlock { Text = dup.Contains(s.Name) || g.Series.Select(x => x.Hardware).Distinct().Count() > 1 ? s.FullName : s.Name, Foreground = Ui.Text });
                string id = s.Id;
                item.MouseEnter += (a, b) => _ws.SetHighlight(id);
                item.MouseLeave += (a, b) => _ws.SetHighlight(null);
                wrap.Children.Add(item);
            }
            return wrap;
        }

        // Saves the graphs as a PNG at twice the screen resolution.
        public string SaveImage(string path)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 10 || h < 10) return "Nothing to save.";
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
