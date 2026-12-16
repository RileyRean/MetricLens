using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace MetricLens.Viewer
{
    public partial class App : Application
    {
        // One viewer per Windows sign-in: two would overwrite each other's viewer.json (it is per user, so the name is
        // in the session's Local\ namespace; a Global\ name could be taken first by another user to keep it from starting).
        const string InstanceName = "Local\\MetricLensViewer";
        static Mutex _instance;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            Log.Init(Paths.ViewerLog);
            // Pictures of every page with demo data, for checking the look on a machine nobody sits at (see UiShots).
            int shots = Array.IndexOf(e.Args, UiShots.Arg);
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
                catch (Exception ex) { Log.Error("Demo data not written: " + ex); Shutdown(3); return; }
                var sw = new MainWindow { Width = 1440, Height = 900, WindowState = WindowState.Normal, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
                sw.Show();
                UiShots.Run(sw, e.Args[shots + 1], demo);
                return;
            }
            bool first;
            try { _instance = new Mutex(true, InstanceName, out first); }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is WaitHandleCannotBeOpenedException)
            {
                // Another account's MetricLens in this Windows session holds the name.
                MessageBox.Show("MetricLens is already running in this Windows session (as another user).", "MetricLens", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }
            if (!first)
            {
                _instance.Dispose();
                _instance = null;
                Log.Info("MetricLens is already running: showing its window instead of starting again.");
                bool shown = ShowRunning();
                bool files = e.Args.Any(a => !a.StartsWith("-"));
                if (!shown || files)
                    MessageBox.Show("MetricLens is already running." + (files ? " Drop the files on its window to open them there." : ""), "MetricLens", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }
            // The data folder is admin-only from the start (the service makes sure again at its start).
            try { DataFolder.EnsureCreated(); } catch (Exception ex) { Log.Warn("The data folder could not be created: " + ex.Message); }
            DispatcherUnhandledException += OnUiError;
            AppDomain.CurrentDomain.UnhandledException += (s, a) => Log.Error("Unhandled: " + a.ExceptionObject);
            var w = new MainWindow();
            w.Show();
            // Files given on the command line (or dropped on the program) open as runs.
            foreach (var f in e.Args.Where(a => !a.StartsWith("-")).Take(4)) w.Workspace.OpenFile(f);
            // First start, or something MetricLens needs is missing (PawnIO, the collector service): the setup window.
            w.Dispatcher.BeginInvoke(new Action(() => { if (SetupWindow.Needed(w.Workspace.S)) new SetupWindow(w).ShowDialog(); }), DispatcherPriority.ApplicationIdle);
        }

        protected override void OnExit(ExitEventArgs e)
        {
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
        public static async void InstallPawnIo(MainWindow w, Action<string> done)
        {
            w.Workspace.Say("Installing PawnIO with winget…");
            if (done != null) done("Installing PawnIO with winget…");
            string msg = "";
            bool ok = await System.Threading.Tasks.Task.Run(() => PawnIo.Install(out msg));
            w.Workspace.Say(msg);
            if (done != null) done(msg);
            if (!ok) MessageBox.Show(w, msg, "PawnIO driver", MessageBoxButton.OK, MessageBoxImage.Warning);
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
                MessageBox.Show(e.Exception.Message + "\n\nDetails are in " + Paths.ViewerLog + ". MetricLens keeps running.", "MetricLens", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _showingError = false;
                _lastError = DateTime.Now;
            }
        }
    }
}
