using System;
using System.Threading.Tasks;
using MetricLens.Collector;

namespace MetricLens.Viewer
{
    // Pauses and resumes recording: stops or starts the collector service, which closes its files properly. The left rail,
    // Home, the tray menu and the tray panel all use this, so they agree on what is going on. Used from the UI thread.
    public static class RecordingControl
    {
        // The service needs a moment to stop or to write its first state: until then the asked-for state is shown.
        static readonly TimeSpan Settle = TimeSpan.FromSeconds(12);
        static DateTime _settled = DateTime.MinValue;
        static bool _target;

        // A pause or resume is being carried out.
        public static bool Busy { get; private set; }

        // Paused from MetricLens (not stopped by Windows or never set up).
        public static bool Paused { get; private set; }

        // Whether recording is on, for a switch: the asked-for state while the service changes, then the collector's own.
        public static bool IsOn(CollectorState st)
        {
            bool alive = st != null && st.IsAlive();
            if (Busy || DateTime.UtcNow < _settled) return _target;
            if (alive) Paused = false;
            return alive;
        }

        // sc.exe takes a few seconds to stop a service, so it runs on a worker. The result is said in the window's status
        // line and returned (null when another change is still running).
        public static async Task<string> Set(MainWindow w, bool on)
        {
            if (Busy) return null;
            Busy = true;
            _target = on;
            _settled = DateTime.MinValue;
            string msg;
            try
            {
                w.Workspace.Say(on ? Loc.T("Starting the collector…") : Loc.T("Stopping the collector…"));
                bool ok = false;
                msg = await Task.Run(() =>
                {
                    if (!on) return ServiceControl.Stop(out ok);
                    string state = ServiceControl.State();
                    if (state == "not installed") return Loc.T("The collector service is not installed: run the setup (Collector, Status).");
                    string r = ServiceControl.Start();
                    state = ServiceControl.State();
                    ok = state == "running" || state == "starting";
                    return r;
                });
                if (ok) { _settled = DateTime.UtcNow + Settle; Paused = !on; }
                if (ok && !on) msg = Loc.F("Recording paused: {0} Switch it on again in the left menu or from the tray icon.", msg);
                Log.Info("Recording " + (on ? "on" : "off") + ": " + msg);
            }
            catch (Exception ex)
            {
                Log.Warn("Recording " + (on ? "on" : "off") + ": " + ex.Message);
                msg = Loc.F("The collector could not be asked: {0}", ex.Message);
            }
            finally { Busy = false; }
            w.Workspace.Say(msg);
            return msg;
        }
    }
}
