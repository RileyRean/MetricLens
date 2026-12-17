using System;
using System.Drawing;
using System.Threading.Tasks;
using MetricLens.Collector;
using WinForms = System.Windows.Forms;

namespace MetricLens.Viewer
{
    // The icon in the notification area, as in RogControl: a click or Open shows the window; the menu also pauses or
    // resumes recording (stops or starts the collector service, which closes its files properly) and quits MetricLens.
    // Shown while the viewer runs, so a window hidden to the tray can always be brought back.
    public sealed class Tray : IDisposable
    {
        readonly WinForms.NotifyIcon _icon;
        readonly WinForms.ContextMenuStrip _menu;
        readonly WinForms.ToolStripMenuItem _pause;
        readonly MainWindow _win;
        bool _busy;

        public Tray(MainWindow win)
        {
            _win = win;
            var menu = _menu = new WinForms.ContextMenuStrip();
            var open = new WinForms.ToolStripMenuItem("Open MetricLens", null, (s, e) => UI(() => _win.ShowFromTray()));
            open.Font = new Font(open.Font, FontStyle.Bold);
            menu.Items.Add(open);
            _pause = new WinForms.ToolStripMenuItem("Pause recording", null, (s, e) => TogglePause());
            menu.Items.Add(_pause);
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("Quit MetricLens", null, (s, e) => UI(() => App.Quit()));
            // The collector's state when the menu opens (state.json, no service query: opening must stay instant).
            menu.Opening += (s, e) => ShowPauseItem();
            _icon = new WinForms.NotifyIcon { Icon = AppIcon(), Text = "MetricLens", Visible = true, ContextMenuStrip = menu };
            _icon.MouseClick += (s, e) => { if (e.Button == WinForms.MouseButtons.Left) UI(() => _win.ShowFromTray()); };
        }

        void ShowPauseItem()
        {
            if (_busy) { _pause.Enabled = false; return; }
            CollectorState st = null;
            try { st = CollectorState.Load(); } catch { }
            bool running = st != null && st.IsAlive();
            _pause.Text = running ? "Pause recording" : "Resume recording";
            _pause.ToolTipText = running
                ? "Stops the collector service until you resume it or Windows starts again. Its files are closed properly."
                : "Starts the collector service.";
            _pause.Enabled = true;
        }

        // sc.exe takes a few seconds to stop a service, so it runs on a worker; the result shows in the status bar.
        async void TogglePause()
        {
            if (_busy) return;
            _busy = true;
            try
            {
                bool running = _pause.Text.StartsWith("Pause");
                string msg = await Task.Run(() =>
                {
                    if (!running) return ServiceControl.State() == "not installed" ? "The collector service is not installed: run the setup (Collector in the menu)." : ServiceControl.Start();
                    return ServiceControl.Stop();
                });
                if (running && !msg.StartsWith("Not")) msg = "Recording paused: " + msg + " Resume it from the tray icon or the Collector settings.";
                Log.Info("Tray: " + msg);
                UI(() => _win.Workspace.Say(msg));
                // Hidden in the tray, the status bar is not seen: a note from the icon instead.
                if (!_win.IsVisible) _icon.ShowBalloonTip(8000, "MetricLens", msg.Length > 250 ? msg.Substring(0, 247) + "..." : msg, WinForms.ToolTipIcon.Info);
                _icon.Text = running && !msg.StartsWith("Not") ? "MetricLens (recording paused)" : "MetricLens";
            }
            catch (Exception ex) { Log.Warn("Tray: " + ex.Message); }
            finally { _busy = false; }
        }

        // The logo in the small tray size, from the icon built into the app; Windows' default icon if that fails.
        static Icon AppIcon()
        {
            try
            {
                var info = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/MetricLens.ico"));
                if (info != null) using (var s = info.Stream) return new Icon(s, WinForms.SystemInformation.SmallIconSize);
            }
            catch (Exception ex) { Log.Warn("Tray icon not loaded: " + ex.Message); }
            return SystemIcons.Application;
        }

        static void UI(Action a)
        {
            var app = System.Windows.Application.Current;
            if (app != null) app.Dispatcher.Invoke(a);
        }

        public void Dispose()
        {
            _icon.Visible = false;
            _icon.Dispose();
            _menu.Dispose();
        }
    }
}
