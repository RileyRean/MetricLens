using System;
using System.Collections.Generic;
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
        // What the pause item does now (its text is translated).
        bool _pauseStops = true;
        readonly MainWindow _win;
        bool _busy;
        // The tooltip says that recording is paused.
        bool _paused;
        // Alerts and hardware errors: state.json is read on a worker every few seconds, also while the window is hidden
        // (that is when a notification matters). Notices from before this viewer started are not shown again.
        readonly System.Windows.Threading.DispatcherTimer _notices = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        DateTime _seen = DateTime.Now;
        bool _reading;

        public Tray(MainWindow win)
        {
            _win = win;
            var menu = _menu = new WinForms.ContextMenuStrip();
            var open = new WinForms.ToolStripMenuItem(Loc.T("Open MetricLens"), null, (s, e) => UI(() => _win.ShowFromTray()));
            open.Font = new Font(open.Font, FontStyle.Bold);
            menu.Items.Add(open);
            _pause = new WinForms.ToolStripMenuItem(Loc.T("Pause recording"), null, (s, e) => TogglePause());
            menu.Items.Add(_pause);
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(Loc.T("Quit MetricLens"), null, (s, e) => UI(() => App.Quit()));
            // The collector's state when the menu opens (state.json, no service query: opening must stay instant).
            menu.Opening += (s, e) => ShowPauseItem();
            _icon = new WinForms.NotifyIcon { Icon = AppIcon(), Text = Loc.T("MetricLens"), Visible = true, ContextMenuStrip = menu };
            _icon.MouseClick += (s, e) => { if (e.Button == WinForms.MouseButtons.Left) UI(() => _win.ShowFromTray()); };
            _icon.BalloonTipClicked += (s, e) => UI(() => _win.ShowFromTray());
            _notices.Tick += (s, e) => CheckNotices();
            _notices.Start();
        }

        async void CheckNotices()
        {
            if (_reading) return;
            _reading = true;
            try
            {
                var st = await Task.Run(() => CollectorState.Load());
                // Resumed elsewhere (Settings, Collector) or by Windows.
                if (_paused && !_busy && st != null && st.IsAlive()) ShowPaused(false);
                if (st == null || st.Alerts == null) return;
                var fresh = CollectorNotice.Newer(st.Alerts, _seen);
                if (fresh.Count == 0) return;
                _seen = fresh[fresh.Count - 1].Time;
                foreach (var n in fresh) Log.Info("Collector notice: " + n.Text);
                if (!_win.Workspace.S.Notifications) return;
                string title, text;
                bool error;
                CollectorNotice.Balloon(fresh, out title, out text, out error);
                _icon.ShowBalloonTip(10000, title, text, error ? WinForms.ToolTipIcon.Error : WinForms.ToolTipIcon.Warning);
                if (_win.IsVisible) _win.Workspace.Say(title + ": " + text);
            }
            catch (Exception ex) { Log.Warn("Tray: notices not read: " + ex.Message); }
            finally { _reading = false; }
        }

        void ShowPaused(bool paused)
        {
            _paused = paused;
            _icon.Text = paused ? Loc.T("MetricLens (recording paused)") : Loc.T("MetricLens");
        }

        void ShowPauseItem()
        {
            if (_busy) { _pause.Enabled = false; return; }
            CollectorState st = null;
            try { st = CollectorState.Load(); } catch { }
            bool running = st != null && st.IsAlive();
            _pauseStops = running;
            _pause.Text = running ? Loc.T("Pause recording") : Loc.T("Resume recording");
            _pause.ToolTipText = running
                ? Loc.T("Stops the collector service until you resume it or Windows starts again. Its files are closed properly.")
                : Loc.T("Starts the collector service.");
            _pause.Enabled = true;
        }

        // sc.exe takes a few seconds to stop a service, so it runs on a worker; the result shows in the status bar.
        async void TogglePause()
        {
            if (_busy) return;
            _busy = true;
            try
            {
                bool running = _pauseStops;
                bool stopped = false;
                string msg = await Task.Run(() =>
                {
                    if (!running) return ServiceControl.State() == "not installed" ? Loc.T("The collector service is not installed: run the setup (Collector in the menu).") : ServiceControl.Start();
                    return ServiceControl.Stop(out stopped);
                });
                bool paused = running && stopped;
                if (paused) msg = Loc.F("Recording paused: {0} Resume it from the tray icon or the Collector settings.", msg);
                Log.Info("Tray: " + msg);
                UI(() => _win.Workspace.Say(msg));
                // Hidden in the tray, the status bar is not seen: a note from the icon instead.
                if (!_win.IsVisible) _icon.ShowBalloonTip(8000, Loc.T("MetricLens"), msg.Length > 250 ? msg.Substring(0, 247) + "..." : msg, WinForms.ToolTipIcon.Info);
                ShowPaused(paused);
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
            _notices.Stop();
            _icon.Visible = false;
            _icon.Dispose();
            _menu.Dispose();
        }
    }
}
