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
    // The pages of the Collector and Settings places, one stack of cards for each tab (Views/Places.cs shows them). What the
    // recording service does is saved to %ProgramData%\MetricLens\settings.json by the changes bar (PendingBar): the
    // collector picks it up at its next poll (a new session file starts when the recorded sensors change). What only
    // concerns the window (theme, startup, overlay, limits, custom sensors) is saved for this user at once.
    public sealed class SettingsPage
    {
        // The choices made so far. Most are read from their controls (ReadInto); the sensor list changes them directly.
        readonly CollectorSettings _s;
        // What is saved, read back through the same controls, so only real changes count as one.
        CollectorSettings _clean;
        SensorCatalog _cat = SensorCatalog.Load();
        DateTime _catTime = CatalogTime();
        readonly TextBlock _state = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        readonly TextBlock _stateMore = Ui.Status();
        readonly Button _install = Ui.Button(Loc.T("Install service"));
        readonly Button _remove = Ui.Danger(Ui.Button(Loc.T("Remove service")));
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

        readonly Button _recommend = Ui.Button(Loc.T("Use recommended"), Loc.T("Records what a new installation records."));
        readonly TextBlock _recommendState = Ui.Status();

        // Games, RogControl, hardware errors and alerts.
        readonly CheckBox _gamesOn = Ui.Check(Loc.T("Save a capture when a game is played"));
        readonly CheckBox _gameByLoad = Ui.Check(Loc.T("Notice other games by their load"));
        readonly StackPanel _foundGames = new StackPanel();
        readonly TextBox _gameLoad = Ui.Number(), _gameCpu = Ui.Number(), _gameSec = Ui.Number(), _gameIdle = Ui.Number();
        readonly TextBox _gameList = MultiLine(110), _gameFolders = MultiLine(150), _gameIgnore = MultiLine(150);
        readonly CheckBox _rog = Ui.Check(Loc.T("Add RogControl's settings to each capture"));
        readonly CheckBox _whea = Ui.Check(Loc.T("Watch for hardware errors (WHEA) and mark them in the recordings"));
        readonly CheckBox _notify = Ui.Check(Loc.T("Show a Windows notification for new alerts and hardware errors"));
        AlertsEditor _alertsEd;

        readonly TextBox _keepDays = Ui.Number(), _maxMb = Ui.Number(80), _keepCaps = Ui.Number(), _maxCapMb = Ui.Number(80);
                readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        static readonly string[] Hardware = { "Cpu", "Gpu", "Memory", "Battery", "Motherboard", "Storage", "Network", "Controller", "Psu" };
        static readonly string[] HardwareNames = { Loc.K("CPU"), Loc.K("GPU"), Loc.K("Memory"), Loc.K("Battery"), Loc.K("Motherboard (Super I/O)"), Loc.K("Drives"), Loc.K("Network"), Loc.K("Fan controllers"), Loc.K("Power supply") };

        readonly Updater _up;
        readonly TextBlock _upState = Ui.Status();
        readonly Button _upCheck = Ui.Button(Loc.T("Check now"));
        readonly Button _upInstall = Ui.Button(Loc.T("Install update"));
        readonly Button _upPage = Ui.Button(Loc.T("Release page"));
        readonly ComboBox _upEvery = new ComboBox { MinWidth = 130 };

        // The cards of each tab, by the tab's key.
        public readonly Dictionary<string, StackPanel> Pages = new Dictionary<string, StackPanel>();
        readonly MainWindow _owner;
        DrivePicker _drive;
        readonly CheckBox _moveOld = Ui.Check(Loc.T("Move the recordings that are already there to the new folder"));
        readonly TextBlock _folderState = Ui.Status();
        string _folderAtStart;

        // Adds cards to a tab, below those it has.
        void Add(string tab, params UIElement[] cards)
        {
            StackPanel page;
            if (!Pages.TryGetValue(tab, out page))
            {
                Pages[tab] = page = new StackPanel();
                // Only while one of the pages is shown: hidden pages must not keep asking Windows about the service.
                page.IsVisibleChanged += (s, a) =>
                {
                    if (!Pages.Values.Any(p => p.IsVisible)) { _timer.Stop(); return; }
                    if (!_timer.IsEnabled) { _timer.Start(); ShowState(); }
                };
            }
            foreach (var c in cards) page.Children.Add(c);
        }

        // A message in the window's status line.
        void Say(string text) { _owner.Workspace.Say(text); }

        // Before the window or these pages are made again: nothing may keep them in memory.
        public void Retire()
        {
            _timer.Stop();
            _up.Changed -= ShowUpdate;
        }

        static TextBlock Text(string t, bool muted = false)
        {
            return new TextBlock { Text = t, Foreground = muted ? Ui.Muted : Ui.Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        }

        // draft: choices not saved yet, carried over from the window before it was made again for a new look.
        public SettingsPage(MainWindow owner, CollectorSettings draft = null)
        {
            var saved = CollectorSettings.Load();
            _s = draft ?? saved;
            _up = owner.Updater;
            _owner = owner;
            // The sensor list in this page should show the sensors as they are now: ask the collector for a fresh one.
            try { CollectorCommand.Send(CollectorCommand.RefreshCatalog, ""); } catch { }

            // ---------- Collector, Status ----------
            var setup = Ui.Button(Loc.T("Run setup"), Loc.T("The first-start setup again: PawnIO, the collector service, the folder and how long recordings are kept."));
            setup.Click += (s, a) => owner.RunSetup("Collector");
            _install.Click += (s, a) => Install();
            _remove.Click += (s, a) =>
            {
                if (MessageBox.Show(_owner, Loc.T("Remove the collector service? Nothing is recorded until you install it again. Recordings are kept."), Loc.T("Remove service"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                Say(ServiceControl.Uninstall());
                ShowState();
            };
            _start.Click += (s, a) => { Say(ServiceControl.Start()); ShowState(); };
            _stop.Click += (s, a) => { Say(ServiceControl.Stop()); ShowState(); };
            _pawnInstall.Click += async (s, a) =>
            {
                _pawnInstall.IsEnabled = false;
                try { await App.InstallPawnIo(owner, m => ShowState()); }
                // Not installed (no network, winget missing): it can be tried again.
                finally { _pawnInstall.IsEnabled = true; }
            };
            Add("Collector",
                Ui.Card(Ui.Stack(
                    Ui.Title(Loc.T("Recording service"), setup),
                    Ui.Note(Loc.T("The collector is a Windows service that records from every start of Windows, before anyone signs in.")),
                    _state, _stateMore,
                    Ui.Buttons(_start, _stop, _install, _remove),
                    Ui.More(Loc.T("The collector writes every poll to a session file at once, so a crash or power loss loses at most the last couple of seconds. The next start marks such a file as ended unexpectedly.")))),
                Ui.Card(Ui.Stack(
                    Ui.Title(Loc.T("PawnIO driver")),
                    Ui.Note(Loc.T("Needed for CPU temperatures, core clocks, CPU power, and the motherboard's fans and voltages.")),
                    _pawn,
                    Ui.Buttons(_pawnInstall),
                    Ui.More(Loc.T("LibreHardwareMonitor reads the CPU's registers and the motherboard's sensor chip through PawnIO, the driver RogControl uses too. GPU, load, battery and drive sensors do not need it. Both programs can run at the same time.")))));

            // ---------- Collector, Recorded sensors ----------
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
            _customRow.Children.Add(Ui.Row(Loc.T("Every"), _interval, Text(Loc.T("ms (250 to 60000)"), true)));
            _customRow.Visibility = preset < 0 ? Visibility.Visible : Visibility.Collapsed;
            _flush.Text = _s.FlushToDiskSeconds.ToString(CultureInfo.InvariantCulture);
            var hw = new WrapPanel();
            for (int i = 0; i < Hardware.Length; i++)
            {
                var cb = Ui.Tick(Loc.Of(HardwareNames[i]));
                cb.IsChecked = GetHw(Hardware[i]);
                cb.Click += (s2, a2) => ShowEstimate();
                _hw[Hardware[i]] = cb;
                hw.Children.Add(cb);
            }
            _derived.IsChecked = _s.Derived;
            _search.ToolTip = Loc.T("Filter by name, hardware or type");
            _search.TextChanged += (s, a) => FillTree();
            _recommend.Click += (s, a) => RecordRecommended();
            _derived.Click += (s, a) => ShowRecommendedState();
            Add("Recorded sensors",
                Ui.Card(Ui.Stack(
                    Ui.Title(Loc.T("Recommended sensors"), _recommend),
                    Ui.Note(Loc.T("CPU, GPU, memory and battery: temperatures, clocks, loads, power, fans and levels, for every core. Below you can choose your own.")),
                    _recommendState,
                    Ui.Note(Loc.T("The graphs show fewer lines than are recorded: choose them in Compare, Shown sensors.")))),
                Ui.Card(Ui.Stack(
                    Ui.Title(Loc.T("How often")),
                    Ui.Note(Loc.T("Shorter intervals catch short spikes; longer ones cost less CPU time and disk space.")),
                    Ui.Segmented("poll", _light, _normal, _detailed, _custom),
                    _customRow,
                    _estimate,
                    Ui.Advanced(Ui.Stack(
                        Ui.Row(Loc.T("Force to disk every"), _flush, Text(Loc.T("s (0 = after every sample)"), true)),
                        Ui.Note(Loc.T("Every sample is handed to Windows at once, which survives a crash of the collector. Forcing the file to the disk also survives a crash of Windows or a power loss, at the cost of a small write."))),
                        Loc.T("Crash safety")))),
                Ui.Card(Ui.Stack(
                    Ui.Title(Loc.T("Hardware to read")),
                    Ui.Note(Loc.T("Each kind costs a little time at every reading. Motherboard and drive sensors are the slowest.")),
                    hw,
                    _derived)),
                Ui.Card(Ui.Stack(
                    Ui.Title(Loc.T("Sensors to record")),
                    Ui.Note(Loc.T("Sensors of the ticked types are recorded on their own, also on hardware added later.")),
                    _types,
                    Ui.Section(Loc.T("Single sensors")),
                    Ui.Note(Loc.T("Choices made here win over the types above.")),
                    _search,
                    _tree,
                    _count)));
            FillTypes();
            FillTree();

            // ---------- Collector, Captures ----------
            _auto.IsChecked = _s.AutoCapture;
            _pre.Text = _s.PreRollSeconds.ToString(CultureInfo.InvariantCulture);
            _post.Text = _s.PostRollSeconds.ToString(CultureInfo.InvariantCulture);
            _min.Text = _s.MinBenchmarkSeconds.ToString(CultureInfo.InvariantCulture);
            _rules.Text = RulesText(_s.Benchmarks);
            Add("Captures",
                Ui.Card(Ui.Stack(
                    Ui.Title(Loc.T("Benchmark captures")),
                    Ui.Note(Loc.T("When a program on the list starts, its run is saved as a capture of its own, with the time before and after it.")),
                    _auto,
                    Ui.Row(Loc.T("Keep"), _pre, Text(Loc.T("s before the start and")), _post, Text(Loc.T("s after the end (games too)"))),
                    Ui.Row(Loc.T("Discard captures of runs shorter than"), _min, Text(Loc.T("s (a launcher opened and closed)"), true)),
                    Ui.Advanced(Ui.Stack(
                        Ui.Note(Loc.T("One per line: Name = process, process. Process names without .exe; * matches any text; !name skips a process (for example a launcher: 3DMark = 3DMark*, !3DMark). A line starting with # is off.")),
                        _rules), Loc.T("Benchmark programs")))),
                GamesCard(),
                ToolSettings.FramesCard(_frames, owner),
                RogCard());
            _frames.IsChecked = _s.RecordFrames;

            // ---------- Collector, Alerts ----------
            Add("Alerts", AlertsCard(), NotifyCard(), WheaCard());

            // ---------- Collector, Storage ----------
            _keepDays.Text = _s.KeepSessionsDays.ToString(CultureInfo.InvariantCulture);
            _maxMb.Text = _s.MaxSessionsMB.ToString(CultureInfo.InvariantCulture);
            _keepCaps.Text = _s.KeepCapturesDays.ToString(CultureInfo.InvariantCulture);
            _maxCapMb.Text = _s.MaxCapturesMB.ToString(CultureInfo.InvariantCulture);
            _folderAtStart = Paths.RecordingsBase(saved);
            _drive = new DrivePicker(_s.RecordingsFolder);
            _drive.Changed += () => CheckFolder();
            _moveOld.IsChecked = true;
            Add("Storage",
                Ui.Card(Ui.Stack(
                    Ui.Title(Loc.T("Drive")),
                    Ui.Note(Loc.T("Where sessions, captures and kept recordings are written.")),
                    Ui.Row(null, _drive),
                    _folderState,
                    _moveOld,
                    Ui.More(Loc.T("On another drive MetricLens uses a MetricLens folder at its top and creates it locked, so only administrators can change it: the collector runs with full system rights, and no other program may slip other files into its way.")))),
                Ui.Card(Ui.Stack(
                    Ui.Title(Loc.T("Automatic clean-up")),
                    Ui.Note(Loc.T("Recordings you keep (Results, right-click a recording, Keep) are never deleted.")),
                    Ui.Section(Loc.T("Sessions")),
                    Ui.Row(Loc.T("Delete after"), _keepDays, Text(Loc.T("days, or sooner when all sessions take more than")), _maxMb, Text(Loc.T("MB"))),
                    Ui.Section(Loc.T("Captures")),
                    Ui.Row(Loc.T("Delete after"), _keepCaps, Text(Loc.T("days (0 = never), or sooner when all captures take more than")), _maxCapMb, Text(Loc.T("MB (0 = no limit)"))))));
            CheckFolder();

            // ---------- Compare: limits and custom sensors (the viewer's own choices, saved at once) ----------
            AddLimits(owner.Workspace);
            Add("Custom sensors", CustomSensorsSection.Build(owner, _cat));

            // ---------- Settings, App: look, startup and tray (the viewer's own choices, saved at once like the update choice) ----------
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
            Add("App", AppearanceSection.Build(owner), Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("Startup and tray")),
                Ui.Note(Loc.T("Only about this window: the collector records from every start of Windows on its own.")),
                startWin,
                startTray,
                minTray,
                closeTray,
                startState,
                Ui.More(Loc.F("MetricLens starts as administrator, so Windows starts it through a task in Task Scheduler (no UAC prompt), and only from a folder that only administrators can change, such as {0}. The tray icon is there while MetricLens runs: click it for a small panel, right-click it for its menu.", ServiceControl.SafePlace)))));
            Add("Overlay", ToolSettings.OverlayCard(vs));

            // ---------- Settings, Updates ----------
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
            Add("Updates", Ui.Card(Ui.Stack(
                Ui.Title(Loc.F("MetricLens {0}", Updater.CurrentText), _upCheck, _upInstall, _upPage),
                _upState,
                Ui.Row(Loc.T("Look for updates"), _upEvery),
                Ui.More(Loc.F("An update downloads the release and checks its checksum, closes MetricLens, stops the collector for a few seconds (its file is closed properly), keeps the current version in {0}, and starts both again. Updates come from the releases of {1} on GitHub.", Updater.Backup, MetricLens.Update.UpdateRelease.DefaultRepo)))));
            ShowUpdate();

            // ---------- Settings, When something is wrong ----------
            var folder = Ui.Button(Loc.T("Open data folder"));
            var log = Ui.Button(Loc.T("Open log"));
            var diag = Ui.Primary(Ui.Button(Loc.T("Copy diagnostics"), Loc.T("Copy versions, the service and PawnIO state, folders, free space and the end of both logs to the clipboard, for a bug report.")));
            var setupAgain = Ui.Button(Loc.T("Run setup"), Loc.T("The first-start setup again: PawnIO, the collector service, the folder and how long recordings are kept."));
            diag.Click += (s, a) => DiagnosticsReport.Copy(Say);
            folder.Click += (s, a) => Shell(Paths.Root);
            log.Click += (s, a) => Shell(Paths.CollectorLog);
            setupAgain.Click += (s, a) => owner.RunSetup("Problems");
            Add("Problems",
                Ui.Card(Ui.Stack(
                    Ui.Title(Loc.T("Nothing is recorded, or values are missing")),
                    Ui.Note(Loc.T("The setup checks PawnIO, the collector service and the recordings folder, and puts right what is missing.")),
                    Ui.Buttons(setupAgain))),
                Ui.Card(Ui.Stack(
                    Ui.Title(Loc.T("Report a problem")),
                    Ui.Note(Loc.T("The diagnostics hold versions, states and the end of both logs. Paste them into the bug report.")),
                    Ui.Buttons(diag, log, folder))));

            ShowEstimate();
            _timer.Tick += (s, a) => { ShowState(); ReloadCatalog(); };
            _clean = draft == null ? Now() : saved;
        }

        // When a run counts as at a limit (the shaded bands on the Compare page and "At limit" in its results). Saved for
        // this user at once (Enter or leaving a box), like the startup choices; the open runs are worked out again.
        void AddLimits(Workspace ws)
        {
            var cur = ws.S.Limits;
            var cpu = Ui.Number(56);
            var gpu = Ui.Number(56);
            var hot = Ui.Number(56);
            var flags = Ui.Check(Loc.T("Use limit flags where a recording has them (HWiNFO logs)"));
            var temps = Ui.Check(Loc.T("Count high temperatures as a limit"));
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
            Add("Limits", Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("When a run counts as held back")),
                Ui.Note(Loc.T("The graphs shade the time a run spent at a limit (red: temperature, amber: power, current or other), and its results show how long it was. For a warning while the PC runs, use Collector, Alerts.")),
                temps,
                Ui.Row(Loc.T("CPU at or above"), cpu, unit(Loc.T("°C (most CPUs throttle from 95 to 105 °C)"))),
                Ui.Row(Loc.T("GPU at or above"), gpu, unit(Loc.T("°C (NVIDIA GPUs lower their clocks from about 83 °C)"))),
                Ui.Row(Loc.T("GPU hot spot or memory junction at or above"), hot, unit("°C")),
                flags,
                state,
                Ui.More(Loc.T("LibreHardwareMonitor gives no throttle flags of its own, so MetricLens recordings use the temperatures; HWiNFO logs also have limit flags. The time above any other value can be set in the table under the graphs (Table button), under each graph's title.")))));
        }

        void ShowUpdate()
        {
            _upState.Text = _up.Status;
            var u = _up.Latest;
            bool ready = u != null && u.Newer && u.AssetUrl.Length > 0;
            _upInstall.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
            _upState.Foreground = ready ? Ui.Good : Ui.Muted;
        }

        // The Recommended button: the sensors and the hardware of a new installation. Like every change here it counts once
        // it is saved, so Discard brings the own choice back.
        void RecordRecommended()
        {
            var fresh = new CollectorSettings();
            foreach (var kv in _hw) kv.Value.IsChecked = (bool)typeof(CollectorSettings).GetProperty(kv.Key).GetValue(fresh);
            _s.UseRecommendedSensors();
            _derived.IsChecked = _s.Derived;
            FillTypes();
            FillTree();
            ShowEstimate();
        }

        void ShowRecommendedState()
        {
            var fresh = new CollectorSettings();
            _s.Derived = _derived.IsChecked == true;
            bool on = _s.HasRecommendedSensors() && _hw.All(kv => (kv.Value.IsChecked == true) == (bool)typeof(CollectorSettings).GetProperty(kv.Key).GetValue(fresh));
            _recommendState.Text = on ? Loc.T("The recommended sensors are chosen.") : Loc.T("You have your own choice. Recommended replaces it; until you save, Discard brings it back.");
            _recommend.IsEnabled = !on;
        }

        // "About 40 MB a day for 120 sensors": a sample line is roughly the time plus ~6 characters per sensor.
        void ShowEstimate()
        {
            ShowRecommendedState();
            int ms;
            if (!int.TryParse(_interval.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ms) || ms < 250) { _estimate.Text = ""; return; }
            int cols = _cat != null && _cat.Sensors.Count > 0 ? _cat.Sensors.Count(x => _s.IsRecorded(x) && HardwareTicked(x)) : 100;
            double perDay = CollectorSettings.EstimateBytesPerDay(cols, ms);
            string size = perDay >= 1024 * 1024 * 1024 ? (perDay / 1024 / 1024 / 1024).ToString("0.0") + " GB" : (perDay / 1024 / 1024).ToString("0") + " MB";
            _estimate.Text = Loc.F("About {0} a day of recordings for {1} sensors", size, cols) + (_cat == null ? Loc.T(" (estimate; the sensor list is not known yet)") : "") + "."
                + (_s.RecordFrames ? Loc.F(" Frame times add about {0} MB per hour of a game at 144 FPS (counted with the captures).", (CollectorSettings.EstimateFrameBytesPerHour(144) / 1024 / 1024)) : "");
        }

        // The chosen recordings folder can be used.
        bool _folderOk = true;

        void CheckFolder()
        {
            string value = _drive.Value;
            string target = value.Length == 0 ? Paths.Root : value;
            bool changed = !Paths.SameFolder(target, _folderAtStart);
            string why = "";
            bool ok = _folderOk = value.Length == 0 || CollectorSettings.CheckRecordingsFolder(value, out why);
            _folderState.Text = !ok ? why : changed ? Loc.F("New recordings go to {0} once you save.", target) : Loc.F("Recordings are kept in {0}.", target);
            _folderState.Foreground = ok ? Ui.Muted : Ui.Bad;
            _moveOld.Visibility = ok && changed ? Visibility.Visible : Visibility.Collapsed;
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
                : _cat == null ? Loc.T("Once the collector has run, its sensors are listed under Recorded sensors.") : "";
            // The version comes from Windows' program list, so it is read only when the state changes.
            if (_pawnShown != pawn)
            {
                _pawnShown = pawn;
                _pawn.Text = PawnIo.Describe();
                _pawn.Foreground = pawn ? Ui.Good : Ui.Warn;
                _pawnInstall.Visibility = pawn ? Visibility.Collapsed : Visibility.Visible;
            }
            // Only what can be done now.
            Action<Button, bool> offer = (b, on) => b.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            offer(_install, svc == "not installed");
            offer(_remove, svc != "not installed" && svc != "unknown");
            offer(_start, svc == "stopped");
            offer(_stop, svc == "running");
        }

        // The service runs as SYSTEM: it is installed only from a program folder only administrators can change.
        async void Install()
        {
            _install.IsEnabled = false;
            try
            {
                Say(Loc.T("Checking the program folder…"));
                string problem = await Task.Run(() => ServiceControl.FolderProblem());
                if (problem != null)
                {
                    Say(Loc.T("The service was not installed: MetricLens is in a folder other users can change."));
                    MessageBox.Show(_owner, ServiceControl.FolderAdvice(problem), Loc.T("Install service"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (!File.Exists(Paths.Settings)) await Save();
                Say(Loc.T("Installing the collector service…"));
                Say(await Task.Run(() => ServiceControl.Install()));
            }
            catch (Exception ex) { Say(Loc.F("The service was not installed: {0}", ex.Message)); }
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
                var cb = Ui.Tick(Units.GroupTitle(type, Units.ForType(type)));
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
                Ui.Note(Loc.T("An early sign of an unstable overclock or undervolt, wrong memory timings or failing hardware.")),
                _whea,
                Ui.More(Loc.T("Windows logs corrected and fatal hardware errors (WHEA-Logger in the System event log): a CPU core or cache, memory or PCI Express that needed correcting. The collector marks each one in red on the graphs at the moment it was logged, and Compare and the Recordings cards count them."))));
        }

        UIElement GamesCard()
        {
            _gamesOn.IsChecked = _s.CaptureGames;
            _gameByLoad.IsChecked = _s.GameByLoad;
            _gameCpu.Text = _s.GameCpuLoad.ToString(CultureInfo.InvariantCulture);
            _gameLoad.Text = _s.GameGpuLoad.ToString(CultureInfo.InvariantCulture);
            _gameSec.Text = _s.GameSeconds.ToString(CultureInfo.InvariantCulture);
            _gameIdle.Text = _s.GameIdleSeconds.ToString(CultureInfo.InvariantCulture);
            _gameList.Text = RulesText(_s.Games);
            _gameFolders.Text = Lines(_s.GameFolders);
            _gameIgnore.Text = Lines(_s.GameIgnore);
            FillFound();
            return Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("Game captures")),
                Ui.Note(Loc.T("Games are captured like benchmarks and named by their folder. A game from Steam, Epic, Ubisoft, EA, Battle.net, Tarkov and other known folders counts however light it is.")),
                _gamesOn,
                _gameByLoad,
                Ui.Advanced(Ui.Stack(
                    Ui.Row(Loc.T("A program anywhere counts when it uses at least"), _gameLoad, Text(Loc.T("% of the GPU or")), _gameCpu, Text(Loc.T("% of the processor for")), _gameSec, Text(Loc.T("s"))),
                    Ui.Row(Loc.T("The capture ends when the game closes or draws nothing for"), _gameIdle, Text(Loc.T("s")))), Loc.T("When a game starts and ends")),
                Ui.Advanced(Ui.Stack(
                    Ui.Note(Loc.T("Noticed by their load and remembered: from then on they are captured as soon as they run, however light they are.")),
                    _foundGames), Loc.T("Games found by their load")),
                Ui.Advanced(Ui.Stack(
                    Ui.Note(Loc.T("Games anywhere on the PC, one per line like the benchmark programs: Name = process, process (for example Minecraft = javaw). A line starting with # is off.")),
                    _gameList), Loc.T("Games by name")),
                Ui.Advanced(Ui.Stack(
                    Ui.Section(Loc.T("Game folders")),
                    Ui.Note(Loc.T("One per line. A part of a path (\\steamapps\\common\\) matches anywhere; a full folder (D:\\Games\\) matches programs inside it. The folder right after it names the game.")),
                    _gameFolders,
                    Ui.Section(Loc.T("Not games")),
                    Ui.Note(Loc.T("Programs that never count as a game: launchers, anti-cheat, tools from Steam. Browsers, video and 3D programs are left out without being listed. One name per line, * matches any text.")),
                    _gameIgnore), Loc.T("Game folders and exceptions")),
                Ui.More(Loc.T("A game listed by name counts as soon as it runs and ends when it closes. A program from a game folder counts as soon as it draws on the GPU, usually within half a minute; the time before the start is in the capture. Any other program counts when its own load stays high; the processor counts only for a program that also draws. The collector is a service: it sees which programs run and what they use, not which window is in front, so a game left open in the background is captured while it draws."))));
        }

        // The games the collector found by their load, except those that are on "Not games" by now.
        void FillFound()
        {
            _foundGames.Children.Clear();
            var ignore = ParseLines(_gameIgnore.Text);
            foreach (var g in FoundGames.Load().Games.Where(g => !GameWatcher.Ignored(g.Process, ignore)).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var process = g.Process;
                var not = Ui.Button(Loc.T("Not a game"), Loc.F("Adds {0} to the programs that never count as a game.", process));
                not.Margin = new Thickness(0, 0, 10, 0);
                not.Click += (o, a) =>
                {
                    _gameIgnore.Text = Lines(ParseLines(_gameIgnore.Text).Concat(new[] { process }));
                    FillFound();
                };
                var row = Ui.Row("", not, new TextBlock { Text = g.Name + "  ·  " + process + ".exe", ToolTip = g.Path, VerticalAlignment = VerticalAlignment.Center });
                _foundGames.Children.Add(row);
            }
            if (_foundGames.Children.Count == 0) _foundGames.Children.Add(Ui.Note(Loc.T("None yet.")));
        }

        UIElement RogCard()
        {
            _rog.IsChecked = _s.ReadRogControl;
            return Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("RogControl")),
                Ui.Note(Loc.T("Shows under a run which profile, power and fan modes, GPU mode and curve optimizer it was made with.")),
                _rog,
                Ui.More(Loc.F("RogControl can publish its current settings in {0}. When a capture starts and that file was updated in the last {1} minutes, they are written into the capture. The file is only read when nobody but administrators can change it.", RogControlState.DefaultPath, RogControlState.MaxAge.TotalMinutes.ToString("0")))));
        }

        UIElement AlertsCard()
        {
            _alertsEd = new AlertsEditor(_s.Alerts, _cat, _s);
            return Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("Alert rules")),
                Ui.Note(Loc.T("A value past its threshold for the time given puts an orange line on the graphs and shows a notification. When a finished run counts as held back is set in Compare, Limits.")),
                _alertsEd,
                Ui.More(Loc.T("The collector checks the rules at every poll. A rule fires again only after its 'again after' time. \"Hardware error (WHEA)\" fires on every hardware error Windows logs. CPU and GPU entries find the right sensor on any PC; other sensors must be recorded to be watched."))));
        }

        UIElement NotifyCard()
        {
            // A viewer choice: saved at once, like the startup ones.
            var vs = _owner.Workspace.S;
            _notify.IsChecked = vs.Notifications;
            _notify.Click += (o, a) => { vs.Notifications = _notify.IsChecked == true; vs.Save(); };
            return Ui.Card(Ui.Stack(Ui.Title(Loc.T("Notifications")), _notify));
        }

        // ---------- save ----------

        static bool Int(TextBox b, int lo, int hi, out int v)
        {
            return int.TryParse(b.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= lo && v <= hi;
        }

        // The controls' values into t. Returns the first value that cannot be used, or null; t keeps its own value for those.
        string ReadInto(CollectorSettings t)
        {
            string problem = null;
            Action<string> no = why => { if (problem == null) problem = why; };
            int a, b;
            if (Int(_interval, 250, 60000, out a)) t.IntervalMs = a; else no(Loc.T("The interval must be 250 to 60000 ms."));
            if (Int(_flush, 0, 300, out a)) t.FlushToDiskSeconds = a; else no(Loc.T("'Force to disk' must be 0 to 300 s."));
            foreach (var kv in _hw) typeof(CollectorSettings).GetProperty(kv.Key).SetValue(t, kv.Value.IsChecked == true);
            t.Derived = _derived.IsChecked == true;

            string err;
            t.AutoCapture = _auto.IsChecked == true;
            t.RecordFrames = _frames.IsChecked == true;
            if (Int(_pre, 0, 1800, out a) && Int(_post, 0, 1800, out b)) { t.PreRollSeconds = a; t.PostRollSeconds = b; }
            else no(Loc.T("Time before and after must be 0 to 1800 s."));
            if (Int(_min, 0, 3600, out a)) t.MinBenchmarkSeconds = a; else no(Loc.T("The shortest run must be 0 to 3600 s."));
            var rules = ParseRules(_rules.Text, out err);
            if (err.Length == 0) t.Benchmarks = rules; else no(Loc.F("Benchmark programs: {0}", err));

            t.CaptureGames = _gamesOn.IsChecked == true;
            t.GameByLoad = _gameByLoad.IsChecked == true;
            if (Int(_gameCpu, 1, 100, out a)) t.GameCpuLoad = a; else no(Loc.T("The processor load for games must be 1 to 100 %."));
            if (Int(_gameLoad, 1, 100, out a)) t.GameGpuLoad = a; else no(Loc.T("The GPU load for games must be 1 to 100 %."));
            if (Int(_gameSec, 0, 3600, out a)) t.GameSeconds = a; else no(Loc.T("The time for games must be 0 to 3600 s."));
            if (Int(_gameIdle, 5, 3600, out a)) t.GameIdleSeconds = a; else no(Loc.T("The idle time that ends a game's capture must be 5 to 3600 s."));
            var games = ParseRules(_gameList.Text, out err);
            if (err.Length == 0) t.Games = games; else no(Loc.F("Games by name: {0}", err));
            t.GameFolders = ParseLines(_gameFolders.Text);
            t.GameIgnore = ParseLines(_gameIgnore.Text);
            t.ReadRogControl = _rog.IsChecked == true;

            List<AlertRule> alerts;
            if (_alertsEd.TryRead(out alerts, out err)) t.Alerts = alerts; else no(err);
            t.WatchWhea = _whea.IsChecked == true;

            if (Int(_keepDays, 1, 3650, out a)) t.KeepSessionsDays = a; else no(Loc.T("Sessions must be kept for 1 to 3650 days."));
            if (Int(_maxMb, 50, 1048576, out a)) t.MaxSessionsMB = a; else no(Loc.T("The space for sessions must be 50 to 1048576 MB."));
            if (Int(_keepCaps, 0, 3650, out a)) t.KeepCapturesDays = a; else no(Loc.T("Captures must be kept for 0 to 3650 days."));
            if (Int(_maxCapMb, 0, 1048576, out a)) t.MaxCapturesMB = a; else no(Loc.T("The space for captures must be 0 to 1048576 MB."));
            if (_folderOk) t.RecordingsFolder = _drive.Value; else no(Loc.F("Choose another drive for the recordings: {0}", _folderState.Text));
            return problem;
        }

        // The choices as they are now, saved or not.
        public CollectorSettings Now()
        {
            var t = SettingsChanges.Copy(_s);
            Problem = ReadInto(t);
            return t;
        }

        // What differs from the saved settings (the changes bar asks), and why it cannot be saved (null: it can).
        public List<SettingChange> Changes() { return SettingsChanges.Diff(_clean, Now()); }
        public string Problem { get; private set; }
        public bool Saving { get; private set; }

        // Saves the choices. True when they were saved; the outcome is said in the status line.
        public async Task<bool> Save()
        {
            if (Saving) return false;
            string problem = ReadInto(_s);
            if (problem != null) { Say(problem); return false; }
            string folder = _drive.Value;
            string oldBase = _folderAtStart;
            string newBase = folder.Length == 0 ? Paths.Root : folder;
            bool changed = !Paths.SameFolder(oldBase, newBase);
            bool move = changed && _moveOld.IsChecked == true;
            Saving = true;
            try
            {
                // The new folder is created (locked) and checked before anything is saved or moved into it.
                if (changed && folder.Length > 0)
                {
                    Say(Loc.F("Preparing {0}…", newBase));
                    string why = await Task.Run(() => RecordingsFolder.Prepare(newBase));
                    if (why != null) { Say(Loc.F("Not saved: {0}", why)); return false; }
                }
                // The old folder is remembered (newest last), so whatever stays there is still listed, and cleaned up if
                // MetricLens made it.
                if (changed && !Paths.SameFolder(oldBase, Paths.Root))
                {
                    _s.OldRecordingsFolders.RemoveAll(x => Paths.SameFolder(x, newBase) || Paths.SameFolder(x, oldBase));
                    _s.OldRecordingsFolders.Add(oldBase);
                }
                _s.Save();
                _clean = SettingsChanges.Copy(_s);
                _folderAtStart = newBase;
                CheckFolder();
                bool running = await Task.Run(() => ServiceControl.State() == "running");
                string done = running ? Loc.T("Saved. The collector uses the new settings within a poll.") : Loc.T("Saved. The collector uses the new settings once it runs.");
                // Moving deletes the originals: only from a folder no user can change (the standard one, or one
                // MetricLens made); recordings in any other folder stay there and are still listed.
                if (move && !Paths.SameFolder(oldBase, Paths.Root) && RecordingsFolder.Check(oldBase) != null)
                {
                    move = false;
                    done += Loc.F(" The recordings in {0} stay there (that folder is not protected) and are still listed.", oldBase);
                }
                Say(move ? done + Loc.T(" Moving the recordings…") : done);
                if (move)
                {
                    // The files the collector is writing stay where they are; it starts new ones in the new folder.
                    var st = CollectorState.Load();
                    var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (st != null && st.IsAlive()) { skip.Add(st.SessionPath ?? ""); skip.Add(st.CapturePath ?? ""); }
                    // The window stays open until the move ends: closing it halfway would leave half-copied files on
                    // another drive.
                    _owner.Workspace.BeginBusy(Loc.F("moving the recordings to {0}", newBase));
                    Tuple<int, string> r;
                    var pairs = new List<KeyValuePair<string, string>>();
                    try { r = await Task.Run(() => { string e; int n = Library.MoveAll(oldBase, newBase, skip, out e, pairs); return Tuple.Create(n, e); }); }
                    finally
                    {
                        // Open runs follow their files, so they are not opened twice and a delete finds them.
                        foreach (var kv in pairs) _owner.Workspace.Moved(kv.Key, kv.Value);
                        _owner.Workspace.EndBusy();
                    }
                    Say(done + Loc.F(" Moved {0} recordings to {1}.{2}", r.Item1, newBase, string.IsNullOrEmpty(r.Item2) ? "" : " " + r.Item2));
                }
                return true;
            }
            catch (UnauthorizedAccessException) { Say(Loc.T("Not saved: MetricLens needs to run as administrator to change the collector's settings.")); return false; }
            catch (Exception ex) { Say(Loc.F("Not saved: {0}", ex.Message)); return false; }
            finally { Saving = false; }
        }
    }
}
