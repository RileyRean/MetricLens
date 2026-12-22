using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // Combine runs: several runs of the same benchmark become one averaged run (MetricLens.Data.Aggregate), aligned at
    // their benchmark start. Lists the runs with their benchmark averages and score, marks outliers (unticked, so they are
    // left out of the average until ticked again), shows the stability (worst / best, 97 % passes), then opens the average
    // in Compare (optionally with its min and max envelope as two more runs) or saves it into kept\ as a new recording.
    public sealed class CombineWindow : Window
    {
        public const int MaxRuns = 20;

        readonly MainWindow _main;
        readonly StackPanel _runs = new StackPanel();
        readonly StackPanel _stability = new StackPanel();
        readonly TextBlock _status = Ui.Status();
        readonly TextBox _threshold = Ui.Number(50);
        readonly CheckBox _envelope = Ui.Check(Loc.T("Also open the min and max of the runs as two more runs (the envelope)"));
        readonly Button _open = Ui.Primary(Ui.Button(Loc.T("Open in Compare")));
        readonly Button _save = Ui.Button(Loc.T("Save to kept…"), Loc.T("Save the average as a new recording in the kept folder (never deleted automatically)."));
        readonly List<AggregateRun> _all = new List<AggregateRun>();
        readonly Dictionary<AggregateRun, CheckBox> _include = new Dictionary<AggregateRun, CheckBox>();
        AggregateResult _result;
        int _gen;

        CombineWindow(MainWindow main)
        {
            _main = main;
            Owner = main;
            Title = Loc.T("Combine runs");
            Width = 900;
            Height = 640;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = Ui.Page;
            _threshold.Text = (Aggregate.DefaultThreshold * 100).ToString("0.#", CultureInfo.CurrentCulture);
            var recalc = Ui.Button(Loc.T("Apply"), Loc.T("Mark outliers again with this threshold"));
            recalc.Click += (s, a) => Remark();
            _open.Click += (s, a) => OpenInCompare();
            _save.Click += (s, a) => Save();
            var close = Ui.Button(Loc.T("Close"));
            close.Click += (s, a) => Close();
            _open.IsEnabled = _save.IsEnabled = false;

            var body = new StackPanel { Margin = new Thickness(18, 12, 18, 12) };
            body.Children.Add(Ui.Note(Loc.T("Each run is aligned at its benchmark start marker (its start when it has none) and resampled onto a common time step; every sensor is averaged over the runs that have a reading at that moment. The average covers the time that at least half of the runs have data for.")));
            body.Children.Add(Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("Runs")),
                Ui.Note(Loc.T("Outlier rule (3 runs or more): the benchmark average of CPU or GPU temperature, power or clock, or the score, differs from the median of the runs by more than the threshold. Outliers are unticked, so they are left out of the average; tick them to include them.")),
                Ui.Row(Loc.T("Outlier when more than"), _threshold, new TextBlock { Text = Loc.T("% from the median"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, recalc),
                _runs)));
            body.Children.Add(Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("Stability")),
                Ui.Note(Loc.T("Worst run divided by the best run, like 3DMark's stress test: 97 % or more passes. From the score when every run has one (Score in the run's notes), from the average FPS over the benchmark when every run has it, and from the average CPU and GPU clock.")),
                _stability)));
            body.Children.Add(_envelope);
            body.Children.Add(_status);
            var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var buttons = Ui.Buttons(_open, _save, close);
            buttons.Margin = new Thickness(18, 8, 18, 10);
            var dock = new DockPanel();
            var bar = new Border { Child = buttons, Background = Ui.Br("#C0141416"), BorderBrush = Ui.Br("#2E2F36"), BorderThickness = new Thickness(0, 1, 0, 0) };
            DockPanel.SetDock(bar, Dock.Bottom);
            dock.Children.Add(bar);
            dock.Children.Add(scroll);
            Content = Chrome.Frame(this, Loc.T("Combine runs"), null, false, dock);
        }

        // recordings: runs already loaded (Compare); paths: files to read first (Recordings page). Either may be null.
        public static CombineWindow ShowFor(MainWindow main, List<Recording> recordings, List<string> paths)
        {
            var w = new CombineWindow(main);
            w.Show();
            w.Load(recordings ?? new List<Recording>(), paths ?? new List<string>());
            return w;
        }

        async void Load(List<Recording> recordings, List<string> paths)
        {
            int total = recordings.Count + paths.Count;
            string limit = total > MaxRuns ? Loc.F("Up to {0} runs can be combined; the first {1} are used. ", MaxRuns, MaxRuns) : "";
            _status.Text = Loc.F("{0}Reading {1} runs…", limit, Math.Min(total, MaxRuns));
            var defs = _main.Workspace.S.CustomSensors.ToList();
            List<AggregateRun> inputs;
            try
            {
                inputs = await Task.Run(() =>
                {
                    var list = new List<AggregateInput>();
                    foreach (var r in recordings.Take(MaxRuns)) list.Add(Input(r));
                    foreach (var p in paths.Take(Math.Max(0, MaxRuns - recordings.Count)))
                    {
                        try
                        {
                            var reader = new RecordingReader(p);
                            reader.ReadMore(true);
                            if (reader.Rec.Count == 0) continue;
                            CustomSensors.Apply(reader.Rec, defs);
                            list.Add(Input(reader.Rec));
                        }
                        catch (Exception ex) { Log.Warn("Combine: " + p + ": " + ex.Message); }
                    }
                    return list.Select(i => new AggregateRun { Input = i, Summary = RunSummary.Of(i.Rec) }).ToList();
                });
            }
            catch (Exception ex) { _status.Text = Loc.F("The runs could not be read: {0}", ex.Message); return; }
            if (inputs.Count < 2) { _status.Text = Loc.T("Two or more runs with samples are needed to combine."); return; }
            _all.AddRange(inputs);
            var benches = _all.Select(r => r.Summary.Benchmark ?? "").Where(b => b.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string note = (limit + (benches.Count > 1 ? Loc.F("These runs are of different benchmarks ({0}): the average may not mean much.", string.Join(", ", benches)) : "")).Trim();
            Remark(note.Length > 0 ? note : null);
        }

        static AggregateInput Input(Recording r)
        {
            var meta = string.IsNullOrEmpty(r.Path) ? new RunMeta() : RunMeta.Load(r.Path);
            return new AggregateInput
            {
                Rec = r, Score = meta.Score, ScoreUnit = meta.ScoreUnit ?? "",
                Name = (meta.Label.Length > 0 ? meta.Label + " · " : "") + r.Title
            };
        }

        // The threshold as a share, typed as "2.5" or "2,5"; anything else shows and uses the default. UI thread only.
        double Threshold()
        {
            double t;
            string s = _threshold.Text.Trim();
            if ((!double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out t) && !double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out t)) || !(t > 0) || t > 100)
            {
                t = Aggregate.DefaultThreshold * 100;
                _threshold.Text = t.ToString("0.#", CultureInfo.CurrentCulture);
            }
            return t / 100;
        }

        // Marks outliers among all runs, unticks them, and builds the average of the ticked ones.
        void Remark(string note = null)
        {
            Aggregate.MarkOutliers(_all, Threshold());
            _include.Clear();
            _runs.Children.Clear();
            var grid = new Grid();
            string[] heads = { "", Loc.T("Run"), Loc.T("Score"), Loc.T("CPU temp"), Loc.T("CPU clock"), Loc.T("GPU clock"), Loc.T("FPS"), "" };
            foreach (var hd in heads) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
            grid.RowDefinitions.Add(new RowDefinition());
            for (int c = 0; c < heads.Length; c++) Cell(grid, 0, c, heads[c], Ui.Muted);
            int row = 1;
            // Outliers start unticked, but never so many that fewer than two runs are left to average: then all stay ticked.
            bool tickAll = _all.Count(x => !x.Outlier) < 2;
            foreach (var r in _all)
            {
                grid.RowDefinitions.Add(new RowDefinition());
                var cb = new CheckBox { IsChecked = tickAll || !r.Outlier, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 8, 3), ToolTip = Loc.T("Include this run in the average") };
                cb.Click += (s, a) => Rebuild();
                _include[r] = cb;
                Grid.SetRow(cb, row);
                grid.Children.Add(cb);
                var date = r.Input.Rec.Start != DateTime.MinValue ? r.Input.Rec.Start.ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture) : "";
                Cell(grid, row, 1, r.Input.Title + (date.Length > 0 ? "  ·  " + date : ""), Ui.Text);
                Cell(grid, row, 2, r.Input.Score.HasValue ? Scores.Format(r.Input.Score.Value) + (r.Input.ScoreUnit.Length > 0 ? " " + r.Input.ScoreUnit : "") : "–", Ui.Text);
                Cell(grid, row, 3, Head(r, "cpu.temp"), Ui.Text);
                Cell(grid, row, 4, Head(r, "cpu.clock"), Ui.Text);
                Cell(grid, row, 5, Head(r, "gpu.clock"), Ui.Text);
                var fps = r.Input.Rec.Get(Aggregate.FpsId);
                var fst = fps != null ? SeriesStats.Of(r.Input.Rec, fps, r.Summary.From, r.Summary.To) : default(SeriesStats);
                Cell(grid, row, 6, fst.Ok ? Ui.Num(fst.Avg) : "–", Ui.Text);
                Cell(grid, row, 7, r.Outlier ? Loc.F("Outlier: {0}", r.Why) : _all.Count >= 3 ? Loc.T("OK") : "", r.Outlier ? Ui.Warn : Ui.Muted);
                row++;
            }
            _runs.Children.Add(grid);
            if (tickAll && _all.Any(x => x.Outlier)) _runs.Children.Add(Ui.Note(Loc.T("Without the outliers fewer than two runs would be left to average, so all of them stay ticked.")));
            if (_all.Count < 3) _runs.Children.Add(Ui.Note(Loc.T("With fewer than 3 runs there is no median to judge outliers by.")));
            Rebuild(note);
        }

        static string Head(AggregateRun r, string key)
        {
            var h = r.Summary.Get(key);
            return h != null && h.Stats.Ok ? Fmt.Value(h.Stats.Avg, h.Type) + " " + h.Unit : "–";
        }

        static void Cell(Grid g, int row, int col, string text, System.Windows.Media.Brush fg)
        {
            var t = new TextBlock { Text = text, Foreground = fg, Margin = new Thickness(0, 3, 14, 3), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            if (col == 7) { t.TextWrapping = TextWrapping.Wrap; t.MaxWidth = 260; }
            Fmt.Tabular(t);
            Grid.SetRow(t, row);
            Grid.SetColumn(t, col);
            g.Children.Add(t);
        }

        // The average of the ticked runs, on a worker.
        async void Rebuild(string note = null)
        {
            int gen = ++_gen;
            var chosen = _all.Where(r => _include[r].IsChecked == true).Select(r => r.Input).ToList();
            _open.IsEnabled = _save.IsEnabled = false;
            _stability.Children.Clear();
            if (chosen.Count < 2)
            {
                _status.Text = Loc.T("Tick two or more runs to combine.");
                _stability.Children.Add(Ui.Note(Loc.T("Tick two runs to see stability.")));
                _result = null;
                return;
            }
            _status.Text = Loc.F("Averaging {0} runs…", chosen.Count);
            AggregateResult res;
            // Read here: the worker may not touch the text box (WPF throws, and nothing would ever be combined).
            double threshold = Threshold();
            try { res = await Task.Run(() => Aggregate.Build(chosen, threshold)); }
            catch (Exception ex) { if (gen == _gen) _status.Text = Loc.F("Not combined: {0}", ex.Message); return; }
            if (gen != _gen) return;
            _result = res;
            foreach (var f in res.Stability)
            {
                var line = new TextBlock { Margin = new Thickness(0, 2, 0, 2), TextWrapping = TextWrapping.Wrap };
                line.Inlines.Add(new System.Windows.Documents.Run(f.Label + ":  "));
                line.Inlines.Add(new System.Windows.Documents.Run(f.Percent.ToString("0.0", CultureInfo.CurrentCulture) + " %  " + (f.Passes ? Loc.T("passes") : Loc.T("below 97 %")))
                    { FontWeight = FontWeights.SemiBold, Foreground = f.Passes ? Ui.Good : Ui.Warn });
                line.Inlines.Add(new System.Windows.Documents.Run("   " + Loc.F("worst {0} {1} ({2}), best {3} {1} ({4})", Ui.Num(f.Worst), f.Unit, f.WorstRun, Ui.Num(f.Best), f.BestRun)) { Foreground = Ui.Muted });
                Fmt.Tabular(line);
                _stability.Children.Add(line);
            }
            if (res.Stability.Count == 0) _stability.Children.Add(Ui.Note(Loc.T("No value every run has (score, FPS or clocks).")));
            _status.Text = (note != null ? note + " " : "") + Loc.F("{0}: {1} samples every {2} s, {3} sensors", res.Average.Name, res.Average.Count, Ui.Num(res.Step), res.Average.Series.Count) + (res.Score.HasValue ? Loc.F(", average score {0}{1}", Scores.Format(res.Score.Value), (res.ScoreUnit.Length > 0 ? " " + res.ScoreUnit : "")) : "") + ".";
            _open.IsEnabled = _save.IsEnabled = true;
        }

        // For the pictures (UiShots): whether the average is ready, and opening it.
        internal bool Ready { get { return _result != null; } }
        internal void OpenForShot() { OpenInCompare(); }

        void OpenInCompare()
        {
            if (_result == null) return;
            var ws = _main.Workspace;
            int need = _envelope.IsChecked == true ? 3 : 1;
            if (ws.Room < need) { _status.Text = Loc.F("Compare has room for {0} more run(s); remove runs there first (× next to a run). This needs {1}.", Math.Max(0, ws.Room), need); return; }
            ws.AddRecording(_result.Average);
            if (need == 3) { ws.AddRecording(_result.Min); ws.AddRecording(_result.Max); }
            _main.ShowPage("Compare");
            ws.Say(need == 3 ? Loc.F("Opened {0} with its min and max. Save it from the Combine window to keep it.", _result.Average.Name) : Loc.F("Opened {0}. Save it from the Combine window to keep it.", _result.Average.Name));
        }

        async void Save()
        {
            if (_result == null) return;
            var avg = _result.Average;
            string suggested = avg.Name + (avg.Benchmark.Length > 0 ? " " + avg.Benchmark : "") + " " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string name = InputDialog.Ask(this, Loc.T("Save average"), Loc.T("Name for the averaged recording (saved in the kept folder, never deleted automatically):"), suggested);
            if (string.IsNullOrWhiteSpace(name)) return;
            string error;
            string baseDir = Paths.RecordingsBase(CollectorSettings.Load());
            string path = Library.NewKeptPath(baseDir, name, out error);
            if (path == null) { _status.Text = Loc.F("Not saved: {0}", error); return; }
            var result = _result;
            var ws = _main.Workspace;
            _save.IsEnabled = false;
            _status.Text = Loc.F("Saving {0}…", Path.GetFileName(path));
            ws.BeginBusy(Loc.T("saving an average of runs"));
            try
            {
                await Task.Run(() =>
                {
                    Aggregate.Save(result.Average, path);
                    if (result.Score.HasValue)
                        RunMeta.Save(path, new RunMeta { Score = result.Score, ScoreUnit = result.ScoreUnit, ScoreSource = "aggregate", Note = "Average of the scores of " + result.Count + " runs." });
                });
                // The open average (if it is open) now has a file.
                if (string.IsNullOrEmpty(result.Average.Path)) result.Average.Path = path;
                _status.Text = Loc.F("Saved as {0} in the kept folder.", Path.GetFileNameWithoutExtension(path));
                ws.Say(Loc.F("Saved {0} in the kept folder.", Path.GetFileName(path)));
                ws.FireRebuild();
            }
            catch (Exception ex) { _status.Text = Loc.F("Not saved: {0}", ex.Message); }
            finally { ws.EndBusy(); _save.IsEnabled = true; }
        }
    }
}
