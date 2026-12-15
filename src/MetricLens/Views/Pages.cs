using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MetricLens.Collector;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // A page of the main window in RogControl's style: a big title, a short note, then the content in a card that fills
    // the rest of the height.
    public abstract class Page : DockPanel
    {
        protected Page(string title, string note)
        {
            Margin = new Thickness(18, 12, 18, 14);
            var head = new StackPanel();
            head.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) });
            if (!string.IsNullOrEmpty(note)) head.Children.Add(Ui.Note(note));
            SetDock(head, Dock.Top);
            Children.Add(head);
        }
    }

    // Recordings: everything the collector saved, newest first under day headings, the kept ones at the top.
    // Double-click opens a recording on the Compare page; Ctrl+click several and Compare opens them side by side;
    // right-click for Compare with the previous run, Keep, Rename, Show in folder and Delete.
    public sealed class RecordingsPage : Page
    {
        readonly Workspace _ws;
        readonly Action _toCompare;
        readonly ListBox _library = new ListBox { SelectionMode = SelectionMode.Extended };
        readonly ComboBox _filter = new ComboBox { MinWidth = 130 };
        readonly TextBlock _libStatus = Ui.Status();

        public RecordingsPage(Workspace ws, Action toCompare)
            : base("Recordings", "Sessions hold everything since a start of Windows; captures hold one benchmark run with the minute before and after. Recordings you keep are never deleted.")
        {
            _ws = ws;
            _toCompare = toCompare;
            foreach (var f in new[] { "Everything", "Captures", "Sessions", "Kept" }) _filter.Items.Add(f);
            _filter.SelectedIndex = 0;
            _filter.SelectionChanged += (s, a) => FillLibrary();
            var add = Ui.Button("Compare", "Open the selected recordings side by side (Ctrl+click to select several), or double-click one.");
            var del = Ui.Button("Delete");
            var folder = Ui.Button("Open folder");
            var refresh = Ui.Button("Refresh");
            add.Click += (s, a) => AddSelected();
            del.Click += (s, a) => DeleteSelected();
            folder.Click += (s, a) => OpenFolder();
            refresh.Click += (s, a) => FillLibrary();
            _library.MouseDoubleClick += (s, a) => AddSelected();
            _library.KeyDown += (s, a) => { if (a.Key == Key.Enter) AddSelected(); else if (a.Key == Key.Delete) DeleteSelected(); };
            // One right-click menu for the list, filled for the recording under the pointer when it opens (building one
            // per recording, each looking for its previous run, made long lists slow to show).
            _library.ContextMenu = new ContextMenu();
            _library.ContextMenuOpening += (s, a) =>
            {
                var li = ItemUnder(a.OriginalSource as DependencyObject);
                var it = li != null ? li.DataContext as LibraryItem : null;
                if (it == null) { a.Handled = true; return; }
                FillMenu(_library.ContextMenu, it);
            };
            var top = Ui.Row("Show", _filter);
            var bottom = Ui.Stack(Ui.Buttons(add, del, folder, refresh), _libStatus);
            var dock = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(bottom, Dock.Bottom);
            dock.Children.Add(top);
            dock.Children.Add(bottom);
            dock.Children.Add(_library);
            Children.Add(Ui.Card(dock, 0));
            // Read when the page is shown (and on Refresh or a filter change), never at every start of the window.
            IsVisibleChanged += (s, a) => { if (IsVisible) FillLibrary(); };
        }

        List<LibraryItem> _items = new List<LibraryItem>();

        // The recordings, newest first, under day headings (Today, Yesterday, Monday 12 Dec, ...), with the recordings you
        // keep at the top. Right-click a recording for Compare with the previous run, Keep, Rename, Show in folder, Delete.
        int _fillGen;

        // The files are read on a worker thread (each one's first 8 KB; a sleeping drive can take a while), then shown.
        public async void FillLibrary()
        {
            int gen = ++_fillGen;
            var st = CollectorState.Load();
            string active = st != null && st.IsAlive() ? st.SessionPath : null;
            var settings = CollectorSettings.Load();
            List<LibraryItem> list;
            try { list = await System.Threading.Tasks.Task.Run(() => Library.List(settings, active)); }
            catch (Exception ex) { _libStatus.Text = "The recordings could not be listed: " + ex.Message; return; }
            if (gen != _fillGen) return;
            var keepSel = new HashSet<string>(_library.SelectedItems.OfType<ListBoxItem>().Select(li => li.Tag as string).Where(p => p != null), StringComparer.OrdinalIgnoreCase);
            _library.Items.Clear();
            _items = list;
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
            var li = new ListBoxItem { Content = t, Tag = it.Path, DataContext = it, ToolTip = it.Path + (it.EndNote.Length > 0 ? "\n" + it.EndNote : "") };
            _library.Items.Add(li);
            if (selected.Contains(it.Path)) li.IsSelected = true;
        }

        static ListBoxItem ItemUnder(DependencyObject d)
        {
            while (d != null && !(d is ListBoxItem))
                d = d is System.Windows.Media.Visual || d is System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d as ListBoxItem;
        }

        void FillMenu(ContextMenu m, LibraryItem it)
        {
            m.Items.Clear();
            Action<string, Action> add = (text, act) => { var mi = new MenuItem { Header = text }; mi.Click += (s, a) => act(); m.Items.Add(mi); };
            add("Compare", AddSelected);
            // The run of the same benchmark just before this one; if this is the oldest, the newest other one.
            var previous = Library.Previous(it, _items);
            var other = previous.Count > 0 ? previous[0] : Library.Others(it, _items).FirstOrDefault();
            if (other != null)
                add("Compare with the " + (previous.Count > 0 ? "previous " : "latest other ") + it.Benchmark + " run (" + other.Started.ToString("d MMM, HH:mm", CultureInfo.CurrentCulture) + ")", () =>
                {
                    var paths = new[] { other.Path, it.Path }.Where(p => !_ws.IsOpen(p)).ToList();
                    if (paths.Count > _ws.Room) { _ws.Say("Remove a run first: " + Workspace.MaxRuns + " can be compared."); return; }
                    // A file the collector is still writing opens live (read as it grows, never as finished).
                    var st = CollectorState.Load();
                    foreach (var p in paths) _ws.OpenFile(p, Workspace.BeingWritten(st, p));
                    _toCompare();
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
            // The recording right-clicked, or all selected ones when it is one of them.
            add("Delete", () =>
            {
                var sel = SelectedPaths();
                Delete(sel.Contains(it.Path) ? sel : new List<string> { it.Path });
            });
        }

        void KeepItem(LibraryItem it)
        {
            string suggested = it.Title + " " + it.Started.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string name = InputDialog.Ask(Window.GetWindow(this), "Keep recording", "Name for this recording (it is kept until you delete it, for comparisons over time):", suggested);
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
            _ws.Say("Keeping " + it.Title + "…");
            // Closing the window while a large file is copied to another drive would leave half a copy.
            _ws.BeginBusy("keeping " + it.Title);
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
            _ws.Say(r.Item1 ? "Kept as '" + Path.GetFileNameWithoutExtension(r.Item2) + "'. It is never deleted automatically." : "Not kept: " + r.Item3);
            FillLibrary();
        }

        void RenameItem(LibraryItem it)
        {
            string name = InputDialog.Ask(Window.GetWindow(this), "Rename", "New name:", it.Title);
            if (string.IsNullOrWhiteSpace(name)) return;
            string newPath, error;
            if (!Library.Rename(it.Path, name, out newPath, out error)) _ws.Say("Not renamed: " + error);
            else _ws.Moved(it.Path, newPath);
            FillLibrary();
        }

        void UnkeepItem(LibraryItem it)
        {
            string newPath, error;
            if (Library.Unkeep(it.Path, Paths.RecordingsBase(CollectorSettings.Load()), out newPath, out error))
            {
                _ws.Moved(it.Path, newPath);
                _ws.Say("No longer kept: it is deleted with the other recordings once it is old.");
            }
            else _ws.Say("Not changed: " + error);
            FillLibrary();
        }

        // Opens every selected recording (Ctrl+click or Shift+click to select several), up to four runs.
        void AddSelected()
        {
            var paths = _library.SelectedItems.OfType<ListBoxItem>().Select(li => li.Tag as string).Where(p => p != null).ToList();
            if (paths.Count == 0) { _ws.Say("Choose a recording first (Ctrl+click to choose several)."); return; }
            var st = CollectorState.Load();
            int room = _ws.Room;
            if (paths.Count > room) _ws.Say("Up to " + Workspace.MaxRuns + " runs can be compared; opening the first " + Math.Max(0, room) + ".");
            // The collector's session or capture opens live: read as it grows, never as a finished file.
            foreach (var path in paths.Take(Math.Max(0, room))) _ws.OpenFile(path, Workspace.BeingWritten(st, path));
            if (paths.Count > 0 && room > 0) _toCompare();
        }

        List<string> SelectedPaths()
        {
            return _library.SelectedItems.OfType<ListBoxItem>().Select(li => li.Tag as string).Where(p => p != null).ToList();
        }

        void DeleteSelected() { Delete(SelectedPaths()); }

        // Deletes the recordings after one question; files the collector is writing are left alone.
        void Delete(List<string> paths)
        {
            if (paths.Count == 0) return;
            var st = CollectorState.Load();
            var busy = st != null && st.IsAlive() ? new[] { st.SessionPath, st.CapturePath } : new string[0];
            var doomed = paths.Where(p => !busy.Any(b => string.Equals(b, p, StringComparison.OrdinalIgnoreCase))).ToList();
            if (doomed.Count == 0) { _ws.Say("The collector is writing this file now; it can be deleted once it is closed."); return; }
            string what = doomed.Count == 1 ? "'" + Path.GetFileNameWithoutExtension(doomed[0]) + "'" : doomed.Count + " recordings";
            if (MessageBox.Show(Window.GetWindow(this), "Delete " + what + "?", "Delete recordings", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            int done = 0;
            string error = "";
            foreach (var path in doomed)
            {
                try { File.Delete(path); done++; }
                catch (Exception ex) { error = ex.Message; continue; }
                // Its run goes too (found by full path, also after it was kept or renamed).
                var open = _ws.RunOf(path);
                if (open != null) _ws.RemoveRun(open);
            }
            _ws.Say("Deleted " + done + (done == 1 ? " recording" : " recordings") + "." + (error.Length > 0 ? " Some could not be deleted: " + error : "")
                + (doomed.Count < paths.Count ? " The file being written was left." : ""));
            FillLibrary();
        }

        static void OpenFolder()
        {
            try
            {
                string dir = Paths.RecordingsBase(CollectorSettings.Load());
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
            }
            catch { }
        }
    }

    // Sensors: what the graphs show, grouped like the graphs, with the same short names.
    public sealed class SensorsPage : Page
    {
        readonly Workspace _ws;
        readonly TextBox _search = new TextBox { Margin = new Thickness(0, 6, 0, 6), MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 300 };
        readonly TreeView _tree = new TreeView();
        readonly DispatcherTimer _searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        readonly HashSet<string> _treeOpen = new HashSet<string>(), _treeClosed = new HashSet<string>();
        bool _filling;
        bool _stale = true;

        public SensorsPage(Workspace ws)
            : base("Sensors", "What the graphs show. A sensor has the same name in every recording, so it shows for every run that has it. Essentials picks package temperatures, total loads, package powers, fans and average clocks.")
        {
            _ws = ws;
            var ess = Ui.Button("Essentials");
            var all = Ui.Button("All");
            var none = Ui.Button("None");
            ess.Click += (s, a) => _ws.SelectOnly(_ws.EssentialIds().ToList());
            all.Click += (s, a) => _ws.SelectOnly(_ws.AllSeries().Select(x => x.Id).ToList());
            none.Click += (s, a) => _ws.SelectOnly(new string[0]);
            _search.ToolTip = "Filter the list by name, hardware or type";
            _search.TextChanged += (s, a) => { _searchDelay.Stop(); _searchDelay.Start(); };
            _searchDelay.Tick += (s, a) => { _searchDelay.Stop(); FillTree(); };
            var top = Ui.Stack(Ui.Buttons(ess, all, none), _search);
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
