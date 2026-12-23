using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using MetricLens.Data;
using Microsoft.Win32;

namespace MetricLens.Viewer
{
    // Report: a clean side-by-side summary of the runs open in Compare and the sensors chosen on the left: the runs (names,
    // labels, dates, benchmark, score), the average and peak of each sensor over each run's benchmark, and a small graph
    // per sensor over the time shown in Compare. Saved as a PNG picture of the preview (RenderTargetBitmap) or as one
    // self-contained HTML file (MetricLens.Data.Report.Html: inline SVG, escaped text, no scripts or external files).
    public sealed class ReportWindow : Window
    {
        readonly MainWindow _main;
        readonly Workspace _ws;
        readonly StackPanel _picks = new StackPanel();
        readonly Dictionary<string, CheckBox> _boxes = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        readonly TextBox _title = new TextBox { Margin = new Thickness(0, 4, 0, 8) };
        readonly StackPanel _doc = new StackPanel { Margin = new Thickness(20), Background = Ui.Page };
        readonly TextBlock _status = Ui.Status();
        ReportModel _model;

        public ReportWindow(MainWindow main)
        {
            _main = main;
            _ws = main.Workspace;
            Owner = main;
            Title = Loc.T("Report");
            Width = 1180;
            Height = 800;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = Ui.Page;

            var bench = _ws.Runs.Select(r => r.Summary.Benchmark).FirstOrDefault(b => !string.IsNullOrEmpty(b));
            _title.Text = (bench != null ? bench + " · " : "") + (_ws.Runs.Count == 1 ? Loc.T("1 run") : Loc.F("{0} runs", _ws.Runs.Count)) + " · " + DateTime.Now.ToString("d MMM yyyy", CultureInfo.CurrentCulture);
            _title.TextChanged += (s, a) => Build();

            // The sensors shown in Compare, grouped like the graphs; the runs' headline sensors are ticked at first.
            var headline = new HashSet<string>(_ws.Runs.SelectMany(r => r.Summary.Items.Select(h => h.SeriesId)), StringComparer.OrdinalIgnoreCase);
            foreach (var g in _ws.Groups)
            {
                _picks.Children.Add(new TextBlock { Text = g.Title, Foreground = Ui.Muted, FontSize = 13, Margin = new Thickness(0, 8, 0, 2), TextTrimming = TextTrimming.CharacterEllipsis });
                foreach (var s in g.Series)
                {
                    if (_boxes.ContainsKey(s.Id)) continue;
                    var cb = new CheckBox { Content = g.Label(s), IsChecked = headline.Contains(s.Id), ToolTip = s.FullName + "\n" + s.Id, Margin = new Thickness(0, 2, 0, 2) };
                    cb.Click += (a, b) => Build();
                    _boxes[s.Id] = cb;
                    _picks.Children.Add(cb);
                }
            }
            if (_boxes.Count > 0 && !_boxes.Values.Any(b => b.IsChecked == true))
                foreach (var b in _boxes.Values.Take(6)) b.IsChecked = true;
            var all = Ui.Button(Loc.T("All"));
            var none = Ui.Button(Loc.T("None"));
            all.Click += (s, a) => { foreach (var b in _boxes.Values.Take(Report.MaxSeries)) b.IsChecked = true; Build(); };
            none.Click += (s, a) => { foreach (var b in _boxes.Values) b.IsChecked = false; Build(); };
            var left = new StackPanel { Margin = new Thickness(14, 10, 10, 10) };
            left.Children.Add(new TextBlock { Text = Loc.T("Title"), FontWeight = FontWeights.SemiBold });
            left.Children.Add(_title);
            left.Children.Add(new TextBlock { Text = Loc.T("Sensors"), FontWeight = FontWeights.SemiBold });
            left.Children.Add(Ui.Note(Loc.F("The sensors shown in Compare (Shown sensors). Up to {0}.", Report.MaxSeries)));
            left.Children.Add(Ui.Buttons(all, none));
            left.Children.Add(_picks);
            var leftBox = new Border
            {
                Width = 280, BorderBrush = Ui.Br("#434953"), BorderThickness = new Thickness(0, 0, 1, 0), Background = Ui.Br("#1D2024"),
                Child = new ScrollViewer { Content = left, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
            };

            var png = Ui.Primary(Ui.Button(Loc.T("Save PNG…"), Loc.T("Save the report below as a picture.")));
            var html = Ui.Button(Loc.T("Save HTML…"), Loc.T("Save the report as one HTML file that opens in any browser: no scripts, nothing loaded from elsewhere."));
            var csv = Ui.Button(Loc.T("Save CSV…"), Loc.T("Save the report's numbers (one column per run) as a CSV file for a spreadsheet."));
            var close = Ui.Button(Loc.T("Close"));
            png.Click += (s, a) => SavePng();
            html.Click += (s, a) => SaveHtml();
            csv.Click += (s, a) => SaveCsv();
            close.Click += (s, a) => Close();
            var bar = new DockPanel { Margin = new Thickness(18, 8, 18, 10) };
            var buttons = Ui.Buttons(png, html, csv, close);
            buttons.Margin = new Thickness(0);
            DockPanel.SetDock(buttons, Dock.Right);
            bar.Children.Add(buttons);
            _status.VerticalAlignment = VerticalAlignment.Center;
            bar.Children.Add(_status);
            var barBox = new Border { Child = bar, Background = Ui.Br("#1D2024"), BorderBrush = Ui.Br("#434953"), BorderThickness = new Thickness(0, 1, 0, 0) };

            var preview = new ScrollViewer { Content = _doc, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
            var dock = new DockPanel();
            DockPanel.SetDock(barBox, Dock.Bottom);
            dock.Children.Add(barBox);
            DockPanel.SetDock(leftBox, Dock.Left);
            dock.Children.Add(leftBox);
            dock.Children.Add(preview);
            Content = Chrome.Frame(this, Loc.T("Report"), null, true, dock);
            Build();
        }

        // The ticked sensors in the order of the list (the graphs' order).
        List<string> Chosen() { return _boxes.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).Take(Report.MaxSeries).ToList(); }

        // The runs with their notes (label, score), read once when the window opens.
        List<ReportRunInput> _inputs;
        SegmentComparison _tests;

        List<ReportRunInput> Inputs()
        {
            if (_inputs != null) return _inputs;
            var list = _inputs = new List<ReportRunInput>();
            foreach (var r in _ws.Runs)
            {
                var meta = string.IsNullOrEmpty(r.Rec.Path) ? new RunMeta() : RunMeta.Load(r.Rec.Path);
                list.Add(new ReportRunInput { Rec = r.Rec, Letter = r.Letter, Label = meta.Label, Score = meta.Score, ScoreUnit = meta.ScoreUnit ?? "", Anchor = r.Anchor, Offset = r.Offset });
            }
            return list;
        }

        string ColorOf(string id)
        {
            var b = _ws.ColorOf(id) as SolidColorBrush;
            return b != null ? b.Color.ToString() : null;
        }

        void Build()
        {
            try
            {
                _model = Report.Build(Inputs(), Chosen(), _ws.XMin, _ws.XMax, ColorOf);
                _model.Title = _title.Text.Trim().Length > 0 ? _title.Text.Trim() : Loc.T("MetricLens report");
                // Comparing manually, the report has no summary either.
                _model.Tests = _ws.S.CompareSummary ? _tests ?? (_tests = SegmentsPanel.Compare(_ws)) : null;
                Render(_model);
                _status.Text = Loc.F("{0} runs, {1} sensors.", _model.Runs.Count, _model.Metrics.Count);
            }
            catch (Exception ex)
            {
                Log.Warn("Report: " + ex);
                _status.Text = Loc.F("The report could not be made: {0}", ex.Message);
            }
        }

        // ---------- preview (also the PNG) ----------

        void Render(ReportModel m)
        {
            _doc.Children.Clear();
            _doc.Children.Add(new TextBlock { Text = m.Title, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            _doc.Children.Add(new TextBlock { Text = Loc.F("Made by MetricLens on {0}.", m.Generated.ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture)) + " " + m.RangeNote, Foreground = Ui.Muted, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 10) });

            // Runs
            var runs = Table(new[] { "", Loc.T("Name"), Loc.T("Label"), Loc.T("Date"), Loc.T("Benchmark"), Loc.T("Length"), Loc.T("Score") });
            int row = 1;
            foreach (var r in m.Runs)
            {
                runs.RowDefinitions.Add(new RowDefinition());
                var badge = Ui.RunBadge(r.Letter);
                badge.Margin = new Thickness(0, 3, 10, 3);
                Grid.SetRow(badge, row);
                runs.Children.Add(badge);
                Cell(runs, row, 1, r.Name, Ui.Text);
                Cell(runs, row, 2, r.Label, Ui.Text);
                Cell(runs, row, 3, r.Date == DateTime.MinValue ? "–" : r.Date.ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture), Ui.Text);
                Cell(runs, row, 4, r.Benchmark.Length > 0 ? r.Benchmark : "–", Ui.Text);
                Cell(runs, row, 5, Ui.Dur(r.HasBenchmark ? r.BenchSeconds : r.Seconds) + (r.HasBenchmark ? Loc.T(" (benchmark)") : ""), Ui.Text);
                Cell(runs, row, 6, r.Score.HasValue ? Scores.Format(r.Score.Value) + (r.ScoreUnit.Length > 0 ? " " + r.ScoreUnit : "") : "–", Ui.Text);
                row++;
            }
            _doc.Children.Add(Ui.Card(Ui.Stack(Ui.Title(Loc.T("Runs")), runs)));

            // The benchmark's tests, run by run
            if (m.Tests != null && m.Tests.Any)
            {
                var data = m.Tests.Table();
                // What changed goes under the table, a line per test: as a column it would make the page too wide.
                int columns = data.Columns.Count - (m.Tests.Runs.Count > 1 ? 1 : 0);
                var t = Table(data.Columns.Take(columns).ToArray());
                row = 1;
                foreach (var line in data.Rows)
                {
                    t.RowDefinitions.Add(new RowDefinition());
                    for (int i = 0; i < columns; i++) Cell(t, row, i, line[i], Ui.Text, i > 1);
                    row++;
                }
                var box = Ui.Stack(Ui.Title(Loc.T("Test by test")));
                foreach (var line in m.Tests.Headlines) box.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
                box.Children.Add(t);
                foreach (var r in m.Tests.Rows)
                    for (int i = 1; i < m.Tests.Runs.Count; i++)
                        if (r.Findings[i].Length > 0) box.Children.Add(new TextBlock { Text = r.Name + ", " + m.Tests.Runs[i].Letter + ": " + r.Findings[i], Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) });
                _doc.Children.Add(Ui.Card(box));
            }

            // Sensors: average and peak per run
            if (m.Metrics.Count > 0)
            {
                var heads = new List<string> { Loc.T("Sensor"), Loc.T("Unit") };
                foreach (var r in m.Runs) { heads.Add(Loc.F("{0} avg", r.Letter)); heads.Add(Loc.F("{0} peak", r.Letter)); }
                var t = Table(heads.ToArray());
                row = 1;
                foreach (var x in m.Metrics)
                {
                    t.RowDefinitions.Add(new RowDefinition());
                    Cell(t, row, 0, x.Label, Ui.Text);
                    Cell(t, row, 1, x.Unit, Ui.Muted);
                    for (int i = 0; i < m.Runs.Count; i++)
                    {
                        Cell(t, row, 2 + i * 2, Fmt.Value(x.Avg[i], x.Type), Ui.Text, true);
                        Cell(t, row, 3 + i * 2, Fmt.Value(x.Peak[i], x.Type), Ui.Muted, true);
                    }
                    row++;
                }
                _doc.Children.Add(Ui.Card(Ui.Stack(Ui.Title(Loc.T("Sensors")), Ui.Note(Loc.T("Average and peak over each run's benchmark.")), t)));
            }

            // Graphs
            if (m.Graphs.Count > 0)
            {
                var legend = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
                for (int i = 0; i < m.Runs.Count; i++)
                {
                    var line = new Line { X1 = 0, X2 = 26, Y1 = 6, Y2 = 6, Stroke = Ui.Text, StrokeThickness = 1.6, VerticalAlignment = VerticalAlignment.Center };
                    var dash = Run.Dashes[i % Run.Dashes.Length];
                    if (dash != null) line.StrokeDashArray = new DoubleCollection(dash);
                    var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 0) };
                    item.Children.Add(new Canvas { Width = 28, Height = 12, Children = { line } });
                    item.Children.Add(new TextBlock { Text = m.Runs[i].Letter + " " + (m.Runs[i].Label.Length > 0 ? m.Runs[i].Label : m.Runs[i].Name), Foreground = Ui.Muted, FontSize = 13 });
                    legend.Children.Add(item);
                }
                var wrap = new WrapPanel();
                foreach (var g in m.Graphs) wrap.Children.Add(Graph(g));
                _doc.Children.Add(Ui.Card(Ui.Stack(Ui.Title(Loc.T("Graphs")), legend, wrap)));
            }
            else _doc.Children.Add(Ui.Note(Loc.T("Tick sensors on the left to add their numbers and graphs.")));
        }

        static Grid Table(string[] heads)
        {
            var g = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var h in heads) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition());
            for (int c = 0; c < heads.Length; c++) Cell(g, 0, c, heads[c], Ui.Muted);
            return g;
        }

        static void Cell(Grid g, int row, int col, string text, Brush fg, bool right = false)
        {
            var t = new TextBlock { Text = text ?? "", Foreground = fg, Margin = new Thickness(0, 3, 16, 3), MaxWidth = 340, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            if (right) t.TextAlignment = TextAlignment.Right;
            Fmt.Tabular(t);
            Grid.SetRow(t, row);
            Grid.SetColumn(t, col);
            g.Children.Add(t);
        }

        const double GW = 360, GH = 150, GL = 46, GR = 8, GT = 8, GB = 20;

        static UIElement Graph(ReportGraph g)
        {
            var canvas = new Canvas { Width = GW, Height = GH, ClipToBounds = true };
            double pw = GW - GL - GR, ph = GH - GT - GB;
            Func<double, double> x = t => GL + (t - g.XMin) / (g.XMax - g.XMin) * pw;
            Func<double, double> y = v => GT + (g.YMax - v) / (g.YMax - g.YMin) * ph;
            canvas.Children.Add(new Rectangle { Width = pw, Height = ph, Stroke = Ui.Br("#434953"), StrokeThickness = 1, Margin = new Thickness(GL, GT, 0, 0) });
            for (int k = 0; k <= 2; k++)
            {
                double v = g.YMin + (g.YMax - g.YMin) * k / 2, yy = y(v);
                canvas.Children.Add(new Line { X1 = GL, X2 = GL + pw, Y1 = yy, Y2 = yy, Stroke = Ui.Br("#434953"), StrokeThickness = 1 });
                var label = new TextBlock { Text = Ui.Num(v), FontSize = 11, Foreground = Ui.Muted, Width = GL - 6, TextAlignment = TextAlignment.Right };
                Canvas.SetLeft(label, 0);
                Canvas.SetTop(label, yy - 7);
                canvas.Children.Add(label);
            }
            var from = new TextBlock { Text = Ui.Dur(g.XMin), FontSize = 11, Foreground = Ui.Muted };
            Canvas.SetLeft(from, GL);
            Canvas.SetTop(from, GH - 16);
            canvas.Children.Add(from);
            var to = new TextBlock { Text = Ui.Dur(g.XMax), FontSize = 11, Foreground = Ui.Muted, Width = 80, TextAlignment = TextAlignment.Right };
            Canvas.SetLeft(to, GL + pw - 80);
            Canvas.SetTop(to, GH - 16);
            canvas.Children.Add(to);
            Brush stroke;
            try { stroke = Ui.Br(Report.SafeColor(g.Color) ?? Report.Palette[0]); } catch { stroke = Ui.Slots[0]; }
            for (int i = 0; i < g.Lines.Count; i++)
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                    foreach (var piece in g.Lines[i])
                    {
                        if (piece.Count == 0) continue;
                        ctx.BeginFigure(new Point(x(piece[0].X), y(piece[0].Y)), false, false);
                        if (piece.Count == 1) ctx.LineTo(new Point(x(piece[0].X) + 1, y(piece[0].Y)), true, false);
                        for (int p = 1; p < piece.Count; p++) ctx.LineTo(new Point(x(piece[p].X), y(piece[p].Y)), true, false);
                    }
                geo.Freeze();
                var path = new System.Windows.Shapes.Path { Data = geo, Stroke = stroke, StrokeThickness = 1.4 };
                var dash = Run.Dashes[i % Run.Dashes.Length];
                if (dash != null) path.StrokeDashArray = new DoubleCollection(dash);
                canvas.Children.Add(path);
            }
            var title = new TextBlock { Text = g.Title + (g.Unit.Length > 0 ? " (" + g.Unit + ")" : ""), FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = GW, Margin = new Thickness(0, 0, 0, 4) };
            return new Border
            {
                Child = Ui.Stack(title, canvas), BorderBrush = Ui.Br("#434953"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8), Margin = new Thickness(0, 0, 10, 10), Background = Ui.Br("#1D2024")
            };
        }

        // ---------- saving ----------

        string FileStem()
        {
            var bad = System.IO.Path.GetInvalidFileNameChars();
            string s = new string((_model != null ? _model.Title : Loc.T("MetricLens report")).Select(c => bad.Contains(c) ? ' ' : c).ToArray()).Trim();
            return s.Length > 0 ? s : Loc.T("MetricLens report");
        }

        void SavePng()
        {
            if (_model == null) return;
            var dlg = new SaveFileDialog { Filter = Loc.T("PNG picture (*.png)|*.png"), FileName = FileStem() + ".png" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                _doc.UpdateLayout();
                double w = _doc.ActualWidth, h = _doc.ActualHeight;
                if (w < 10 || h < 10) { _status.Text = Loc.T("Nothing to save."); return; }
                // Two pixels per point, but never a picture larger than about 16000 pixels high.
                double scale = Math.Min(2, 16000 / h);
                var rtb = new RenderTargetBitmap((int)(w * scale), (int)(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(Ui.Page, null, new Rect(0, 0, w, h));
                    dc.DrawRectangle(new VisualBrush(_doc) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, w, h));
                }
                rtb.Render(dv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using (var fs = File.Create(dlg.FileName)) enc.Save(fs);
                _status.Text = Loc.F("Saved {0}.", System.IO.Path.GetFileName(dlg.FileName));
            }
            catch (Exception ex) { _status.Text = Loc.F("Not saved: {0}", ex.Message); }
        }

        void SaveHtml()
        {
            if (_model == null) return;
            var dlg = new SaveFileDialog { Filter = Loc.T("Web page (*.html)|*.html"), FileName = FileStem() + ".html" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                File.WriteAllText(dlg.FileName, Report.Html(_model), new UTF8Encoding(false));
                _status.Text = Loc.F("Saved {0}.", System.IO.Path.GetFileName(dlg.FileName));
            }
            catch (Exception ex) { _status.Text = Loc.F("Not saved: {0}", ex.Message); }
        }

        void SaveCsv()
        {
            if (_model == null) return;
            var dlg = new SaveFileDialog { Filter = Loc.T("CSV file (*.csv)|*.csv"), FileName = FileStem() + ".csv" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                // With a BOM, so Excel reads the degree sign and other text as UTF-8.
                File.WriteAllText(dlg.FileName, Report.Csv(_model), new UTF8Encoding(true));
                _status.Text = Loc.F("Saved {0}.", System.IO.Path.GetFileName(dlg.FileName));
            }
            catch (Exception ex) { _status.Text = Loc.F("Not saved: {0}", ex.Message); }
        }

        // For the pictures (UiShots): the preview as it is.
        internal FrameworkElement Preview { get { return _doc; } }
    }
}
