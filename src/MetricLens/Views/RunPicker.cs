using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using MetricLens.Collector;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // The list that opens from the name on top of a side of Compare: which recording is shown there. The other open runs
    // come first (picking one changes places with it), then the other runs of the same benchmark, then everything else,
    // newest first, with a search box. The recordings are listed on a worker.
    public sealed class RunPicker
    {
        // The search narrows a longer list.
        const int MostShown = 150;

        sealed class Entry
        {
            public LibraryItem Item;
            public RunMeta Meta;
            public bool Live;
        }

        readonly Workspace _ws;
        readonly int _slot;
        readonly SearchBox _search = new SearchBox(Loc.T("Search name, label or tag"), double.NaN) { Margin = new Thickness(4, 4, 4, 6), Height = 34 };
        readonly ListBox _list = new ListBox { ItemContainerStyle = Application.Current.TryFindResource("SearchItem") as Style };
        readonly Border _box;
        readonly Popup _popup;
        List<Entry> _all;

        RunPicker(Workspace ws, int slot, UIElement under)
        {
            _ws = ws;
            _slot = slot;
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
            AutomationProperties.SetName(_list, Loc.F("Recordings for side {0}", Letter(slot)));
            var dock = new DockPanel();
            DockPanel.SetDock(_search, Dock.Top);
            dock.Children.Add(_search);
            dock.Children.Add(_list);
            _box = new Border
            {
                Background = Ui.Br("#1B1E22"), BorderBrush = Ui.Br("#6B7380"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4), Width = 440, MaxHeight = 460, Child = dock
            };
            TextElement.SetFontFamily(_box, Ui.Font);
            TextElement.SetFontSize(_box, 15);
            TextElement.SetForeground(_box, Ui.Text);
            _popup = new Popup { PlacementTarget = under, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 4, Child = _box };
            _search.Search += q => Fill();
            _search.Next += Take;
            _search.Box.PreviewKeyDown += OnKey;
            _list.PreviewKeyDown += OnKey;
            _list.PreviewMouseLeftButtonUp += (s, a) =>
            {
                var item = ItemsControl.ContainerFromElement(_list, a.OriginalSource as DependencyObject) as ListBoxItem;
                if (item != null) Take(item.Content as FrameworkElement);
            };
        }

        static string Letter(int slot) { return ((char)('A' + slot)).ToString(); }

        // Opens the list under a button.
        public static async void Open(Workspace ws, int slot, UIElement under)
        {
            var p = new RunPicker(ws, slot, under);
            p.Note(Loc.T("Reading the recordings…"));
            p._popup.IsOpen = true;
            _ = p._search.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => p._search.FocusBox()));
            await p.Load();
        }

        async Task Load()
        {
            try { _all = await Task.Run(() => Read()); }
            catch (Exception ex)
            {
                Log.Warn("Recordings for Compare: " + ex.Message);
                Note(Loc.F("The recordings could not be listed: {0}", ex.Message));
                return;
            }
            Fill();
        }

        static List<Entry> Read()
        {
            var st = CollectorState.Load();
            return Library.List(CollectorSettings.Load(), st != null && st.IsAlive() ? st.SessionPath : null)
                .Select(i => new Entry { Item = i, Meta = RunMetaCache.Load(i.Path), Live = Workspace.BeingWritten(st, i.Path) }).ToList();
        }

        void Note(string text)
        {
            _list.Items.Clear();
            _list.Items.Add(new TextBlock { Text = text, Foreground = Ui.Muted, IsHitTestVisible = false, TextWrapping = TextWrapping.Wrap });
        }

        void Fill()
        {
            if (_all == null) return;
            _list.Items.Clear();
            var words = RunSearch.Words(_search.Text);
            var here = _ws.Runs.FirstOrDefault(r => r.Slot == _slot);
            var others = _ws.Runs.Where(r => r != here).ToList();
            // The benchmark to offer first: the other side's, so the two can be compared, else the one shown here.
            var with = others.FirstOrDefault() ?? here;
            string bench = with != null ? with.Summary.Benchmark : "";

            // A free side has nothing to swap: moving the only run there would just empty its own side.
            var open = (here == null ? new List<Run>() : others).Where(r => Matches(words, r.Label + " " + r.Rec.Title + " " + r.Summary.Benchmark, r.Meta)).ToList();
            if (open.Count > 0) Head(Loc.T("Open now"));
            foreach (var r in open)
                Row(r.Heading + (r.Label.Length > 0 ? "" : "  ·  " + (r.Summary.Benchmark.Length > 0 ? r.Summary.Benchmark : r.Rec.Title)),
                    Loc.F("Swap: {0} goes to side {1}, this run to side {2}", r.Letter, Letter(_slot), r.Letter), () => _ws.Choose(_slot, r.Rec.Path, r.Live), !r.Synthetic);

            var list = _all.Where(e => _ws.RunOf(e.Item.Path) == null && Matches(words, e.Item.Title + " " + e.Item.Benchmark + " " + e.Item.Name, e.Meta)).ToList();
            var same = bench.Length > 0 ? list.Where(e => string.Equals(e.Item.Benchmark, bench, StringComparison.OrdinalIgnoreCase)).ToList() : new List<Entry>();
            var rest = list.Except(same).ToList();
            int room = MostShown;
            Group(Loc.F("More runs of {0}", bench), same, ref room);
            Group(open.Count + same.Count > 0 ? Loc.T("Other recordings") : Loc.T("Recordings"), rest, ref room);
            if (_list.Items.Count == 0) Note(words.Count > 0 ? Loc.F("Nothing found for '{0}'.", _search.Text.Trim()) : Loc.T("There are no other recordings yet."));
            else if (list.Count > MostShown) _list.Items.Add(new TextBlock { Text = Loc.F("{0} more: search to find them.", list.Count - MostShown), Foreground = Ui.Muted, IsHitTestVisible = false });
            _list.SelectedItem = _list.Items.OfType<FrameworkElement>().FirstOrDefault(x => x.Tag is Action);
        }

        static bool Matches(List<string> words, string text, RunMeta m) { return words.Count == 0 || RunSearch.Matches(words, new[] { text, m != null ? m.Label : "", m != null ? m.Note : "" }, m != null ? m.Tags : null); }

        void Group(string title, List<Entry> list, ref int room)
        {
            if (list.Count == 0 || room <= 0) return;
            Head(title);
            foreach (var e in list.Take(room))
            {
                var it = e.Item;
                string label = RunLabel.Of(e.Meta, it.Path), when = it.Started.ToString(it.Started.Year == DateTime.Now.Year ? "ddd d MMM, HH:mm" : "d MMM yyyy, HH:mm", CultureInfo.CurrentCulture);
                string score = e.Meta != null && e.Meta.Score.HasValue ? "  ·  " + Scores.Format(e.Meta.Score.Value) + (e.Meta.ScoreUnit.Length > 0 ? " " + e.Meta.ScoreUnit : "") : "";
                Row(label.Length > 0 && label != it.Title ? label + "  ·  " + it.Title : it.Title, when + score + (e.Live ? Loc.T(" · live") : ""), () => _ws.Choose(_slot, it.Path, e.Live), true);
            }
            room -= list.Count;
        }

        void Head(string text)
        {
            _list.Items.Add(new TextBlock { Text = text, Foreground = Ui.Muted, FontSize = 13, FontWeight = FontWeights.SemiBold, IsHitTestVisible = false, Margin = new Thickness(0, 4, 0, 0) });
        }

        void Row(string title, string sub, Action pick, bool can)
        {
            if (!can) return;
            var row = new StackPanel { Tag = pick };
            row.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(Fmt.Tabular(new TextBlock { Text = sub, Foreground = Ui.Muted, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis }));
            AutomationProperties.SetName(row, title + ", " + sub);
            _list.Items.Add(row);
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _search.Text.Length == 0) { _popup.IsOpen = false; e.Handled = true; }
            else if (e.Key == Key.Enter && sender == _list) { Take(); e.Handled = true; }
            else if (e.Key == Key.Down || e.Key == Key.Up)
            {
                // Headings are passed over.
                int step = e.Key == Key.Down ? 1 : -1, i = _list.SelectedIndex + step;
                while (i >= 0 && i < _list.Items.Count && !(((FrameworkElement)_list.Items[i]).Tag is Action)) i += step;
                if (i >= 0 && i < _list.Items.Count) { _list.SelectedIndex = i; _list.ScrollIntoView(_list.SelectedItem); }
                e.Handled = true;
            }
        }

        void Take() { Take(_list.SelectedItem as FrameworkElement); }

        void Take(FrameworkElement row)
        {
            var pick = row != null ? row.Tag as Action : null;
            if (pick == null) return;
            _popup.IsOpen = false;
            pick();
        }

        // For the UI pictures: the filled list without its pop-up (a window of its own that a picture misses).
        internal static async Task<FrameworkElement> ForShot(Workspace ws, int slot)
        {
            var p = new RunPicker(ws, slot, null);
            await p.Load();
            p._popup.Child = null;
            return p._box;
        }
    }
}
