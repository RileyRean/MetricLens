using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MetricLens.Collector;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // A page of the main window below its place's title and tabs (PlaceView): a row for the page's own controls (left and
    // right), a short note, then the content, which fills the rest of the height.
    public abstract class Page : DockPanel
    {
        protected readonly DockPanel TitleRow = new DockPanel { LastChildFill = false };

        protected Page(string note)
        {
            Margin = new Thickness(28, 2, 28, 14);
            var head = Ui.Stack(TitleRow, string.IsNullOrEmpty(note) ? null : Ui.Note(note));
            SetDock(head, Dock.Top);
            Children.Add(head);
        }
    }

    // Recordings, like a benchmark app's results list: every benchmark run is a card with its name, when it ran, how long
    // and its headline numbers (averages over the benchmark, RunSummary); sessions are slim rows. Newest first under day
    // headings; in All the kept ones come first. Click cards to choose runs, then Compare (or double-click one to open it);
    // each card offers Compare with previous; right-click for Keep, Rename, Show in folder and Delete.
    public sealed class RecordingsPage : Page
    {
        // Filters, in the order of the switch.
        const int Benchmarks = 0, Sessions = 1, KeptOnly = 2, All = 3;
        // Cards built at a time ("Show more" adds the next ones): hundreds of recordings stay quick to show.
        const int Batch = 150;

        readonly Workspace _ws;
        readonly Action _toCompare;
        // More runs than the graphs take: Compare, Many runs.
        readonly Action<List<string>> _toMany;
        readonly StackPanel _list = new StackPanel { Background = Brushes.Transparent };
        readonly ScrollViewer _scroll;
        readonly TextBlock _libStatus = Ui.Status();
        readonly RadioButton[] _filters;
        readonly Button _compare, _clear;
        readonly TextBlock _selText = new TextBlock { Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
        readonly HashSet<string> _selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly List<Entry> _shown = new List<Entry>();
        readonly DispatcherTimer _watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        List<LibraryItem> _items = new List<LibraryItem>();
        Dictionary<string, LibraryItem> _previous = new Dictionary<string, LibraryItem>(StringComparer.OrdinalIgnoreCase);
        // Notes, tags and scores by path (RunMetaCache, read with the list), and the search words.
        Dictionary<string, RunMeta> _metas = new Dictionary<string, RunMeta>(StringComparer.OrdinalIgnoreCase);
        readonly SearchBox _search = new SearchBox(Loc.T("Search name, label, note, #tag"), 240);
        List<string> _words = new List<string>();
        CollectorState _state;
        CollectorSettings _settings = new CollectorSettings();
        int _filter = Benchmarks, _limit = Batch, _fillGen, _showGen;
        string _anchor, _folders;
        bool _listed;


        public RecordingsPage(Workspace ws, Action toCompare, Action<List<string>> toMany)
            : base(Loc.T("Click runs to choose them, then Compare; double-click one to open it. Its … button (or a right-click) keeps, renames or deletes it."))
        {
            _ws = ws;
            _toCompare = toCompare;
            _toMany = toMany;
            _filters = new[] { Loc.T("Benchmarks"), Loc.T("Sessions"), Loc.T("Kept"), Loc.T("All") }.Select(n => new RadioButton { Content = n }).ToArray();
            _filters[Benchmarks].ToolTip = Loc.T("Benchmark runs and captures, with their headline numbers");
            _filters[Sessions].ToolTip = Loc.T("Everyday recordings: everything since a start of Windows");
            _filters[KeptOnly].ToolTip = Loc.T("Recordings you kept: never deleted by the clean-up");
            _filters[All].ToolTip = Loc.T("Everything, the kept recordings first");
            _filters[_filter].IsChecked = true;
            for (int i = 0; i < _filters.Length; i++)
            {
                int f = i;
                // A new filter starts a new choice: Delete and Compare act only on runs that can be seen.
                _filters[i].Checked += (s, a) => { if (_filter == f) return; _filter = f; _limit = Batch; _anchor = null; _selected.Clear(); Show(); _scroll.ScrollToTop(); };
            }
            var seg = Ui.Segmented("recordings-filter", _filters);
            seg.Margin = new Thickness(0);
            DockPanel.SetDock(seg, Dock.Left);
            TitleRow.Children.Add(seg);
            // Search by name, benchmark, label, note and tags (every word must be found; #word only in tags). Ctrl+F.
            _search.Margin = new Thickness(12, 0, 10, 0);
            _search.Box.ToolTip = Loc.T("Find runs by name, benchmark, label, note or tag (#tag). Every word must match. Ctrl+F; Esc clears.");
            _search.Search += q => { _words = RunSearch.Words(q); _limit = Batch; _anchor = null; KeepVisibleChosen(); Show(); };
            // Notes saved anywhere (this page, Compare, Home) show on the cards at once.
            RunMetaCache.Changed += path =>
            {
                var m = RunMetaCache.Get(path);
                if (m == null) return;
                _metas[path] = m;
                foreach (var e in _shown.Where(x => string.Equals(x.Item.Path, path, StringComparison.OrdinalIgnoreCase))) e.SetMeta(m);
            };

            _compare = Ui.Primary(Ui.Button(Loc.T("Compare"), null));
            var folder = Ui.Button(Loc.T("Open folder"), Loc.T("Show the recordings folder in Explorer."));
            _clear = new Button { Content = Loc.T("Clear"), Style = (Style)Application.Current.FindResource("Tool"), ToolTip = Loc.T("Choose none (Esc)"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            _compare.Click += (s, a) => AddSelected();
            ToolTipService.SetShowOnDisabled(_compare, true);
            folder.Click += (s, a) => OpenFolder();
            _clear.Click += (s, a) => { _selected.Clear(); UpdateSelection(); };
            folder.Margin = new Thickness(0, 4, 0, 4);
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(_selText);
            right.Children.Add(_clear);
            right.Children.Add(_compare);
            right.Children.Add(folder);
            DockPanel.SetDock(right, Dock.Right);
            TitleRow.Children.Add(right);
            // The search comes last and fills what is left (280 at most, down to 160, the same with and without text), so with runs chosen the
            // buttons on the right (Clear, Compare, Open folder) keep their room on a narrow window.
            _search.Width = double.NaN;
            var searchHost = new Grid();
            searchHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 182, MaxWidth = 302 });
            searchHost.Children.Add(_search);
            TitleRow.LastChildFill = true;
            TitleRow.Children.Add(searchHost);

            _scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = true, FocusVisualStyle = null, Padding = new Thickness(0, 4, 0, 0) };
            // One right-click menu for the list, filled for the recording under the pointer when it opens (building one
            // per recording, each looking for its previous run, made long lists slow to show).
            _list.ContextMenu = new ContextMenu();
            _list.ContextMenuOpening += (s, a) =>
            {
                var e = EntryUnder(a.OriginalSource as DependencyObject);
                if (e == null) { a.Handled = true; return; }
                FillMenu(_list.ContextMenu, e.Item);
            };
            Grid.SetIsSharedSizeScope(_list, true);
            PreviewKeyDown += OnKey;
            SetDock(_libStatus, Dock.Bottom);
            Children.Add(_libStatus);
            Children.Add(_scroll);
            UpdateSelection();
            // Read when the page is shown, and again while it is shown when a recordings folder changes (a new capture,
            // one deleted elsewhere); never at every start of the window.
            IsVisibleChanged += (s, a) =>
            {
                if (IsVisible) { FillLibrary(); _watch.Start(); }
                else _watch.Stop();
            };
            _watch.Tick += (s, a) => Watch();
        }

        // ---------- reading and showing ----------

        // The files are read on a worker thread (each one's first 8 KB; a sleeping drive can take a while), then shown.
        public async void FillLibrary()
        {
            int gen = ++_fillGen;
            var st = CollectorState.Load();
            string active = st != null && st.IsAlive() ? st.SessionPath : null;
            var settings = CollectorSettings.Load();
            List<LibraryItem> list;
            string folders;
            Dictionary<string, RunMeta> metas;
            try
            {
                list = await System.Threading.Tasks.Task.Run(() => Library.List(settings, active));
                folders = await System.Threading.Tasks.Task.Run(() => FolderStamp(settings, st));
                // The notes of every recording (small side files, read again only when they changed).
                var l = list;
                metas = await System.Threading.Tasks.Task.Run(() =>
                {
                    var d = new Dictionary<string, RunMeta>(StringComparer.OrdinalIgnoreCase);
                    foreach (var i in l) d[i.Path] = RunMetaCache.Load(i.Path);
                    return d;
                });
            }
            catch (Exception ex) { if (gen == _fillGen) _libStatus.Text = Loc.F("The recordings could not be listed: {0}", ex.Message); return; }
            if (gen != _fillGen) return;
            _items = list;
            _state = st;
            _settings = settings;
            _folders = folders;
            _metas = metas;
            _previous = Library.PreviousOfEach(list);
            _listed = true;
            // Numbers of files that are gone are forgotten.
            var paths = new HashSet<string>(list.Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
            SummaryCache.Keep(paths);
            _selected.RemoveWhere(p => !paths.Contains(p));
            Show();
        }

        // What changes when a recording is added, deleted, kept or renamed, or the collector starts or ends a file: the
        // folders' last write times and the files being written. Cheap: no file is opened.
        static string FolderStamp(CollectorSettings s, CollectorState st)
        {
            var bases = new List<string> { Paths.RecordingsBase(s), Paths.Root };
            try { bases.AddRange(Paths.OldRecordingsBases(s)); } catch { }
            var sb = new System.Text.StringBuilder();
            foreach (var b in bases)
                foreach (var d in new[] { Paths.CapturesIn(b), Paths.SessionsIn(b), Paths.KeptIn(b) })
                    try { sb.Append(Directory.Exists(d) ? Directory.GetLastWriteTimeUtc(d).Ticks : 0).Append('|'); } catch { sb.Append("?|"); }
            if (st != null && st.IsAlive()) sb.Append(st.SessionPath).Append('|').Append(st.CapturePath);
            return sb.ToString();
        }

        async void Watch()
        {
            if (!IsVisible || !_listed || _folders == null) return;
            var settings = _settings;
            string now;
            try { now = await System.Threading.Tasks.Task.Run(() => FolderStamp(settings, CollectorState.Load())); }
            catch { return; }
            // FillLibrary sets the new stamp when it has listed the folders; if listing fails, the old one stays and the
            // next look tries again.
            if (IsVisible && _folders != null && now != _folders) FillLibrary();
        }

        RunMeta MetaOf(LibraryItem it)
        {
            RunMeta m;
            return _metas.TryGetValue(it.Path, out m) ? m : null;
        }

        // Runs the search hides are no longer chosen, as with the filters: Delete and Compare must not act on runs nobody sees.
        void KeepVisibleChosen()
        {
            if (_selected.Count == 0) return;
            var seen = new HashSet<string>(Filtered().Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
            _selected.RemoveWhere(p => !seen.Contains(p));
        }

        List<LibraryItem> Filtered()
        {
            if (_words.Count == 0) return ByFilter();
            return ByFilter().Where(i => RunSearch.Matches(_words, i, MetaOf(i))).ToList();
        }

        List<LibraryItem> ByFilter()
        {
            switch (_filter)
            {
                case Benchmarks: return _items.Where(i => i.Kind != "session").ToList();
                case Sessions: return _items.Where(i => i.Kind == "session").ToList();
                case KeptOnly: return _items.Where(i => i.Kept).ToList();
                default: return _items.Where(i => i.Kept).Concat(_items.Where(i => !i.Kept)).ToList();
            }
        }

        // Builds the cards of the chosen filter, newest first under day headings, then reads the captures' numbers.
        void Show()
        {
            int gen = ++_showGen;
            _list.Children.Clear();
            _shown.Clear();
            var items = Filtered();
            var cards = new List<ResultCard>();
            if (items.Count == 0) _list.Children.Add(Empty());
            string day = null;
            bool keptHead = false;
            int n = 0;
            foreach (var it in items)
            {
                if (n >= _limit)
                {
                    var more = Ui.Button(Loc.F("Show {0} more", Math.Min(Batch, items.Count - n)), Loc.F("{0} older recordings are not shown yet.", (items.Count - n)));
                    more.HorizontalAlignment = HorizontalAlignment.Center;
                    more.Click += (s, a) => { _limit += Batch; Show(); };
                    _list.Children.Add(more);
                    break;
                }
                // In All the kept recordings come first, under their own heading and with their date.
                bool inKept = _filter == All && it.Kept;
                if (inKept && !keptHead) { Heading(Loc.T("Kept  ·  never deleted")); keptHead = true; }
                if (!inKept)
                {
                    string d = DayName(it.Started);
                    if (d != day) { Heading(d); day = d; }
                }
                bool live = Workspace.BeingWritten(_state, it.Path) || it.Active;
                Entry e;
                if (it.Kind == "session") e = new SessionRow(it, inKept, live);
                else
                {
                    LibraryItem prev;
                    _previous.TryGetValue(it.Path, out prev);
                    var c = new ResultCard(it, inKept, live, prev);
                    if (prev != null) { var p = prev; c.ComparePrevious.Click += (s, a) => ComparePair(p, it); }
                    RunSummary hit;
                    if (SummaryCache.TryGet(it, out hit)) c.SetSummary(hit);
                    // Every card goes through LoadSummaries: cached numbers come back at once, and it looks for a score.
                    cards.Add(c);
                    e = c;
                }
                e.Open.Click += (s, a) => OpenOne(it);
                var dots = e.More;
                dots.Click += (s, a) =>
                {
                    var m = new ContextMenu { PlacementTarget = dots, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                    FillMenu(m, it);
                    m.IsOpen = true;
                };
                var meta = MetaOf(it);
                if (meta != null) e.SetMeta(meta);
                e.MouseLeftButtonDown += (s, a) => OnEntryClick((Entry)s, a);
                e.SetSelected(_selected.Contains(it.Path));
                _shown.Add(e);
                _list.Children.Add(e);
                n++;
            }
            _libStatus.Text = StatusText(items.Count);
            UpdateSelection();
            LoadSummaries(gen, cards);
        }

        // The captures' headline numbers, one file at a time on a worker thread, newest (the first on screen) first.
        // A card shows "–" until its numbers are in; a new Show stops this round (what was read stays cached).
        async void LoadSummaries(int gen, List<ResultCard> cards)
        {
            foreach (var c in cards)
            {
                // Stops when a new list is shown or the page is left (opening runs on Compare should not wait for this).
                if (gen != _showGen || !IsVisible) return;
                var it = c.Item;
                if (c.Live) continue;
                // The numbers, and a score from the benchmark's own files when the run has none yet (3DMark's result,
                // PresentMon's average FPS): read only, on the worker.
                var r = await System.Threading.Tasks.Task.Run(() => Tuple.Create(it.Bytes > SummaryCache.MaxBytes ? null : SummaryCache.Load(it), RunMetaCache.AutoImport(it)));
                if (r.Item2 != null) { _metas[it.Path] = r.Item2; RunMetaCache.RaiseChanged(_ws, it.Path); }
                if (gen != _showGen) return;
                if (r.Item1 != null) c.SetSummary(r.Item1);
            }
        }

        string StatusText(int shown)
        {
            if (!_listed) return Loc.T("Reading the recordings…");
            string where = Paths.RecordingsBase(_settings);
            if (_items.Count == 0) return "";
            return (shown == 0 ? Loc.F("Recordings are in {0}.", where) : shown == 1 ? Loc.F("1 recording in {0}.", where) : Loc.F("{0} recordings in {1}.", shown, where))
                + Loc.F(" Sessions are deleted after {0} days", _settings.KeepSessionsDays)
                + (_settings.KeepCapturesDays > 0 ? Loc.F(", benchmark runs after {0} days", _settings.KeepCapturesDays) : "") + Loc.T("; kept ones stay.");
        }

        // What an empty filter says, and what to do about it.
        UIElement Empty()
        {
            string title, text;
            int sessions = _items.Count(i => i.Kind == "session"), runs = _items.Count(i => i.Kind != "session");
            bool setUp = Directory.Exists(Paths.RecordingsBase(_settings));
            if (!_listed) { title = Loc.T("Reading the recordings…"); text = ""; }
            else if (_words.Count > 0 && ByFilter().Count > 0)
            {
                title = Loc.F("Nothing matches '{0}'", _search.Text.Trim());
                text = Loc.T("The search looks at names, benchmarks, labels, notes and tags (#tag looks at tags only). Esc in the search box shows everything again.");
            }
            else if (_items.Count == 0)
            {
                title = Loc.T("No recordings yet");
                text = setUp ? Loc.T("The collector saves a session from every start of Windows and a capture of every benchmark it recognizes. They show here as soon as there is one.")
                    : Loc.T("Run the setup (Collector, Status) to record from every start of Windows and save every benchmark run.");
            }
            else switch (_filter)
            {
                case Benchmarks:
                    title = Loc.T("No benchmark runs yet");
                    text = Loc.T("Start a benchmark the collector knows (Collector, Captures lists them) and its run is saved here with the minute before and after, or use Start capture on Home for any test.")
                        + (sessions > 0 ? Loc.F(" Your everyday recordings are under Sessions ({0}).", sessions) : "");
                    break;
                case Sessions:
                    title = Loc.T("No sessions");
                    text = Loc.F("Sessions are the everyday recordings, one from every start of Windows; the collector deletes them after {0} days.", _settings.KeepSessionsDays)
                        + (runs > 0 ? Loc.F(" Benchmark runs are under Benchmarks ({0}).", runs) : "");
                    break;
                default:
                    title = Loc.T("Nothing kept yet");
                    text = Loc.T("Press … on a recording and choose Keep to give it a name, for example 'Before repaste'. Kept recordings are never deleted, for comparisons over months.");
                    break;
            }
            var s = new StackPanel { Margin = new Thickness(4, 8, 4, 4) };
            s.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold });
            if (text.Length > 0) s.Children.Add(Ui.Note(text));
            return Ui.Card(s, 0);
        }

        static string DayName(DateTime t)
        {
            var d = t.Date;
            if (d == DateTime.Today) return Loc.T("Today");
            if (d == DateTime.Today.AddDays(-1)) return Loc.T("Yesterday");
            if ((DateTime.Today - d).TotalDays < 7) return d.ToString("dddd", CultureInfo.CurrentCulture);
            return d.ToString(d.Year == DateTime.Today.Year ? "dddd d MMMM" : "d MMMM yyyy", CultureInfo.CurrentCulture);
        }

        void Heading(string text)
        {
            _list.Children.Add(new TextBlock
            {
                Text = text.ToUpper(CultureInfo.CurrentCulture), Foreground = Ui.Muted, FontSize = 13, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(2, _list.Children.Count == 0 ? 2 : 12, 0, 6)
            });
        }

        // ---------- cards ----------

        // "10 min", "2 min 30 s", "45 s", "1 h 05 min".
        static string LengthText(double sec)
        {
            if (double.IsNaN(sec) || sec < 0) return "";
            var t = TimeSpan.FromSeconds(Math.Round(sec));
            if (t.TotalHours >= 1) return (int)t.TotalHours + " h " + t.Minutes.ToString("00", CultureInfo.CurrentCulture) + " min";
            if (t.TotalMinutes >= 10) return (int)Math.Round(t.TotalMinutes) + " min";
            if (t.TotalMinutes >= 1) return t.Minutes + " min" + (t.Seconds > 0 ? " " + t.Seconds + " s" : "");
            return t.Seconds + " s";
        }

        static string Size(long bytes)
        {
            return bytes >= 1024L * 1024 * 1024 ? (bytes / 1024.0 / 1024 / 1024).ToString("0.0", CultureInfo.CurrentCulture) + " GB"
                : bytes >= 1024 * 1024 ? (bytes / 1024.0 / 1024).ToString("0.0", CultureInfo.CurrentCulture) + " MB"
                : (bytes / 1024 + 1) + " KB";
        }

        // A small rounded label: Kept, Recording now, Ended unexpectedly. Colour only for a state.
        static Border Pill(string text, Brush fg)
        {
            return new Border
            {
                Child = new TextBlock { Text = text, FontSize = 13, Foreground = fg },
                Background = Ui.Br("#3A4049"), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 2),
                Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center
            };
        }

        static void AddTags(Panel p, LibraryItem it, bool live)
        {
            if (it.Kept) p.Children.Add(Pill(Loc.T("Kept"), Ui.Text));
            if (live) p.Children.Add(Pill(Loc.T("Recording now"), Ui.Good));
            else if (it.Crashed) p.Children.Add(Pill(Loc.T("Ended unexpectedly"), Ui.Warn));
            else if (!it.Ended) p.Children.Add(Pill(Loc.T("Not closed"), Ui.Muted));
        }

        static Button ActionButton(string text, string tip)
        {
            return new Button { Content = text, ToolTip = tip, Style = (Style)Application.Current.FindResource("Tool"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
        }

        // One recording in the list: a card that is chosen by a click (a tick on the left, an accent border).
        abstract class Entry : Border
        {
            public readonly LibraryItem Item;
            public readonly bool Live;
            // What a right-click offers, for those who do not think of one.
            public readonly Button More = Ui.Tool("\uE712", null, Loc.T("Notes and score, keep, rename, delete and more"));
            public readonly Button Open = ActionButton(Loc.T("Open"), Loc.T("Open this recording on the Compare page (or double-click it)"));
            protected readonly CheckBox Box = new CheckBox { IsHitTestVisible = false, Focusable = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            bool _sel;

            protected Entry(LibraryItem it, bool live, Thickness padding)
            {
                Item = it;
                Live = live;
                Background = Ui.Surface;
                BorderBrush = Ui.Br("#434953");
                BorderThickness = new Thickness(1);
                CornerRadius = new CornerRadius(6);
                Padding = padding;
                Margin = new Thickness(0, 0, 0, 6);
                Cursor = Cursors.Hand;
                ToolTip = it.Path + (it.EndNote.Length > 0 ? "\n" + it.EndNote : "");
                ToolTipService.SetInitialShowDelay(this, 900);
                MouseEnter += (s, a) => Paint();
                MouseLeave += (s, a) => Paint();
            }

            public bool Selected { get { return _sel; } }

            // The label, tags and note line (and the score on result cards).
            public virtual void SetMeta(RunMeta m) { }

            public void SetSelected(bool on)
            {
                _sel = on;
                Box.IsChecked = on;
                Paint();
            }

            void Paint()
            {
                Background = _sel ? Ui.Br("#3A4049") : IsMouseOver ? Ui.Br("#343941") : Ui.Surface;
                BorderBrush = _sel ? Ui.Accent : Ui.Br("#434953");
            }
        }

        // A benchmark run: name, when and how long on the left, the headline numbers (averages over the benchmark) on the
        // right, then Compare with previous and Open.
        sealed class ResultCard : Entry
        {
            static readonly string[] Keys = { "cpu.temp", "cpu.power", "gpu.temp", "gpu.power" };
            static readonly string[] Labels = { Loc.K("CPU temp"), Loc.K("CPU power"), Loc.K("GPU temp"), Loc.K("GPU power") };
            readonly TextBlock[] _values = new TextBlock[4];
            readonly TextBlock _meta = new TextBlock { Foreground = Ui.Muted, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            // Hardware errors (red), alerts and RogControl's settings, once the numbers are read; hidden when there are none.
            readonly TextBlock _extra = new TextBlock { FontSize = 14, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, Visibility = Visibility.Collapsed };
            readonly bool _withDate;
            public readonly Button ComparePrevious;
            // The user's label, tags and note under the name; the score (big) and score per watt before the numbers.
            readonly TextBlock _notes = new TextBlock { Foreground = Ui.Muted, FontSize = 14, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, Visibility = Visibility.Collapsed };
            readonly TextBlock _score = Fmt.Tabular(new TextBlock { Text = "", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Ui.Text });
            readonly TextBlock _perWatt = Fmt.Tabular(new TextBlock { Foreground = Ui.Muted, FontSize = 13 });
            readonly StackPanel _scoreCell = new StackPanel { Width = 118, Visibility = Visibility.Hidden, Margin = new Thickness(0, 0, 8, 0) };
            RunMeta _metaShown;
            RunSummary _sumShown;

            public ResultCard(LibraryItem it, bool withDate, bool live, LibraryItem previous) : base(it, live, new Thickness(12, 10, 10, 10))
            {
                _withDate = withDate;
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 190 });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                // As wide on every card (with or without Compare with previous), so the numbers line up in columns.
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "Actions" });
                grid.Children.Add(Box);

                var name = new TextBlock { Text = it.Title, ToolTip = it.Title, FontSize = 17, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
                var line = new DockPanel { Margin = new Thickness(0, 3, 0, 0), LastChildFill = true };
                var tags = new StackPanel { Orientation = Orientation.Horizontal };
                AddTags(tags, it, live);
                DockPanel.SetDock(tags, Dock.Left);
                line.Children.Add(tags);
                line.Children.Add(_meta);
                var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
                left.Children.Add(name);
                left.Children.Add(line);
                left.Children.Add(_extra);
                left.Children.Add(_notes);
                Grid.SetColumn(left, 1);
                grid.Children.Add(left);

                var nums = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                _scoreCell.Children.Add(new TextBlock { Text = Loc.T("Score"), Foreground = Ui.Muted, FontSize = 13 });
                _scoreCell.Children.Add(_score);
                _scoreCell.Children.Add(_perWatt);
                nums.Children.Add(_scoreCell);
                for (int i = 0; i < Keys.Length; i++)
                {
                    var v = Fmt.Tabular(new TextBlock { Text = "–", FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Ui.Text });
                    _values[i] = v;
                    var cell = new StackPanel { Width = 82 };
                    cell.Children.Add(new TextBlock { Text = Loc.Of(Labels[i]), Foreground = Ui.Muted, FontSize = 13 });
                    cell.Children.Add(v);
                    nums.Children.Add(cell);
                }
                nums.ToolTip = Loc.T("Averages over the benchmark, from its start to its end");
                Grid.SetColumn(nums, 2);
                grid.Children.Add(nums);

                // One above the other: next to each other they ran past the card's right edge on a narrow window.
                var acts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(6, 0, 0, 0) };
                if (previous != null)
                {
                    ComparePrevious = ActionButton(Loc.T("vs previous"), Loc.F("Open this run and the {0} run before it ({1}) side by side", it.Benchmark, previous.Started.ToString("d MMM, HH:mm", CultureInfo.CurrentCulture)));
                    acts.Children.Add(ComparePrevious);
                }
                var last = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                last.Children.Add(Open);
                last.Children.Add(More);
                acts.Children.Add(last);
                Grid.SetColumn(acts, 3);
                grid.Children.Add(acts);
                Child = grid;
                SetMeta(double.NaN);
            }

            // "3 hardware errors · 1 alert · RogControl: Profile Turbo · CO -20".
            void SetExtra(RunSummary sum)
            {
                _extra.Inlines.Clear();
                if (sum.HardwareErrors > 0) _extra.Inlines.Add(new System.Windows.Documents.Run(RunSummary.ErrorsText(sum.HardwareErrors)) { Foreground = Ui.Bad, FontWeight = FontWeights.SemiBold });
                if (sum.Alerts > 0) Add(new System.Windows.Documents.Run(sum.Alerts == 1 ? Loc.T("1 alert") : Loc.F("{0} alerts", sum.Alerts)) { Foreground = Ui.Warn });
                if (sum.RogControl.Count > 0)
                {
                    Add(new System.Windows.Documents.Run("RogControl: ") { Foreground = Ui.Muted });
                    _extra.Inlines.Add(new System.Windows.Documents.Run(string.Join("  ·  ", sum.RogControl.Select(kv => kv.Key + " " + kv.Value))) { Foreground = Ui.Muted });
                    _extra.ToolTip = Loc.T("RogControl's settings when the capture started:\n") + string.Join("\n", sum.RogControl.Select(kv => kv.Key + ": " + kv.Value));
                }
                _extra.Visibility = _extra.Inlines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }

            void Add(System.Windows.Documents.Run r)
            {
                if (_extra.Inlines.Count > 0) _extra.Inlines.Add(new System.Windows.Documents.Run("  ·  ") { Foreground = Ui.Muted });
                _extra.Inlines.Add(r);
            }

            // "Today 19:30 · 10 min": the benchmark's own length once the numbers are read, the file's until then.
            void SetMeta(double benchSeconds)
            {
                var it = Item;
                var parts = new List<string>();
                if (it.Kept && it.Benchmark.Length > 0 && !string.Equals(it.Benchmark, it.Title, StringComparison.OrdinalIgnoreCase)) parts.Add(it.Benchmark);
                parts.Add(it.Started.ToString(_withDate ? "d MMM yyyy, HH:mm" : "HH:mm", CultureInfo.CurrentCulture));
                double sec = !double.IsNaN(benchSeconds) ? benchSeconds : (it.Modified - it.Started).TotalSeconds;
                string len = LengthText(sec);
                if (len.Length > 0) parts.Add(len);
                _meta.Text = string.Join("  ·  ", parts);
            }

            public override void SetMeta(RunMeta m)
            {
                _metaShown = m;
                string line = RunSearch.Summary(m);
                _notes.Text = line;
                _notes.ToolTip = m != null && m.Note.Length > 0 ? m.Note : null;
                _notes.Visibility = line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                ShowScore();
            }

            void ShowScore()
            {
                var m = _metaShown;
                if (m == null || !m.Score.HasValue) { _scoreCell.Visibility = Visibility.Hidden; return; }
                _scoreCell.Visibility = Visibility.Visible;
                _score.Inlines.Clear();
                _score.Inlines.Add(new System.Windows.Documents.Run(Scores.Format(m.Score.Value)));
                if (m.ScoreUnit.Length > 0) _score.Inlines.Add(new System.Windows.Documents.Run(" " + m.ScoreUnit) { FontSize = 13, FontWeight = FontWeights.Normal, Foreground = Ui.Muted });
                double pw = Scores.PerWatt(m.Score, _sumShown);
                _perWatt.Text = double.IsNaN(pw) ? "" : Scores.Format(pw) + " " + Scores.PerWattUnit(m.ScoreUnit);
                _scoreCell.ToolTip = Loc.T("The benchmark's score") + (m.ScoreSource.Length > 0 && m.ScoreSource != "manual" ? Loc.F(" (imported: {0})", m.ScoreSource) : "")
                    + (double.IsNaN(pw) ? "" : Loc.F("\nPer watt: the score over the average CPU + GPU power during the benchmark ({0} W).", Ui.Num(Scores.AveragePower(_sumShown))));
            }

            public void SetSummary(RunSummary sum)
            {
                if (sum == null) return;
                _sumShown = sum;
                ShowScore();
                if (sum.HasBenchmark && sum.Seconds > 0) SetMeta(sum.Seconds);
                SetExtra(sum);
                for (int i = 0; i < Keys.Length; i++)
                {
                    var h = sum.Get(Keys[i]);
                    var v = _values[i];
                    v.Inlines.Clear();
                    if (h == null) { v.Text = "–"; v.ToolTip = Loc.T("Not in this recording"); continue; }
                    v.Inlines.Add(new System.Windows.Documents.Run(Fmt.Avg(h)));
                    if (h.Unit.Length > 0) v.Inlines.Add(new System.Windows.Documents.Run(" " + h.Unit) { FontSize = 13, FontWeight = FontWeights.Normal, Foreground = Ui.Muted });
                    v.ToolTip = Loc.F("{0}: average {1} {2}, {3}", h.Label, Fmt.Avg(h), h.Unit, Fmt.Peak(h)) + (sum.HasBenchmark ? Loc.T(" (over the benchmark)") : Loc.T(" (over the whole recording)"));
                }
            }
        }

        // An everyday recording: one slim row (start to end, length, size); never read for numbers (it can be large).
        sealed class SessionRow : Entry
        {
            readonly TextBlock _notes = new TextBlock { Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360, Margin = new Thickness(4, 0, 0, 0) };

            public override void SetMeta(RunMeta m)
            {
                _notes.Text = RunSearch.Summary(m, 50);
                _notes.ToolTip = m != null && m.Note.Length > 0 ? m.Note : null;
            }

            public SessionRow(LibraryItem it, bool withDate, bool live) : base(it, live, new Thickness(12, 6, 10, 6))
            {
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 100 });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.Children.Add(Box);
                string from = it.Started.ToString(withDate ? "d MMM yyyy, HH:mm" : "HH:mm", CultureInfo.CurrentCulture);
                string to = live ? Loc.T("now") : it.Modified.Date == it.Started.Date ? it.Modified.ToString("HH:mm", CultureInfo.CurrentCulture) : it.Modified.ToString("ddd HH:mm", CultureInfo.CurrentCulture);
                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(new TextBlock { Text = it.Title, FontWeight = FontWeights.SemiBold, Width = 170, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(Fmt.Tabular(new TextBlock { Text = from + " – " + to, Width = withDate ? 210 : 130, VerticalAlignment = VerticalAlignment.Center }));
                row.Children.Add(Fmt.Tabular(new TextBlock { Text = LengthText((it.Modified - it.Started).TotalSeconds), Foreground = Ui.Muted, Width = 100, VerticalAlignment = VerticalAlignment.Center }));
                row.Children.Add(Fmt.Tabular(new TextBlock { Text = Size(it.Bytes), Foreground = Ui.Muted, Width = 80, VerticalAlignment = VerticalAlignment.Center }));
                AddTags(row, it, live);
                row.Children.Add(_notes);
                Grid.SetColumn(row, 1);
                grid.Children.Add(row);
                var acts = new StackPanel { Orientation = Orientation.Horizontal };
                acts.Children.Add(Open);
                acts.Children.Add(More);
                Grid.SetColumn(acts, 2);
                grid.Children.Add(acts);
                Child = grid;
            }
        }

        static Entry EntryUnder(DependencyObject d)
        {
            while (d != null && !(d is Entry))
                d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d as Entry;
        }

        // ---------- choosing ----------

        // A click chooses or un-chooses a card (Shift+click: the cards from the last one clicked); a double-click opens it.
        void OnEntryClick(Entry e, MouseButtonEventArgs a)
        {
            _scroll.Focus();
            string path = e.Item.Path;
            if (a.ClickCount >= 2)
            {
                // The first click of the double-click chose it: undo that, then open it.
                if (_selected.Contains(path)) _selected.Remove(path); else _selected.Add(path);
                UpdateSelection();
                OpenOne(e.Item);
                a.Handled = true;
                return;
            }
            int at = _shown.IndexOf(e), from = _anchor != null ? _shown.FindIndex(x => string.Equals(x.Item.Path, _anchor, StringComparison.OrdinalIgnoreCase)) : -1;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 && from >= 0 && at >= 0)
                for (int i = Math.Min(from, at); i <= Math.Max(from, at); i++) _selected.Add(_shown[i].Item.Path);
            else if (_selected.Contains(path)) _selected.Remove(path);
            else _selected.Add(path);
            _anchor = path;
            UpdateSelection();
            a.Handled = true;
        }

        void UpdateSelection()
        {
            foreach (var e in _shown) if (e.Selected != _selected.Contains(e.Item.Path)) e.SetSelected(!e.Selected);
            int n = _selected.Count;
            _selText.Text = n == 0 ? "" : Loc.F("{0} selected", n);
            _clear.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
            _compare.IsEnabled = n >= 2;
            _compare.ToolTip = n > Workspace.MaxRuns ? Loc.F("Compare the {0} chosen runs in one table (Compare, Many runs).", n) : Loc.F("Click the runs to compare. 2 to {0} open side by side with their graphs, more in one table.", Workspace.MaxRuns);
        }

        void OnKey(object sender, KeyEventArgs a)
        {
            if (a.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { FocusSearch(); a.Handled = true; return; }
            if (a.OriginalSource is TextBox) return;
            if (a.Key == Key.Enter && _selected.Count > 0) { AddSelected(); a.Handled = true; }
            else if (a.Key == Key.Delete && _selected.Count > 0) { DeleteSelected(); a.Handled = true; }
            else if (a.Key == Key.Escape && _selected.Count > 0) { _selected.Clear(); UpdateSelection(); a.Handled = true; }
            else if (a.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control) { foreach (var e in _shown) _selected.Add(e.Item.Path); UpdateSelection(); a.Handled = true; }
        }

        // For the UI pictures: a filter and the first cards chosen.
        public void ShowForShot(int filter, int choose)
        {
            _filters[Math.Max(0, Math.Min(_filters.Length - 1, filter))].IsChecked = true;
            _selected.Clear();
            foreach (var e in _shown.Take(choose)) _selected.Add(e.Item.Path);
            UpdateSelection();
        }

        // ---------- actions ----------

        void FillMenu(ContextMenu m, LibraryItem it)
        {
            m.Items.Clear();
            Action<string, Action> add = (text, act) => { var mi = new MenuItem { Header = text }; mi.Click += (s, a) => act(); m.Items.Add(mi); };
            add(Loc.T("Open"), () => OpenOne(it));
            if (_selected.Count >= 2 && _selected.Contains(it.Path))
            {
                add(Loc.F("Compare the {0} selected", _selected.Count), AddSelected);
                add(Loc.F("Combine runs…  (average the {0} selected)", _selected.Count), CombineSelected);
            }
            // The run of the same benchmark just before this one; if this is the oldest, the newest other one.
            var previous = Library.Previous(it, _items);
            var other = previous.Count > 0 ? previous[0] : Library.Others(it, _items).FirstOrDefault();
            if (other != null)
                add(previous.Count > 0 ? Loc.F("Compare with the previous {0} run ({1})", it.Benchmark, other.Started.ToString("d MMM, HH:mm", CultureInfo.CurrentCulture))
                    : Loc.F("Compare with the latest other {0} run ({1})", it.Benchmark, other.Started.ToString("d MMM, HH:mm", CultureInfo.CurrentCulture)), () => ComparePair(other, it));
            m.Items.Add(new Separator());
            add(Loc.T("Notes and score…"), () => EditNotes(it));
            if (!it.Kept) add(Loc.T("Keep…  (never delete it)"), () => KeepItem(it));
            else
            {
                add(Loc.T("Rename…"), () => RenameItem(it));
                add(Loc.T("Stop keeping (delete it with the others when it is old)"), () => UnkeepItem(it));
            }
            add(Loc.T("Show in folder"), () =>
            {
                Ui.OpenInExplorer(it.Path, true);
            });
            m.Items.Add(new Separator());
            // The recording right-clicked, or all selected ones when it is one of them.
            add(_selected.Count > 1 && _selected.Contains(it.Path) ? Loc.F("Delete the {0} selected", _selected.Count) : Loc.T("Delete"), () =>
                Delete(_selected.Contains(it.Path) ? _selected.ToList() : new List<string> { it.Path }));
        }

        // A run and the one to compare it with, both opened (a file the collector is still writing opens live).
        void ComparePair(LibraryItem other, LibraryItem it)
        {
            var paths = new[] { other.Path, it.Path }.Where(p => !_ws.IsOpen(p)).ToList();
            if (paths.Count > _ws.Room) { _ws.Say(Loc.F("Remove a run first: {0} can be compared.", Workspace.MaxRuns)); return; }
            var st = CollectorState.Load();
            foreach (var p in paths) _ws.OpenFile(p, Workspace.BeingWritten(st, p));
            _toCompare();
        }

        void OpenOne(LibraryItem it)
        {
            if (_ws.IsOpen(it.Path)) { _toCompare(); return; }
            if (_ws.Room <= 0) { _ws.Say(Loc.F("Remove a run first: {0} can be compared.", Workspace.MaxRuns)); return; }
            _ws.OpenFile(it.Path, Workspace.BeingWritten(CollectorState.Load(), it.Path));
            _toCompare();
        }

        // Opens every chosen recording, newest first as on the list; more than four go to the table of Many runs. The choice
        // is cleared after.
        void AddSelected()
        {
            var paths = _items.Where(i => _selected.Contains(i.Path)).Select(i => i.Path).ToList();
            if (paths.Count == 0) { _ws.Say(Loc.T("Choose recordings first: click the runs to compare.")); return; }
            if (paths.Count > Workspace.MaxRuns)
            {
                _selected.Clear();
                UpdateSelection();
                _toMany(paths);
                return;
            }
            var st = CollectorState.Load();
            var fresh = paths.Where(p => !_ws.IsOpen(p)).ToList();
            int room = _ws.Room;
            if (fresh.Count > room) _ws.Say(Loc.F("Up to {0} runs can be compared; opening the first {1}.", Workspace.MaxRuns, Math.Max(0, room)));
            // The collector's session or capture opens live: read as it grows, never as a finished file.
            foreach (var path in fresh.Take(Math.Max(0, room))) _ws.OpenFile(path, Workspace.BeingWritten(st, path));
            _selected.Clear();
            UpdateSelection();
            _toCompare();
        }

        // Averages the chosen runs into one (Combine runs window); files the collector is still writing are left out.
        void CombineSelected()
        {
            var st = CollectorState.Load();
            var paths = _items.Where(i => _selected.Contains(i.Path) && !Workspace.BeingWritten(st, i.Path)).Select(i => i.Path).ToList();
            if (paths.Count < 2) { _ws.Say(Loc.T("Choose two or more finished runs to combine.")); return; }
            var main = Window.GetWindow(this) as MainWindow;
            if (main != null) CombineWindow.ShowFor(main, null, paths);
        }

        void KeepItem(LibraryItem it)
        {
            string suggested = it.Title + " " + it.Started.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string name = InputDialog.Ask(Window.GetWindow(this), Loc.T("Keep recording"), Loc.T("Name for this recording (it is kept until you delete it, for comparisons over time):"), suggested);
            if (string.IsNullOrWhiteSpace(name)) return;
            KeepAsync(it, name);
        }

        // Moving a large session to another drive copies it: done on a worker thread.
        async void KeepAsync(LibraryItem it, string name)
        {
            var st = CollectorState.Load();
            bool alive = st != null && st.IsAlive();
            string session = alive ? st.SessionPath : "", capture = alive ? st.CapturePath : "";
            string baseDir = Paths.RecordingsBase(CollectorSettings.Load());
            _ws.Say(Loc.F("Keeping {0}…", it.Title));
            // Closing the window while a large file is copied to another drive would leave half a copy.
            _ws.BeginBusy(Loc.F("keeping {0}", it.Title));
            Tuple<bool, string, string> r;
            try
            {
                r = await System.Threading.Tasks.Task.Run(() =>
                {
                    string newPath, error;
                    bool ok = Library.Keep(it.Path, name, baseDir, session, capture, out newPath, out error);
                    return Tuple.Create(ok, newPath, error);
                });
            }
            finally { _ws.EndBusy(); }
            if (r.Item1) _ws.Moved(it.Path, r.Item2);
            _ws.Say(r.Item1 ? Loc.F("Kept as '{0}'. It is never deleted automatically.", Path.GetFileNameWithoutExtension(r.Item2)) : Loc.F("Not kept: {0}", r.Item3));
            FillLibrary();
        }

        void RenameItem(LibraryItem it)
        {
            string name = InputDialog.Ask(Window.GetWindow(this), Loc.T("Rename"), Loc.T("New name:"), it.Title);
            if (string.IsNullOrWhiteSpace(name)) return;
            string newPath, error;
            if (!Library.Rename(it.Path, name, out newPath, out error)) _ws.Say(Loc.F("Not renamed: {0}", error));
            else _ws.Moved(it.Path, newPath);
            FillLibrary();
        }

        void UnkeepItem(LibraryItem it)
        {
            string newPath, error;
            if (Library.Unkeep(it.Path, Paths.RecordingsBase(CollectorSettings.Load()), out newPath, out error))
            {
                _ws.Moved(it.Path, newPath);
                _ws.Say(Loc.T("No longer kept: it is deleted with the other recordings once it is old."));
            }
            else _ws.Say(Loc.F("Not changed: {0}", error));
            FillLibrary();
        }

        void DeleteSelected() { Delete(_selected.ToList()); }

        // Label, tags, note and score of a recording (a small window; saved next to the recording).
        void EditNotes(LibraryItem it)
        {
            RunSummary sum;
            SummaryCache.TryGet(it, out sum);
            NotesWindow.Edit(Window.GetWindow(this), _ws, it.Path, it.Title + "  ·  " + it.Started.ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture), sum);
        }

        // Ctrl+F on this page.
        public void FocusSearch() { _search.FocusBox(); }

        // For the UI pictures: a search typed in (shown after the search box's short delay).
        public void SearchForShot(string q) { _search.Text = q; }

        // Deletes the recordings after one question; files the collector is writing are left alone.
        void Delete(List<string> paths)
        {
            if (paths.Count == 0) return;
            var st = CollectorState.Load();
            var busy = st != null && st.IsAlive() ? new[] { st.SessionPath, st.CapturePath } : new string[0];
            var doomed = paths.Where(p => !busy.Any(b => string.Equals(b, p, StringComparison.OrdinalIgnoreCase))).ToList();
            if (doomed.Count == 0) { _ws.Say(Loc.T("The collector is writing this file now; it can be deleted once it is closed.")); return; }
            string what = doomed.Count == 1 ? "'" + Path.GetFileNameWithoutExtension(doomed[0]) + "'" : Loc.F("{0} recordings", doomed.Count);
            if (MessageBox.Show(Window.GetWindow(this), Loc.F("Delete {0}?", what), Loc.T("Delete recordings"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            int done = 0;
            string error = "";
            foreach (var path in doomed)
            {
                // Checked again now, not when the list was made: the folder (or one above it) may have become a link
                // since, and the elevated viewer must not delete through it.
                string bad = Library.WritableProblem(Library.BaseOf(path));
                if (bad != null) { error = bad; Log.Warn("Not deleted " + path + ": " + bad); continue; }
                try { File.Delete(path); done++; }
                catch (Exception ex) { error = ex.Message; continue; }
                // Its notes and frame times go with it.
                Library.DeleteSideFiles(path);
                RunMetaCache.Forget(path);
                _selected.Remove(path);
                // Its run goes too (found by full path, also after it was kept or renamed).
                var open = _ws.RunOf(path);
                if (open != null) _ws.RemoveRun(open);
            }
            _ws.Say((done == 1 ? Loc.T("Deleted 1 recording.") : Loc.F("Deleted {0} recordings.", done)) + (error.Length > 0 ? Loc.F(" Some could not be deleted: {0}", error) : "")
                + (doomed.Count < paths.Count ? Loc.T(" The file being written was left.") : ""));
            FillLibrary();
        }

        static void OpenFolder()
        {
            try
            {
                string dir = Paths.RecordingsBase(CollectorSettings.Load());
                Directory.CreateDirectory(dir);
                Ui.OpenInExplorer(dir);
            }
            catch { }
        }
    }

    // Compare, Shown sensors: what the graphs show, grouped like the graphs, with the same short names.
    public sealed class SensorsPage : Page
    {
        readonly Workspace _ws;
        readonly SearchBox _search = new SearchBox(Loc.T("Filter by name, hardware or type"), 360) { Margin = new Thickness(0, 6, 0, 6), HorizontalAlignment = HorizontalAlignment.Left };
        readonly TreeView _tree = new TreeView();
        readonly HashSet<string> _treeOpen = new HashSet<string>(), _treeClosed = new HashSet<string>();
        readonly RadioButton _rec = new RadioButton { Content = Loc.T("Recommended"), ToolTip = Loc.T("What most people compare: package temperatures, total loads, power, fans and average clocks, without a line for every core. Picked for each run you open.") };
        readonly RadioButton _own = new RadioButton { Content = Loc.T("My own choice"), ToolTip = Loc.T("The sensors you ticked. They are remembered while Recommended is on.") };
        bool _filling;
        bool _stale = true;

        public SensorsPage(Workspace ws)
            : base(Loc.T("What the graphs show. Recommended is a good start; tick or untick any sensor below to make it your own choice. This changes only the graphs, never what is recorded. A sensor that is not here was not recorded: turn it on in Collector, Recorded sensors."))
        {
            _ws = ws;
            var all = Ui.Button(Loc.T("All"));
            var none = Ui.Button(Loc.T("None"));
            // Click, not Checked: FillTree sets them to what is in use.
            _rec.Click += (s, a) => { if (!_ws.ShowsRecommended) _ws.ShowRecommended(); };
            _own.Click += (s, a) => _ws.ShowOwn();
            var choice = Ui.Segmented("shownsensors", _rec, _own);
            choice.Margin = new Thickness(0, 0, 14, 6);
            all.Click += (s, a) => _ws.SelectOnly(_ws.AllSeries().Select(x => x.Id).ToList());
            none.Click += (s, a) => _ws.SelectOnly(new string[0]);
            _search.Box.ToolTip = Loc.T("Filter the list by name, hardware or type");
            _search.Search += q => FillTree();
            // The choice, the search and the two buttons share a line; it wraps on a narrow window.
            _search.Margin = new Thickness(0, 0, 14, 6);
            foreach (var b in new[] { all, none }) b.Margin = new Thickness(0, 0, 8, 6);
            var top = new WrapPanel();
            foreach (var x in new UIElement[] { choice, _search, all, none }) top.Children.Add(x);
            var dock = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);
            dock.Children.Add(_tree);
            Children.Add(Ui.Card(dock, 0));
            // The list is long: build it only while the page is shown, and when it is shown after a change.
            ws.Rebuild += () => { if (IsVisible) FillTree(); else _stale = true; };
            IsVisibleChanged += (s, a) => { if (IsVisible && _stale) FillTree(); };
        }

        void FillTree()
        {
            if (_filling) return;
            _stale = false;
            _filling = true;
            try
            {
                (_ws.ShowsRecommended ? _rec : _own).IsChecked = true;
                _tree.Items.Clear();
                string q = _search.Text.Trim();
                var all = _ws.AllSeries().ToList();
                if (all.Count == 0) { _tree.Items.Add(new TreeViewItem { Header = new TextBlock { Text = Loc.T("Open a recording to choose its sensors."), Foreground = Ui.Muted } }); return; }
                var match = all.Where(s => q.Length == 0
                    || s.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || s.Hardware.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || s.GroupTitle.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                // The same groups as the graphs (CPU · Load, GPU · Temperatures, ...), with the same short names.
                foreach (var grp in Group.Build(match))
                {
                    var list = grp.Series;
                    int on = list.Count(s => _ws.Selected.Contains(s.Id));
                    var head = new CheckBox { Content = grp.Title + "  (" + on + "/" + list.Count + ")", IsChecked = on == 0 ? false : on == list.Count ? (bool?)true : null, IsThreeState = false, FontWeight = FontWeights.SemiBold };
                    var ids = list.Select(s => s.Id).ToList();
                    head.Click += (s, a) => _ws.SetSelected(ids, on < list.Count);
                    // Open groups stay open when the list is built again after a tick.
                    string key = grp.Key;
                    bool open = q.Length > 0 || (_treeOpen.Contains(key) || (on > 0 && !_treeClosed.Contains(key)));
                    var node = new TreeViewItem { Header = head, IsExpanded = open };
                    node.Expanded += (a, b) => { if (b.OriginalSource == node) { _treeOpen.Add(key); _treeClosed.Remove(key); } };
                    node.Collapsed += (a, b) => { if (b.OriginalSource == node) { _treeOpen.Remove(key); _treeClosed.Add(key); } };
                    foreach (var s in list)
                    {
                        var id = s.Id;
                        var cb = new CheckBox { Content = grp.Label(s), IsChecked = _ws.Selected.Contains(id), ToolTip = s.FullName + (s.Unit.Length > 0 ? " [" + s.Unit + "]" : "") + "\n" + id };
                        cb.Click += (a, b) => _ws.SetSelected(new[] { id }, cb.IsChecked == true);
                        node.Items.Add(new TreeViewItem { Header = cb });
                    }
                    _tree.Items.Add(node);
                }
            }
            finally { _filling = false; }
        }
    }
}
