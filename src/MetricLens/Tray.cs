using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using MetricLens.Collector;
using WinForms = System.Windows.Forms;

namespace MetricLens.Viewer
{
    // The icon in the notification area, as in RogControl: a click shows the small panel (TrayPanel); the menu opens the window,
    // pauses or resumes recording (RecordingControl) and quits MetricLens.
    // Shown while the viewer runs, so a window hidden to the tray can always be brought back.
    public sealed class Tray : IDisposable
    {
        readonly WinForms.NotifyIcon _icon;
        readonly WinForms.ContextMenuStrip _menu;
        readonly WinForms.ToolStripMenuItem _pause;
        // What the pause item does now (its text is translated).
        bool _pauseStops = true;
        readonly MainWindow _win;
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
            _icon.MouseClick += (s, e) => { if (e.Button == WinForms.MouseButtons.Left) UI(() => TrayPanel.Toggle(_win)); };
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
                // Paused or resumed anywhere (IsOn notices when the collector runs again).
                RecordingControl.IsOn(st);
                _icon.Text = RecordingControl.Paused ? Loc.T("MetricLens (recording paused)") : Loc.T("MetricLens");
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

        void ShowPauseItem()
        {
            if (RecordingControl.Busy) { _pause.Enabled = false; return; }
            CollectorState st = null;
            try { st = CollectorState.Load(); } catch { }
            bool running = RecordingControl.IsOn(st);
            _pauseStops = running;
            _pause.Text = running ? Loc.T("Pause recording") : Loc.T("Resume recording");
            _pause.ToolTipText = running
                ? Loc.T("Stops the collector service until you resume it or Windows starts again. Its files are closed properly.")
                : Loc.T("Starts the collector service.");
            _pause.Enabled = true;
        }

        async void TogglePause()
        {
            bool hidden = !_win.IsVisible;
            string msg = await RecordingControl.Set(_win, !_pauseStops);
            // Hidden in the tray, the status line is not seen: a note from the icon instead.
            if (msg != null && hidden) _icon.ShowBalloonTip(8000, Loc.T("MetricLens"), msg.Length > 250 ? msg.Substring(0, 247) + "..." : msg, WinForms.ToolTipIcon.Info);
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
            TrayPanel.CloseOpen();
            _icon.Visible = false;
            _icon.Dispose();
            _menu.Dispose();
        }
    }
}
