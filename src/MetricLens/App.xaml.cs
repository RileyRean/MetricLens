using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using MetricLens.Collector;

namespace MetricLens.Viewer
{
    public partial class App : Application
    {
        // One viewer per Windows sign-in: two would overwrite each other's viewer.json (it is per user, so the name is
        // in the session's Local\ namespace; a Global\ name could be taken first by another user to keep it from starting).
        const string InstanceName = "Local\\MetricLensViewer";
        // Set by a second start to bring this one's window back, also when it is hidden in the tray (a hidden window has
        // no MainWindowHandle, so ShowRunning cannot find it).
        const string ShowName = "Local\\MetricLensViewerShow";
        static Mutex _instance;
        static EventWaitHandle _show;
        static Tray _tray;

        // True once MetricLens is really quitting (Quit on the tray menu, an update, Windows signing out): closing the
        // window then ends the program instead of hiding it to the tray.
        public static bool Quitting { get; private set; }

        // Quitting without a chance to ask anything (Windows signs out or shuts down, an update).
        public static bool EndsNow { get; private set; }

        // The user chose to stay (a stress test runs): closing the window hides it to the tray again, if that is set.
        public static void StayOpen() { Quitting = false; }

        // Whether the tray icon is there: without it the window never hides (it could not be brought back).
        public static bool HasTray { get { return _tray != null; } }

        // Quit on the tray menu: through the window's normal close, so a move or copy of recordings that is still running
        // finishes first (Application.Shutdown would ignore the window's cancel and cut it short).
        public static void Quit()
        {
            Quitting = true;
            var w = Current.MainWindow;
            if (w != null) w.Close();
            else Current.Shutdown();
        }

        // For an update, which has already checked that nothing is busy: ends at once.
        public static void QuitNow()
        {
            Quitting = EndsNow = true;
            Current.Shutdown();
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            // Pictures of every page with demo data, for checking the look on a machine nobody sits at (see UiShots).
            int shots = Array.IndexOf(e.Args, UiShots.Arg);
            if (shots < 0)
            {
                LimitEnvironment();
                // Before anything is written: the viewer's own settings and log are in the data folder too (users\<SID>),
                // and a missing folder created by the first write would get ProgramData's permissions (anybody may add files).
                try
                {
                    _dataNote = DataFolder.EnsureCreated();
                    using (var id = System.Security.Principal.WindowsIdentity.GetCurrent()) DataFolder.EnsureUserDir(Paths.UserDir, id.User);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(Loc.F("MetricLens cannot start: its data folder {0} is not safe and could not be made safe.\n\n{1}", Paths.Root, ex.Message), Loc.T("MetricLens"), MessageBoxButton.OK, MessageBoxImage.Error);
                    Shutdown(1);
                    return;
                }
            }
            Log.Init(Paths.ViewerLog);
            if (_dataNote != null) Log.Warn(_dataNote);
            if (shots < 0) WarnRuntimeVariables();
            // Colours and language before the first window is made (Settings, App). The picture mode never
            // reads or writes the user's own settings.
            if (shots >= 0 && shots + 1 < e.Args.Length) ViewerSettings.ReadOnly = true;
            try { ApplyLook(ViewerSettings.Load()); }
            catch (Exception ex) when (shots >= 0 && shots + 1 < e.Args.Length)
            {
                Log.Error("Look not applied: " + ex);
                UiShots.WriteError(e.Args[shots + 1], "Look not applied: " + ex);
            }
            if (shots >= 0 && shots + 1 < e.Args.Length)
            {
                // Only into a data folder of its own: the demo writes recordings, the collector state and the sensor list,
                // and moves the captures folder away for its empty-page picture.
                string refused = UiShots.Refuse();
                if (refused != null)
                {
                    Log.Warn("Pictures not taken: " + refused);
                    Console.Error.WriteLine(refused);
                    Shutdown(2);
                    return;
                }
                ViewerSettings.ReadOnly = true;
                List<string> demo;
                try { demo = UiShots.Prepare(); }
                catch (Exception ex) { Log.Error("Demo data not written: " + ex); UiShots.WriteError(e.Args[shots + 1], "Demo data not written: " + ex); Shutdown(3); return; }
                try
                {
                    var sw = new MainWindow { Width = 1440, Height = 900, WindowState = WindowState.Normal, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
                    sw.Show();
                    _main = sw;
                    UiShots.Run(sw, e.Args[shots + 1], demo);
                }
                catch (Exception ex)
                {
                    // The CI log shows error.txt: without it a failed start leaves no trace there.
                    Log.Error("Pictures not taken: " + ex);
                    UiShots.WriteError(e.Args[shots + 1], "Main window failed: " + ex);
                    Shutdown(4);
                }
                return;
            }
            bool first;
            try { _instance = new Mutex(true, InstanceName, out first); }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is WaitHandleCannotBeOpenedException)
            {
                // Another account's MetricLens in this Windows session holds the name.
                MessageBox.Show(Loc.T("MetricLens is already running in this Windows session (as another user)."), Loc.T("MetricLens"), MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }
            if (!first)
            {
                _instance.Dispose();
                _instance = null;
                Log.Info("MetricLens is already running: showing its window instead of starting again.");
                // Started with Windows while it already runs (started by hand first): nothing to show.
                if (e.Args.Contains(StartupTask.AutostartArg)) { Shutdown(); return; }
                bool shown = SignalRunning() || ShowRunning();
                bool hasFiles = e.Args.Any(a => !a.StartsWith("-"));
                if (!shown || hasFiles)
                    MessageBox.Show(Loc.T("MetricLens is already running.") + (hasFiles ? Loc.T(" Drop the files on its window to open them there.") : ""), Loc.T("MetricLens"), MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }
            DispatcherUnhandledException += OnUiError;
            AppDomain.CurrentDomain.UnhandledException += (s, a) => Log.Error("Unhandled: " + a.ExceptionObject);
            // Signing out or shutting down Windows must not be held up by a window that hides to the tray on close.
            SessionEnding += (s, a) => Quitting = EndsNow = true;
            var w = _main = NewMain();
            // Follow Windows: not while a dialog of the window is open (it would close with the window); the next change or
            // start picks the colours up then.
            Theme.WatchWindows(() => _main != null ? _main.Workspace.S.Theme : "", () => { if (_main != null && _main.OwnedWindows.Count == 0) Restyle(_main.CurrentPage); });
            var files = e.Args.Where(a => !a.StartsWith("-")).Take(4).ToList();
            // Started with Windows and "Start in the tray": only the tray icon, unless the setup has something to ask
            // (it needs the window as its owner) or files were given.
            bool autostart = e.Args.Contains(StartupTask.AutostartArg);
            bool hidden = autostart && w.Workspace.S.StartInTray && files.Count == 0 && !SetupWindow.Needed(w.Workspace.S);
            if (!hidden) w.Show();
            else Log.Info("Started with Windows: in the tray.");
            try { _tray = new Tray(w); }
            catch (Exception ex)
            {
                // Without the icon a hidden window could not be brought back.
                Log.Warn("Tray icon not shown: " + ex.Message);
                if (hidden) w.Show();
            }
            ListenForShow(w);
            // Files given on the command line (or dropped on the program) open as runs.
            foreach (var f in files) w.Workspace.OpenFile(f);
            // First start, or something MetricLens needs is missing (PawnIO, the collector service): the setup window.
            w.Dispatcher.BeginInvoke(new Action(() => { if (w.IsVisible && SetupWindow.Needed(w.Workspace.S)) new SetupWindow(w).ShowDialog(); }), DispatcherPriority.ApplicationIdle);
            System.Threading.Tasks.Task.Run(InstalledVersion.Update);
            // A startup task that was deleted in Task Scheduler, or that starts a copy of MetricLens in another folder.
            if (w.Workspace.S.StartWithWindows)
                System.Threading.Tasks.Task.Run(() => StartupTask.Check()).ContinueWith(t =>
                {
                    if (t.Result) return;
                    w.Workspace.S.StartWithWindows = false;
                    w.Workspace.S.Save();
                }, System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
        }

        // MetricLens runs as administrator (and, with Start with Windows, without a prompt), but its environment comes from
        // the user's own HKCU\Environment, which any of the user's programs can change. METRICLENS_DATA moves the folder
        // the elevated viewer writes to, so here only its machine-wide value counts (the one the service sees too).
        static void LimitEnvironment()
        {
            const string name = "METRICLENS_DATA";
            string mine = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrEmpty(mine)) return;
            string machine = null;
            try { machine = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine); } catch { }
            if (string.Equals(mine, machine, StringComparison.Ordinal)) return;
            Environment.SetEnvironmentVariable(name, string.IsNullOrEmpty(machine) ? null : machine);
            _ignoredData = mine;
        }

        static string _ignoredData, _dataNote;

        // .NET acts on some variables before MetricLens's own code runs (startup hooks are switched off in the build, but
        // diagnostics and dumps are not). Noted in the log so a changed environment can be found.
        static void WarnRuntimeVariables()
        {
            if (_ignoredData != null) Log.Warn("METRICLENS_DATA=" + _ignoredData + " is not used: only a machine-wide value counts.");
            try
            {
                foreach (System.Collections.DictionaryEntry v in Environment.GetEnvironmentVariables())
                {
                    string k = v.Key as string ?? "";
                    if (k.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("COMPlus_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("CORECLR_", StringComparison.OrdinalIgnoreCase))
                        Log.Warn("The .NET setting " + k + " is set in MetricLens's environment. If you did not set it, remove it (System, Advanced system settings, Environment Variables).");
                }
            }
            catch { }
        }

        // Waits on a worker for a second start's signal, then shows the window.
        static void ListenForShow(MainWindow w)
        {
            try
            {
                bool created;
                _show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName, out created);
                var t = new Thread(() =>
                {
                    try
                    {
                        while (_show.WaitOne())
                            w.Dispatcher.BeginInvoke(new Action(() => { if (_main != null) _main.ShowFromTray(); }));
                    }
                    catch (ObjectDisposedException) { }
                }) { IsBackground = true, Name = "Show signal" };
                t.Start();
            }
            catch (Exception ex) { Log.Warn("A second start cannot bring this window back: " + ex.Message); }
        }

        // Asks the running MetricLens of this sign-in to show its window. False when it does not listen (an older version).
        static bool SignalRunning()
        {
            try
            {
                EventWaitHandle h;
                if (!EventWaitHandle.TryOpenExisting(ShowName, out h)) return false;
                using (h) h.Set();
                return true;
            }
            catch (Exception ex) { Log.Warn("Could not signal the running MetricLens: " + ex.Message); return false; }
        }

        // The main window (a new one after Rebuild).
        static MainWindow _main;
        public static MainWindow Shell { get { return _main; } }

        // True while Rebuild closes the old main window (it must close, not hide to the tray, and MetricLens keeps running).
        public static bool Rebuilding { get; private set; }

        // The theme and language of these settings. True when either changed.
        static bool ApplyLook(ViewerSettings s)
        {
            bool lang = Languages.Apply(s.Language);
            bool theme = Theme.Apply(Theme.Resolve(s.Theme));
            return lang || theme;
        }

        // After a change in Settings, App (or of Windows' app mode with "Follow Windows"): the new colours and
        // texts at once. Everything is made in code with its colours and texts, so the main window is made again: the
        // open runs are opened again (the last comparison, with their alignment), the live run follows again, and the page
        // shown stays. Waits while recordings are being moved (closing would cut that short) or a stress test runs, and is
        // done when that has ended.
        public static void Restyle(string page)
        {
            var old = _main;
            if (old == null || Rebuilding) return;
            if (old.Workspace.Busy != null) { old.Workspace.Say(Loc.F("The new look is used once MetricLens has finished {0}.", old.Workspace.Busy)); RestyleWhenIdle(old); return; }
            if (!ApplyLook(old.Workspace.S)) return;
            Rebuild(page);
        }

        static MainWindow _waitsForIdle;

        static void RestyleWhenIdle(MainWindow w)
        {
            if (_waitsForIdle == w) return;
            _waitsForIdle = w;
            Action idle = null;
            idle = () =>
            {
                w.Workspace.Idle -= idle;
                _waitsForIdle = null;
                // After the window's own answer to Idle: it closes then when that was asked for meanwhile.
                // Not while a window of its own is open (Combine, the setup): it would close with it.
                Current.Dispatcher.BeginInvoke(new Action(() => { if (_main == w && !w.Workspace.Closed && !Quitting && w.OwnedWindows.Count == 0) Restyle(w.CurrentPage); }), DispatcherPriority.Background);
            };
            w.Workspace.Idle += idle;
        }

        static void Rebuild(string page)
        {
            var old = _main;
            bool reopen = old.Workspace.Runs.Any(r => !r.Live), live = old.Workspace.Runs.Any(r => r.Live);
            bool visible = old.IsVisible;
            var state = old.WindowState == WindowState.Minimized ? WindowState.Normal : old.WindowState;
            double left = old.Left, top = old.Top;
            // Collector settings changed but not saved yet go along.
            var draft = old.UnsavedSettings();
            var mode = Current.ShutdownMode;
            Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Rebuilding = true;
            try
            {
                var sw = Stopwatch.StartNew();
                old.Retire();
                old.Close();
                old.Workspace.Close();
                // Pages of the old window listen to these; they must not keep it (and its runs) in memory.
                RunMetaCache.DropListeners();
                var w = _main = NewMain(draft);
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                if (state == WindowState.Normal && !double.IsNaN(left)) { w.Left = left; w.Top = top; }
                w.WindowState = state;
                Current.MainWindow = w;
                if (_tray != null)
                {
                    _tray.Dispose();
                    try { _tray = new Tray(w); }
                    catch (Exception ex) { _tray = null; Log.Warn("Tray icon not shown again: " + ex.Message); visible = true; }
                }
                if (visible) w.Show();
                page = string.IsNullOrEmpty(page) ? "Home" : page;
                int expected = old.Workspace.Runs.Count;
                if (reopen) w.Workspace.Say(LastCompare.Reopen(w.Workspace));
                if (live) w.Workspace.OpenLive();
                w.ShowPage(page);
                if (page != "Compare" && expected > 0) KeepPage(w, page, expected);
                Log.Info("Timing: window made again for the new look in " + sw.ElapsedMilliseconds + " ms (" + (Theme.IsLight ? "light" : "dark") + ", " + Loc.Code + ")");
            }
            finally
            {
                Rebuilding = false;
                Current.ShutdownMode = mode;
            }
        }

        // A main window whose workspace stops its live timer when the window really closes (not when it hides to the
        // tray), so a closed window is not kept in memory by the timer.
        static MainWindow NewMain(CollectorSettings draft = null)
        {
            var w = new MainWindow(draft);
            w.Closed += (s, a) => w.Workspace.Close();
            return w;
        }

        // The runs reopened after a new look load on workers, and the main window shows Compare whenever a run is added.
        // Until the runs that were open are back (at most a minute), the page the user was on is shown again instead.
        // Handlers run in the order they were added, so this one runs after the window's own.
        static void KeepPage(MainWindow w, string page, int expected)
        {
            var until = DateTime.UtcNow.AddMinutes(1);
            Action keep = null;
            keep = () =>
            {
                bool done = w.Workspace.Runs.Count >= expected || DateTime.UtcNow > until || _main != w || w.MenuPicked;
                if (DateTime.UtcNow <= until && _main == w && !w.MenuPicked && w.CurrentPage == "Compare") w.ShowPage(page);
                if (done) w.Workspace.Rebuild -= keep;
            };
            w.Workspace.Rebuild += keep;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_tray != null) { _tray.Dispose(); _tray = null; }
            if (_instance != null)
            {
                try { _instance.ReleaseMutex(); } catch (ApplicationException) { }
                _instance.Dispose();
                _instance = null;
            }
            base.OnExit(e);
        }

        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
        const int SwRestore = 9;

        // Brings the other MetricLens window of this sign-in to the front. False when it has no window (yet).
        static bool ShowRunning()
        {
            try
            {
                using (var me = Process.GetCurrentProcess())
                    foreach (var p in Process.GetProcessesByName(me.ProcessName))
                        using (p)
                        {
                            if (p.Id == me.Id || p.SessionId != me.SessionId) continue;
                            IntPtr h = p.MainWindowHandle;
                            if (h == IntPtr.Zero) continue;
                            if (IsIconic(h)) ShowWindow(h, SwRestore);
                            SetForegroundWindow(h);
                            return true;
                        }
            }
            catch (Exception ex) { Log.Warn("Could not show the running MetricLens: " + ex.Message); }
            return false;
        }

        // Runs winget off the UI thread and reports in the status line (and to done, for the Settings window).
        public static async System.Threading.Tasks.Task InstallPawnIo(MainWindow w, Action<string> done)
        {
            w.Workspace.Say(Loc.T("Installing PawnIO with winget…"));
            if (done != null) done(Loc.T("Installing PawnIO with winget…"));
            string msg = "";
            bool ok = await System.Threading.Tasks.Task.Run(() => PawnIo.Install(out msg));
            w.Workspace.Say(msg);
            if (done != null) done(msg);
            if (!ok) MessageBox.Show(w, msg, Loc.T("PawnIO driver"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        bool _showingError;
        DateTime _lastError = DateTime.MinValue;

        // Logs every error with its stack (viewer.log) and keeps running. One message box at a time: an error while
        // drawing repeats at every frame and would otherwise stack up boxes.
        void OnUiError(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Log.Error("UI error: " + e.Exception);
            e.Handled = true;
            if (_showingError || (DateTime.Now - _lastError).TotalSeconds < 10) return;
            _showingError = true;
            try
            {
                MessageBox.Show(Loc.F("{0}\n\nDetails are in {1}. MetricLens keeps running.", e.Exception.Message, Paths.ViewerLog), Loc.T("MetricLens"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _showingError = false;
                _lastError = DateTime.Now;
            }
        }
    }
}
