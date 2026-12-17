using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MetricLens.Collector;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // History: every run of one benchmark over time. The score (or the average clocks when no run has a score), the
    // average temperatures and the average power over each benchmark, with labels and notes next to the points. Click a
    // point (or a row) to open that run on the Compare page. The numbers come from Core (Library, RunSummary, RunMeta) on a
    // worker thread; summaries are cached by path, size and time (SummaryCache), notes by their side file (RunMetaCache).
    public sealed class HistoryPage : Page
    {
        readonly MainWindow _main;
        readonly Workspace _ws;
        readonly ComboBox _bench = new ComboBox { MinWidth = 240, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0) };
        readonly StackPanel _content = new StackPanel();
        readonly TextBlock _status = Ui.Status();
        List<LibraryItem> _items = new List<LibraryItem>();
        int _gen;
        bool _filling, _stale = true;

        public HistoryPage(MainWindow main)
            : base("History", "Every run of a benchmark over time: did the repaste, the undervolt or the new driver change anything? Labels and notes show next to the points; click a point to open that run.")
        {
            _main = main;
            _ws = main.Workspace;
            _bench.ToolTip = "The benchmark to show (most runs first)";
            DockPanel.SetDock(_bench, Dock.Left);
            TitleRow.Children.Add(_bench);
            _bench.SelectionChanged += (s, a) => { if (!_filling) ShowBenchmark(); };
            SetDock(_status, Dock.Bottom);
            Children.Add(_status);
            Children.Add(new ScrollViewer { Content = _content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
            IsVisibleChanged += (s, a) => { if (IsVisible && _stale) Load(); };
            // New notes or scores: read again next time the page is shown (or now, when it is shown).
            RunMetaCache.Changed += p => { _stale = true; if (IsVisible) ShowBenchmark(); };
        }

        // The recordings list (each file's first 8 KB) on a worker, then the benchmark chosen before (or the one with most runs).
        async void Load()
        {
            _stale = false;
            int gen = ++_gen;
            _status.Text = "Reading the recordings…";
            var settings = CollectorSettings.Load();
            List<LibraryItem> list;
            try { list = await Task.Run(() => Library.List(settings, null)); }
            catch (Exception ex) { _status.Text = "The recordings could not be listed: " + ex.Message; return; }
            if (gen != _gen) return;
            _items = list;
            var names = History.Benchmarks(list);
            string was = _bench.SelectedItem as string;
            _filling = true;
            _bench.ItemsSource = names;
            _bench.SelectedItem = names.FirstOrDefault(n => string.Equals(n, was, StringComparison.OrdinalIgnoreCase)) ?? names.FirstOrDefault();
            _filling = false;
            if (names.Count == 0)
            {
                _status.Text = "";
                _content.Children.Clear();
                var go = Ui.Button("Benchmarks list", "Which programs count as benchmarks.");
                go.Click += (s, a) => _main.ShowPage("Benchmarks");
                _content.Children.Add(Ui.Card(Ui.Stack(
                    Ui.Title("No benchmark runs yet"),
                    Ui.Note("Each run of a benchmark from the Benchmarks list is saved as a capture. Once a benchmark has runs, they show here over time with their scores, temperatures and power."),
                    Ui.Buttons(go)), 0));
                return;
            }
            ShowBenchmark();
        }

        // Pick a benchmark (UI pictures, and History from other pages).
        public void Choose(string benchmark)
        {
            var names = _bench.ItemsSource as List<string>;
            var hit = names != null ? names.FirstOrDefault(n => string.Equals(n, benchmark, StringComparison.OrdinalIgnoreCase)) : null;
            if (hit != null) _bench.SelectedItem = hit;
        }

        async void ShowBenchmark()
        {
            string bench = _bench.SelectedItem as string;
            if (string.IsNullOrEmpty(bench)) return;
            int gen = ++_gen;
            var items = _items;
            int count = items.Count(i => string.Equals((i.Benchmark ?? "").Trim(), bench, StringComparison.OrdinalIgnoreCase));
            _status.Text = "Reading " + count + (count == 1 ? " run" : " runs") + " of " + bench + "…";
            List<HistoryPoint> pts;
            try
            {
                pts = await Task.Run(() => History.Build(items, bench,
                    it => it.Bytes > SummaryCache.MaxBytes ? null : SummaryCache.Load(it),
                    it => RunMetaCache.Load(it.Path)));
            }
            catch (Exception ex) { if (gen == _gen) _status.Text = "Not read: " + ex.Message; return; }
            if (gen != _gen) return;
            Show(bench, pts);
        }

        void Show(string bench, List<HistoryPoint> pts)
        {
            _content.Children.Clear();
            bool scores = History.HasScores(pts);
            string unit = History.ScoreUnit(pts);
            if (scores)
            {
                _content.Children.Add(ChartCard("Score", "The benchmark's own result of each run (typed in Notes and score, or imported).",
                    new List<HistoryChart.Line> { new HistoryChart.Line { Name = "Score", Color = Ui.Slots[0], Value = p => p.Score } }, unit, Scores.Format, pts));
                if (pts.Any(p => !double.IsNaN(p.PerWatt)))
                    _content.Children.Add(ChartCard("Score per watt", "The score over the average CPU + GPU power during the benchmark.",
                        new List<HistoryChart.Line> { new HistoryChart.Line { Name = "Per watt", Color = Ui.Slots[2], Value = p => p.PerWatt } }, Scores.PerWattUnit(unit), Scores.Format, pts));
            }
            else
                _content.Children.Add(ChartCard("Average clock", "No run of " + bench + " has a score yet (add one with Notes and score on the Recordings page): the average clocks over each benchmark instead.",
                    Lines(pts, p => p.CpuClock, p => p.GpuClock), "MHz", v => v.ToString("0", CultureInfo.CurrentCulture), pts));
            _content.Children.Add(ChartCard("Average temperature", "Averages over each benchmark, from its start to its end marker.",
                Lines(pts, p => p.CpuTemp, p => p.GpuTemp), "°C", v => v.ToString("0.#", CultureInfo.CurrentCulture), pts));
            _content.Children.Add(ChartCard("Average power", "CPU + GPU power, averaged over each benchmark.",
                new List<HistoryChart.Line> { new HistoryChart.Line { Name = "CPU + GPU", Color = Ui.Slots[3], Value = p => p.Power } }, "W", v => v.ToString("0.#", CultureInfo.CurrentCulture), pts));
            _content.Children.Add(Table(pts));
            _status.Text = pts.Count + (pts.Count == 1 ? " run" : " runs") + " of " + bench + (pts.Count > 0 ? ", " + pts[0].Time.ToString("d MMM yyyy", CultureInfo.CurrentCulture) + " to " + pts[pts.Count - 1].Time.ToString("d MMM yyyy", CultureInfo.CurrentCulture) : "") + ".";
        }

        // A CPU and a GPU line of the same unit, only those some run has.
        static List<HistoryChart.Line> Lines(List<HistoryPoint> pts, Func<HistoryPoint, double> cpu, Func<HistoryPoint, double> gpu)
        {
            var l = new List<HistoryChart.Line>();
            if (pts.Any(p => !double.IsNaN(cpu(p)))) l.Add(new HistoryChart.Line { Name = "CPU", Color = Ui.Slots[0], Value = cpu });
            if (pts.Any(p => !double.IsNaN(gpu(p)))) l.Add(new HistoryChart.Line { Name = "GPU", Color = Ui.Slots[1], Value = gpu });
            return l;
        }

        UIElement ChartCard(string title, string note, List<HistoryChart.Line> lines, string unit, Func<double, string> fmt, List<HistoryPoint> pts)
        {
            if (lines.Count == 0) return Ui.Card(Ui.Stack(Ui.Title(title), Ui.Note("No run has these sensors.")));
            var chart = new HistoryChart(pts, lines, unit, fmt, 190) { Margin = new Thickness(0, 6, 0, 0) };
            chart.PointClicked += OpenRun;
            return Ui.Card(Ui.Stack(Ui.Title(title), new TextBlock { Text = note, Foreground = Ui.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap }, chart));
        }

        // Every run as a row, newest first: date, label and note, score, temperatures and power. A click opens it.
        UIElement Table(List<HistoryPoint> pts)
        {
            var s = new StackPanel();
            s.Children.Add(Ui.Title("Runs"));
            s.Children.Add(Row("When", "Label and notes", "Score", "CPU temp", "GPU temp", "Power", true));
            foreach (var p in Enumerable.Reverse(pts))
            {
                string notes = RunSearch.Summary(new RunMeta { Label = p.Label, Note = p.Note, Tags = p.Tags }, 70);
                var row = Row(p.Time.ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture), notes,
                    double.IsNaN(p.Score) ? "–" : Scores.Format(p.Score) + " " + p.ScoreUnit,
                    N(p.CpuTemp, "°C"), N(p.GpuTemp, "°C"), N(p.Power, "W"), false);
                string path = p.Path;
                var box = new Border { Child = row, Background = System.Windows.Media.Brushes.Transparent, CornerRadius = new CornerRadius(4), Cursor = Cursors.Hand, ToolTip = "Open on the Compare page\n" + path };
                box.MouseEnter += (a, b) => box.Background = Ui.Br("#2C2E36");
                box.MouseLeave += (a, b) => box.Background = System.Windows.Media.Brushes.Transparent;
                box.MouseLeftButtonUp += (a, b) => OpenRun(path);
                s.Children.Add(box);
            }
            return Ui.Card(s, 0);
        }

        static string N(double v, string unit) { return double.IsNaN(v) ? "–" : v.ToString("0.#", CultureInfo.CurrentCulture) + " " + unit; }

        static Grid Row(string when, string notes, string score, string cpu, string gpu, string power, bool head)
        {
            var g = new Grid { MinHeight = head ? 0 : 28, Margin = new Thickness(0, head ? 8 : 0, 0, head ? 2 : 0) };
            foreach (var w in new[] { new GridLength(170), new GridLength(1, GridUnitType.Star), new GridLength(130), new GridLength(90), new GridLength(90), new GridLength(90) })
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            var cells = new[] { when, notes, score, cpu, gpu, power };
            for (int i = 0; i < cells.Length; i++)
            {
                var t = new TextBlock
                {
                    Text = cells[i], VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = head || i == 0 ? Ui.Muted : Ui.Text, FontSize = head ? 11.5 : 13,
                    TextAlignment = i >= 2 ? TextAlignment.Right : TextAlignment.Left, Margin = new Thickness(i == 0 ? 8 : 0, 0, i == cells.Length - 1 ? 8 : 6, 0)
                };
                Grid.SetColumn(t, i);
                g.Children.Add(Fmt.Tabular(t));
            }
            return g;
        }

        void OpenRun(string path)
        {
            if (_ws.IsOpen(path)) { _main.ShowPage("Compare"); return; }
            if (_ws.Room <= 0) { _ws.Say("Remove a run on the Compare page first: " + Workspace.MaxRuns + " can be compared."); _main.ShowPage("Compare"); return; }
            _ws.OpenFile(path, Workspace.BeingWritten(CollectorState.Load(), path));
        }
    }
}
