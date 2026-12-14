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
using Microsoft.Win32;

namespace MetricLens.Viewer
{
    // Left column: the runs being compared on top; below them two tabs that use the rest of the height:
    // Recordings (what the collector saved, to open and compare) and Sensors (what the graphs show).
    public sealed class SidePanel : Grid
    {
        readonly Workspace _ws;
        readonly StackPanel _runs = new StackPanel();
        readonly ListBox _library = new ListBox { SelectionMode = SelectionMode.Extended };
        readonly ComboBox _filter = new ComboBox { MinWidth = 110 };
        readonly TextBox _search = new TextBox { Margin = new Thickness(0, 6, 0, 6) };
        readonly TreeView _tree = new TreeView();
        readonly TextBlock _libStatus = Ui.Status();
        readonly RadioButton _tabRecordings = new RadioButton { Content = "Recordings" };
        readonly RadioButton _tabSensors = new RadioButton { Content = "Sensors" };
        readonly DispatcherTimer _searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        bool _filling;
        readonly HashSet<string> _treeOpen = new HashSet<string>(), _treeClosed = new HashSet<string>();

        public SidePanel(Workspace ws)
        {
            _ws = ws;
            Margin = new Thickness(12, 12, 4, 12);
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // ---------- runs ----------
            var runsScroll = new ScrollViewer { Content = _runs, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 330 };
            var runsCard = Ui.Card(Ui.Stack(Ui.Title("Compared runs"), runsScroll), 10);
            Children.Add(runsCard);

            // ---------- tabs ----------
            var tabs = Ui.Segmented("sidetab", _tabRecordings, _tabSensors);
            tabs.HorizontalAlignment = HorizontalAlignment.Left;
            tabs.Margin = new Thickness(0, 0, 0, 10);
            SetRow(tabs, 1);
            Children.Add(tabs);

            // ---------- recordings ----------
            foreach (var f in new[] { "Everything", "Captures", "Sessions", "Kept" }) _filter.Items.Add(f);
            _filter.SelectedIndex = 0;
            _filter.SelectionChanged += (s, a) => FillLibrary();
            var add = Ui.Button("Compare", "Open the selected recordings side by side (select several with Ctrl+click), or double-click one.");
            var del = Ui.Button("Delete");
            var folder = Ui.Button("Folder");
            var refresh = Ui.Button("Refresh");
            add.Click += (s, a) => AddSelected();
            del.Click += (s, a) => DeleteSelected();
            folder.Click += (s, a) => OpenFolder();
            refresh.Click += (s, a) => FillLibrary();
            _library.MouseDoubleClick += (s, a) => AddSelected();
            _library.KeyDown += (s, a) => { if (a.Key == Key.Enter) AddSelected(); else if (a.Key == Key.Delete) DeleteSelected(); };
            var libTop = Ui.Stack(Ui.Title("Recordings", _filter), Ui.Note("Double-click to open; Ctrl+click several and press Compare. Right-click for Keep and Compare with the previous run."));
            var libBottom = Ui.Stack(Ui.Buttons(add, del, folder, refresh), _libStatus);
            var libDock = new DockPanel();
            DockPanel.SetDock(libTop, Dock.Top);
            DockPanel.SetDock(libBottom, Dock.Bottom);
            libDock.Children.Add(libTop);
            libDock.Children.Add(libBottom);
            libDock.Children.Add(_library);
            var libCard = Ui.Card(libDock, 0);
            SetRow(libCard, 2);
            Children.Add(libCard);

            // ---------- sensors ----------
            var ess = Ui.Button("Essentials", "Package temperatures, total loads, package powers, fans and average clocks.");
            var all = Ui.Button("All");
            var none = Ui.Button("None");
            ess.Click += (s, a) => _ws.SelectOnly(_ws.EssentialIds().ToList());
            all.Click += (s, a) => _ws.SelectOnly(_ws.AllSeries().Select(x => x.Id).ToList());
            none.Click += (s, a) => _ws.SelectOnly(new string[0]);
            _search.ToolTip = "Filter the list by name, hardware or type";
            _search.TextChanged += (s, a) => { _searchDelay.Stop(); _searchDelay.Start(); };
            _searchDelay.Tick += (s, a) => { _searchDelay.Stop(); FillTree(); };
            var senTop = Ui.Stack(
                Ui.Title("Sensors"),
                Ui.Note("What the graphs show, grouped like the graphs. A sensor has the same name in every recording, so it shows for every run that has it."),
                Ui.Buttons(ess, all, none),
                _search);
            var senDock = new DockPanel();
            DockPanel.SetDock(senTop, Dock.Top);
            senDock.Children.Add(senTop);
            senDock.Children.Add(_tree);
            var senCard = Ui.Card(senDock, 0);
            SetRow(senCard, 2);
            Children.Add(senCard);

            Action showTab = () =>
            {
                bool rec = _tabRecordings.IsChecked == true;
                libCard.Visibility = rec ? Visibility.Visible : Visibility.Collapsed;
                senCard.Visibility = rec ? Visibility.Collapsed : Visibility.Visible;
            };
            _tabRecordings.IsChecked = true;
            _tabRecordings.Checked += (s, a) => showTab();
            _tabSensors.Checked += (s, a) => showTab();
            showTab();

            ws.Rebuild += () => { FillRuns(); FillTree(); };
            FillRuns();
            FillTree();
            FillLibrary();
        }

        // ---------- runs ----------

        void FillRuns()
        {
            _runs.Children.Clear();
            if (_ws.Runs.Count == 0)
            {
                _runs.Children.Add(Ui.Note("No run open yet. Double-click a recording below, select several and press Compare, or use Open and Live in the toolbar."));
                return;
            }
            foreach (var r in _ws.Runs) _runs.Children.Add(RunRow(r));
        }

        UIElement RunRow(Run r)
        {
            var box = new StackPanel { Margin = new Thickness(0, 4, 0, 8) };
            var close = new Button { Content = "×", Padding = new Thickness(0), ToolTip = "Remove this run", Margin = new Thickness(6, 0, 0, 0) };
            close.Click += (s, a) => _ws.RemoveRun(r);
            var head = new DockPanel();
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            var title = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = r.Rec.Path };
            title.Inlines.Add(new System.Windows.Documents.Run(r.Letter + "  ") { FontWeight = FontWeights.Bold });
            title.Inlines.Add(new System.Windows.Documents.Run(r.Rec.Title));
            head.Children.Add(title);
            box.Children.Add(head);

            string info = r.Rec.Format + " · " + Ui.Dur(r.Rec.Duration) + " · " + r.Rec.Series.Count + " series" + (r.Live ? " · live" : "");
            if (r.Rec.HasEnd && r.Rec.EndNote.StartsWith("unexpected", StringComparison.OrdinalIgnoreCase)) info += " · ended unexpectedly";
            box.Children.Add(new TextBlock { Text = info, Foreground = r.Rec.EndNote.StartsWith("unexpected", StringComparison.OrdinalIgnoreCase) ? Ui.Warn : Ui.Muted, FontSize = 11, TextWrapping = TextWrapping.Wrap });

            // Anchor: which moment of this run is time 0.
            var anchor = new ComboBox { MinWidth = 180, MaxWidth = 230, ToolTip = "The moment of this run that is time 0. Pick the same event in every run to line them up." };
            anchor.Items.Add(new ComboBoxItem { Content = "Start of the recording", Tag = null });
            int sel = 0;
            foreach (var m in r.Rec.Markers)
            {
                string label = Ui.Dur(m.T) + "  " + m.Text;
                anchor.Items.Add(new ComboBoxItem { Content = label, Tag = m, ToolTip = label });
                if (r.Anchor == m.T && r.AnchorText == m.Text) sel = anchor.Items.Count - 1;
            }
            anchor.SelectedIndex = sel;
            anchor.SelectionChanged += (s, a) =>
            {
                var it = anchor.SelectedItem as ComboBoxItem;
                _ws.SetAnchor(r, it != null ? it.Tag as Marker : null);
            };
            box.Children.Add(Ui.Row("0 =", anchor));

            // Offset: fine shift in seconds.
            var off = Ui.Number(56);
            off.Text = r.Offset.ToString("0.#", CultureInfo.CurrentCulture);
            off.ToolTip = "Moves this run in time (seconds; + = later). Enter applies.";
            var minus = new Button { Content = "−1 s", Padding = new Thickness(6, 2, 6, 2) };
            var plus = new Button { Content = "+1 s", Padding = new Thickness(6, 2, 6, 2) };
            Action<double> set = v => { _ws.SetOffset(r, v); off.Text = v.ToString("0.#", CultureInfo.CurrentCulture); };
            minus.Click += (s, a) => set(r.Offset - 1);
            plus.Click += (s, a) => set(r.Offset + 1);
            off.KeyDown += (s, a) =>
            {
                if (a.Key != Key.Enter) return;
                double v;
                if (double.TryParse(off.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out v) || double.TryParse(off.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) set(v);
            };
            box.Children.Add(Ui.Row("Shift", off, minus, plus));
            return box;
        }

        void OpenDialog()
        {
            var dlg = new OpenFileDialog
            {
                Filter = "Logs (*.csv;*.txt)|*.csv;*.txt|All files|*.*",
                Multiselect = true,
                Title = "Open logs to compare"
            };
            if (Directory.Exists(_ws.S.LastFolder)) dlg.InitialDirectory = _ws.S.LastFolder;
            if (dlg.ShowDialog() != true) return;
            _ws.S.LastFolder = Path.GetDirectoryName(dlg.FileNames[0]) ?? "";
            _ws.S.Save();
            foreach (var f in dlg.FileNames) _ws.OpenFile(f);
        }

        // ---------- library ----------

        List<LibraryItem> _items = new List<LibraryItem>();

        // The recordings, newest first, under day headings (Today, Yesterday, Monday 12 Dec, ...), with the recordings you
        // keep at the top. Right-click a recording for Compare with the previous run, Keep, Rename, Show in folder, Delete.
        public void FillLibrary()
        {
            var st = CollectorState.Load();
            string active = st != null && st.IsAlive() ? st.SessionPath : null;
            var keepSel = new HashSet<string>(_library.SelectedItems.OfType<ListBoxItem>().Select(li => li.Tag as string).Where(p => p != null), StringComparer.OrdinalIgnoreCase);
            _library.Items.Clear();
            _items = Library.List(CollectorSettings.Load(), active);
            var items = _items;
            switch (_filter.SelectedIndex)
            {
                case 1: items = items.Where(i => i.Kind == "capture" && !i.Kept).ToList(); break;
                case 2: items = items.Where(i => i.Kind == "session" && !i.Kept).ToList(); break;
                case 3: items = items.Where(i => i.Kept).ToList(); break;
            }
            var kept = items.Where(i => i.Kept).ToList();
            if (kept.Count > 0)
            {
                Heading("Kept  ·  never deleted");
                foreach (var it in kept) AddItem(it, keepSel);
            }
            string day = null;
            foreach (var it in items.Where(i => !i.Kept))
            {
                string d = DayName(it.Started);
                if (d != day) { Heading(d); day = d; }
                AddItem(it, keepSel);
            }
            var s = CollectorSettings.Load();
            string where = Paths.RecordingsBase(s);
            _libStatus.Text = items.Count == 0
                ? (Directory.Exists(where) ? "No recordings yet." : "No recordings yet. Run the setup (Settings, Run setup) to record from every start of Windows.")
                : items.Count + " recordings in " + where + ". Sessions are deleted after " + s.KeepSessionsDays + " days" + (s.KeepCapturesDays > 0 ? ", captures after " + s.KeepCapturesDays + " days" : "") + "; kept ones stay.";
        }

        static string DayName(DateTime t)
        {
            var d = t.Date;
            if (d == DateTime.Today) return "Today";
            if (d == DateTime.Today.AddDays(-1)) return "Yesterday";
            if ((DateTime.Today - d).TotalDays < 7) return d.ToString("dddd", CultureInfo.CurrentCulture);
            return d.ToString(d.Year == DateTime.Today.Year ? "dddd d MMMM" : "d MMMM yyyy", CultureInfo.CurrentCulture);
        }

        void Heading(string text)
        {
            _library.Items.Add(new ListBoxItem
            {
                Content = new TextBlock { Text = text, Foreground = Ui.Muted, FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0) },
                IsEnabled = false, Focusable = false, IsHitTestVisible = false
            });
        }

        void AddItem(LibraryItem it, HashSet<string> selected)
        {
            var t = new TextBlock { TextWrapping = TextWrapping.Wrap };
            string icon = it.Kept ? "\u2605 " : "";
            t.Inlines.Add(new System.Windows.Documents.Run(icon + it.Title) { FontWeight = FontWeights.SemiBold });
            string when = it.Kept ? it.Started.ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture) : it.Started.ToString("HH:mm", CultureInfo.CurrentCulture);
            t.Inlines.Add(new System.Windows.Documents.Run("  " + when) { Foreground = Ui.Muted });
            t.Inlines.Add(new System.Windows.Documents.LineBreak());
            string kind = it.Kind == "capture" ? (it.Kept && it.Benchmark.Length > 0 ? it.Benchmark + " capture" : "capture") : "session";
            t.Inlines.Add(new System.Windows.Documents.Run(kind + " · " + it.Describe()) { Foreground = it.Crashed ? Ui.Warn : it.Active ? Ui.Good : Ui.Muted, FontSize = 11 });
            var li = new ListBoxItem { Content = t, Tag = it.Path, ToolTip = it.Path + (it.EndNote.Length > 0 ? "\n" + it.EndNote : "") };
            li.ContextMenu = Menu(it);
            _library.Items.Add(li);
            if (selected.Contains(it.Path)) li.IsSelected = true;
        }

        ContextMenu Menu(LibraryItem it)
        {
            var m = new ContextMenu();
            Action<string, Action> add = (text, act) => { var mi = new MenuItem { Header = text }; mi.Click += (s, a) => act(); m.Items.Add(mi); };
            add("Compare", AddSelected);
            var previous = Library.Previous(it, _items);
            if (previous.Count > 0)
                add("Compare with the previous " + it.Benchmark + " run (" + previous[0].Started.ToString("d MMM, HH:mm", CultureInfo.CurrentCulture) + ")", () =>
                {
                    var st = CollectorState.Load();
                    foreach (var p in new[] { previous[0].Path, it.Path })
                        if (!_ws.IsOpen(p) && _ws.Runs.Count < Workspace.MaxRuns) _ws.OpenFile(p);
                });
            m.Items.Add(new Separator());
            if (!it.Kept) add("Keep…  (never delete it)", () => KeepItem(it));
            else
            {
                add("Rename…", () => RenameItem(it));
                add("Stop keeping (delete it with the others when it is old)", () => UnkeepItem(it));
            }
            add("Show in folder", () =>
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + it.Path + "\"") { UseShellExecute = true }); } catch { }
            });
            m.Items.Add(new Separator());
            add("Delete", DeleteSelected);
            return m;
        }

        void KeepItem(LibraryItem it)
        {
            string suggested = it.Title + " " + it.Started.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string name = InputDialog.Ask(Window.GetWindow(this), "Keep recording", "Name for this recording (it is kept until you delete it, for comparisons over time):", suggested);
            if (string.IsNullOrWhiteSpace(name)) return;
            var st = CollectorState.Load();
            string newPath, error;
            bool alive = st != null && st.IsAlive();
            if (Library.Keep(it.Path, name, Paths.RecordingsBase(CollectorSettings.Load()), alive ? st.SessionPath : "", alive ? st.CapturePath : "", out newPath, out error))
                _ws.Say("Kept as '" + Path.GetFileNameWithoutExtension(newPath) + "'. It is never deleted automatically.");
            else _ws.Say("Not kept: " + error);
            FillLibrary();
        }

        void RenameItem(LibraryItem it)
        {
            string name = InputDialog.Ask(Window.GetWindow(this), "Rename", "New name:", it.Title);
            if (string.IsNullOrWhiteSpace(name)) return;
            string newPath, error;
            if (!Library.Rename(it.Path, name, out newPath, out error)) _ws.Say("Not renamed: " + error);
            FillLibrary();
        }

        void UnkeepItem(LibraryItem it)
        {
            string newPath, error;
            if (Library.Unkeep(it.Path, Paths.RecordingsBase(CollectorSettings.Load()), out newPath, out error))
                _ws.Say("No longer kept: it is deleted with the other recordings once it is old.");
            else _ws.Say("Not changed: " + error);
            FillLibrary();
        }

        // Opens every selected recording (Ctrl+click or Shift+click to select several), up to four runs.
        void AddSelected()
        {
            var paths = _library.SelectedItems.OfType<ListBoxItem>().Select(li => li.Tag as string).Where(p => p != null).ToList();
            if (paths.Count == 0) { _ws.Say("Choose a recording first (Ctrl+click to choose several)."); return; }
            var st = CollectorState.Load();
            int room = Workspace.MaxRuns - _ws.Runs.Count;
            if (paths.Count > room) _ws.Say("Up to " + Workspace.MaxRuns + " runs can be compared; opening the first " + Math.Max(0, room) + ".");
            foreach (var path in paths.Take(Math.Max(0, room)))
            {
                bool live = st != null && st.IsAlive() && string.Equals(st.SessionPath, path, StringComparison.OrdinalIgnoreCase);
                _ws.OpenFile(path, live);
            }
        }

        void DeleteSelected()
        {
            var li = _library.SelectedItem as ListBoxItem;
            string path = li != null ? li.Tag as string : null;
            if (path == null) return;
            var st = CollectorState.Load();
            if (st != null && st.IsAlive() && (string.Equals(st.SessionPath, path, StringComparison.OrdinalIgnoreCase) || string.Equals(st.CapturePath, path, StringComparison.OrdinalIgnoreCase)))
            {
                _ws.Say("The collector is writing this file now; it can be deleted once it is closed.");
                return;
            }
            if (MessageBox.Show("Delete '" + Path.GetFileNameWithoutExtension(path) + "'?", "Delete recording", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            var open = _ws.Runs.FirstOrDefault(r => string.Equals(r.Rec.Path, path, StringComparison.OrdinalIgnoreCase));
            if (open != null) _ws.RemoveRun(open);
            try { File.Delete(path); _ws.Say("Deleted " + Path.GetFileName(path) + "."); }
            catch (Exception ex) { _ws.Say("Could not delete: " + ex.Message); }
            FillLibrary();
        }

        static void OpenFolder()
        {
            try
            {
                Directory.CreateDirectory(Paths.Root);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Paths.Root + "\"") { UseShellExecute = true });
            }
            catch { }
        }

        // ---------- sensors ----------

        void FillTree()
        {
            if (_filling) return;
            _filling = true;
            try
            {
                _tree.Items.Clear();
                string q = (_search.Text ?? "").Trim();
                var all = _ws.AllSeries().ToList();
                if (all.Count == 0) { _tree.Items.Add(new TreeViewItem { Header = new TextBlock { Text = "Open a recording to choose its sensors.", Foreground = Ui.Muted } }); return; }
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
