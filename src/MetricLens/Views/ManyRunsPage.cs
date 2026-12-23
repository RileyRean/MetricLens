using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MetricLens.Collector;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // Compare, Many runs: any number of runs in one table (ManyRuns), a row per run with its averages and their difference
    // to one run the user picks. A click on a number's heading sorts by it and puts it on the chart above. Up to four runs
    // ticked here open with their graphs. The runs are those of a benchmark, or the ones chosen on Recordings. History shows
    // one benchmark over time; this page ranks runs, also of different settings on one day.
    public sealed class ManyRunsPage : Page
    {
        // Rows built at a time ("Show more" adds the next ones); the chart always has every run.
        const int Batch = 100;

        readonly MainWindow _main;
        readonly Workspace _ws;
        readonly ComboBox _source = new ComboBox { MinWidth = 240, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0) };
        // The run the others are compared with (_data's runs by index, newest first).
        readonly ComboBox _against = new ComboBox { MinWidth = 260, MaxDropDownHeight = 420, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0) };
        readonly TextBlock _chartNote = Ui.Note("");
        readonly Button _open, _export;
        readonly StackPanel _content = new StackPanel(), _empty = new StackPanel { Visibility = Visibility.Collapsed };
        readonly TextBlock _status = Ui.Status();
        readonly ManyRunsChart _chart = new ManyRunsChart { Margin = new Thickness(0, 8, 0, 0) };
        readonly TextBlock _chartTitle = new TextBlock { FontSize = 17, FontWeight = FontWeights.SemiBold };
        readonly StackPanel _table = new StackPanel();
        readonly HashSet<string> _ticked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, CheckBox> _boxes = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        List<LibraryItem> _items = new List<LibraryItem>();
        // The runs chosen on Recordings (paths), offered first in the list; null when none were.
        List<string> _chosen;
        ManyRuns _data;
        List<ManyRun> _order = new List<ManyRun>();
        string _baseline, _sort, _metric;
        bool _down, _filling;
        int _gen, _limit = Batch;

        public ManyRunsPage(MainWindow main)
            : base(Loc.F("Which settings were best? 1. Choose a benchmark. 2. Click a heading, such as Score or GPU temp, to rank its runs by it. 3. Tick up to {0} runs and press Open graphs.", Workspace.MaxRuns))
        {
            _main = main;
            _ws = main.Workspace;
            _source.ToolTip = Loc.T("Which runs: all of one benchmark, or the ones chosen on Recordings");
            AutomationProperties.SetName(_source, Loc.T("Which runs"));
            var which = Ui.Row(Loc.T("Benchmark"), _source);
            DockPanel.SetDock(which, Dock.Left);
            TitleRow.Children.Add(which);
            _open = Ui.Primary(Ui.Button(Loc.T("Open graphs"), Loc.F("Open the ticked runs with their graphs, in place of the ones open now. Tick 1 to {0} runs.", Workspace.MaxRuns)));
            ToolTipService.SetShowOnDisabled(_open, true);
            _open.Click += (s, a) => OpenGraphs();
            _export = Ui.Tool(Ui.GlyphSave, Loc.T("Export"), Loc.T("Copy or save this table."));
            _export.Click += (s, a) => ShowExport();
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(_export);
            right.Children.Add(_open);
            DockPanel.SetDock(right, Dock.Right);
            TitleRow.Children.Add(right);
            _source.SelectionChanged += (s, a) => { if (_filling) return; Forget(); Read(); };
            SetDock(_status, Dock.Bottom);
            Children.Add(_status);
            Children.Add(new ScrollViewer { Content = Ui.Stack(_empty, _content), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
            _chart.Clicked += r => Tick(r, !_ticked.Contains(r.Item.Path));
            _content.Children.Add(Ui.Card(Ui.Stack(_chartTitle, _chartNote, _chart)));
            AutomationProperties.SetName(_against, Loc.T("Compare every run with"));
            _against.ToolTip = Loc.T("The baseline: the small numbers in the table are each run's difference to it.");
            _against.SelectionChanged += (s, a) =>
            {
                var it = _against.SelectedItem as ComboBoxItem;
                if (_filling || it == null || _data == null) return;
                _data.Baseline = (ManyRun)it.Tag;
                _baseline = _data.Baseline.Item.Path;
                Show();
            };
            var with = new TextBlock { Text = Loc.T("The small numbers are the difference to it."), Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            _content.Children.Add(Ui.Card(Ui.Stack(Ui.Row(Loc.T("Compare every run with"), _against, with), _table), 0));
            _content.Visibility = Visibility.Collapsed;
            UpdateButtons();
            // Listed again each time the page is shown: a benchmark may have run since (known numbers come from the cache).
            IsVisibleChanged += (s, a) => { if (IsVisible) Load(); };
            RunMetaCache.Changed += p => { if (IsVisible && _data != null && _data.Runs.Any(r => string.Equals(r.Item.Path, p, StringComparison.OrdinalIgnoreCase))) Read(); };
        }

        // The runs chosen on Recordings; shown when the page is.
        public void Choose(List<string> paths)
        {
            _chosen = paths;
            Forget();
            // Load picks the first entry, which is this choice.
            _filling = true;
            _source.SelectedIndex = -1;
            _filling = false;
            if (IsVisible) Load();
        }

        // Other runs: the ticks and the baseline of the ones before mean nothing for them.
        void Forget()
        {
            _ticked.Clear();
            _baseline = null;
            _limit = Batch;
            UpdateButtons();
        }

        bool OfChoice { get { return _chosen != null && _source.SelectedIndex == 0; } }

        async void Load()
        {
            int gen = ++_gen;
            _status.Text = Loc.T("Reading the recordings…");
            var settings = CollectorSettings.Load();
            List<LibraryItem> list;
            try { list = await Task.Run(() => Library.List(settings, null)); }
            catch (Exception ex) { if (gen == _gen) _status.Text = Loc.F("The recordings could not be listed: {0}", ex.Message); return; }
            if (gen != _gen) return;
            _items = list;
            bool choice = _source.SelectedIndex < 0 ? _chosen != null : OfChoice;
            string was = choice ? null : _source.SelectedItem as string;
            var names = History.Benchmarks(list);
            var entries = names.ToList();
            if (_chosen != null) entries.Insert(0, Loc.F("Chosen on Recordings ({0})", _chosen.Count));
            int at = choice ? 0 : entries.FindIndex(n => string.Equals(n, was, StringComparison.OrdinalIgnoreCase));
            _filling = true;
            _source.ItemsSource = entries;
            _source.SelectedIndex = entries.Count == 0 ? -1 : Math.Max(0, at);
            _filling = false;
            Read();
        }

        // The numbers of the runs, on a worker: files not read before take a moment each.
        async void Read()
        {
            int gen = ++_gen;
            string bench = _source.SelectedItem as string;
            var items = OfChoice ? _items.Where(i => _chosen.Contains(i.Path, StringComparer.OrdinalIgnoreCase)).ToList()
                : bench == null ? new List<LibraryItem>()
                : _items.Where(i => Library.IsRun(i) && string.Equals(i.Benchmark.Trim(), bench, StringComparison.OrdinalIgnoreCase)).ToList();
            if (items.Count == 0)
            {
                _data = null;
                _content.Visibility = Visibility.Collapsed;
                _status.Text = "";
                ShowEmpty(OfChoice);
                UpdateButtons();
                return;
            }
            var progress = new Progress<int>(n => { if (gen == _gen) _status.Text = Loc.F("Reading run {0} of {1}…", n, items.Count); });
            List<ManyRun> runs;
            try
            {
                runs = await Task.Run(() =>
                {
                    var l = new List<ManyRun>();
                    foreach (var it in items)
                    {
                        // Other runs were picked meanwhile.
                        if (System.Threading.Volatile.Read(ref _gen) != gen) break;
                        ((IProgress<int>)progress).Report(l.Count + 1);
                        l.Add(new ManyRun { Item = it, Summary = SummaryCache.Load(it), Meta = RunMetaCache.Load(it.Path) });
                    }
                    return l;
                });
            }
            catch (Exception ex) { if (gen == _gen) _status.Text = Loc.F("Not read: {0}", ex.Message); return; }
            if (gen != _gen) return;
            // A late progress report must not write over the line below.
            gen = ++_gen;
            _data = new ManyRuns(runs);
            _data.Baseline = _data.Runs.FirstOrDefault(r => string.Equals(r.Item.Path, _baseline, StringComparison.OrdinalIgnoreCase)) ?? _data.Baseline;
            _ticked.RemoveWhere(p => !runs.Any(r => string.Equals(r.Item.Path, p, StringComparison.OrdinalIgnoreCase)));
            if (_data.Columns.All(c => c.Key != _metric)) _metric = _data.Columns.Count > 0 ? _data.Columns[0].Key : null;
            if (_sort != ManyRuns.When && _sort != ManyRuns.Name && _data.Columns.All(c => c.Key != _sort))
            {
                _sort = _metric ?? ManyRuns.When;
                _down = _metric == null || !_data.Columns[0].LowFirst;
            }
            _content.Visibility = Visibility.Visible;
            _empty.Visibility = Visibility.Collapsed;
            FillAgainst();
            int empty = runs.Count(r => r.Summary.Items.Count == 0);
            _status.Text = (runs.Count == 1 ? Loc.T("1 run.") : Loc.F("{0} runs.", runs.Count))
                + (_data.Mixed ? " " + Loc.T("They are of different benchmarks: scores and frame rates are compared only within the same one.") : "")
                + (empty > 0 ? " " + Loc.F("{0} without sensor numbers (not readable, or too large to read here).", empty) : "");
            Show();
        }

        // Nothing to compare: said where the table would be, with what to do.
        void ShowEmpty(bool gone)
        {
            _empty.Children.Clear();
            var go = Ui.Button(Loc.T("Choose recordings"));
            go.Click += (s, a) => _main.ShowPage("Recordings");
            _empty.Children.Add(Ui.Card(Ui.Stack(
                Ui.Title(gone ? Loc.T("The chosen recordings are no longer there") : Loc.T("No benchmark runs yet"), go),
                Ui.Note(Loc.T("This page ranks the runs of a benchmark: which settings gave the best score, the lowest temperature or the least power. Each run of a benchmark is saved by itself and shows here.")))));
            _empty.Visibility = Visibility.Visible;
        }

        void FillAgainst()
        {
            _filling = true;
            _against.Items.Clear();
            foreach (var r in _data.Runs.AsEnumerable().Reverse())
            {
                var it = new ComboBoxItem { Content = r.Name + "  ·  " + When(r), Tag = r };
                _against.Items.Add(it);
                if (ReferenceEquals(r, _data.Baseline)) _against.SelectedItem = it;
            }
            _filling = false;
        }

        static string When(ManyRun r)
        {
            return r.Item.Started.ToString(r.Item.Started.Year == DateTime.Now.Year ? "d MMM, HH:mm" : "d MMM yyyy, HH:mm", CultureInfo.CurrentCulture);
        }

        void Show()
        {
            _order = _data.Sorted(_sort, _down);
            Draw();
            _table.Children.Clear();
            _boxes.Clear();
            _table.Children.Add(Heading());
            foreach (var r in _order.Take(_limit)) _table.Children.Add(Row(r));
            if (_order.Count > _limit)
            {
                var more = Ui.Button(Loc.F("Show {0} more", Math.Min(Batch, _order.Count - _limit)));
                more.Click += (s, a) => { _limit += Batch; Show(); };
                _table.Children.Add(Ui.Buttons(more));
            }
            UpdateButtons();
        }

        void Draw()
        {
            var c = _data.Columns.FirstOrDefault(x => x.Key == _metric);
            _chartTitle.Text = c == null ? Loc.T("No run has numbers to compare") : c.Label;
            _chart.Visibility = _chartNote.Visibility = c == null ? Visibility.Collapsed : Visibility.Visible;
            if (c != null)
                _chartNote.Text = Loc.T("Each dot is a run, in the table's order. Point at one for its name, click it to tick it.")
                    + (_data.Baseline != null && !double.IsNaN(ManyRuns.Value(_data.Baseline, c.Key)) ? " " + Loc.F("The dashed line is {0}, the run they are compared with.", _data.Baseline.Name) : "");
            if (c != null) _chart.Show(_data, c, _order, r => _ticked.Contains(r.Item.Path));
        }

        // ---------- table ----------

        Grid Columns(double height)
        {
            var g = new Grid { MinHeight = height };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.4, GridUnitType.Star), MinWidth = 130 });
            foreach (var c in _data.Columns) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return g;
        }

        static void Put(Grid g, UIElement e, int column) { Grid.SetColumn(e, column); g.Children.Add(e); }

        Grid Heading()
        {
            var g = Columns(40);
            var who = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
            who.Children.Add(Sorter(ManyRuns.Name, Loc.T("Run"), "", false, false));
            who.Children.Add(Sorter(ManyRuns.When, Loc.T("Recorded"), "", true, false));
            Put(g, who, 1);
            for (int i = 0; i < _data.Columns.Count; i++)
            {
                var c = _data.Columns[i];
                Put(g, Sorter(c.Key, c.Label, c.Unit, !c.LowFirst, true), i + 2);
            }
            return g;
        }

        // A heading that sorts by its column; again turns the order around. A number also goes on the chart.
        Button Sorter(string key, string text, string unit, bool down, bool number)
        {
            bool on = _sort == key;
            // Two words of a heading go below each other when the column is narrow ("GPU temp").
            var t = new TextBlock { TextAlignment = number ? TextAlignment.Right : TextAlignment.Left, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = on ? Ui.Text : Ui.Muted };
            string arrow = on ? _down ? " ▾" : " ▴" : "";
            // The arrow of a number stands by its unit, which leaves room for it in a narrow column; "points" does not fit there.
            if (unit == "points") unit = "pts"; else if (unit == "points/W") unit = "pts/W";
            t.Inlines.Add(number ? text : text + arrow);
            if (number) { t.Inlines.Add(new System.Windows.Documents.LineBreak()); t.Inlines.Add((unit.Length > 0 ? unit : " ") + arrow); }
            var b = new Button
            {
                Content = t, Style = (Style)Application.Current.FindResource("Tool"), Padding = number ? new Thickness(0, 2, 4, 2) : new Thickness(4, 2, 4, 2), Margin = new Thickness(0),
                HorizontalAlignment = number ? HorizontalAlignment.Right : HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                ToolTip = number ? Loc.F("{0}: sort by it and show it on the chart (again: turn the order around)", text) : Loc.F("{0}: sort by it (again: turn the order around)", text)
            };
            AutomationProperties.SetName(b, text);
            b.Click += (s, a) =>
            {
                _down = _sort == key ? !_down : down;
                _sort = key;
                if (number) _metric = key;
                Show();
            };
            return b;
        }

        UIElement Row(ManyRun r)
        {
            bool isBase = ReferenceEquals(r, _data.Baseline);
            var g = Columns(46);
            var tick = new CheckBox { IsChecked = _ticked.Contains(r.Item.Path), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), ToolTip = Loc.T("Open this run's graphs with the others ticked") };
            AutomationProperties.SetName(tick, r.Name);
            tick.Click += (s, a) => Tick(r, tick.IsChecked == true);
            _boxes[r.Item.Path] = tick;
            Put(g, tick, 0);

            var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
            who.Children.Add(new TextBlock { Text = r.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var sub = Fmt.Tabular(new TextBlock { Foreground = Ui.Muted, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
            sub.Inlines.Add((_data.Mixed && r.Item.Benchmark.Length > 0 && r.Name != r.Item.Benchmark ? r.Item.Benchmark + "  ·  " : "")
                + When(r));
            if (isBase) sub.Inlines.Add(new System.Windows.Documents.Run("  ·  " + Loc.T("baseline")) { Foreground = Ui.Text, FontWeight = FontWeights.SemiBold });
            if (r.Summary.HardwareErrors > 0) sub.Inlines.Add(new System.Windows.Documents.Run("  ·  " + RunSummary.ErrorsText(r.Summary.HardwareErrors)) { Foreground = Ui.Bad });
            who.Children.Add(sub);
            var tip = new List<string> { r.Name };
            if (r.Meta.Tags != null && r.Meta.Tags.Count > 0) tip.Add(string.Join(" ", r.Meta.Tags.Select(t => "#" + t)));
            if (!string.IsNullOrEmpty(r.Meta.Note)) tip.Add(r.Meta.Note.Length > 300 ? r.Meta.Note.Substring(0, 300) + "…" : r.Meta.Note);
            if (r.Summary.RogControl.Count > 0) tip.Add(string.Join("  ·  ", r.Summary.RogControl.Select(kv => kv.Key + " " + kv.Value)));
            tip.Add(r.Item.Path);
            who.ToolTip = string.Join("\n", tip);
            Put(g, who, 1);

            for (int i = 0; i < _data.Columns.Count; i++)
            {
                var c = _data.Columns[i];
                var cell = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 4, 0) };
                cell.Children.Add(Fmt.Tabular(new TextBlock { Text = _data.Text(r, c), TextAlignment = TextAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = c.Key == _metric ? FontWeights.SemiBold : FontWeights.Normal }));
                string diff = _data.DifferenceText(r, c);
                cell.Children.Add(Fmt.Tabular(new TextBlock { Text = diff.Length > 0 ? diff : _data.OwnUnit(r, c), TextAlignment = TextAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.Muted, FontSize = 12.5 }));
                Put(g, cell, i + 2);
            }

            // The whole row ticks it.
            var box = new Border { Child = g, Background = isBase ? Ui.Inset : Brushes.Transparent, CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand };
            box.MouseEnter += (s, a) => box.Background = Ui.Br("#3A4049");
            box.MouseLeave += (s, a) => box.Background = isBase ? Ui.Inset : Brushes.Transparent;
            box.MouseLeftButtonUp += (s, a) => Tick(r, !_ticked.Contains(r.Item.Path));
            return box;
        }

        // ---------- actions ----------

        void Tick(ManyRun r, bool on)
        {
            if (on && _ticked.Count >= Workspace.MaxRuns && !_ticked.Contains(r.Item.Path)) _ws.Say(Loc.F("Graphs can be shown for up to {0} runs: untick one first.", Workspace.MaxRuns));
            else if (on) _ticked.Add(r.Item.Path);
            else _ticked.Remove(r.Item.Path);
            CheckBox box;
            if (_boxes.TryGetValue(r.Item.Path, out box)) box.IsChecked = _ticked.Contains(r.Item.Path);
            Draw();
            UpdateButtons();
        }

        void UpdateButtons()
        {
            _open.IsEnabled = _ticked.Count > 0;
            _open.Content = _ticked.Count > 0 ? Loc.F("Open graphs ({0})", _ticked.Count) : Loc.T("Open graphs");
            _export.IsEnabled = _data != null;
        }

        // The ticked runs on Compare in place of the open ones: the baseline first (side A), then in the table's order.
        void OpenGraphs()
        {
            if (_data == null) return;
            var paths = _order.Where(r => _ticked.Contains(r.Item.Path)).OrderByDescending(r => ReferenceEquals(r, _data.Baseline)).Select(r => r.Item.Path).ToList();
            if (paths.Count == 0) return;
            foreach (var r in _ws.Runs.ToList()) _ws.RemoveRun(r);
            var st = CollectorState.Load();
            for (int i = 0; i < paths.Count; i++) _ws.Choose(i, paths[i], Workspace.BeingWritten(st, paths[i]));
            _main.ShowPage("Compare");
        }

        void ShowExport()
        {
            if (_data == null) return;
            var m = new ContextMenu { PlacementTarget = _export, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            Action<string, Action> add = (text, act) => { var it = new MenuItem { Header = text }; it.Click += (o, e) => act(); m.Items.Add(it); };
            add(Loc.T("Copy as text"), () => Export.Copy(_ws, _data.Table(_order), false));
            add(Loc.T("Copy as Markdown"), () => Export.Copy(_ws, _data.Table(_order), true));
            add(Loc.T("Save as CSV…"), () => Export.SaveCsv(_ws, _data.Table(_order), "MetricLens many runs"));
            m.IsOpen = true;
        }

        // For the UI pictures: what a click on a number's heading and on rows does.
        internal ManyRuns Data { get { return _data; } }
        internal void ForShot(string sort, bool down, int tick)
        {
            _sort = _metric = sort;
            _down = down;
            Show();
            foreach (var r in _order.Take(tick)) Tick(r, true);
        }
        internal void OpenForShot() { OpenGraphs(); }
    }
}
