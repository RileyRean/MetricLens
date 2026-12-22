using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MetricLens.Collector;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // Sets up the collector: the service, how often it measures, which sensors it records, which programs count as
    // benchmarks, and how long recordings are kept. Saved to %ProgramData%\MetricLens\settings.json; the collector picks
    // the changes up at its next poll (a new session file starts when the recorded sensors change).
    public sealed class SettingsPage : DockPanel
    {
        readonly CollectorSettings _s = CollectorSettings.Load();
        SensorCatalog _cat = SensorCatalog.Load();
        DateTime _catTime = CatalogTime();
        // A jump from the menu: report that section while the page scrolls to it (the last sections cannot reach the top).
        string _jump;
        DateTime _jumpAt;

        readonly TextBlock _state = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        readonly TextBlock _stateMore = Ui.Status();
        readonly Button _install = Ui.Button(Loc.T("Install service"));
        readonly Button _remove = Ui.Button(Loc.T("Remove service"));
        readonly Button _start = Ui.Button(Loc.T("Start"));
        readonly Button _stop = Ui.Button(Loc.T("Stop"));
        readonly TextBlock _pawn = Ui.Status();
        bool? _pawnShown;
        readonly Button _pawnInstall = Ui.Button(Loc.T("Install PawnIO"), Loc.T("Installs the PawnIO driver with winget (winget install namazso.PawnIO)."));

        readonly TextBox _interval = Ui.Number();
        // Polling choice: three presets and Custom (the box above, in milliseconds).
        static readonly int[] PresetMs = { 2000, 1000, 500 };
        readonly RadioButton _light = new RadioButton { Content = Loc.T("Light · every 2 s"), ToolTip = Loc.T("Least CPU time and disk space. Fine for long sessions.") };
        readonly RadioButton _normal = new RadioButton { Content = Loc.T("Normal · every 1 s"), ToolTip = Loc.T("The default: enough detail for benchmarks and games.") };
        readonly RadioButton _detailed = new RadioButton { Content = Loc.T("Detailed · every 0.5 s"), ToolTip = Loc.T("Catches short spikes; twice the disk space of Normal.") };
        readonly RadioButton _custom = new RadioButton { Content = Loc.T("Custom"), ToolTip = Loc.T("Any interval from 250 ms to 60 s.") };
        readonly StackPanel _customRow = new StackPanel();
        readonly TextBlock _estimate = Ui.Status();
        readonly TextBox _flush = Ui.Number();
        readonly Dictionary<string, CheckBox> _hw = new Dictionary<string, CheckBox>();
        readonly CheckBox _derived = Ui.Check(Loc.T("Average and fastest core clock (computed from the per-core clocks)"));

        readonly WrapPanel _types = new WrapPanel();
        readonly TextBox _search = new TextBox { Margin = new Thickness(0, 6, 0, 6) };
        readonly TreeView _tree = new TreeView { MaxHeight = 460 };
        readonly TextBlock _count = Ui.Status();

        readonly CheckBox _auto = Ui.Check(Loc.T("Save a capture whenever one of these programs runs"));
        readonly CheckBox _frames = Ui.Check(Loc.T("Record frame times during captures (PresentMon)"));
        readonly TextBox _pre = Ui.Number(), _post = Ui.Number(), _min = Ui.Number();
        readonly TextBox _rules = new TextBox { AcceptsReturn = true, Height = 200, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new System.Windows.Media.FontFamily("Consolas"), TextWrapping = TextWrapping.NoWrap };

        // Games, RogControl, hardware errors and alerts.
        readonly CheckBox _gamesOn = Ui.Check(Loc.T("Save a capture when a game is played"));
        readonly TextBox _gameLoad = Ui.Number(), _gameSec = Ui.Number(), _gameIdle = Ui.Number();
        readonly TextBox _gameList = MultiLine(110), _gameFolders = MultiLine(150), _gameIgnore = MultiLine(150);
        readonly CheckBox _rog = Ui.Check(Loc.T("Add RogControl's settings (profile, power and fan modes, GPU mode, curve optimizer) to each capture"));
        readonly CheckBox _whea = Ui.Check(Loc.T("Watch for hardware errors (WHEA) and mark them in the recordings"));
        readonly CheckBox _notify = Ui.Check(Loc.T("Show a Windows notification for new alerts and hardware errors"));
        AlertsEditor _alertsEd;

        readonly TextBox _keepDays = Ui.Number(), _maxMb = Ui.Number(80), _keepCaps = Ui.Number(), _maxCapMb = Ui.Number(80);
        readonly TextBlock _status = Ui.Status();
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        static readonly string[] Hardware = { "Cpu", "Gpu", "Memory", "Battery", "Motherboard", "Storage", "Network", "Controller", "Psu" };
        static readonly string[] HardwareNames = { Loc.K("CPU"), Loc.K("GPU"), Loc.K("Memory"), Loc.K("Battery"), Loc.K("Motherboard (Super I/O)"), Loc.K("Drives"), Loc.K("Network"), Loc.K("Fan controllers"), Loc.K("Power supply") };

        readonly Updater _up;
        readonly TextBlock _upState = Ui.Status();
        readonly Button _upCheck = Ui.Button(Loc.T("Check now"));
        readonly Button _upInstall = Ui.Button(Loc.T("Install update"));
        readonly Button _upPage = Ui.Button(Loc.T("Release page"));
        readonly ComboBox _upEvery = new ComboBox { MinWidth = 130 };

        // Sections of the page, in order, for the left menu (RogControl's one-page layout: the menu jumps to a section and
        // marks the one in view).
        public readonly List<KeyValuePair<string, FrameworkElement>> Sections = new List<KeyValuePair<string, FrameworkElement>>();
        public event Action<string> SectionInView;
        readonly MainWindow _owner;
        readonly StackPanel _page = new StackPanel { Margin = new Thickness(0, 0, 6, 24) };
        readonly ScrollViewer _scroll;
        DrivePicker _drive;
        Button _save;
        readonly CheckBox _moveOld = Ui.Check(Loc.T("Move the recordings that are already there to the new folder"));
        readonly TextBlock _folderState = Ui.Status();
        string _folderAtStart;

        void AddSection(string name, params UIElement[] cards)
        {
            var box = new StackPanel { Margin = new Thickness(18, 0, 18, 0) };
            if (Sections.Count > 0) box.Children.Add(new Border { Height = 1, Background = Ui.Br("#2E2F36"), Margin = new Thickness(0, 22, 0, 0) });
            box.Children.Add(new TextBlock { Text = Loc.Of(name), FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, Sections.Count > 0 ? 18 : 12, 0, 10) });
            foreach (var c in cards) box.Children.Add(c);
            _page.Children.Add(box);
            Sections.Add(new KeyValuePair<string, FrameworkElement>(name, box));
        }

        public void ScrollTo(string name)
        {
            _jump = name;
            _jumpAt = DateTime.UtcNow;
            foreach (var kv in Sections)
                if (kv.Key == name)
                {
                    _scroll.UpdateLayout();
                    try { _scroll.ScrollToVerticalOffset(Math.Max(0, kv.Value.TransformToAncestor(_page).Transform(new Point(0, 0)).Y)); }
                    catch { kv.Value.BringIntoView(); }
                }
        }

        void OnScrolled()
        {
            string current = null;
            if (_jump != null && (DateTime.UtcNow - _jumpAt).TotalMilliseconds < 600)
            {
                var hj = SectionInView;
                if (hj != null) hj(_jump);
                return;
            }
            _jump = null;
            try
            {
                if (_scroll.ScrollableHeight > 0 && _scroll.VerticalOffset >= _scroll.ScrollableHeight - 1) current = Sections.Last().Key;
                else
                    foreach (var kv in Sections)
                    {
                        if (kv.Value.TransformToAncestor(_page).Transform(new Point(0, 0)).Y <= _scroll.VerticalOffset + 60) current = kv.Key;
                        else break;
                    }
            }
            catch { }
            var h = SectionInView;
            if (current != null && h != null) h(current);
        }

        SettingsSearch _finder;

        // Ctrl+F on the settings page.
        public void FocusSearch() { if (_finder != null) _finder.FocusBox(); }

        // For the UI pictures.
        public void SearchForShot(string q) { if (_finder != null) _finder.SearchForShot(q); }

        public SettingsPage(MainWindow owner)
        {
            _up = owner.Updater;
            _owner = owner;
            _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _page, Focusable = false };
            _scroll.ScrollChanged += (s, a) => { if (a.OriginalSource == _scroll) OnScrolled(); };
            // The sensor list in this page should show the sensors as they are now: ask the collector for a fresh one.
            try { CollectorCommand.Send(CollectorCommand.RefreshCatalog, ""); } catch { }

            // ---------- service ----------
            var setup = Ui.Button(Loc.T("Run setup"), Loc.T("The first-start setup again: PawnIO, the collector service, the folder and how long recordings are kept."));
            // The setup may change the folder and the clean-up: build this page again so Save cannot write old values back.
            setup.Click += (s, a) => { new SetupWindow(_owner).ShowDialog(); _owner.ReopenSettings("Collector"); };
            var folder = Ui.Button(Loc.T("Open data folder"));
            var log = Ui.Button(Loc.T("Open log"));
            var diag = Ui.Button(Loc.T("Copy diagnostics"), Loc.T("Copy versions, the service and PawnIO state, folders, free space and the end of both logs to the clipboard, for a bug report."));
            diag.Click += (s, a) => DiagnosticsReport.Copy(m => _status.Text = m);
            _install.Click += (s, a) => Install();
            _remove.Click += (s, a) =>
            {
                if (MessageBox.Show(Window.GetWindow(this), Loc.T("Remove the collector service? Nothing is recorded until you install it again. Recordings are kept."), Loc.T("Remove service"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                _status.Text = ServiceControl.Uninstall();
                ShowState();
            };
            _start.Click += (s, a) => { _status.Text = ServiceControl.Start(); ShowState(); };
            _stop.Click += (s, a) => { _status.Text = ServiceControl.Stop(); ShowState(); };
            _pawnInstall.Click += async (s, a) =>
            {
                _pawnInstall.IsEnabled = false;
                try { await App.InstallPawnIo(owner, m => { _status.Text = m; ShowState(); }); }
                // Not installed (no network, winget missing): it can be tried again.
                finally { _pawnInstall.IsEnabled = true; }
            };
            folder.Click += (s, a) => Shell(Paths.Root);
            log.Click += (s, a) => Shell(Paths.CollectorLog);
            AddSection("Collector", Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("Service")),
                Ui.Note(Loc.T("The collector is a Windows service: it starts with Windows, before anyone signs in, and writes every poll to a session file at once, so a crash or power loss loses at most the last couple of seconds. The next start marks such a file as ended unexpectedly.")),
                _state, _stateMore,
                Ui.Buttons(setup, _install, _remove, _start, _stop, folder, log, diag),
                Ui.Section(Loc.T("PawnIO driver")),
                Ui.Note(Loc.T("LibreHardwareMonitor reads the CPU's registers and the motherboard's sensor chip through PawnIO, the driver RogControl uses too. CPU temperatures, core clocks, CPU power and motherboard fans and voltages need it; GPU, load, battery and drive sensors do not. Both programs can run at the same time.")),
                _pawn,
                Ui.Buttons(_pawnInstall))),
                WheaCard());

            // ---------- sampling ----------
            _interval.Text = _s.IntervalMs.ToString(CultureInfo.InvariantCulture);
            int preset = Array.IndexOf(PresetMs, _s.IntervalMs);
            (preset == 0 ? _light : preset == 1 ? _normal : preset == 2 ? _detailed : _custom).IsChecked = true;
            Action pollChanged = () =>
            {
                int i = _light.IsChecked == true ? 0 : _normal.IsChecked == true ? 1 : _detailed.IsChecked == true ? 2 : -1;
                if (i >= 0) _interval.Text = PresetMs[i].ToString(CultureInfo.InvariantCulture);
                _customRow.Visibility = i < 0 ? Visibility.Visible : Visibility.Collapsed;
                ShowEstimate();
            };
            foreach (var rb in new[] { _light, _normal, _detailed, _custom }) rb.Checked += (s, a) => pollChanged();
            _interval.TextChanged += (s, a) => ShowEstimate();
            _customRow.Children.Add(Ui.Row(Loc.T("Every"), _interval, new TextBlock { Text = Loc.T("ms (250 to 60000)"), Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center }));
            _customRow.Visibility = preset < 0 ? Visibility.Visible : Visibility.Collapsed;
            _flush.Text = _s.FlushToDiskSeconds.ToString(CultureInfo.InvariantCulture);
            var hw = new WrapPanel();
            for (int i = 0; i < Hardware.Length; i++)
            {
                var cb = Ui.Check(Loc.Of(HardwareNames[i]));
                cb.Margin = new Thickness(0, 4, 18, 4);
                cb.IsChecked = GetHw(Hardware[i]);
                cb.Click += (s2, a2) => ShowEstimate();
                _hw[Hardware[i]] = cb;
                hw.Children.Add(cb);
            }
            _derived.IsChecked = _s.Derived;
            AddSection("Measuring", Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("How often")),
                Ui.Note(Loc.T("How often the collector reads the sensors. Each reading costs a little CPU time and disk space, so choose what you need: shorter intervals catch short spikes, longer ones keep the collector lighter.")),
                Ui.Segmented("poll", _light, _normal, _detailed, _custom),
                _customRow,
                _estimate,
                Ui.Section(Loc.T("Hardware to read")),
                Ui.Note(Loc.T("Each kind of hardware the collector opens costs a little time at every poll. Motherboard and drive sensors are the slowest.")),
                hw,
                _derived,
                Ui.Advanced(Ui.Stack(
                    Ui.Row(Loc.T("Force to disk every"), _flush, new TextBlock { Text = Loc.T("s (0 = after every sample)"), Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center }),
                    Ui.Note(Loc.T("Every sample is handed to Windows at once, which survives a crash of the collector. Forcing the file to the disk also survives a crash of Windows or a power loss, at the cost of a small write."))),
                    Loc.T("Crash safety")))));

            // ---------- sensors ----------
            _search.ToolTip = Loc.T("Filter by name, hardware or type");
            _search.TextChanged += (s, a) => FillTree();
            AddSection("Recorded sensors", Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("Sensors to record")),
                Ui.Note(Loc.T("Sensors of the ticked types are recorded on their own, also on hardware added later. Below, switch single sensors on or off; those choices win over the types.")),
                _types,
                _search,
                _tree,
                _count)));
            FillTypes();
            FillTree();

            // ---------- benchmarks ----------
            _auto.IsChecked = _s.AutoCapture;
            _pre.Text = _s.PreRollSeconds.ToString(CultureInfo.InvariantCulture);
            _post.Text = _s.PostRollSeconds.ToString(CultureInfo.InvariantCulture);
            _min.Text = _s.MinBenchmarkSeconds.ToString(CultureInfo.InvariantCulture);
            _rules.Text = RulesText(_s.Benchmarks);
            AddSection("Benchmarks", Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("Benchmark captures")),
                Ui.Note(Loc.T("When a listed program starts, the collector saves a capture: the time before it from memory, the run, and the time after it. The start and end are marked, and captures line up at the start when you compare them.")),
                _auto,
                Ui.Row(Loc.T("Keep"), _pre, new TextBlock { Text = Loc.T("s before the start and"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, _post, new TextBlock { Text = Loc.T("s after the end"), VerticalAlignment = VerticalAlignment.Center }),
                Ui.Row(Loc.T("Discard captures of runs shorter than"), _min, new TextBlock { Text = Loc.T("s (a launcher opened and closed)"), Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center }),
                Ui.Section(Loc.T("Programs")),
                Ui.Note(Loc.T("One per line: Name = process, process. Process names without .exe; * matches any text; !name skips a process (for example a launcher: 3DMark = 3DMark*, !3DMark). A line starting with # is off.")),
                _rules)),
                GamesCard(),
                ToolSettings.FramesCard(_frames, owner));
            _frames.IsChecked = _s.RecordFrames;

            // ---------- alerts ----------
            AddSection("Alerts", AlertsCard());

            // ---------- storage ----------
            _keepDays.Text = _s.KeepSessionsDays.ToString(CultureInfo.InvariantCulture);
            _maxMb.Text = _s.MaxSessionsMB.ToString(CultureInfo.InvariantCulture);
            _keepCaps.Text = _s.KeepCapturesDays.ToString(CultureInfo.InvariantCulture);
            _maxCapMb.Text = _s.MaxCapturesMB.ToString(CultureInfo.InvariantCulture);
            _folderAtStart = Paths.RecordingsBase(_s);
            _drive = new DrivePicker(_s.RecordingsFolder);
            _drive.Changed += () => CheckFolder();
            _moveOld.IsChecked = true;
            AddSection("Storage",
                Ui.Card(Ui.Stack(
                    Ui.Title(Loc.T("Drive")),
                    Ui.Note(Loc.T("Where the collector writes sessions, captures and kept recordings. On another drive MetricLens uses a MetricLens folder at its top and creates it locked, so only administrators can change it: the collector runs with full system rights, and no other program may slip other files into its way.")),
                    Ui.Row(null, _drive),
                    _folderState,
                    _moveOld)),
                Ui.Card(Ui.Stack(
                    Ui.Title(Loc.T("Automatic clean-up")),
                    Ui.Row(Loc.T("Delete sessions older than"), _keepDays, new TextBlock { Text = Loc.T("days, and the oldest while all sessions take more than"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, _maxMb, new TextBlock { Text = Loc.T("MB"), VerticalAlignment = VerticalAlignment.Center }),
                    Ui.Row(Loc.T("Delete captures older than"), _keepCaps, new TextBlock { Text = Loc.T("days (0 = never), and the oldest while all captures take more than"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, _maxCapMb, new TextBlock { Text = Loc.T("MB (0 = no limit)"), Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center }),
                    Ui.Note(Loc.T("Recordings you keep (Recordings page, right-click, Keep) are never deleted, so you can compare against them months later.")))));
            CheckFolder();

            // ---------- analysis (the viewer's own choices, saved at once) ----------
            AddAnalysisSection(owner.Workspace);
            // ---------- custom sensors (the viewer's own choice, saved at once) ----------
            AddSection("Custom sensors", CustomSensorsSection.Build(owner, _cat));

            // ---------- startup and tray (the viewer's own choices, saved at once like the update choice) ----------
            var vs = owner.Workspace.S;
            var startWin = Ui.Check(Loc.T("Start MetricLens when I sign in to Windows"));
            var startTray = Ui.Check(Loc.T("Start in the tray (only the icon, no window)"), 28);
            var minTray = Ui.Check(Loc.T("Minimize to the tray"));
            var closeTray = Ui.Check(Loc.T("Close to the tray (quit from the tray icon's menu)"));
            var startState = Ui.Status();
            startWin.IsChecked = vs.StartWithWindows;
            startTray.IsChecked = vs.StartInTray;
            startTray.IsEnabled = vs.StartWithWindows;
            minTray.IsChecked = vs.MinimizeToTray;
            closeTray.IsChecked = vs.CloseToTray;
            startTray.Click += (s, a) => { vs.StartInTray = startTray.IsChecked == true; vs.Save(); };
            minTray.Click += (s, a) => { vs.MinimizeToTray = minTray.IsChecked == true; vs.Save(); };
            closeTray.Click += (s, a) => { vs.CloseToTray = closeTray.IsChecked == true; vs.Save(); };
            // schtasks takes a moment: on a worker, and the box shows what Windows really has afterwards.
            startWin.Click += async (s, a) =>
            {
                bool want = startWin.IsChecked == true;
                startWin.IsEnabled = false;
                startState.Text = want ? Loc.T("Adding MetricLens to the startup tasks…") : Loc.T("Removing MetricLens from the startup tasks…");
                string why = await System.Threading.Tasks.Task.Run(() => want ? StartupTask.Enable() : StartupTask.Disable());
                startWin.IsEnabled = true;
                if (why == null) vs.StartWithWindows = want;
                vs.Save();
                startWin.IsChecked = vs.StartWithWindows;
                startTray.IsEnabled = vs.StartWithWindows;
                startState.Foreground = why == null ? Ui.Muted : Ui.Warn;
                startState.Text = why ?? (want ? Loc.T("MetricLens starts when you sign in") + (vs.StartInTray ? Loc.T(", in the tray.") : ".") : Loc.T("MetricLens no longer starts with Windows."));
            };
            AddSection("Overlay", ToolSettings.OverlayCard(vs));
            AddSection("Appearance", AppearanceSection.Build(owner));
            AddSection("Startup", Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("Startup and tray")),
                Ui.Note(Loc.F("The collector records from every start of Windows on its own; these choices are only about this window. MetricLens starts as administrator, so Windows starts it through a task in Task Scheduler (no UAC prompt), and only from a folder that only administrators can change, such as {0}. The tray icon is there while MetricLens runs: click it to open the window, right-click it to pause or resume recording or to quit.", ServiceControl.SafePlace)),
                startWin,
                startTray,
                minTray,
                closeTray,
                startState)));

            // ---------- updates ----------
            foreach (var t in new[] { Loc.T("Every day"), Loc.T("Every week"), Loc.T("Never") }) _upEvery.Items.Add(t);
            _upEvery.SelectedIndex = vs.UpdateCheck == "weekly" ? 1 : vs.UpdateCheck == "off" ? 2 : 0;
            _upEvery.SelectionChanged += (s, a) => { vs.UpdateCheck = new[] { "daily", "weekly", "off" }[Math.Max(0, _upEvery.SelectedIndex)]; vs.Save(); };
            _upCheck.Click += async (s, a) => { _upCheck.IsEnabled = false; await _up.CheckAsync(); _upCheck.IsEnabled = true; };
            _upInstall.Click += (s, a) => owner.InstallUpdate();
            _upPage.Click += (s, a) =>
            {
                // The page from the release JSON only when it is on GitHub; else the fixed repository's releases.
                string url = _up.Latest != null ? _up.Latest.PageUrl ?? "" : "";
                if (!url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) url = "https://github.com/" + MetricLens.Update.UpdateRelease.DefaultRepo + "/releases";
                Ui.OpenInExplorer(url);
            };
            _up.Changed += ShowUpdate;
            Unloaded += (s, a) => _up.Changed -= ShowUpdate;
            AddSection("Updates", Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("This version"), _upCheck, _upInstall, _upPage),
                Ui.Note(Loc.F("MetricLens {0}. An update downloads the release and checks its checksum, closes MetricLens, stops the collector for a few seconds (its file is closed properly), keeps the current version in {1}, and starts both again. Updates come from the releases of {2} on GitHub.", Updater.CurrentText, Updater.Backup, MetricLens.Update.UpdateRelease.DefaultRepo)),
                Ui.Row(Loc.T("Look for updates"), _upEvery),
                _upState)));
            ShowUpdate();

            var save = _save = Ui.Primary(Ui.Button(Loc.T("Save changes")));
            save.Click += (s, a) => Save();
            var bar = new DockPanel { Margin = new Thickness(18, 8, 18, 10) };
            var buttons = Ui.Buttons(save);
            buttons.Margin = new Thickness(0);
            DockPanel.SetDock(buttons, Dock.Right);
            bar.Children.Add(buttons);
            bar.Children.Add(_status);
            _status.VerticalAlignment = VerticalAlignment.Center;

            var barBox = new Border { Child = bar, Background = Ui.Br("#C0141416"), BorderBrush = Ui.Br("#2E2F36"), BorderThickness = new Thickness(0, 1, 0, 0) };
            SetDock(barBox, Dock.Bottom);
            Children.Add(barBox);
            // Ctrl+F: find any setting by its text.
            _finder = new SettingsSearch(_scroll, _page);
            SetDock(_finder, Dock.Top);
            Children.Add(_finder);
            Children.Add(_scroll);
            ShowEstimate();

            // Only while the page is shown: a hidden page must not keep asking Windows about the service.
            _timer.Tick += (s, a) => { ShowState(); ReloadCatalog(); };
            IsVisibleChanged += (s, a) => { if (IsVisible) { _timer.Start(); ShowState(); } else _timer.Stop(); };
            Unloaded += (s, a) => _timer.Stop();
            ShowState();
        }

        // When a run counts as at a limit (the shaded bands on the Compare page and "At limit" in its results). Saved for
        // this user at once (Enter or leaving a box), like the startup choices; the open runs are worked out again.
        void AddAnalysisSection(Workspace ws)
        {
            var cur = ws.S.Limits;
            var cpu = Ui.Number(56);
            var gpu = Ui.Number(56);
            var hot = Ui.Number(56);
            var flags = Ui.Check(Loc.T("Use limit flags where the recording has them (HWiNFO's Thermal Throttling, Power Limit Exceeded, Performance Limit and the like)"));
            var temps = Ui.Check(Loc.T("Count CPU and GPU temperatures at or above these values as a thermal limit"));
            var state = Ui.Status();
            cpu.Text = cur.CpuTemp.ToString("0.#", CultureInfo.CurrentCulture);
            gpu.Text = cur.GpuTemp.ToString("0.#", CultureInfo.CurrentCulture);
            hot.Text = cur.GpuHotSpot.ToString("0.#", CultureInfo.CurrentCulture);
            flags.IsChecked = cur.UseFlags;
            temps.IsChecked = cur.UseTemperatures;
            Func<TextBox, double, double> read = (box, old) =>
            {
                double v;
                string t = box.Text.Trim();
                if ((double.TryParse(t, NumberStyles.Float, CultureInfo.CurrentCulture, out v) || double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) && LimitSettings.ValidTemp(v)) return v;
                box.Text = old.ToString("0.#", CultureInfo.CurrentCulture);
                state.Foreground = Ui.Warn;
                state.Text = Loc.F("Temperatures from 30 to 150 °C. '{0}' was not taken.", t);
                return old;
            };
            Action apply = () =>
            {
                var now = ws.S.Limits;
                var next = now.Clone();
                state.Foreground = Ui.Muted;
                state.Text = "";
                next.CpuTemp = read(cpu, now.CpuTemp);
                next.GpuTemp = read(gpu, now.GpuTemp);
                next.GpuHotSpot = read(hot, now.GpuHotSpot);
                next.UseFlags = flags.IsChecked == true;
                next.UseTemperatures = temps.IsChecked == true;
                if (next.Key == now.Key) return;
                ws.SetLimits(next);
                if (state.Text.Length == 0) state.Text = Loc.T("Saved. The open runs show the new limit bands.");
            };
            foreach (var box in new[] { cpu, gpu, hot })
            {
                box.KeyDown += (s, a) => { if (a.Key == System.Windows.Input.Key.Enter) apply(); };
                box.LostKeyboardFocus += (s, a) => apply();
            }
            flags.Click += (s, a) => apply();
            temps.Click += (s, a) => apply();
            Func<string, TextBlock> unit = t => new TextBlock { Text = t, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center };
            AddSection("Analysis", Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("Thermal, power and current limits")),
                Ui.Note(Loc.T("The Compare page shades the stretches where a run was held back by a limit (red: thermal, amber: power, current or other) and shows the time at a limit in each run's results. LibreHardwareMonitor gives no throttle flags of its own, so MetricLens recordings use the temperatures below; HWiNFO logs also have limit flags.")),
                flags,
                temps,
                Ui.Row(Loc.T("CPU at or above"), cpu, unit(Loc.T("°C (most CPUs throttle from 95 to 105 °C)"))),
                Ui.Row(Loc.T("GPU at or above"), gpu, unit(Loc.T("°C (NVIDIA GPUs lower their clocks from about 83 °C)"))),
                Ui.Row(Loc.T("GPU hot spot or memory junction at or above"), hot, unit("°C")),
                state,
                Ui.Section(Loc.T("Visible range table")),
                Ui.Note(Loc.T("The table under the graphs (Table button) shows Min, the 1st percentile (P1), Avg, the 99th percentile (P99) and Max over the time shown, and the time above a value you set under each graph's title in the table (95 °C for temperatures at first; any unit can have one). Right-click the table or the results, or use Copy in the toolbar, to copy them as text or Markdown or save them as CSV.")))));
        }

        void ShowUpdate()
        {
            _upState.Text = _up.Status;
            var u = _up.Latest;
            _upInstall.IsEnabled = u != null && u.Newer && u.AssetUrl.Length > 0;
            _upState.Foreground = _upInstall.IsEnabled ? Ui.Good : Ui.Muted;
        }

        // "About 40 MB a day for 120 sensors": a sample line is roughly the time plus ~6 characters per sensor.
        void ShowEstimate()
        {
            int ms;
            if (!int.TryParse(_interval.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ms) || ms < 250) { _estimate.Text = ""; return; }
            int cols = _cat != null && _cat.Sensors.Count > 0 ? _cat.Sensors.Count(x => _s.IsRecorded(x) && HardwareTicked(x)) : 100;
            double perDay = CollectorSettings.EstimateBytesPerDay(cols, ms);
            string size = perDay >= 1024 * 1024 * 1024 ? (perDay / 1024 / 1024 / 1024).ToString("0.0") + " GB" : (perDay / 1024 / 1024).ToString("0") + " MB";
            _estimate.Text = Loc.F("About {0} a day of recordings for {1} sensors", size, cols) + (_cat == null ? Loc.T(" (estimate; the sensor list is not known yet)") : "") + "."
                + (_s.RecordFrames ? Loc.F(" Frame times add about {0} MB per hour of a game at 144 FPS (counted with the captures).", (CollectorSettings.EstimateFrameBytesPerHour(144) / 1024 / 1024)) : "");
        }

        bool CheckFolder()
        {
            string value = _drive.Value;
            string target = value.Length == 0 ? Paths.Root : value;
            bool changed = !Paths.SameFolder(target, _folderAtStart);
            string why = "";
            bool ok = value.Length == 0 || CollectorSettings.CheckRecordingsFolder(value, out why);
            _folderState.Text = !ok ? why : changed ? Loc.F("New recordings go to {0} once you save.", target) : Loc.F("Recordings are kept in {0}.", target);
            _folderState.Foreground = ok ? Ui.Muted : Ui.Bad;
            _moveOld.Visibility = ok && changed ? Visibility.Visible : Visibility.Collapsed;
            return ok;
        }

        // Whether the sensor's hardware is ticked under "Hardware to read" right now (saved or not).
        bool HardwareTicked(SensorInfo x)
        {
            string t = x.HardwareType ?? "";
            string key = t == "Cpu" ? "Cpu" : t.StartsWith("Gpu") ? "Gpu" : t == "Memory" ? "Memory" : t == "Battery" ? "Battery"
                : t == "Motherboard" || t == "SuperIO" || t == "EmbeddedController" ? "Motherboard" : t == "Storage" ? "Storage"
                : t == "Network" ? "Network" : t == "Cooler" ? "Controller" : t == "Psu" ? "Psu" : "";
            CheckBox cb;
            return key.Length == 0 || !_hw.TryGetValue(key, out cb) || cb.IsChecked == true;
        }

        bool GetHw(string key) { return (bool)typeof(CollectorSettings).GetProperty(key).GetValue(_s); }
        void SetHw(string key, bool v) { typeof(CollectorSettings).GetProperty(key).SetValue(_s, v); }

        // Through Explorer, never ShellExecute (Ui.OpenInExplorer): a file is shown selected in its folder.
        static void Shell(string path) { Ui.OpenInExplorer(path); }

        static DateTime CatalogTime()
        {
            try { return File.Exists(Paths.Catalog) ? File.GetLastWriteTimeUtc(Paths.Catalog) : DateTime.MinValue; } catch { return DateTime.MinValue; }
        }

        // The collector writes a fresh sensor list when the page asks for it (and every 10 minutes): show it once it is
        // there, keeping the choices not saved yet.
        bool _catRefreshed;

        void ReloadCatalog()
        {
            // Once: the fresh list this page asked for. Later rewrites (every 10 minutes) would fold the list while you edit.
            if (_catRefreshed) return;
            var t = CatalogTime();
            if (t == _catTime) return;
            _catRefreshed = true;
            _catTime = t;
            var c = SensorCatalog.Load();
            if (c == null) return;
            _cat = c;
            FillTypes();
            FillTree();
            ShowEstimate();
        }

        bool _stateBusy;

        // sc.exe and the registry are asked on a worker thread, so the window never waits for them. Called by a timer
        // (async void): a failure shows in the state line instead of ending MetricLens.
        async void ShowState()
        {
            try { await ShowStateCore(); }
            catch (Exception ex)
            {
                Log.Warn("Collector state: " + ex.Message);
                _state.Text = Loc.F("The collector's state could not be read: {0}", ex.Message);
                _state.Foreground = Ui.Warn;
            }
        }

        async System.Threading.Tasks.Task ShowStateCore()
        {
            if (_stateBusy) return;
            _stateBusy = true;
            string svc;
            bool pawn;
            try
            {
                var r = await System.Threading.Tasks.Task.Run(() => Tuple.Create(ServiceControl.State(), PawnIo.IsInstalled()));
                svc = r.Item1;
                pawn = r.Item2;
            }
            finally { _stateBusy = false; }
            var st = CollectorState.Load();
            bool alive = st != null && st.IsAlive();
            _state.Text = svc == "not installed"
                ? (alive ? Loc.T("Collecting (started by hand, not as a service).") : Loc.T("The collector service is not installed."))
                : (alive ? Loc.F("Service: {0}, collecting.", Loc.Of(svc)) : Loc.F("Service: {0}.", Loc.Of(svc)));
            _state.Foreground = alive ? Ui.Good : svc == "not installed" ? Ui.Warn : Ui.Muted;
            _stateMore.Text = alive
                ? Loc.F("{0} sensors every {1} ms", st.Columns, st.IntervalMs) + (string.IsNullOrEmpty(st.SessionPath) ? Loc.T("; no session file open") : Loc.F(", {0} samples in {1}", st.SessionSamples, Path.GetFileName(st.SessionPath)))
                    + (st.CaptureName.Length > 0 ? Loc.F(". Capturing: {0}", st.CaptureName) : "") + "." + (st.Message.Length > 0 ? "\n" + st.Message : "")
                : _cat == null ? Loc.T("Once the collector has run, its sensors are listed below.") : "";
            // The version comes from Windows' program list, so it is read only when the state changes.
            if (_pawnShown != pawn)
            {
                _pawnShown = pawn;
                _pawn.Text = PawnIo.Describe();
                _pawn.Foreground = pawn ? Ui.Good : Ui.Warn;
                _pawnInstall.Visibility = pawn ? Visibility.Collapsed : Visibility.Visible;
            }
            _install.IsEnabled = svc == "not installed";
            _remove.IsEnabled = svc != "not installed" && svc != "unknown";
            _start.IsEnabled = svc == "stopped";
            _stop.IsEnabled = svc == "running";
        }

        // The service runs as SYSTEM: it is installed only from a program folder only administrators can change.
        async void Install()
        {
            _install.IsEnabled = false;
            try
            {
                _status.Text = Loc.T("Checking the program folder…");
                string problem = await Task.Run(() => ServiceControl.FolderProblem());
                if (problem != null)
                {
                    _status.Text = Loc.T("The service was not installed: MetricLens is in a folder other users can change.");
                    MessageBox.Show(Window.GetWindow(this), ServiceControl.FolderAdvice(problem), Loc.T("Install service"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (!File.Exists(Paths.Settings)) Save();
                _status.Text = Loc.T("Installing the collector service…");
                _status.Text = await Task.Run(() => ServiceControl.Install());
            }
            catch (Exception ex) { _status.Text = Loc.F("The service was not installed: {0}", ex.Message); }
            finally { ShowState(); }
        }

        // ---------- sensors ----------

        IEnumerable<string> KnownTypes()
        {
            var types = new List<string>(CollectorSettings.DefaultTypes()) { "Voltage", "Current", "Frequency", "Data", "SmallData", "Throughput", "Factor", "Energy" };
            if (_cat != null) types.AddRange(_cat.Sensors.Select(x => x.Type));
            return types.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(Units.Rank);
        }

        void FillTypes()
        {
            _types.Children.Clear();
            foreach (var t in KnownTypes())
            {
                string type = t;
                var cb = Ui.Check(Units.GroupTitle(type, Units.ForType(type)));
                cb.Margin = new Thickness(0, 4, 18, 4);
                cb.IsChecked = _s.AutoTypes.Contains(type, StringComparer.OrdinalIgnoreCase);
                cb.Click += (s, a) =>
                {
                    _s.AutoTypes.RemoveAll(x => string.Equals(x, type, StringComparison.OrdinalIgnoreCase));
                    if (cb.IsChecked == true) _s.AutoTypes.Add(type);
                    FillTree();
                    ShowEstimate();
                };
                _types.Children.Add(cb);
            }
        }

        void FillTree()
        {
            _tree.Items.Clear();
            if (_cat == null || _cat.Sensors.Count == 0)
            {
                _tree.Items.Add(new TreeViewItem { Header = new TextBlock { Text = Loc.T("No sensor list yet: install or start the collector, then open this window again."), Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap } });
                _count.Text = "";
                return;
            }
            string q = (_search.Text ?? "").Trim();
            int on = _cat.Sensors.Count(_s.IsRecorded);
            _count.Text = Loc.F("{0} of {1} sensors are recorded (list from {2}).", on, _cat.Sensors.Count, _cat.Updated.ToString("g", CultureInfo.CurrentCulture));
            var list = _cat.Sensors.Where(x => q.Length == 0 || x.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || x.Hardware.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || x.Type.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            foreach (var hw in list.GroupBy(x => x.Hardware))
            {
                var hn = new TreeViewItem { Header = new TextBlock { Text = hw.Key.Length > 0 ? hw.Key : Loc.T("Computed"), FontWeight = FontWeights.SemiBold }, IsExpanded = q.Length > 0 };
                foreach (var type in hw.GroupBy(x => x.Type).OrderBy(g => Units.Rank(g.Key)))
                {
                    var tn = new TreeViewItem { Header = new TextBlock { Text = Units.GroupTitle(type.Key, Units.ForType(type.Key)), Foreground = Ui.Muted }, IsExpanded = q.Length > 0 };
                    foreach (var sensor in type)
                    {
                        var si = sensor;
                        var cb = new CheckBox
                        {
                            Content = si.Name + (si.Value.HasValue ? "   " + Ui.Num(si.Value.Value) + (si.Unit.Length > 0 ? " " + si.Unit : "") : ""),
                            IsChecked = _s.IsRecorded(si),
                            ToolTip = si.Id
                        };
                        cb.Click += (s, a) =>
                        {
                            _s.SetRecorded(si, cb.IsChecked == true);
                            _count.Text = Loc.F("{0} of {1} sensors are recorded.", _cat.Sensors.Count(_s.IsRecorded), _cat.Sensors.Count);
                            ShowEstimate();
                        };
                        tn.Items.Add(new TreeViewItem { Header = cb });
                    }
                    hn.Items.Add(tn);
                }
                _tree.Items.Add(hn);
            }
        }

        // ---------- benchmarks ----------

        static string RulesText(IEnumerable<BenchmarkRule> rules)
        {
            return string.Join(Environment.NewLine, rules.Select(r => (r.Enabled ? "" : "# ") + r.Name + " = " + string.Join(", ", r.Processes)));
        }

        static List<BenchmarkRule> ParseRules(string text, out string error)
        {
            error = "";
            var list = new List<BenchmarkRule>();
            int n = 0;
            foreach (var raw in (text ?? "").Split('\n'))
            {
                n++;
                string line = raw.Trim();
                if (line.Length == 0) continue;
                bool on = true;
                if (line.StartsWith("#")) { on = false; line = line.TrimStart('#').Trim(); }
                int eq = line.IndexOf('=');
                if (eq <= 0) { if (on) error = Loc.F("Line {0} has no '=': write Name = process, process.", n); continue; }
                string name = line.Substring(0, eq).Trim();
                var procs = line.Substring(eq + 1).Split(',').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
                if (procs.Count == 0) { if (on) error = Loc.F("Line {0} names no process.", n); continue; }
                list.Add(new BenchmarkRule { Name = name, Processes = procs, Enabled = on });
            }
            return list;
        }

        // ---------- hardware errors, games, RogControl and alerts ----------

        static TextBox MultiLine(double height)
        {
            return new TextBox { AcceptsReturn = true, Height = height, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new System.Windows.Media.FontFamily("Consolas"), TextWrapping = TextWrapping.NoWrap };
        }

        static string Lines(IEnumerable<string> list) { return string.Join(Environment.NewLine, list ?? Enumerable.Empty<string>()); }

        static List<string> ParseLines(string text)
        {
            return (text ?? "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0 && !x.StartsWith("#")).ToList();
        }

        UIElement WheaCard()
        {
            _whea.IsChecked = _s.WatchWhea;
            return Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("Hardware errors")),
                Ui.Note(Loc.T("Windows logs corrected and fatal hardware errors (WHEA-Logger in the System event log): a CPU core or cache, memory or PCI Express that needed correcting. They are an early sign of an unstable overclock or undervolt (curve optimizer), memory timings or failing hardware. The collector marks each one in red on the graphs at the moment it was logged, and the Compare page and the Recordings cards count them.")),
                _whea));
        }

        UIElement GamesCard()
        {
            _gamesOn.IsChecked = _s.CaptureGames;
            _gameLoad.Text = _s.GameGpuLoad.ToString(CultureInfo.InvariantCulture);
            _gameSec.Text = _s.GameSeconds.ToString(CultureInfo.InvariantCulture);
            _gameIdle.Text = _s.GameIdleSeconds.ToString(CultureInfo.InvariantCulture);
            _gameList.Text = RulesText(_s.Games);
            _gameFolders.Text = Lines(_s.GameFolders);
            _gameIgnore.Text = Lines(_s.GameIgnore);
            _rog.IsChecked = _s.ReadRogControl;
            return Ui.Stack(
                Ui.Card(Ui.Stack(
                    Ui.Title(Loc.T("Game captures")),
                    Ui.Note(Loc.T("Games are captured like benchmarks, with the time before and after above, and named by their folder (steamapps\\common\\Cyberpunk 2077 gives \"Cyberpunk 2077\"). A program from one of the game folders below counts as a game when it started shortly before the GPU got busy and the GPU stays busy for a while, and its capture ends when the GPU idles; a game listed by name counts as soon as it runs and ends when it closes. The collector is a service: it sees which programs run, not which window is in front, so a game left open in the background is captured while it keeps the GPU busy.")),
                    _gamesOn,
                    Ui.Row(Loc.T("A program from a game folder is a game when the GPU load stays at or above"), _gameLoad, new TextBlock { Text = Loc.T("% for"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, _gameSec, new TextBlock { Text = "s", VerticalAlignment = VerticalAlignment.Center }),
                    Ui.Row(Loc.T("Such a game's capture ends when the GPU load stays below that for"), _gameIdle, new TextBlock { Text = Loc.T("s (or when it closes)"), VerticalAlignment = VerticalAlignment.Center }),
                    Ui.Section(Loc.T("Games by name")),
                    Ui.Note(Loc.T("Games anywhere on the PC, one per line like the benchmark programs: Name = process, process (for example Minecraft = javaw). A line starting with # is off.")),
                    _gameList,
                    Ui.Advanced(Ui.Stack(
                        Ui.Section(Loc.T("Game folders")),
                        Ui.Note(Loc.T("One per line. A part of a path (\\steamapps\\common\\) matches anywhere; a full folder (D:\\Games\\) matches programs inside it. The folder right after it names the game.")),
                        _gameFolders,
                        Ui.Section(Loc.T("Not games")),
                        Ui.Note(Loc.T("Programs in game folders that are not the game: launchers, crash reporters, anti-cheat, installers. One name per line, * matches any text.")),
                        _gameIgnore), Loc.T("Game folders and exceptions")))),
                Ui.Card(Ui.Stack(
                    Ui.Title(Loc.T("RogControl")),
                    Ui.Note(Loc.F("RogControl can publish its current settings in {0}. When a capture starts and that file was updated in the last {1} minutes, its profile, power and fan modes, GPU mode and curve optimizer are written into the capture and shown under the run on the Compare page and on the Recordings cards. The file is only read when nobody but administrators can change it.", RogControlState.DefaultPath, RogControlState.MaxAge.TotalMinutes.ToString("0"))),
                    _rog)));
        }

        UIElement AlertsCard()
        {
            _notify.IsChecked = _owner.Workspace.S.Notifications;
            var vs = _owner.Workspace.S;
            // A viewer choice: saved at once, like Startup.
            _notify.Click += (o, a) => { vs.Notifications = _notify.IsChecked == true; vs.Save(); };
            _alertsEd = new AlertsEditor(_s.Alerts, _cat, _s);
            return Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("Alert rules")),
                Ui.Note(Loc.T("The collector checks these at every poll. When a value stays past its threshold for the time given, it writes an alert into the recording (an orange line on the graphs) and MetricLens shows a notification from its tray icon. A rule fires again only after its 'again after' time. \"Hardware error (WHEA)\" fires on every hardware error Windows logs. CPU and GPU entries find the right sensor on any PC; other sensors must be recorded to be watched.")),
                _alertsEd,
                Ui.Section(Loc.T("Notifications")),
                _notify));
        }

        // The values of the cards above into _s; false with a message when one cannot be used.
        bool ReadExtras(out string error)
        {
            error = "";
            int load, sec;
            if (!Int(_gameLoad, 1, 100, out load)) { error = Loc.T("The GPU load for games must be 1 to 100 %."); return false; }
            if (!Int(_gameSec, 0, 3600, out sec)) { error = Loc.T("The time for games must be 0 to 3600 s."); return false; }
            int idle;
            if (!Int(_gameIdle, 5, 3600, out idle)) { error = Loc.T("The idle time that ends a game's capture must be 5 to 3600 s."); return false; }
            var games = ParseRules(_gameList.Text, out error);
            if (error.Length > 0) { error = Loc.F("Games by name: {0}", error); return false; }
            List<AlertRule> alerts = null;
            if (_alertsEd != null && !_alertsEd.TryRead(out alerts, out error)) return false;
            if (alerts != null) _s.Alerts = alerts;
            _s.WatchWhea = _whea.IsChecked == true;
            _s.CaptureGames = _gamesOn.IsChecked == true;
            _s.GameGpuLoad = load;
            _s.GameSeconds = sec;
            _s.GameIdleSeconds = idle;
            _s.Games = games;
            _s.GameFolders = ParseLines(_gameFolders.Text);
            _s.GameIgnore = ParseLines(_gameIgnore.Text);
            _s.ReadRogControl = _rog.IsChecked == true;
            return true;
        }

        // ---------- save ----------

        static bool Int(TextBox b, int lo, int hi, out int v)
        {
            return int.TryParse(b.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= lo && v <= hi;
        }

        async void Save()
        {
            int interval, flush, pre, post, min, days, mb, caps, capMb;
            if (!Int(_interval, 250, 60000, out interval)) { _status.Text = Loc.T("The interval must be 250 to 60000 ms."); return; }
            if (!Int(_flush, 0, 300, out flush)) { _status.Text = Loc.T("'Force to disk' must be 0 to 300 s."); return; }
            if (!Int(_pre, 0, 1800, out pre) || !Int(_post, 0, 1800, out post)) { _status.Text = Loc.T("Time before and after must be 0 to 1800 s."); return; }
            if (!Int(_min, 0, 3600, out min)) { _status.Text = Loc.T("The shortest run must be 0 to 3600 s."); return; }
            if (!Int(_keepDays, 1, 3650, out days) || !Int(_maxMb, 50, 1048576, out mb) || !Int(_keepCaps, 0, 3650, out caps) || !Int(_maxCapMb, 0, 1048576, out capMb)) { _status.Text = Loc.T("Check the numbers under 'Automatic clean-up'."); return; }
            string err;
            var rules = ParseRules(_rules.Text, out err);
            if (err.Length > 0) { _status.Text = err; return; }
            if (!ReadExtras(out err)) { _status.Text = err; return; }

            _s.IntervalMs = interval;
            _s.FlushToDiskSeconds = flush;
            foreach (var kv in _hw) SetHw(kv.Key, kv.Value.IsChecked == true);
            _s.Derived = _derived.IsChecked == true;
            _s.AutoCapture = _auto.IsChecked == true;
            _s.RecordFrames = _frames.IsChecked == true;
            _s.PreRollSeconds = pre;
            _s.PostRollSeconds = post;
            _s.MinBenchmarkSeconds = min;
            _s.Benchmarks = rules;
            _s.KeepSessionsDays = days;
            _s.MaxSessionsMB = mb;
            _s.KeepCapturesDays = caps;
            _s.MaxCapturesMB = capMb;
            if (!CheckFolder()) { _status.Text = Loc.F("Choose another drive for the recordings: {0}", _folderState.Text); return; }
            string folder = _drive.Value;
            string oldBase = Paths.RecordingsBase(_s);
            string newBase = folder.Length == 0 ? Paths.Root : folder;
            bool changed = !Paths.SameFolder(oldBase, newBase);
            bool move = changed && _moveOld.IsChecked == true;
            _save.IsEnabled = false;
            try
            {
                // The new folder is created (locked) and checked before anything is saved or moved into it.
                if (changed && folder.Length > 0)
                {
                    _status.Text = Loc.F("Preparing {0}…", newBase);
                    string why = await System.Threading.Tasks.Task.Run(() => RecordingsFolder.Prepare(newBase));
                    if (why != null) { _status.Text = Loc.F("Not saved: {0}", why); return; }
                }
                _s.RecordingsFolder = folder;
                // The old folder is remembered (newest last), so whatever stays there is still listed, and cleaned up if
                // MetricLens made it.
                if (changed && !Paths.SameFolder(oldBase, Paths.Root))
                {
                    _s.OldRecordingsFolders.RemoveAll(x => Paths.SameFolder(x, newBase) || Paths.SameFolder(x, oldBase));
                    _s.OldRecordingsFolders.Add(oldBase);
                }
                _s.Save();
                _folderAtStart = newBase;
                CheckFolder();
                bool running = await System.Threading.Tasks.Task.Run(() => ServiceControl.State() == "running");
                _status.Text = Loc.T("Saved. The collector uses the new settings within a poll") + (running ? "." : Loc.T(" once it runs."));
                // Moving deletes the originals: only from a folder no user can change (the standard one, or one
                // MetricLens made); recordings in any other folder stay there and are still listed.
                if (move && !Paths.SameFolder(oldBase, Paths.Root) && RecordingsFolder.Check(oldBase) != null)
                {
                    move = false;
                    _status.Text += Loc.F(" The recordings in {0} stay there (that folder is not protected) and are still listed.", oldBase);
                }
                if (move)
                {
                    // The files the collector is writing stay where they are; it starts new ones in the new folder.
                    var st = CollectorState.Load();
                    var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (st != null && st.IsAlive()) { skip.Add(st.SessionPath ?? ""); skip.Add(st.CapturePath ?? ""); }
                    string error;
                    _status.Text += Loc.T(" Moving the recordings…");
                    // The window stays open until the move ends: closing it halfway would leave half-copied files on
                    // another drive.
                    _owner.Workspace.BeginBusy(Loc.F("moving the recordings to {0}", newBase));
                    Tuple<int, string> r;
                    var pairs = new List<KeyValuePair<string, string>>();
                    try { r = await System.Threading.Tasks.Task.Run(() => { string e; int n = Library.MoveAll(oldBase, newBase, skip, out e, pairs); return Tuple.Create(n, e); }); }
                    finally
                    {
                        // Open runs follow their files, so they are not opened twice and a delete finds them.
                        foreach (var kv in pairs) _owner.Workspace.Moved(kv.Key, kv.Value);
                        _owner.Workspace.EndBusy();
                    }
                    int moved = r.Item1;
                    error = r.Item2;
                    _status.Text = _status.Text.Replace(Loc.T(" Moving the recordings…"), "");
                    _status.Text += Loc.F(" Moved {0} recordings to {1}.{2}", moved, newBase, (string.IsNullOrEmpty(error) ? "" : " " + error));
                }
            }
            catch (UnauthorizedAccessException) { _status.Text = Loc.T("Not saved: MetricLens needs to run as administrator to change the collector's settings."); }
            catch (Exception ex) { _status.Text = Loc.F("Not saved: {0}", ex.Message); }
            finally { _save.IsEnabled = true; }
        }
    }
}
