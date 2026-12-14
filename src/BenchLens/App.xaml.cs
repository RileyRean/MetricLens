using System;
using System.Linq;
using System.Windows;
using System.Windows.Threading;

namespace BenchLens.Viewer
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
        }

        void OnUiError(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Log.Error("UI error: " + e.Exception);
            MessageBox.Show(e.Exception.Message, "BenchLens", MessageBoxButton.OK, MessageBoxImage.Warning);
            e.Handled = true;
        }
    }
}
