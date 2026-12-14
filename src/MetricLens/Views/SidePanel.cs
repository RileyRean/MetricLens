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
    // Left column: the runs being compared, the recordings the collector wrote, and the sensors to show.
    public sealed class SidePanel : StackPanel
    {
        readonly Workspace _ws;
        readonly StackPanel _runs = new StackPanel();
        readonly ListBox _library = new ListBox { MaxHeight = 320 };
        readonly ComboBox _filter = new ComboBox { MinWidth = 120 };
        readonly TextBox _search = new TextBox { Margin = new Thickness(0, 4, 0, 6) };
        readonly TreeView _tree = new TreeView { MaxHeight = 520 };
        readonly TextBlock _libStatus = Ui.Status();
        readonly DispatcherTimer _searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        bool _filling;

        public SidePanel(Workspace ws)
        {
            _ws = ws;
            Margin = new Thickness(14, 12, 0, 12);

            // ---------- runs ----------
            var open = Ui.Button("Open file…", "Open a MetricLens, RogControl, HWiNFO or CSV log. You can also drop files on the window.");
            var live = Ui.Button("Live", "Follow the collector's current session as it is written.");
            open.Click += (s, a) => OpenDialog();
            live.Click += (s, a) => _ws.OpenLive();
            Children.Add(Ui.Card(Ui.Stack(Ui.Title("Runs", open, live), _runs)));

            // ---------- library ----------
            foreach (var f in new[] { "Everything", "Captures", "Sessions" }) _filter.Items.Add(f);
            _filter.SelectedIndex = 0;
            _filter.SelectionChanged += (s, a) => FillLibrary();
            var add = Ui.Button("Compare", "Add the selected recording to the comparison (or double-click it).");
            var del = Ui.Button("Delete");
            var folder = Ui.Button("Folder");
            var refresh = Ui.Button("Refresh");
            add.Click += (s, a) => AddSelected();
            del.Click += (s, a) => DeleteSelected();
            folder.Click += (s, a) => OpenFolder();
            refresh.Click += (s, a) => FillLibrary();
            _library.MouseDoubleClick += (s, a) => AddSelected();
            _library.KeyDown += (s, a) => { if (a.Key == Key.Enter) AddSelected(); else if (a.Key == Key.Delete) DeleteSelected(); };
            Children.Add(Ui.Card(Ui.Stack(
                Ui.Title("Recordings", _filter),
                Ui.Note("Captures are benchmark runs the collector saved by itself, with the minute before and after. Sessions are everything since a start of Windows."),
                _library,
                Ui.Buttons(add, del, folder, refresh),
                _libStatus)));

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
            Children.Add(Ui.Card(Ui.Stack(
                Ui.Title("Sensors"),
                Ui.Note("What the graphs show. A sensor has the same name in every recording, so it shows for every run that has it."),
                Ui.Buttons(ess, all, none),
                _search,
                _tree)));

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
                _runs.Children.Add(Ui.Note("No run open. Double-click a recording below, press 'Open file…', or 'Live' for what the collector records now."));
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

        public void FillLibrary()
        {
            var st = CollectorState.Load();
            string active = st != null && st.IsAlive() ? st.SessionPath : null;
            string keep = (_library.SelectedItem as ListBoxItem)?.Tag as string;
            _library.Items.Clear();
            var items = Library.List(active);
            if (_filter.SelectedIndex == 1) items = items.Where(i => i.Kind == "capture").ToList();
            if (_filter.SelectedIndex == 2) items = items.Where(i => i.Kind == "session").ToList();
            foreach (var it in items)
            {
                var t = new TextBlock { TextWrapping = TextWrapping.Wrap };
                string name = it.Kind == "capture" && it.Name.Length > 20 ? it.Name.Substring(20) : it.Kind == "session" ? "Session" : it.Name;
                t.Inlines.Add(new System.Windows.Documents.Run(name) { FontWeight = FontWeights.SemiBold });
                t.Inlines.Add(new System.Windows.Documents.Run("  " + it.Started.ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture)) { Foreground = Ui.Muted });
                t.Inlines.Add(new System.Windows.Documents.LineBreak());
                t.Inlines.Add(new System.Windows.Documents.Run(it.Describe()) { Foreground = it.Crashed ? Ui.Warn : it.Active ? Ui.Good : Ui.Muted, FontSize = 11 });
                var li = new ListBoxItem { Content = t, Tag = it.Path, ToolTip = it.Path + (it.EndNote.Length > 0 ? "\n" + it.EndNote : "") };
                _library.Items.Add(li);
                if (it.Path == keep) _library.SelectedItem = li;
            }
            _libStatus.Text = items.Count == 0
                ? (Directory.Exists(Paths.Root) ? "No recordings yet." : "No recordings yet. Install the collector (button 'Settings' at the top) to record from every start of Windows.")
                : items.Count + " recordings in " + Paths.Root + ".";
        }

        void AddSelected()
        {
            var li = _library.SelectedItem as ListBoxItem;
            string path = li != null ? li.Tag as string : null;
            if (path == null) { _ws.Say("Choose a recording first."); return; }
            var st = CollectorState.Load();
            bool live = st != null && st.IsAlive() && string.Equals(st.SessionPath, path, StringComparison.OrdinalIgnoreCase);
            _ws.OpenFile(path, live);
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
                foreach (var grp in match.GroupBy(s => s.Group).OrderBy(g => Units.Rank(g.First().Type)).ThenBy(g => g.First().GroupTitle))
                {
                    var list = grp.ToList();
                    int on = list.Count(s => _ws.Selected.Contains(s.Id));
                    var head = new CheckBox { Content = list[0].GroupTitle + "  (" + on + "/" + list.Count + ")", IsChecked = on == 0 ? false : on == list.Count ? (bool?)true : null, IsThreeState = false, FontWeight = FontWeights.SemiBold };
                    var ids = list.Select(s => s.Id).ToList();
                    head.Click += (s, a) => _ws.SetSelected(ids, on < list.Count);
                    var node = new TreeViewItem { Header = head, IsExpanded = q.Length > 0 || on > 0 };
                    foreach (var hw in list.GroupBy(s => s.Hardware))
                    {
                        ItemsControl parent = node;
                        if (list.Select(s => s.Hardware).Distinct().Count() > 1 && hw.Key.Length > 0)
                        {
                            var hn = new TreeViewItem { Header = new TextBlock { Text = hw.Key, Foreground = Ui.Muted }, IsExpanded = true };
                            node.Items.Add(hn);
                            parent = hn;
                        }
                        foreach (var s in hw)
                        {
                            var id = s.Id;
                            var cb = new CheckBox { Content = s.Name, IsChecked = _ws.Selected.Contains(id), ToolTip = s.FullName + (s.Unit.Length > 0 ? " [" + s.Unit + "]" : "") + "\n" + id };
                            cb.Click += (a, b) => _ws.SetSelected(new[] { id }, cb.IsChecked == true);
                            parent.Items.Add(new TreeViewItem { Header = cb });
                        }
                    }
                    _tree.Items.Add(node);
                }
            }
            finally { _filling = false; }
        }
    }
}
