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
    // The main window, laid out like RogControl: a dotted backdrop behind everything, a see-through title bar (logo,
    // collector status, update, settings, window buttons) and a see-through menu on the left with group headings and a
    // red bar on the chosen item. The menu switches between pages: Home (the start page: the collector now, the latest
    // benchmark), Compare (toolbar, compared runs, graphs and the values table), Recordings, Sensors, and the settings,
    // which are sections of one scrolling page like RogControl's. A status bar at the bottom shows messages and how the
    // mouse works on the graphs.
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
        readonly Border _settingsHost = new Border();
        SettingsPage _settings;
        readonly FrameworkElement _compare;
        readonly Dictionary<string, RadioButton> _nav = new Dictionary<string, RadioButton>();
        readonly TextBlock _collectorText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 };
        readonly System.Windows.Shapes.Ellipse _collectorDot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _message = new TextBlock { Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(14, 0, 14, 0) };
        readonly Button _capture, _marker;
        // Compare's Table button: opens or closes the values table under the graphs.
        readonly Button _table = Ui.Tool(GlyphTableOpen, null, null);
        const string GlyphTableOpen = "\uE70E", GlyphTableClose = "\uE70D";
        // How the mouse works on the graphs, in the status bar while Compare is shown.
        readonly TextBlock _hint = new TextBlock();
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        CollectorState _state;
        bool _navigating, _stateLoading;
        // Pages shown at least once (their first build and layout is timed in the log).
        readonly HashSet<string> _timedPages = new HashSet<string>();
        string _page = "";

        // Menu: group heading, then its items. The Collector and App items are sections of the settings page.
        internal static readonly string[][] Menu =
        {
            new[] { Loc.K("Analyze"), Loc.K("Home"), Loc.K("Compare"), Loc.K("Recordings"), Loc.K("History"), Loc.K("Sensors"), Loc.K("Stress test") },
            new[] { Loc.K("Collector"), Loc.K("Collector"), Loc.K("Measuring"), Loc.K("Recorded sensors"), Loc.K("Benchmarks"), Loc.K("Alerts"), Loc.K("Storage") },
            new[] { Loc.K("App"), Loc.K("Analysis"), Loc.K("Custom sensors"), Loc.K("Overlay"), Loc.K("Appearance"), Loc.K("Startup"), Loc.K("Updates") }
        };

        public MainWindow()
        {
            var built = Stopwatch.StartNew();
            Title = Loc.T("MetricLens");
            Background = new SolidColorBrush(Backdrop.BaseColor);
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
            _recordings = new RecordingsPage(Workspace, () => ShowPage("Compare"));
            _sensors = new SensorsPage(Workspace);
            _stress = new StressPage(Workspace);
            // The RTSS overlay (Settings, Overlay) runs while MetricLens runs; it releases its slot when MetricLens closes.
            RtssOverlay.Current = new RtssOverlay(Workspace.S);
            Closed += (s, a) => { if (RtssOverlay.Current != null) { RtssOverlay.Current.Dispose(); RtssOverlay.Current = null; } };

            _history = new HistoryPage(this);
            // The last comparison is remembered for "Reopen last comparison" (Home, empty Compare page).
            LastCompare.Attach(Workspace);
            _charts.ReopenLast = () => Workspace.Say(LastCompare.Reopen(Workspace));
            // ---------- Compare page: toolbar, run results, graphs | values ----------
            var open = Ui.Tool(Ui.GlyphOpen, Loc.T("Open"), Loc.T("Open log files (Ctrl+O): MetricLens, RogControl, HWiNFO or CSV. You can also drop files on the window."));
            var live = Ui.Tool(Ui.GlyphLive, Loc.T("Live"), Loc.T("Follow what the collector records right now."));
            var stacked = new RadioButton { Content = Loc.T("Side by side"), ToolTip = Loc.T("One column per run, A on the left and B to its right, on the same time window and scales.") };
            var overlay = new RadioButton { Content = Loc.T("Overlay"), ToolTip = Loc.T("All runs in one graph; runs differ by line style.") };
            stacked.IsChecked = Workspace.S.Stacked;
            overlay.IsChecked = !Workspace.S.Stacked;
            stacked.Checked += (s, a) => { Workspace.S.Stacked = true; Workspace.S.Save(); Workspace.FireRebuild(); };
            overlay.Checked += (s, a) => { Workspace.S.Stacked = false; Workspace.S.Save(); Workspace.FireRebuild(); };
            var fit = Ui.Tool(Ui.GlyphFit, Loc.T("All"), Loc.T("Show every run from start to end (or double-click a graph)."));
            var zoomOut = Ui.Tool(Ui.GlyphZoomOut, null, Loc.T("Zoom out (or turn the mouse wheel down over a graph)."));
            _table.ToolTip = Loc.T("Show or hide the values table under the graphs: every run's values at the cursor, or Min, P1, Avg, P99 and Max over the visible range.");
            var marker = _marker = Ui.Tool(Ui.GlyphMarker, Loc.T("Marker"), Loc.T("Write a note into the recording now, for example 'side panel off'."));
            _capture = Ui.Tool(Ui.GlyphRecord, Loc.T("Capture"), Loc.T("Save a capture now, until you stop it: for a test no benchmark rule catches."));
            var image = Ui.Tool(Ui.GlyphImage, Loc.T("Save image"), Loc.T("Save the graphs as a PNG picture."));
            open.Click += (s, a) => OpenDialog();
            live.Click += (s, a) => Workspace.OpenLive();
            fit.Click += (s, a) => Workspace.Fit();
            zoomOut.Click += (s, a) => Workspace.Zoom((Workspace.XMin + Workspace.XMax) / 2, 2);
            marker.Click += (s, a) => AddMarker();
            _capture.Click += (s, a) => ToggleCapture();
            image.Click += (s, a) => SaveImage();
            var extras = Extras = new CompareExtras(this);
            var tools = new WrapPanel { Orientation = Orientation.Horizontal };
            // On a narrow window the tools wrap to a second row group by group, so Play stays next to its speeds.
            Func<UIElement[], StackPanel> toolGroup = items =>
            {
                var g = new StackPanel { Orientation = Orientation.Horizontal, MinHeight = 32 };
                foreach (var it in items) g.Children.Add(it);
                return g;
            };
            tools.Children.Add(toolGroup(new UIElement[] { open, live, extras.Combine, Ui.Divider() }));
            tools.Children.Add(toolGroup(new UIElement[] { Ui.Segmented("layout", stacked, overlay), new Border { Width = 8 }, fit, zoomOut }));
            tools.Children.Add(toolGroup(new UIElement[] { extras.Play, extras.Speed, Ui.Divider() }));
            tools.Children.Add(toolGroup(new UIElement[] { marker, _capture }));
            var toolbar = new DockPanel { Margin = new Thickness(12, 6, 12, 6) };
            // Export group: Report, Copy (a menu: the graphs as a picture, the results and the range table as text, Markdown or
            // CSV), then Save image.
            var copy = Ui.Tool(Ui.GlyphCopy, Loc.T("Copy"), Loc.T("Copy the graphs as a picture, or the results and the range table as text, Markdown or CSV."));
            var exportGroup = toolGroup(new UIElement[] { _table, Ui.Divider(), extras.Report, copy, image });
            exportGroup.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(exportGroup, Dock.Right);
            toolbar.Children.Add(exportGroup);
            toolbar.Children.Add(tools);
            // Without a run there is nothing to play, report, copy or save: those buttons wait for one.
            Action needRuns = () =>
            {
                bool any = Workspace.Runs.Count > 0;
                foreach (var b in new UIElement[] { extras.Play, extras.Speed, extras.Report, copy, image }) b.IsEnabled = any;
            };
            Workspace.Rebuild += needRuns;
            needRuns();
            var toolbarBox = new Border { Child = toolbar, Background = Ui.Br("#B3141416"), BorderBrush = Ui.Br("#2E2F36"), BorderThickness = new Thickness(0, 0, 0, 1) };

            // The runs' results on top, then the graphs; both scroll, so the graphs get the whole height once scrolled to.
            var runsBar = new RunsBar(Workspace);
            copy.Click += (s, a) =>
            {
                if (Workspace.Runs.Count == 0) { Workspace.Say(Loc.T("Open a recording first.")); return; }
                var m = new ContextMenu { PlacementTarget = copy, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                Action<string, Action> add = (text, act) => { var it = new MenuItem { Header = text }; it.Click += (o, e) => act(); m.Items.Add(it); };
                add(Loc.T("Copy the graphs as a picture"), () => { try { Workspace.Say(_charts.CopyImage()); } catch (Exception ex) { Workspace.Say(Loc.F("Not copied: {0}", ex.Message)); } });
                m.Items.Add(new Separator());
                add(Loc.T("Copy results as text"), () => Export.Copy(Workspace, runsBar.ResultsTable(), false));
                add(Loc.T("Copy results as Markdown"), () => Export.Copy(Workspace, runsBar.ResultsTable(), true));
                add(Loc.T("Save results as CSV…"), () => Export.SaveCsv(Workspace, runsBar.ResultsTable(), "MetricLens results"));
                m.Items.Add(new Separator());
                add(Loc.T("Copy the range table as text"), () => Export.Copy(Workspace, _readout.RangeTable(), false));
                add(Loc.T("Copy the range table as Markdown"), () => Export.Copy(Workspace, _readout.RangeTable(), true));
                add(Loc.T("Save the range table as CSV…"), () => Export.SaveCsv(Workspace, _readout.RangeTable(), "MetricLens range"));
                m.IsOpen = true;
            };
            var chartsCol = new ScrollViewer { Content = Ui.Stack(runsBar, new FramesPanel(Workspace), _charts), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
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
            var drawer = new Border { Child = readScroll, Background = Ui.Br("#B3141416"), BorderBrush = Ui.Br("#2E2F36"), BorderThickness = new Thickness(0, 1, 0, 0) };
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
                bool on = Workspace.S.TableOpen;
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
            showDrawer();
            var compare = new DockPanel();
            DockPanel.SetDock(toolbarBox, Dock.Top);
            compare.Children.Add(toolbarBox);
            compare.Children.Add(grid);
            _compare = compare;

            // ---------- pages ----------
            var pages = new Grid();
            foreach (var p in new FrameworkElement[] { _home, _compare, _recordings, _history, _sensors, _stress, _settingsHost }) pages.Children.Add(p);

            // ---------- status bar ----------
            var hint = _hint;
            hint.Text = Loc.T("Wheel: zoom   ·   Drag: zoom to a range   ·   Right-drag: move   ·   Click: pin the cursor   ·   Double-click: everything");
            hint.Foreground = Ui.Muted;
            hint.FontSize = 11;
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.Margin = new Thickness(0, 0, 14, 0);
            var statusDock = new DockPanel();
            DockPanel.SetDock(hint, Dock.Right);
            statusDock.Children.Add(hint);
            statusDock.Children.Add(_message);
            var status = new Border { Background = Ui.Br("#B30E0E10"), Padding = new Thickness(0, 5, 0, 5), Child = statusDock, BorderBrush = Ui.Br("#2E2F36"), BorderThickness = new Thickness(0, 1, 0, 0) };

            // ---------- menu | pages ----------
            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var nav = BuildNav();
            Grid.SetColumn(pages, 1);
            body.Children.Add(nav);
            body.Children.Add(pages);
            var main = new DockPanel();
            DockPanel.SetDock(status, Dock.Bottom);
            main.Children.Add(status);
            main.Children.Add(body);

            // ---------- title bar: collector status, update, settings ----------
            var pillContent = new StackPanel { Orientation = Orientation.Horizontal };
            pillContent.Children.Add(_collectorDot);
            pillContent.Children.Add(_collectorText);
            var pill = new Border
            {
                Child = pillContent, Background = Ui.Br("#1F2129"), CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 3, 12, 3),
                Margin = new Thickness(0, 0, 10, 0), Cursor = Cursors.Hand, ToolTip = Loc.T("The collector records in the background from every start of Windows. Click for its settings.")
            };
            pill.MouseLeftButtonUp += (s, a) => ShowSettings("Collector");
            _update.Click += (s, a) => InstallUpdate();
            var gear = new Button { Content = Ui.GlyphSettings, ToolTip = Loc.T("Settings"), Style = (Style)Application.Current.FindResource("CaptionBtn"), FontSize = 14 };
            gear.Click += (s, a) => ShowSettings("Collector");
            var frame = Chrome.Frame(this, "MetricLens", new UIElement[] { pill, _update, gear }, true, main, Ui.Br("#B30E0E10"));
            var root = new Grid();
            root.Children.Add(new Backdrop());
            root.Children.Add(frame);
            Content = root;

            Workspace.Message += m => _message.Text = m;
            _message.Text = Loc.T("Open a result on Home, or pick recordings on the Recordings page. Point at a graph to compare the runs at that moment.");
            Drop += OnDrop;
            PreviewKeyDown += (s, a) =>
            {
                if (a.Key == Key.Escape && Workspace.Pinned) { Workspace.Unpin(); a.Handled = true; }
                else if (a.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) { a.Handled = true; OpenDialog(); }
                else OnShortcut(a);
            };
            Updater.Changed += ShowUpdate;
            string failed = Updater.LastFailure();
            if (failed != null) _message.Text = failed;
            // state.json is read on a worker: a slow disk or a virus scan must not stall the window every 2 s.
            _timer.Tick += async (s, a) =>
            {
                if (_stateLoading) return;
                _stateLoading = true;
                CollectorState st;
                try { st = await Task.Run(() => CollectorState.Load()); }
                finally { _stateLoading = false; }
                ShowCollector(st);
            };
            // Started once the window is shown (IsVisibleChanged): started in the tray, nothing needs it.
            ShowCollector();
            ShowPage("Home");
            // A run opened from anywhere (drop, Open, Live, command line) shows the graphs.
            int runs = 0;
            Workspace.Rebuild += () =>
            {
                if (Workspace.Runs.Count > runs && _page != "Compare") ShowPage("Compare");
                runs = Workspace.Runs.Count;
            };
            bool closeWhenIdle = false;
            Workspace.Idle += () => { if (closeWhenIdle) Dispatcher.BeginInvoke(new Action(Close)); };
            // Minimize and close to the tray (Settings, Startup): the window hides, the tray icon brings it back.
            StateChanged += (s, a) =>
            {
                if (WindowState == WindowState.Minimized && Workspace.S.MinimizeToTray && App.HasTray) HideToTray();
                else if (WindowState != WindowState.Minimized) _restoreState = WindowState;
            };
            // Nothing to show while hidden: the title bar's 2 s state read stops too (the pages stop their own timers).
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

        // The page shown (a menu item's name).
        internal string CurrentPage { get { return _page; } }

        // Before App.Rebuild closes this window for a new look: its timers stop (the new window has its own).
        internal void Retire()
        {
            _timer.Stop();
            Updater.Stop();
            _stress.Retire();
            if (Extras != null && Extras.Replay.Playing) Extras.Replay.Stop();
        }

        // The Compare page (UI pictures look for its own buttons in it, not the menu's items of the same name).
        internal FrameworkElement ComparePage { get { return _compare; } }

        // Opens or closes Compare's values table, as the Table button does.
        internal void ShowTable(bool on)
        {
            if (Workspace.S.TableOpen != on) _table.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }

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

        // A group heading in the left menu, as in RogControl: bold capitals with a red mark in front and a line after, clearly
        // above the items listed under it.
        static FrameworkElement GroupHeading(string group, bool first)
        {
            var row = new DockPanel { Margin = new Thickness(4, first ? 4 : 16, 4, 5) };
            var mark = new Border { Width = 3, Height = 14, CornerRadius = new CornerRadius(1.5), Background = Ui.Br("#E22E3A"), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            var text = new TextBlock
            {
                Text = group.ToUpper(System.Globalization.CultureInfo.CurrentCulture), FontSize = 13, FontWeight = FontWeights.Bold, Foreground = Ui.Br("#F4F4F6"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0)
            };
            System.Windows.Automation.AutomationProperties.SetHeadingLevel(text, System.Windows.Automation.AutomationHeadingLevel.Level2);
            DockPanel.SetDock(mark, Dock.Left);
            DockPanel.SetDock(text, Dock.Left);
            row.Children.Add(mark);
            row.Children.Add(text);
            row.Children.Add(new Border { Height = 1, Background = Ui.Br("#3A3B42"), VerticalAlignment = VerticalAlignment.Center });
            return row;
        }

        // RogControl's left menu: see-through panel, group headings, one item per page or settings section.
        FrameworkElement BuildNav()
        {
            var list = new StackPanel { Margin = new Thickness(10, 6, 10, 6) };
            var style = Application.Current.TryFindResource("NavItem") as Style;
            foreach (var group in Menu)
            {
                list.Children.Add(GroupHeading(Loc.Of(group[0]), list.Children.Count == 0));
                for (int i = 1; i < group.Length; i++)
                {
                    string name = group[i];
                    var rb = new RadioButton { Content = Loc.Of(name), GroupName = "nav", Style = style };
                    // A message about the page left behind (an export, a replay) means nothing on the next one.
                    rb.Click += (s, a) => { if ((IsSettings(name) ? "Settings" : name) != _page) _message.Text = ""; MenuPicked = true; ShowPage(name); };
                    _nav[name] = rb;
                    list.Children.Add(rb);
                }
            }
            return new Border
            {
                Background = Ui.Br("#A6121214"),
                BorderBrush = Ui.Br("#2E2F36"),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list, Focusable = false }
            };
        }

        static bool IsSettings(string name) { return Menu[1].Skip(1).Contains(name) || Menu[2].Skip(1).Contains(name); }

        // Set when the user picks a page in the menu (App's KeepPage stops sending them back then).
        public bool MenuPicked;

        public void ShowPage(string name)
        {
            if (_navigating) return;
            _navigating = true;
            var shown = Stopwatch.StartNew();
            try
            {
                bool settings = IsSettings(name);
                _page = settings ? "Settings" : name;
                _home.Visibility = name == "Home" ? Visibility.Visible : Visibility.Collapsed;
                _compare.Visibility = name == "Compare" ? Visibility.Visible : Visibility.Collapsed;
                _hint.Visibility = _compare.Visibility;
                _recordings.Visibility = name == "Recordings" ? Visibility.Visible : Visibility.Collapsed;
                _sensors.Visibility = name == "Sensors" ? Visibility.Visible : Visibility.Collapsed;
                _stress.Visibility = name == "Stress test" ? Visibility.Visible : Visibility.Collapsed;
                _history.Visibility = name == "History" ? Visibility.Visible : Visibility.Collapsed;
                _settingsHost.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
                if (settings)
                {
                    // Built once and kept, so choices not saved yet survive a visit to another page. ReopenSettings
                    // builds it again after the setup changed the saved settings.
                    if (_settings == null)
                    {
                        var build = Stopwatch.StartNew();
                        _settings = new SettingsPage(this);
                        Log.Info("Timing: settings page built in " + build.ElapsedMilliseconds + " ms");
                        _settings.SectionInView += sec =>
                        {
                            RadioButton rb;
                            if (_navigating || !_nav.TryGetValue(sec, out rb) || rb.IsChecked == true) return;
                            _navigating = true;
                            rb.IsChecked = true;
                            _navigating = false;
                        };
                        _settingsHost.Child = _settings;
                    }
                    string target = name;
                    Dispatcher.BeginInvoke(new Action(() => _settings.ScrollTo(target)), DispatcherPriority.Loaded);
                }
                RadioButton nav;
                if (_nav.TryGetValue(name, out nav)) nav.IsChecked = true;
                // The first visit of each page: how long until it is laid out and drawn (Loaded runs after the render).
                if (_timedPages.Add(_page))
                {
                    string page = _page;
                    Dispatcher.BeginInvoke(new Action(() => Log.Info("Timing: " + page + " page shown in " + shown.ElapsedMilliseconds + " ms (first visit)")), DispatcherPriority.Loaded);
                }
            }
            finally { _navigating = false; }
        }

        // Builds the settings page again from what is saved now (after the setup changed something), then shows it.
        public void ReopenSettings(string section)
        {
            _settings = null;
            _settingsHost.Child = null;
            ShowPage(section);
        }

        public void ShowSettings(string section = "Collector")
        {
            ShowPage(section);
            ShowCollector();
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

        // The pill in the title bar: green dot while collecting, orange when capturing or something needs attention.
        void ShowCollector() { ShowCollector(CollectorState.Load()); }

        void ShowCollector(CollectorState st)
        {
            _state = st;
            bool alive = _state != null && _state.IsAlive();
            if (!alive)
            {
                _collectorText.Text = Loc.T("Collector not running");
                _collectorText.Foreground = Ui.Warn;
                _collectorDot.Fill = Ui.Warn;
                _capture.IsEnabled = false;
                _marker.IsEnabled = false;
                return;
            }
            bool capturing = _state.CaptureName.Length > 0;
            _collectorText.Text = capturing
                ? Loc.F("Capturing {0}", _state.CaptureName)
                : Loc.F("Recording {0} sensors every {1} s", _state.Columns, (_state.IntervalMs / 1000.0).ToString("0.##"));
            if (capturing && !string.IsNullOrEmpty(_state.Frames)) _collectorText.Text += "  ·  " + _state.Frames;
            if (_state.Message.Length > 0) _collectorText.Text += "  ·  " + _state.Message;
            _collectorText.ToolTip = _state.Message.Length > 0 ? _state.Message : null;
            _collectorText.Foreground = _state.Message.Length > 0 ? Ui.Warn : Ui.Text;
            _collectorDot.Fill = _state.Message.Length > 0 || capturing ? Ui.Warn : Ui.Good;
            _capture.IsEnabled = true;
            _marker.IsEnabled = true;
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
                if (page != null) { a.Handled = true; ShowPage(page); return; }
                if (key == Key.M) { a.Handled = true; AddMarker(); return; }
                if (key == Key.F)
                {
                    if (_page == "Recordings") { a.Handled = true; _recordings.FocusSearch(); }
                    else if (_page == "Settings" && _settings != null) { a.Handled = true; _settings.FocusSearch(); }
                    return;
                }
            }
            if (mods != ModifierKeys.None) return;
            if (key == Key.F1) { a.Handled = true; Shortcuts.ShowHelp(this); }
            else if (key == Key.F9) { a.Handled = true; if (_capture.IsEnabled) ToggleCapture(); else Workspace.Say(Loc.T("The collector is not running: nothing can be captured.")); }
            else if (key == Key.M && !Shortcuts.Typing()) { a.Handled = true; AddMarker(); }
        }

        void ToggleCapture()
        {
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

        void AddMarker()
        {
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
            Owner = owner;
            Title = title;
            Width = 440;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = Ui.Page;
            var ok = Ui.Button(Loc.T("OK"));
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
