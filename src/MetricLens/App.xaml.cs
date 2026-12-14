using System;
using System.Linq;
using System.Windows;
using System.Windows.Threading;

namespace MetricLens.Viewer
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            Log.Init(Paths.ViewerLog);
            DispatcherUnhandledException += OnUiError;
            AppDomain.CurrentDomain.UnhandledException += (s, a) => Log.Error("Unhandled: " + a.ExceptionObject);
            var w = new MainWindow();
            w.Show();
            // Files given on the command line (or dropped on the program) open as runs.
            foreach (var f in e.Args.Where(a => !a.StartsWith("-")).Take(4)) w.Workspace.OpenFile(f);
            w.Dispatcher.BeginInvoke(new Action(() => AskPawnIo(w)), DispatcherPriority.ApplicationIdle);
        }

        // Like RogControl's PawnIoCheck: without the driver there are no CPU temperatures, clocks or power.
        static void AskPawnIo(MainWindow w)
        {
            if (PawnIo.IsInstalled() || w.Workspace.S.PawnIoDeclined) return;
            var r = MessageBox.Show(w,
                "MetricLens reads the CPU through the PawnIO driver (the same driver RogControl uses). It is not installed, so CPU temperatures, core clocks, CPU power and motherboard sensors cannot be recorded. GPU, load and battery sensors work without it.\n\n" +
                "Install PawnIO now with winget?\n\nYes = install now\nNo = not now, and do not ask at start again (the Settings window still offers it)",
                "PawnIO driver", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r == MessageBoxResult.Yes) InstallPawnIo(w, null);
            else { w.Workspace.S.PawnIoDeclined = true; w.Workspace.S.Save(); }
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
