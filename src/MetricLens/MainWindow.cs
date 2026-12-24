using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MetricLens.Collector;
using Microsoft.Win32;

namespace MetricLens.Viewer
{
    // The main window, laid out like RogControl's: a rail on the left with six places and the collector's state at its end,
    // a row on top with the search, the update button and the window's own buttons, and the chosen place below it, with its
    // tabs (Views/Places.cs says which page is where). At the bottom, only when there is something to say: the bar of
    // settings not saved yet and a line for messages, which on Compare also tells how the mouse works on the graphs.
    public sealed class MainWindow : Window
    {
        public readonly Workspace Workspace = new Workspace();
        public readonly Updater Updater;
        readonly Button _update = new Button { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 8, 0), ToolTip = Loc.T("A newer MetricLens is available.") };
        readonly ChartsPanel _charts;
        readonly ReadoutPanel _readout;
        readonly HomePage _home;
        readonly RecordingsPage _recordings;
        readonly SensorsPage _sensors;
        readonly StressPage _stress;
        readonly HistoryPage _history;
        readonly ManyRunsPage _many;
        SettingsPage _settings;
        // Settings not saved yet, from the window before this one was made again for a new look.
        readonly CollectorSettings _draft;
        readonly FrameworkElement _compare;
        readonly List<PlaceView> _places = new List<PlaceView>();
        readonly PlaceSearch _search;
        readonly RailStatus _rail;
        readonly PendingBar _pending;
        readonly TextBlock _message = new TextBlock { Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(14, 0, 14, 0) };
        readonly Button _capture, _marker;
        // Compare's Table button: opens or closes the values table under the graphs.
        readonly Button _table = Ui.Tool(GlyphTableOpen, null, null);
        const string GlyphTableOpen = "\uE70E", GlyphTableClose = "\uE70D";
        // How the mouse works on the graphs, in the status line while Compare is shown.
        readonly TextBlock _hint = new TextBlock();
        readonly Border _statusLine;
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        CollectorState _state;
        bool _navigating, _stateLoading;
        int _stateGen;
        // Pages shown at least once (their first build and layout is timed in the log).
        readonly HashSet<string> _timedPages = new HashSet<string>();
        string _page = "";

        // For the search and the changes bar.
        internal IReadOnlyList<PlaceView> PlaceViews { get { return _places; } }
        internal SettingsPage SettingsPages { get { return _settings; } }

        public MainWindow(CollectorSettings draft = null)
        {
            _draft = draft;
            var built = Stopwatch.StartNew();
            Title = Loc.T("MetricLens");
            Background = Ui.Page;
            Width = Math.Max(1180, Workspace.S.Width);
            Height = Math.Max(700, Workspace.S.Height);
            MinWidth = 1080;
            MinHeight = 620;
            if (Workspace.S.Maximized) WindowState = WindowState.Maximized;
            _restoreState = WindowState;
            AllowDrop = true;

            Updater = new Updater(Workspace.S);
            _charts = new ChartsPanel(Workspace, () => ShowPage("Recordings"));
            _readout = new ReadoutPanel(Workspace);
            _home = new HomePage(this);
            _many = new ManyRunsPage(this);
            _recordings = new RecordingsPage(Workspace, () => ShowPage("Compare"), paths => { _many.Choose(paths); ShowPage("Many runs"); });
            _sensors = new SensorsPage(Workspace);
            _stress = new StressPage(Workspace);
            // The RTSS overlay (Settings, In-game overlay) runs while MetricLens runs; it releases its slot when MetricLens closes.
            RtssOverlay.Current = new RtssOverlay(Workspace.S);
            Closed += (s, a) => { if (RtssOverlay.Current != null) { RtssOverlay.Current.Dispose(); RtssOverlay.Current = null; } };

            _history = new HistoryPage(this);
            // The last comparison is remembered for "Reopen last comparison" (Home, empty Compare page).
            LastCompare.Attach(Workspace);
            _charts.ReopenLast = () => Workspace.Say(LastCompare.Reopen(Workspace));
            // ---------- Compare page: toolbar, run results, graphs | values ----------
            var open = Ui.Tool(Ui.GlyphOpen, Loc.T("Open"), Loc.T("Open log files (Ctrl+O): MetricLens, RogControl, HWiNFO or CSV. You can also drop files on the window."));
            var live = Ui.Tool(Ui.GlyphLive, Loc.T("Live"), Loc.T("Follow what the collector records right now."));
            var clear = Ui.Tool(Ui.GlyphClear, Loc.T("Clear"), Loc.T("Take every run off Compare and start again. No recording is deleted, and Reopen last comparison brings them back; only an average you did not save is lost."));
            var stacked = new RadioButton { Content = Loc.T("Side by side"), ToolTip = Loc.T("One column per run, A on the left and B to its right, on the same time window and scales.") };
            var overlay = new RadioButton { Content = Loc.T("Overlay"), ToolTip = Loc.T("All runs in one graph; runs differ by line style.") };
            stacked.IsChecked = Workspace.S.Stacked;
            overlay.IsChecked = !Workspace.S.Stacked;
            stacked.Checked += (s, a) => { Workspace.S.Stacked = true; Workspace.S.Save(); Workspace.FireRebuild(); };
            overlay.Checked += (s, a) => { Workspace.S.Stacked = false; Workspace.S.Save(); Workspace.FireRebuild(); };
            // How to compare: by hand on the graphs, or the test by test summary.
            var manual = new RadioButton { Content = Loc.T("Graphs"), ToolTip = Loc.T("The graphs, to compare yourself: MetricLens does not line the runs up for you.") };
            var summary = new RadioButton { Content = Loc.T("Summary"), ToolTip = Loc.T("The results and the test by test summary, without graphs. Click a test there to see it on the graphs.") };
            manual.IsChecked = !Workspace.S.CompareSummary;
            summary.IsChecked = Workspace.S.CompareSummary;
            manual.Checked += (s, a) => Workspace.SetCompareSummary(false);
            summary.Checked += (s, a) => Workspace.SetCompareSummary(true);
            var views = Ui.Segmented("compare-view", manual, summary);
            var fit = Ui.Tool(Ui.GlyphFit, Loc.T("All"), Loc.T("Show every run from start to end (or double-click a graph)."));
            var zoomOut = Ui.Tool(Ui.GlyphZoomOut, null, Loc.T("Zoom out (or turn the mouse wheel down over a graph)."));
            _table.ToolTip = Loc.T("Show or hide the values table under the graphs: every run's values at the cursor, or Min, P1, Avg, P99 and Max over the visible range.");
            var marker = _marker = Ui.Tool(Ui.GlyphMarker, Loc.T("Marker"), Loc.T("Write a note into the recording now, for example 'side panel off'."));
            _capture = Ui.Tool(Ui.GlyphRecord, Loc.T("Capture"), Loc.T("Save a capture now, until you stop it: for a test no benchmark rule catches."));
            open.Click += (s, a) => OpenDialog();
            live.Click += (s, a) => Workspace.OpenLive();
            clear.Click += (s, a) => Workspace.ClearRuns();
            fit.Click += (s, a) => Workspace.Fit();
            zoomOut.Click += (s, a) => Workspace.Zoom((Workspace.XMin + Workspace.XMax) / 2, 2);
            marker.Click += (s, a) => AddMarker();
            _capture.Click += (s, a) => ToggleCapture();
            var extras = Extras = new CompareExtras(this);
            var tools = new WrapPanel { Orientation = Orientation.Horizontal };
            // On a narrow window the tools wrap to a second row group by group, so Play stays next to its speeds.
            Func<UIElement[], StackPanel> toolGroup = items =>
            {
                var g = new StackPanel { Orientation = Orientation.Horizontal, MinHeight = 32 };
                foreach (var it in items) g.Children.Add(it);
                return g;
            };
            tools.Children.Add(toolGroup(new UIElement[] { open, live, extras.Combine, clear }));
            var viewTools = toolGroup(new UIElement[] { Ui.Divider(), views, new Border { Width = 8 } });
            tools.Children.Add(viewTools);
            // The graphs' own tools come last: on a small window they are the second row, and with the summary only they go.
            // Marker and Capture act on what is recorded now, so they are here only while a live run is open (always on Home).
            var liveTools = toolGroup(new UIElement[] { Ui.Divider(), marker, _capture, new Border { Width = 8 } });
            tools.Children.Add(liveTools);
            var layoutTools = toolGroup(new UIElement[] { Ui.Segmented("layout", stacked, overlay), new Border { Width = 8 }, fit, zoomOut });
            var playTools = toolGroup(new UIElement[] { extras.Play, extras.Speed });
            tools.Children.Add(layoutTools);
            tools.Children.Add(playTools);
            var toolbar = new DockPanel { Margin = new Thickness(19, 6, 12, 6) };
            // One Export button with a menu (report, picture, results, range table): the toolbar stays short on a small window.
            var export = Ui.Tool(Ui.GlyphSave, Loc.T("Export"), Loc.T("Make a report, or save or copy the graphs, the results and the range table."));
            var exportGroup = toolGroup(new UIElement[] { _table, export });
            exportGroup.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(exportGroup, Dock.Right);
            toolbar.Children.Add(exportGroup);
            toolbar.Children.Add(tools);
            // Only what can be used now: without a run there is nothing to view or export, and one run cannot be combined.
            Action needRuns = () =>
            {
                Func<bool, Visibility> when = on => on ? Visibility.Visible : Visibility.Collapsed;
                viewTools.Visibility = export.Visibility = clear.Visibility = when(Workspace.Runs.Count > 0);
                extras.Combine.Visibility = when(Workspace.Runs.Count > 1);
                liveTools.Visibility = when(Workspace.Runs.Any(r => r.Live));
            };
            Workspace.Rebuild += needRuns;
            needRuns();
            var toolbarBox = new Border { Child = toolbar, Background = Ui.Br("#1D2024"), BorderBrush = Ui.Br("#434953"), BorderThickness = new Thickness(0, 0, 0, 1) };

            // The runs' results on top, then the graphs; both scroll, so the graphs get the whole height once scrolled to.
            var runsBar = new RunsBar(Workspace);
            var tests = new SegmentsPanel(Workspace);
            export.Click += (s, a) =>
            {
                if (Workspace.Runs.Count == 0) { Workspace.Say(Loc.T("Open a recording first.")); return; }
                var m = new ContextMenu { PlacementTarget = export, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                Action<string, Action> add = (text, act) => { var it = new MenuItem { Header = text }; it.Click += (o, e) => act(); m.Items.Add(it); };
                add(Loc.T("Report…"), extras.OpenReport);
                bool graphs = !Workspace.S.CompareSummary;
                if (graphs) m.Items.Add(new Separator());
                if (graphs) add(Loc.T("Save the graphs as a picture…"), SaveImage);
                if (graphs) add(Loc.T("Copy the graphs as a picture"), () => { try { Workspace.Say(_charts.CopyImage()); } catch (Exception ex) { Workspace.Say(Loc.F("Not copied: {0}", ex.Message)); } });
                m.Items.Add(new Separator());
                add(Loc.T("Copy results as text"), () => Export.Copy(Workspace, runsBar.ResultsTable(), false));
                add(Loc.T("Copy results as Markdown"), () => Export.Copy(Workspace, runsBar.ResultsTable(), true));
                add(Loc.T("Save results as CSV…"), () => Export.SaveCsv(Workspace, runsBar.ResultsTable(), "MetricLens results"));
                if (tests.Table() != null)
                {
                    m.Items.Add(new Separator());
                    add(Loc.T("Copy the test by test summary as text"), () => Export.Copy(Workspace, tests.Table(), false));
                    add(Loc.T("Copy the test by test summary as Markdown"), () => Export.Copy(Workspace, tests.Table(), true));
                    add(Loc.T("Save the test by test summary as CSV…"), () => Export.SaveCsv(Workspace, tests.Table(), "MetricLens test by test"));
                }
                // The range is what the graphs show.
                if (graphs) m.Items.Add(new Separator());
                if (graphs) add(Loc.T("Copy the range table as text"), () => Export.Copy(Workspace, _readout.RangeTable(), false));
                if (graphs) add(Loc.T("Copy the range table as Markdown"), () => Export.Copy(Workspace, _readout.RangeTable(), true));
                if (graphs) add(Loc.T("Save the range table as CSV…"), () => Export.SaveCsv(Workspace, _readout.RangeTable(), "MetricLens range"));
                m.IsOpen = true;
            };
            var graphsBox = Ui.Stack(new FramesPanel(Workspace), _charts);
            var chartsCol = new ScrollViewer { Content = Ui.Stack(runsBar, tests, graphsBox), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            // The graphs get the whole width (their time axis is horizontal). The values table ("At the cursor" or "Visible
            // range") is a drawer under them, across the whole width, closed by default and opened with the Table button;
            // its height is dragged with the splitter above it. Both are remembered in the viewer settings.
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 160 });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var drawerRow = new RowDefinition { Height = new GridLength(0) };
            grid.RowDefinitions.Add(drawerRow);
            // Only vertical scrolling: the table gets the drawer's width, so its Min/P1/Avg/P99/Max columns stay in view.
            var readScroll = new ScrollViewer { Content = _readout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var drawer = new Border { Child = readScroll, Background = Ui.Br("#1D2024"), BorderBrush = Ui.Br("#434953"), BorderThickness = new Thickness(0, 1, 0, 0) };
            Grid.SetRow(drawer, 2);
            var splitter = new GridSplitter
            {
                Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent,
                ResizeDirection = GridResizeDirection.Rows, ResizeBehavior = GridResizeBehavior.PreviousAndNext, ToolTip = Loc.T("Drag to resize")
            };
            Grid.SetRow(splitter, 1);
            grid.Children.Add(chartsCol);
            grid.Children.Add(splitter);
            grid.Children.Add(drawer);
            // The drawer never takes more than the window leaves above the graphs' 160 px (a small window, a tall saved height).
            grid.SizeChanged += (s, a) => drawerRow.MaxHeight = Math.Max(120, grid.ActualHeight - 170);
            Action showDrawer = () =>
            {
                bool on = Workspace.S.TableOpen && GraphsShown && Workspace.Runs.Count > 0;
                drawer.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                splitter.Visibility = drawer.Visibility;
                drawerRow.MinHeight = on ? 120 : 0;
                drawerRow.Height = new GridLength(on ? ViewerSettings.TableHeightOk(Workspace.S.TableHeight) : 0);
                Ui.SetTool(_table, on ? GlyphTableClose : GlyphTableOpen, Loc.T("Table"));
                _table.Foreground = on ? Ui.Accent : Ui.Text;
            };
            // The dragged height is kept when the drawer closes.
            splitter.DragCompleted += (s, a) => { Workspace.S.TableHeight = ViewerSettings.TableHeightOk(drawerRow.ActualHeight); Workspace.S.Save(); };
            _table.Click += (s, a) =>
            {
                if (Workspace.S.TableOpen && drawerRow.ActualHeight > 0) Workspace.S.TableHeight = ViewerSettings.TableHeightOk(drawerRow.ActualHeight);
                Workspace.S.TableOpen = !Workspace.S.TableOpen;
                Workspace.S.Save();
                showDrawer();
            };
            // Summary: the graphs go, and with them the tools and the table that work on them.
            bool? graphsShown = null, toolsShown = null;
            Action showView = () =>
            {
                // A click on a test in the summary goes to the graphs by itself.
                (Workspace.S.CompareSummary ? summary : manual).IsChecked = true;
                bool on = GraphsShown, use = on && Workspace.Runs.Count > 0;
                if (graphsShown == on && toolsShown == use) return;
                graphsShown = on;
                toolsShown = use;
                if (!on && extras.Replay.Playing) extras.Replay.Stop();
                graphsBox.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                foreach (var e in new UIElement[] { layoutTools, playTools, _table }) e.Visibility = use ? Visibility.Visible : Visibility.Collapsed;
                if (!on) chartsCol.ScrollToHome();
                showDrawer();
                ShowStatusLine();
            };
            // The test picked in the summary is on the graphs, which are below the results.
            Workspace.PartShown += () => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
                chartsCol.ScrollToVerticalOffset(Math.Max(0, _charts.TranslatePoint(new Point(0, 0), (UIElement)chartsCol.Content).Y - 8))));
            var compare = new DockPanel();
            DockPanel.SetDock(toolbarBox, Dock.Top);
            compare.Children.Add(toolbarBox);
            compare.Children.Add(grid);
            _compare = compare;

            // ---------- places ----------
            var pages = new Grid();
            foreach (var def in Places.All)
            {
                var view = new PlaceView(def, tab =>
                {
                    // A message about the page left behind (an export, a replay) means nothing on the next one.
                    if (tab.Def.Key != _page) Say("");
                    MenuPicked = true;
                    ShowPage(tab.Def.Key);
                });
                _places.Add(view);
                pages.Children.Add(view);
            }
            var made = new Dictionary<string, FrameworkElement>
            {
                { "Home", _home }, { "Recordings", _recordings }, { "History", _history }, { "Compare", _compare }, { "Many runs", _many }, { "Shown sensors", _sensors }, { "Stress test", _stress }
            };
            foreach (var tab in _places.SelectMany(p => p.Tabs))
            {
                FrameworkElement page;
                if (made.TryGetValue(tab.Def.Key, out page)) PlaceView.Fill(tab, page, false);
            }

            // ---------- messages, and the changes not saved yet ----------
            _hint.Text = Loc.T("Wheel: zoom   ·   Drag: zoom to a range   ·   Right-drag: move   ·   Click: pin the cursor   ·   Double-click: everything");
            _hint.Foreground = Ui.Muted;
            _hint.FontSize = 13;
            _hint.VerticalAlignment = VerticalAlignment.Center;
            _hint.TextTrimming = TextTrimming.CharacterEllipsis;
            _hint.Margin = new Thickness(0, 0, 18, 0);
            var statusDock = new DockPanel();
            // The message comes first and takes the room it needs; the mouse hint gets what is left.
            _hint.HorizontalAlignment = HorizontalAlignment.Right;
            DockPanel.SetDock(_message, Dock.Left);
            statusDock.Children.Add(_message);
            statusDock.Children.Add(_hint);
            _statusLine = new Border { Background = Ui.Inset, Padding = new Thickness(14, 6, 0, 6), Child = statusDock, Visibility = Visibility.Collapsed };
            System.Windows.Automation.AutomationProperties.SetLiveSetting(_message, System.Windows.Automation.AutomationLiveSetting.Polite);
            _pending = new PendingBar(this);
            Workspace.Rebuild += showView;
            showView();

            // ---------- rail ----------
            var nav = new StackPanel();
            foreach (var p in _places) nav.Children.Add(p.Nav);
            _rail = new RailStatus(this);
            var rail = new DockPanel();
            DockPanel.SetDock(_rail, Dock.Bottom);
            rail.Children.Add(_rail);
            rail.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = nav, Focusable = false });

            _search = new PlaceSearch(this) { MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Stretch };
            _update.Click += (s, a) => InstallUpdate();
            var main = new DockPanel();
            DockPanel.SetDock(_statusLine, Dock.Bottom);
            DockPanel.SetDock(_pending, Dock.Bottom);
            main.Children.Add(_statusLine);
            main.Children.Add(_pending);
            main.Children.Add(pages);
            Content = Chrome.MainFrame(this, rail, _search, _update, main);

            Workspace.Message += Say;
            Drop += OnDrop;
            PreviewKeyDown += (s, a) =>
            {
                if (a.Key == Key.Escape && Workspace.Pinned) { Workspace.Unpin(); a.Handled = true; }
                else if (a.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) { a.Handled = true; OpenDialog(); }
                else OnShortcut(a);
            };
            Updater.Changed += ShowUpdate;
            string failed = Updater.LastFailure();
            if (failed != null) Say(failed);
            // state.json is read on a worker: a slow disk or a virus scan must not stall the window every 2 s.
            _timer.Tick += async (s, a) =>
            {
                if (_stateLoading) return;
                _stateLoading = true;
                int gen = _stateGen;
                CollectorState st;
                try { st = await Task.Run(() => CollectorState.Load()); }
                finally { _stateLoading = false; }
                // Read again meanwhile (a pause or resume): this one is older.
                if (gen == _stateGen) ShowCollector(st);
            };
            // Started once the window is shown (IsVisibleChanged): started in the tray, nothing needs it.
            RefreshCollector();
            ShowPage("Home");
            if (draft != null) BuildSettings();
            // A run opened from anywhere (drop, Open, Live, command line) shows the graphs.
            int runs = 0;
            Workspace.Rebuild += () =>
            {
                if (Workspace.Runs.Count > runs && _page != "Compare") ShowPage("Compare");
                runs = Workspace.Runs.Count;
            };
            bool closeWhenIdle = false;
            Workspace.Idle += () => { if (closeWhenIdle) Dispatcher.BeginInvoke(new Action(Close)); };
            // Minimize and close to the tray (Settings, App): the window hides, the tray icon brings it back.
            StateChanged += (s, a) =>
            {
                if (WindowState == WindowState.Minimized && Workspace.S.MinimizeToTray && App.HasTray) HideToTray();
                else if (WindowState != WindowState.Minimized) _restoreState = WindowState;
            };
            // Nothing to show while hidden: the rail's 2 s state read stops too (the pages stop their own timers).
            // A live run on Compare is not read while hidden either; it catches up when the window comes back.
            IsVisibleChanged += (s, a) =>
            {
                if (IsVisible) _timer.Start(); else _timer.Stop();
                Workspace.SetWindowHidden(!IsVisible);
            };
            bool asking = false;
            // A stress test runs for up to an hour, so quitting offers to stop it. Asked after Closing: a message box inside
            // it would leave the window half closed.
            Action askStress = () =>
            {
                try
                {
                    if (_stress.Running)
                    {
                        if (!IsVisible) ShowFromTray();
                        if (MessageBox.Show(this, Loc.T("A stress test is running. Stop it and close MetricLens?\n\nIts capture so far is kept. With No, the test goes on and MetricLens stays open."), Loc.T("Stress test"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                        {
                            App.StayOpen();
                            return;
                        }
                        _stress.StopForQuit();
                    }
                }
                finally { asking = false; }
                Close();
            };
            Closing += (s, a) =>
            {
                if (!App.Quitting && !App.Rebuilding && Workspace.S.CloseToTray && App.HasTray)
                {
                    a.Cancel = true;
                    HideToTray();
                    return;
                }
                if (_stress.Running)
                {
                    // Windows signs out or an update closes MetricLens: no time for a question.
                    if (App.EndsNow) _stress.StopForQuit();
                    else
                    {
                        a.Cancel = true;
                        if (!asking) { asking = true; Dispatcher.BeginInvoke(askStress); }
                        return;
                    }
                }
                // Moving or keeping recordings runs on a worker: closing now would cut a copy to another drive short.
                if (Workspace.Busy != null)
                {
                    a.Cancel = true;
                    closeWhenIdle = true;
                    // Quit from the tray while hidden: the window shows why MetricLens is still there.
                    if (!IsVisible) ShowFromTray();
                    Workspace.Say(Loc.F("MetricLens closes once it has finished {0}. Please wait.", Workspace.Busy));
                    return;
                }
                Workspace.S.Maximized = (WindowState == WindowState.Minimized ? _restoreState : WindowState) == WindowState.Maximized;
                if (WindowState == WindowState.Normal) { Workspace.S.Width = Width; Workspace.S.Height = Height; }
                Workspace.S.Save();
            };
            Log.Info("Timing: main window built in " + built.ElapsedMilliseconds + " ms");
            ContentRendered += (s, a) =>
            {
                double sinceStart = -1;
                try { using (var me = Process.GetCurrentProcess()) sinceStart = (DateTime.Now - me.StartTime).TotalMilliseconds; } catch { }
                Log.Info("Timing: first frame " + built.ElapsedMilliseconds + " ms after the main window started, " + sinceStart.ToString("0") + " ms after the process started");
            };
        }

        WindowState _restoreState = WindowState.Normal;

        // The page shown (its tab's key in Places).
        internal string CurrentPage { get { return _page; } }

        // Before App.Rebuild closes this window for a new look: its timers stop (the new window has its own).
        internal void Retire()
        {
            _timer.Stop();
            _pending.Stop();
            if (_settings != null) _settings.Retire();
            Updater.Stop();
            _stress.Retire();
            if (Extras != null && Extras.Replay.Playing) Extras.Replay.Stop();
        }

        // The Compare page (UI pictures look for its own buttons in it, not the menu's items of the same name).
        internal FrameworkElement ComparePage { get { return _compare; } }

        // Whether Compare shows its graphs: not when the user wants the summary only. Without a run they stay, because their
        // empty page is what offers to open one.
        bool GraphsShown { get { return !Workspace.S.CompareSummary || Workspace.Runs.Count == 0; } }

        // Opens or closes Compare's values table, as the Table button does.
        internal void ShowTable(bool on)
        {
            if (Workspace.S.TableOpen != on) _table.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }

        // For the UI pictures: the search's results, and the search box as it was.
        internal FrameworkElement SearchForShot(string q) { return _search.ResultsForShot(q); }
        internal void ResetSearchForShot() { _search.Reset(); }

        // Compare's combine, replay and report tools.
        internal CompareExtras Extras { get; private set; }

        void HideToTray()
        {
            if (WindowState != WindowState.Minimized) _restoreState = WindowState;
            Workspace.S.Maximized = _restoreState == WindowState.Maximized;
            if (WindowState == WindowState.Normal) { Workspace.S.Width = Width; Workspace.S.Height = Height; }
            Workspace.S.Save();
            Hide();
        }

        // From the tray icon, or a second start of MetricLens: the window as it was before it was hidden or minimized.
        public void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = _restoreState;
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
        }

        // Messages of the workspace and the pages, in the line at the bottom ("" clears it).
        void Say(string text)
        {
            _message.Text = text ?? "";
            ShowStatusLine();
        }

        void ShowStatusLine()
        {
            _hint.Visibility = _page == "Compare" && GraphsShown && Workspace.Runs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _statusLine.Visibility = _page == "Compare" || _message.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // Set when the user picks a page in the menu (App's KeepPage stops sending them back then).
        public bool MenuPicked;

        // Shows a page by its key in Places, or a place by its name with the tab used there last.
        public void ShowPage(string name)
        {
            if (_navigating) return;
            var tab = _places.SelectMany(p => p.Tabs).FirstOrDefault(t => t.Def.Key == name);
            if (tab == null)
            {
                var place = _places.FirstOrDefault(p => p.Def.Name == name);
                if (place == null) { Log.Warn("No page " + name); return; }
                tab = place.Current;
            }
            _navigating = true;
            var shown = Stopwatch.StartNew();
            try
            {
                if (tab.Def.FromSettings) BuildSettings();
                _page = tab.Def.Key;
                foreach (var p in _places) p.Visibility = p == tab.Place ? Visibility.Visible : Visibility.Collapsed;
                tab.Place.Show(tab);
                ShowStatusLine();
                // The first visit of each page: how long until it is laid out and drawn (Loaded runs after the render).
                if (_timedPages.Add(_page))
                {
                    string page = _page;
                    Dispatcher.BeginInvoke(new Action(() => Log.Info("Timing: " + page + " page shown in " + shown.ElapsedMilliseconds + " ms (first visit)")), DispatcherPriority.Loaded);
                }
            }
            finally { _navigating = false; }
        }

        // The pages made of settings, on the first visit to one of them (or the first search). Built once and kept, so
        // choices not saved yet survive a visit to another page.
        internal void BuildSettings()
        {
            if (_settings != null) return;
            var build = Stopwatch.StartNew();
            _settings = new SettingsPage(this, _draftUsed ? null : _draft);
            _draftUsed = true;
            foreach (var tab in _places.SelectMany(p => p.Tabs).Where(t => t.Def.FromSettings)) PlaceView.Fill(tab, _settings.Pages[tab.Def.Key], true);
            Log.Info("Timing: settings pages built in " + build.ElapsedMilliseconds + " ms");
            _pending.Start();
        }

        bool _draftUsed;

        // Builds the settings pages again from what is saved now: after the setup changed something, or to give up the
        // changes not saved yet.
        internal void DiscardSettings()
        {
            if (_settings == null) return;
            _settings.Retire();
            _settings = null;
            BuildSettings();
            _pending.Check();
        }

        // The choices not saved yet, or null: App.Rebuild hands them to the window it makes.
        internal CollectorSettings UnsavedSettings()
        {
            return _settings != null && _settings.Changes().Count > 0 ? _settings.Now() : null;
        }

        // The setup again. It may change the saved settings, so the pages are built again; changes not saved yet are asked
        // about first, or they would be lost.
        internal void RunSetup(string page)
        {
            if (UnsavedSettings() != null && MessageBox.Show(this, Loc.T("There are changes that are not saved yet. Discard them and run the setup?"), Loc.T("Run setup"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            new SetupWindow(this).ShowDialog();
            DiscardSettings();
            ShowPage(page);
            RefreshCollector();
        }

        void ShowUpdate()
        {
            var u = Updater.Latest;
            bool newer = u != null && u.Newer && u.AssetUrl.Length > 0;
            _update.Visibility = newer ? Visibility.Visible : Visibility.Collapsed;
            if (newer) _update.Content = Loc.F("Update to {0}", u.Tag);
            if (newer) _update.Foreground = Ui.Good;
        }

        // Asks, then installs: MetricLens closes, the update script stops the collector service, copies the new version
        // and starts both again.
        public async void InstallUpdate()
        {
            var u = Updater.Latest;
            if (u == null || !u.Newer) return;
            if (Workspace.Busy != null) { Workspace.Say(Loc.F("Update after MetricLens has finished {0}.", Workspace.Busy)); return; }
            string notes = (u.Notes ?? "").Trim();
            if (notes.Length > 700) notes = notes.Substring(0, 700) + "…";
            var r = MessageBox.Show(this,
                Loc.F("Install MetricLens {0} (installed: {1})?\n\nMetricLens closes and the collector stops for a few seconds (its session file is closed properly and a new one starts). Both start again with the new version. The current version is kept in {2}.\n\n", u.Tag, Updater.CurrentText, Updater.Backup) +
                (notes.Length > 0 ? Loc.F("What changed:\n{0}", notes) : ""),
                Loc.T("Update MetricLens"), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
            Workspace.Say(Loc.T("Downloading the update…"));
            // Checked again right before MetricLens closes for the update: a move may have started during the download.
            Updater.Busy = () => Workspace.Busy;
            if (await Updater.InstallAsync()) App.QuitNow();
            else Workspace.Say(Updater.Status);
        }

        void OpenDialog()
        {
            var dlg = new OpenFileDialog { Filter = Loc.T("Logs (*.csv;*.txt)|*.csv;*.txt|All files|*.*"), Multiselect = true };
            if (dlg.ShowDialog(this) == true) foreach (var f in dlg.FileNames) Workspace.OpenFile(f);
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null) return;
            foreach (var f in files.Where(File.Exists)) Workspace.OpenFile(f);
        }

        // The collector's state in the rail and on Compare's buttons.
        internal void RefreshCollector() { _stateGen++; ShowCollector(CollectorState.Load()); }

        void ShowCollector(CollectorState st)
        {
            _state = st;
            _rail.Show(st);
            _capture.IsEnabled = _marker.IsEnabled = NowText.Alive(st);
            if (!NowText.Alive(st)) return;
            bool capturing = NowText.Capturing(st);
            Ui.SetTool(_capture, capturing ? Ui.GlyphStop : Ui.GlyphRecord, capturing ? Loc.T("Stop capture") : Loc.T("Capture"));
        }

        // Keyboard shortcuts (Views/Shortcuts.cs): pages, capture, marker, search, the list. Keys without Ctrl are left to
        // text boxes and lists while one has the focus.
        void OnShortcut(KeyEventArgs a)
        {
            var mods = Keyboard.Modifiers;
            var key = a.Key == Key.System ? a.SystemKey : a.Key;
            if (mods == ModifierKeys.Control)
            {
                string page = Shortcuts.PageFor(key);
                if (page != null) { a.Handled = true; MenuPicked = true; if (_places.First(p => p.Def.Name == page).Current.Def.Key != _page) Say(""); ShowPage(page); return; }
                if (key == Key.M) { a.Handled = true; AddMarker(); return; }
                if (key == Key.F)
                {
                    a.Handled = true;
                    if (_page == "Recordings") _recordings.FocusSearch(); else _search.FocusBox();
                    return;
                }
            }
            if (mods != ModifierKeys.None) return;
            if (key == Key.F1) { a.Handled = true; Shortcuts.ShowHelp(this); }
            else if (key == Key.F9) { a.Handled = true; ToggleCapture(); }
            else if (key == Key.M && !Shortcuts.Typing()) { a.Handled = true; AddMarker(); }
        }

        // Starts a capture by hand, or stops the one that runs (Compare, Home, the tray panel, F9).
        internal void ToggleCapture()
        {
            RefreshCollector();
            if (!NowText.Alive(_state)) { Workspace.Say(Loc.T("The collector is not running: nothing can be captured.")); return; }
            try
            {
                if (_state != null && _state.CaptureName.Length > 0)
                {
                    CollectorCommand.Send(CollectorCommand.CaptureStop, "");
                    Workspace.Say(Loc.F("Asked the collector to finish the capture of {0}.", _state.CaptureName));
                }
                else
                {
                    string name = InputDialog.Ask(this, Loc.T("Start capture"), Loc.T("Name of this test (for the file name and the start marker):"), Loc.T("Manual test"));
                    if (name == null) return;
                    string process = AskFramesProcess();
                    if (process == null) return;
                    CollectorCommand.Send(CollectorCommand.CaptureStart, name, process);
                    Workspace.Say(Loc.F("Asked the collector to capture '{0}', with the last {1} s before now.", name, CollectorSettings.Load().PreRollSeconds));
                }
            }
            catch (Exception ex) { Workspace.Say(Loc.F("The collector could not be asked: {0}", ex.Message)); }
        }

        // With frame times on and PresentMon downloaded: the game whose frames to record ("" for none, null: cancelled).
        string AskFramesProcess()
        {
            try
            {
                if (!CollectorSettings.Load().RecordFrames || !Directory.Exists(MetricLens.Tools.PinnedTool.PresentMon.Dir)) return "";
            }
            catch { return ""; }
            while (true)
            {
                string p = InputDialog.Ask(this, Loc.T("Frame times"), Loc.T("Program whose frame times to record, for example game.exe (leave empty for none):"), "");
                if (p == null) return null;
                if (p.Length == 0) return "";
                string safe = FrameCapture.SafeProcessName(p);
                if (safe != null) return safe;
                MessageBox.Show(this, Loc.T("Enter only the program's file name, like game.exe (no folder, no * or quotes)."), Loc.T("Frame times"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        internal void AddMarker()
        {
            RefreshCollector();
            if (_state == null || !_state.IsAlive()) { Workspace.Say(Loc.T("Markers go into the collector's recording, and it is not running.")); return; }
            string text = InputDialog.Ask(this, Loc.T("Add marker"), Loc.T("Text of the marker (shown on the graphs at this moment):"), "");
            if (text == null) return;
            try { CollectorCommand.Send(CollectorCommand.Marker, text); Workspace.Say(Loc.F("Marker sent: {0}", text)); }
            catch (Exception ex) { Workspace.Say(Loc.F("The collector could not be asked: {0}", ex.Message)); }
        }

        void SaveImage()
        {
            if (Workspace.Runs.Count == 0) { Workspace.Say(Loc.T("Open a recording first.")); return; }
            var dlg = new SaveFileDialog { Filter = Loc.T("PNG picture (*.png)|*.png"), FileName = "MetricLens " + DateTime.Now.ToString("yyyy-MM-dd HH-mm") + ".png" };
            if (dlg.ShowDialog(this) != true) return;
            try { Workspace.Say(_charts.SaveImage(dlg.FileName)); }
            catch (Exception ex) { Workspace.Say(Loc.F("Not saved: {0}", ex.Message)); }
        }
    }

    // A one-line text question.
    public sealed class InputDialog : Window
    {
        readonly TextBox _box = new TextBox { Margin = new Thickness(0, 6, 0, 10) };

        InputDialog(Window owner, string title, string question, string value)
        {
            // From the tray panel while the window is hidden: a hidden window cannot own a dialog.
            if (owner != null && owner.IsVisible) Owner = owner; else { Topmost = true; ShowInTaskbar = true; }
            Ui.SetFont(this);
            Title = title;
            Width = 440;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = Owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
            Background = Ui.Page;
            var ok = Ui.Primary(Ui.Button(Loc.T("OK")));
            var cancel = Ui.Button(Loc.T("Cancel"));
            ok.IsDefault = true;
            cancel.IsCancel = true;
            ok.Click += (s, a) => { DialogResult = true; };
            _box.Text = value ?? "";
            Content = new Border { Padding = new Thickness(16), Child = Ui.Stack(new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap }, _box, Ui.Buttons(ok, cancel)) };
            Loaded += (s, a) => { _box.Focus(); _box.SelectAll(); };
        }

        public static string Ask(Window owner, string title, string question, string value)
        {
            var d = new InputDialog(owner, title, question, value);
            return d.ShowDialog() == true ? d._box.Text.Trim() : null;
        }
    }
}
