using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Threading;
using MetricLens.Collector;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // Home: the start page, answering "what is my PC doing, and how did my last benchmark go?" like a benchmark program's
    // result screen. On top what the collector does, large and in its colour, with what can be done about it; then Right now
    // (live tiles from its session file), This PC (hardware from the sensor
    // catalog), Latest benchmark (the newest capture's headline numbers against the run before it, with Compare and Open)
    // and Recent results (the last five captures; a click opens one). Files are read on worker threads; the live tiles
    // update every 2 s while the page is shown.
    public sealed class HomePage : Page
    {
        const int RecentCount = 5;

        readonly MainWindow _main;
        readonly Workspace _ws;
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        // What the collector does now, large and in its colour (dark text on it, the same in both themes).
        readonly Border _hero = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(26, 18, 26, 18), Margin = new Thickness(0, 0, 0, 14) };
        readonly TextBlock _state = new TextBlock { FontSize = 40, FontWeight = FontWeights.Bold, Foreground = Ui.Br(NowText.OnFill), TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _stateNote = Fmt.Tabular(new TextBlock { FontSize = 17, FontWeight = FontWeights.Medium, Foreground = Ui.Br(NowText.OnFill), TextWrapping = TextWrapping.Wrap });
        readonly TextBlock _stateMore = Fmt.Tabular(new TextBlock { Foreground = Ui.Br(NowText.OnFill), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        readonly TextBlock _stateMessage = new TextBlock { Foreground = Ui.Br(NowText.OnFill), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        readonly Button _capture = Ui.Styled(Ui.Button(Loc.T("Start capture"), Loc.T("Save a capture now, until you stop it: for a test no benchmark rule catches.")), "HeroPrimary");
        readonly Button _marker = Ui.Styled(Ui.Button(Loc.T("Add marker"), Loc.T("Write a note into the recording now, for example 'side panel off'.")), "HeroButton");
        readonly Button _record = Ui.Styled(Ui.Button(Loc.T("Start recording"), Loc.T("Starts the collector service.")), "HeroPrimary");
        readonly Button _setup = Ui.Styled(Ui.Button(Loc.T("Run setup"), Loc.T("Install the collector service, check PawnIO and choose where recordings go.")), "HeroButton");
        // Right now
        readonly Border _liveHost = new Border { Margin = new Thickness(0, 12, 0, 0) };
        readonly Border _nowCard, _pcCard;
        // This PC
        readonly StackPanel _pc = new StackPanel();
        // Latest benchmark and recent results
        readonly StackPanel _latest = new StackPanel();
        readonly StackPanel _recent = new StackPanel();
        readonly Border _recentCard;
        // First-run checklist (what is still missing), on top until everything is done or it is hidden.
        readonly ChecklistCard _checklist;

        // The collector's session file, read as it grows (only new lines at each tick).
        RecordingReader _reader;
        string _readerPath = "";
        // A tick is running (one at a time), and another was asked for meanwhile (it runs right after).
        bool _ticking, _again;
        List<Headline> _live;
        // The live tiles shown now, kept while the same sensors are shown: each tick only changes their numbers.
        string _tilesKey;
        readonly List<Tuple<Headline, System.Windows.Documents.Run>> _tileValues = new List<Tuple<Headline, System.Windows.Documents.Run>>();
        int _livePicked;
        string _capturing;
        int _resultsGen, _pcGen;

        // Run summaries by file, so showing the page again does not read the files again.

        sealed class Result { public LibraryItem Item; public RunSummary Sum; public RunMeta Meta; }
        sealed class Results { public Result Latest, Previous; public List<Result> Recent = new List<Result>(); }

        public HomePage(MainWindow main)
            : base(null)
        {
            _main = main;
            _ws = main.Workspace;

            Margin = new Thickness(28, 2, 22, 0);
            // ---------- the collector's state ----------
            _capture.Click += (s, a) => main.ToggleCapture();
            _marker.Click += (s, a) => main.AddMarker();
            _record.Click += async (s, a) =>
            {
                _record.IsEnabled = false;
                try { await RecordingControl.Set(main, true); }
                finally { _record.IsEnabled = true; main.RefreshCollector(); Tick(); }
            };
            _setup.Click += (s, a) => RunSetup();
            var actions = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0), MaxWidth = 330 };
            foreach (var b in new[] { _capture, _marker, _record, _setup }) { b.Visibility = Visibility.Collapsed; actions.Children.Add(b); }
            var hero = new DockPanel();
            DockPanel.SetDock(actions, Dock.Right);
            hero.Children.Add(actions);
            hero.Children.Add(Ui.Stack(_state, _stateNote, _stateMore, _stateMessage));
            _hero.Child = hero;
            _hero.Background = NowText.Fill(null);
            _state.Text = "…";

            // ---------- Right now | This PC ----------
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.65, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _nowCard = Ui.Card(Ui.Stack(Ui.Title(Loc.T("Right now")), _liveHost));
            _pcCard = Ui.Card(Ui.Stack(Ui.Title(Loc.T("This PC")), _pc));
            Grid.SetColumn(_pcCard, 2);
            top.Children.Add(_nowCard);
            top.Children.Add(_pcCard);

            // ---------- Latest benchmark, Recent results ----------
            _recentCard = Ui.Card(_recent, 0);
            _recentCard.Visibility = Visibility.Collapsed;
            _checklist = new ChecklistCard(main, RunSetup);
            var content = Ui.Stack(_checklist, _hero, top, Ui.Card(_latest), _recentCard);
            // Room for the scroll bar, and not wider than reads well.
            content.Margin = new Thickness(0, 0, 6, 14);
            var width = new Grid();
            width.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 1246 });
            width.Children.Add(content);
            // Notes or a score saved anywhere: the latest benchmark card shows them.
            RunMetaCache.Changed += p => { if (IsVisible) LoadResults(); };
            Children.Add(new ScrollViewer { Content = width, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });

            _latest.Children.Add(Ui.Title(Loc.T("Latest benchmark")));
            _latest.Children.Add(Ui.Note(Loc.T("Reading the latest results…")));
            _pc.Children.Add(Ui.Note(Loc.T("Reading the hardware list…")));

            _timer.Tick += (s, a) => Tick();
            // Only while the page is shown: no reading or timers behind other pages.
            IsVisibleChanged += (s, a) =>
            {
                if (IsVisible) { _timer.Start(); Tick(); LoadResults(); LoadPc(); _checklist.Refresh(); }
                else _timer.Stop();
            };
            Unloaded += (s, a) => _timer.Stop();
        }

        // ---------- Now ----------

        async void Tick()
        {
            // One tick at a time: state.json and the session file are read on workers, and the reader must not be used by
            // two reads at once. A tick asked for while one runs (the page shown again, the setup closed) runs after it, so
            // it is not lost.
            if (_ticking) { _again = true; return; }
            _ticking = true;
            try
            {
                do
                {
                    _again = false;
                    await TickCore();
                }
                while (_again && IsVisible);
            }
            catch (Exception ex)
            {
                // An async void timer: an exception here would end MetricLens. Shown under the state instead.
                Log.Warn("Home update: " + ex.Message);
                _stateMessage.Text = Loc.F("Could not read the collector's state: {0}", ex.Message);
                _stateMessage.Visibility = Visibility.Visible;
            }
            finally { _ticking = false; _again = false; }
        }

        async Task TickCore()
        {
            var st = await Task.Run(() => CollectorState.Load());
            bool alive = st != null && st.IsAlive();
            ShowState(st, alive);
            // A capture that just ended is the new latest benchmark.
            string capture = alive ? st.CapturePath ?? "" : "";
            if (!string.IsNullOrEmpty(_capturing) && !string.Equals(capture, _capturing, StringComparison.OrdinalIgnoreCase)) LoadResults();
            _capturing = capture;

            string path = alive ? st.SessionPath ?? "" : "";
            if (!string.Equals(path, _readerPath, StringComparison.OrdinalIgnoreCase))
            {
                _readerPath = path;
                // Only the latest values are shown: read the head and the last 512 KB, keep the last 300 samples, so a
                // session of many days costs no more than a fresh one.
                _reader = path.Length > 0 ? new RecordingReader(path) { TailBytes = 512 * 1024, KeepLast = 300 } : null;
                _live = null;
            }
            var r = _reader;
            // No other read of the reader runs now (Tick runs one TickCore at a time).
            if (r != null)
            {
                try { await Task.Run(() => r.ReadMore()); }
                catch (Exception) { }  // gone or locked for a moment: the next tick tries again
                if (r != _reader) return;
            }
            ShowLive(alive, st);
        }

        void ShowState(CollectorState st, bool alive)
        {
            bool capturing = NowText.Capturing(st);
            _hero.Background = NowText.Fill(st);
            _state.Text = NowText.Name(st);
            _stateNote.Text = capturing ? st.CaptureName : NowText.Detail(st);
            if (!alive)
                _stateMore.Text = (RecordingControl.Paused ? Loc.T("Nothing is recorded until you start it again, or Windows starts again.")
                    : st == null ? Loc.T("The setup installs the collector as a Windows service: it records from every start of Windows and saves each benchmark run by itself.")
                    : Loc.T("Nothing is recorded now."))
                    + (st != null && !RecordingControl.Paused && st.Updated > DateTime.MinValue ? Loc.F(" Last seen {0}.", InText(When(st.Updated))) : "");
            else
                _stateMore.Text = capturing ? Loc.T("The result shows below when the benchmark ends.") + (string.IsNullOrEmpty(st.Frames) ? "" : "  " + st.Frames)
                    : Loc.F("Since {0}. Benchmarks and games are captured by themselves.", InText(When(st.Started)));
            _stateMessage.Text = alive ? st.Message : "";
            _stateMessage.Visibility = _stateMessage.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            // Only what makes sense now. One Run setup button on the page: the Getting started list's when it shows one.
            bool listed = _checklist.Visibility == Visibility.Visible && _checklist.OffersSetup;
            Action<Button, bool> offer = (b, on) => b.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            _capture.Content = capturing ? Loc.T("Stop capture") : Loc.T("Start capture");
            offer(_capture, alive);
            offer(_marker, alive);
            offer(_record, !alive && st != null);
            offer(_setup, !alive && !listed);
            _nowCard.Visibility = alive ? Visibility.Visible : Visibility.Collapsed;
            Grid.SetColumn(_pcCard, alive ? 2 : 0);
            Grid.SetColumnSpan(_pcCard, alive ? 1 : 3);
        }

        static readonly string[][] LiveRows = { new[] { "cpu.temp", "cpu.power", "cpu.load" }, new[] { "gpu.temp", "gpu.power", "gpu.load" } };

        void ShowLive(bool alive, CollectorState st)
        {
            if (!alive) { ShowLiveChild(null); return; }
            var rec = _reader != null ? _reader.Rec : null;
            if (rec == null || rec.Count == 0)
            {
                ShowLiveChild(Ui.Note(string.IsNullOrEmpty(st.SessionPath) ? Loc.T("The collector has not opened its session file yet.") : Loc.T("Waiting for the first samples…")));
                return;
            }
            // The series are picked again every minute: the busiest GPU can change when a game starts.
            if (_live == null || ++_livePicked >= 30) { _live = RunSummary.Series(rec, true); _livePicked = 0; }
            var shown = new List<Headline>();
            var key = new System.Text.StringBuilder();
            foreach (var keys in LiveRows)
            {
                foreach (var k in keys)
                {
                    var h = _live.FirstOrDefault(x => x.Key == k);
                    if (h == null) continue;
                    var s = rec.Get(h.SeriesId);
                    shown.Add(h);
                    key.Append(h.Key).Append('|').Append(h.SeriesId).Append('|').Append(h.Short).Append('|').Append(h.Unit).Append('|').Append(s != null ? s.Info.Name : "").Append('\n');
                }
                key.Append("--\n");
            }
            // The same tiles as at the last tick: only their numbers change (no new tiles and no new layout of the page).
            if (_tilesKey == key.ToString() && _liveHost.Child != null)
            {
                foreach (var v in _tileValues)
                {
                    var h = v.Item1;
                    string text = Fmt.Value(RunSummary.Last(rec, h.SeriesId), h.Type);
                    if (v.Item2.Text != text) v.Item2.Text = text;
                }
                return;
            }
            _tileValues.Clear();
            var rows = new List<List<UIElement>>();
            foreach (var keys in LiveRows)
            {
                var row = new List<UIElement>();
                foreach (var k in keys)
                {
                    var h = shown.FirstOrDefault(x => x.Key == k);
                    if (h == null) continue;
                    var s = rec.Get(h.SeriesId);
                    var tile = Ui.StatTile(h.Short, Fmt.Value(RunSummary.Last(rec, h.SeriesId), h.Type), h.Unit, s != null ? s.Info.Name : null);
                    var value = Ui.StatTileValue(tile);
                    if (value != null) _tileValues.Add(Tuple.Create(h, value));
                    row.Add(tile);
                }
                if (row.Count > 0) rows.Add(row);
            }
            _liveHost.Child = rows.Count > 0 ? TileRows(rows) : Ui.Note(Loc.T("The session has no CPU or GPU temperature, power or load sensors. Choose them in Collector, Recorded sensors."));
            // Tiles that cannot all be updated in place are built again at the next tick.
            _tilesKey = rows.Count > 0 && _tileValues.Count == shown.Count ? key.ToString() : null;
        }

        // Anything but the live tiles: they are built again when they come back.
        void ShowLiveChild(UIElement child)
        {
            _tilesKey = null;
            _tileValues.Clear();
            _liveHost.Child = child;
        }

        void RunSetup()
        {
            _main.RunSetup("Home");
            Tick();
            _checklist.Refresh();
        }

        // ---------- This PC ----------

        async void LoadPc()
        {
            int gen = ++_pcGen;
            List<KeyValuePair<string, string>> rows;
            try { rows = await Task.Run(() => Hardware(SensorCatalog.Load())); }
            catch (Exception) { rows = new List<KeyValuePair<string, string>>(); }
            if (gen != _pcGen) return;
            _pc.Children.Clear();
            if (rows.Count == 0) { _pc.Children.Add(Ui.Note(Loc.T("The hardware shows here once the collector has run and listed the sensors."))); return; }
            var g = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            string last = null;
            foreach (var r in rows)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                int i = g.RowDefinitions.Count - 1;
                // The label only on the first line of a kind (two GPUs, several drives).
                var label = new TextBlock { Text = r.Key == last ? "" : Loc.Of(r.Key), Foreground = Ui.Muted, Margin = new Thickness(0, 3, 16, 3) };
                var value = new TextBlock { Text = r.Value, Foreground = Ui.Text, Margin = new Thickness(0, 3, 0, 3), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = r.Value };
                last = r.Key;
                Grid.SetRow(label, i);
                Grid.SetRow(value, i);
                Grid.SetColumn(value, 1);
                g.Children.Add(label);
                g.Children.Add(Fmt.Tabular(value));
            }
            _pc.Children.Add(g);
        }

        // One line per CPU, GPU, memory and drive (at most four, then how many more), by the catalog's hardware names.
        static List<KeyValuePair<string, string>> Hardware(SensorCatalog c)
        {
            var rows = new List<KeyValuePair<string, string>>();
            if (c == null || c.Sensors == null || c.Sensors.Count == 0) return rows;
            Func<Func<SensorInfo, bool>, List<string>> names = f => c.Sensors.Where(s => s != null && f(s)).Select(s => (s.Hardware ?? "").Trim())
                .Where(h => h.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Func<string, string, bool> type = (t, want) => (t ?? "").StartsWith(want, StringComparison.OrdinalIgnoreCase);
            foreach (var n in names(s => type(s.HardwareType, "Cpu"))) rows.Add(new KeyValuePair<string, string>("CPU", n));
            // Discrete GPUs first (an AMD one may be integrated too, so only Intel's go last).
            foreach (var n in names(s => type(s.HardwareType, "GpuNvidia")).Concat(names(s => type(s.HardwareType, "GpuAmd"))).Concat(names(s => type(s.HardwareType, "GpuIntel"))))
                rows.Add(new KeyValuePair<string, string>("GPU", n));
            string mem = Memory(c.Sensors);
            if (mem != null) rows.Add(new KeyValuePair<string, string>("Memory", mem));
            var drives = names(s => type(s.HardwareType, "Storage"));
            foreach (var n in drives.Take(drives.Count > 4 ? 3 : 4)) rows.Add(new KeyValuePair<string, string>("Drives", n));
            if (drives.Count > 4) rows.Add(new KeyValuePair<string, string>("Drives", Loc.F("and {0} more", (drives.Count - 3))));
            return rows;
        }

        // "31.7 GB" from the memory's used and available sensors; without them the memory's name (not the virtual memory).
        static string Memory(List<SensorInfo> sensors)
        {
            var mem = sensors.Where(s => s != null && string.Equals(s.HardwareType, "Memory", StringComparison.OrdinalIgnoreCase)
                && (s.Hardware ?? "").IndexOf("virtual", StringComparison.OrdinalIgnoreCase) < 0).ToList();
            if (mem.Count == 0) return null;
            Func<string, double?> data = name => mem.Where(s => s.Type == "Data" && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)).Select(s => s.Value).FirstOrDefault();
            double? used = data("Memory Used"), free = data("Memory Available");
            if (used.HasValue && free.HasValue && used + free > 0) return (used.Value + free.Value).ToString("0.#", CultureInfo.CurrentCulture) + " GB";
            return mem.Select(s => s.Hardware ?? "").FirstOrDefault(h => h.Length > 0);
        }

        // ---------- Latest benchmark, Recent results ----------

        async void LoadResults()
        {
            int gen = ++_resultsGen;
            var st = CollectorState.Load();
            bool alive = st != null && st.IsAlive();
            string active = alive ? st.SessionPath : null, capturing = alive ? st.CapturePath ?? "" : "";
            var settings = CollectorSettings.Load();
            Results r;
            try { r = await Task.Run(() => ReadResults(settings, active, capturing)); }
            catch (Exception ex)
            {
                if (gen != _resultsGen) return;
                _latest.Children.Clear();
                _latest.Children.Add(Ui.Title(Loc.T("Latest benchmark")));
                _latest.Children.Add(Ui.Note(Loc.F("The recordings could not be listed: {0}", ex.Message)));
                return;
            }
            if (gen != _resultsGen) return;
            ShowLatest(r);
            ShowRecent(r);
        }

        // On a worker thread: the list (each file's first 8 KB), then the newest captures read whole for their summaries.
        Results ReadResults(CollectorSettings settings, string active, string capturing)
        {
            var all = Library.List(settings, active);
            // Captures only (kept ones too), without the one the collector is writing now.
            var caps = all.Where(i => i.Kind == "capture" && !string.Equals(i.Path, capturing, StringComparison.OrdinalIgnoreCase)).ToList();
            var r = new Results();
            if (caps.Count == 0) return r;
            r.Latest = new Result { Item = caps[0], Sum = SummaryOf(caps[0]) };
            // Its notes, and its score from the benchmark's own files when it has none yet (3DMark, PresentMon).
            r.Latest.Meta = RunMetaCache.AutoImport(caps[0]) ?? RunMetaCache.Load(caps[0].Path);
            var prev = Library.Previous(caps[0], all).FirstOrDefault(p => !string.Equals(p.Path, capturing, StringComparison.OrdinalIgnoreCase));
            if (prev != null) r.Previous = new Result { Item = prev, Sum = SummaryOf(prev), Meta = RunMetaCache.Load(prev.Path) };
            foreach (var it in caps.Take(RecentCount)) r.Recent.Add(it == caps[0] ? r.Latest : new Result { Item = it, Sum = SummaryOf(it) });
            return r;
        }

        // Shared with the Recordings page (read once per file change; very large files are skipped).
        static RunSummary SummaryOf(LibraryItem it)
        {
            var sum = SummaryCache.Load(it);
            return sum != null && sum.Items.Count > 0 ? sum : null;
        }

        void ShowLatest(Results r)
        {
            _latest.Children.Clear();
            if (r.Latest == null)
            {
                var rules = Ui.Button(Loc.T("Benchmark programs"), Loc.T("Which programs count as benchmarks."));
                rules.Click += (s, a) => _main.ShowPage("Captures");
                _latest.Children.Add(Ui.Title(Loc.T("Latest benchmark")));
                _latest.Children.Add(new TextBlock { Text = Loc.T("No benchmark results yet"), FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2) });
                _latest.Children.Add(Ui.Note(Loc.T("Start a benchmark (3DMark, Cinebench, Geekbench, FurMark and more): the collector captures it by itself, and its temperatures, power and clocks show here, next to the run before it. Anything else can be captured with Start capture above.")));
                var reopenEmpty = ReopenButton();
                _latest.Children.Add(reopenEmpty != null ? Ui.Buttons(rules, reopenEmpty) : Ui.Buttons(rules));
                return;
            }
            var it = r.Latest.Item;
            var sum = r.Latest.Sum;
            var prev = r.Previous;
            var buttons = new List<UIElement>();
            if (prev != null)
            {
                var cmp = Ui.Primary(Ui.Button(Loc.T("Compare with previous run"), Loc.F("Open this run and the {0} run of {1} side by side.", prev.Item.Title, When(prev.Item.Started))));
                cmp.Click += (s, a) => Open(prev.Item.Path, it.Path);
                buttons.Add(cmp);
            }
            var open = Ui.Button(Loc.T("Open"), Loc.T("Show this run's graphs on the Compare page."));
            open.Click += (s, a) => Open(it.Path);
            buttons.Add(open);
            var notesBtn = Ui.Button(Loc.T("Notes and score…"), Loc.T("Give this run a label, tags, a note and its benchmark score."));
            var latestSum = sum;
            notesBtn.Click += (s, a) => NotesWindow.Edit(_main, _ws, it.Path, it.Title + "  ·  " + When(it.Started), latestSum);
            buttons.Add(notesBtn);
            var reopen = ReopenButton();
            if (reopen != null) buttons.Add(reopen);
            _latest.Children.Add(Ui.Title(Loc.T("Latest benchmark"), buttons.ToArray()));

            var name = new TextBlock { Margin = new Thickness(0, 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            name.Inlines.Add(new System.Windows.Documents.Run(it.Title) { FontSize = 22, FontWeight = FontWeights.SemiBold });
            name.Inlines.Add(new System.Windows.Documents.Run("   " + When(it.Started)) { FontSize = 14, Foreground = Ui.Muted });
            _latest.Children.Add(Fmt.Tabular(name));
            var facts = new List<string>();
            if (sum != null) facts.Add(sum.HasBenchmark ? Loc.F("Benchmark {0}", Ui.Dur(sum.Seconds)) : Loc.F("Recording {0}", Ui.Dur(sum.Seconds)));
            if (it.Kept && it.Benchmark.Length > 0 && it.Benchmark != it.Title) facts.Add(it.Benchmark);
            if (it.Crashed) facts.Add(Loc.T("the recording ended unexpectedly"));
            facts.Add(prev != null ? Loc.F("▲▼ average against the previous run of {0}", InText(When(prev.Item.Started))) : Loc.T("no earlier run of this benchmark to compare with"));
            _latest.Children.Add(Fmt.Tabular(new TextBlock { Text = string.Join("  ·  ", facts), Foreground = Ui.Muted, Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap }));
            var meta = r.Latest.Meta;
            string notes = RunSearch.Summary(meta, 140);
            if (notes.Length > 0) _latest.Children.Add(new TextBlock { Text = notes, Foreground = Ui.Text, Margin = new Thickness(0, -6, 0, 12), TextWrapping = TextWrapping.Wrap });
            // The score big, with score per watt and the difference to the previous run's score.
            if (meta != null && meta.Score.HasValue)
            {
                double pw = Scores.PerWatt(meta.Score, sum);
                string sub = double.IsNaN(pw) ? "" : Scores.Format(pw) + " " + Scores.PerWattUnit(meta.ScoreUnit);
                var pm = prev != null ? prev.Meta : null;
                if (pm != null && pm.Score.HasValue && pm.Score.Value != 0 && string.Equals(pm.ScoreUnit, meta.ScoreUnit, StringComparison.OrdinalIgnoreCase))
                    sub += (sub.Length > 0 ? "  ·  " : "") + Loc.F("{0} vs previous", Fmt.Percent(meta.Score.Value - pm.Score.Value, pm.Score.Value));
                var tile = Ui.StatTile(Loc.T("Score"), Scores.Format(meta.Score.Value), meta.ScoreUnit, sub.Length > 0 ? sub : null);
                tile.HorizontalAlignment = HorizontalAlignment.Left;
                tile.MinWidth = 220;
                tile.ToolTip = Loc.T("The benchmark's own result") + (meta.ScoreSource.Length > 0 && meta.ScoreSource != "manual" ? Loc.F(" (imported: {0})", meta.ScoreSource) : "")
                    + (double.IsNaN(pw) ? "" : Loc.F(". Per watt: over the average CPU + GPU power during the benchmark ({0} W).", Ui.Num(Scores.AveragePower(sum))));
                _latest.Children.Add(tile);
            }

            if (sum == null || sum.Items.Count == 0)
            {
                _latest.Children.Add(Ui.Note(sum == null ? Loc.T("This recording could not be read.") : Loc.T("This recording has no CPU or GPU temperature, power or clock sensors.")));
                return;
            }
            // CPU and fan on the first row, GPU on the second: the same place for a number in every run.
            var rows = new List<List<UIElement>>();
            foreach (var keys in new[] { new[] { "cpu.temp", "cpu.power", "cpu.clock", "fan" }, new[] { "gpu.temp", "gpu.power", "gpu.clock" } })
            {
                var row = new List<UIElement>();
                foreach (var key in keys)
                {
                    var h = sum.Get(key);
                    if (h == null) continue;
                    string sub = Fmt.Peak(h);
                    var before = prev != null && prev.Sum != null ? prev.Sum.Get(key) : null;
                    if (before != null)
                    {
                        // Direction in the arrow, never in a colour: more power is not worse, it is just more.
                        string d = Fmt.Delta(h.Stats.Avg - before.Stats.Avg, h.Type);
                        if (d.Length > 0) sub += "  ·  " + (d == "= 0" ? Loc.T("no change") : d);
                    }
                    row.Add(Ui.StatTile(h.Label, Fmt.Avg(h), h.Unit, sub));
                }
                if (row.Count > 0) rows.Add(row);
            }
            _latest.Children.Add(TileRows(rows));
            _latest.Children.Add(new TextBlock { Text = Loc.T("Averages over the benchmark; the small line has the peak."), Foreground = Ui.Muted, FontSize = 13, Margin = new Thickness(0, 0, 0, 0) });
        }

        void ShowRecent(Results r)
        {
            _recent.Children.Clear();
            // With fewer than two captures the list would only repeat the card above.
            if (r.Recent.Count < 2) { _recentCard.Visibility = Visibility.Collapsed; return; }
            _recentCard.Visibility = Visibility.Visible;
            var all = Ui.Button(Loc.T("All recordings"));
            all.Click += (s, a) => _main.ShowPage("Recordings");
            _recent.Children.Add(Ui.Title(Loc.T("Recent results"), all));
            var head = RecentRow(Loc.T("Benchmark"), Loc.T("When"), Loc.T("Duration"), Loc.T("CPU temp"), Loc.T("GPU temp"), true);
            head.Margin = new Thickness(0, 10, 0, 2);
            _recent.Children.Add(head);
            foreach (var res in r.Recent)
            {
                var sum = res.Sum;
                Func<string, string> avg = key =>
                {
                    var h = sum != null ? sum.Get(key) : null;
                    return h != null ? Fmt.Avg(h) + " " + h.Unit : "–";
                };
                var row = RecentRow(res.Item.Title, When(res.Item.Started), sum != null ? Ui.Dur(sum.Seconds) : "–", avg("cpu.temp"), avg("gpu.temp"), false);
                string path = res.Item.Path;
                var box = new Border { Child = row, Background = System.Windows.Media.Brushes.Transparent, CornerRadius = new CornerRadius(4), Cursor = Cursors.Hand, ToolTip = Loc.F("Open on the Compare page\n{0}", path) };
                box.MouseEnter += (s, a) => box.Background = Ui.Br("#3A4049");
                box.MouseLeave += (s, a) => box.Background = System.Windows.Media.Brushes.Transparent;
                box.MouseLeftButtonUp += (s, a) => Open(path);
                _recent.Children.Add(box);
            }
            _recent.Children.Add(new TextBlock { Text = Loc.T("Temperatures are averages over each benchmark. Click a run to open it."), Foreground = Ui.Muted, FontSize = 13, Margin = new Thickness(0, 6, 0, 0) });
        }

        static Grid RecentRow(string name, string when, string dur, string cpu, string gpu, bool head)
        {
            var g = new Grid { Margin = new Thickness(0), MinHeight = head ? 0 : 30 };
            foreach (var w in new[] { new GridLength(1, GridUnitType.Star), new GridLength(190), new GridLength(110), new GridLength(120), new GridLength(120) })
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            var cells = new[] { name, when, dur, cpu, gpu };
            for (int i = 0; i < cells.Length; i++)
            {
                var t = new TextBlock
                {
                    Text = cells[i], VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = head || i == 1 ? Ui.Muted : Ui.Text, FontSize = head ? 13 : 15,
                    FontWeight = !head && i == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                    TextAlignment = i >= 2 ? TextAlignment.Right : TextAlignment.Left,
                    Margin = new Thickness(i == 0 ? 8 : 0, 0, i == cells.Length - 1 ? 8 : 0, 0)
                };
                Grid.SetColumn(t, i);
                g.Children.Add(Fmt.Tabular(t));
            }
            return g;
        }

        // ---------- shared ----------

        // "Reopen last comparison" when there is one (null otherwise).
        Button ReopenButton()
        {
            if (!LastCompare.Available(_ws)) return null;
            var b = Ui.Button(Loc.T("Reopen last comparison"), Loc.F("Open the runs of the last comparison again, lined up as they were:\n{0}", LastCompare.Describe(_ws)));
            b.Click += (s, a) => { _ws.Say(LastCompare.Reopen(_ws)); _main.ShowPage("Compare"); };
            return b;
        }

        // Opens the recordings on the Compare page (which shows itself when a run is added); a file the collector is
        // writing opens live.
        void Open(params string[] paths)
        {
            var todo = paths.Where(p => !_ws.IsOpen(p)).ToList();
            if (todo.Count == 0) { _main.ShowPage("Compare"); return; }
            if (todo.Count > _ws.Room)
            {
                _ws.Say(Loc.F("Remove a run on the Compare page first: {0} can be compared.", Workspace.MaxRuns));
                _main.ShowPage("Compare");
                return;
            }
            var st = CollectorState.Load();
            foreach (var p in todo) _ws.OpenFile(p, Workspace.BeingWritten(st, p));
        }

        // Tiles in rows of equal columns; a shorter row keeps the columns of the longest (a number stays in its place).
        static UIElement TileRows(List<List<UIElement>> rows)
        {
            int cols = Math.Max(1, rows.Max(x => x.Count));
            var tiles = new List<UIElement>();
            foreach (var row in rows)
            {
                tiles.AddRange(row);
                for (int i = row.Count; i < cols; i++) tiles.Add(new Border());
            }
            var g = Ui.Tiles(cols, tiles.ToArray());
            // The tiles' own right and bottom margins would leave a gap at the card's edge.
            g.Margin = new Thickness(0, 0, -8, 0);
            return g;
        }

        // "today, 19:30" inside a sentence.
        static string InText(string when)
        {
            // Only in English: other languages keep the word as their translation has it.
            if (Loc.Code != "en") return when;
            return when.StartsWith("Today", StringComparison.Ordinal) || when.StartsWith("Yesterday", StringComparison.Ordinal) ? char.ToLowerInvariant(when[0]) + when.Substring(1) : when;
        }

        // "Today, 19:30", "Yesterday, 08:05", "14 Dec, 19:30", "3 Mar 2025".
        static string When(DateTime t)
        {
            var c = CultureInfo.CurrentCulture;
            string time = t.ToString("HH:mm", c);
            if (t.Date == DateTime.Today) return Loc.F("Today, {0}", time);
            if (t.Date == DateTime.Today.AddDays(-1)) return Loc.F("Yesterday, {0}", time);
            return t.Year == DateTime.Today.Year ? t.ToString("d MMM", c) + ", " + time : t.ToString("d MMM yyyy", c);
        }
    }
}
