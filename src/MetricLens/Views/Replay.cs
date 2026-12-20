using System;
using System.Diagnostics;
using System.Windows.Threading;

namespace MetricLens.Viewer
{
    // Plays the compared runs back: the pinned cursor moves through time at 1, 5, 20 or 60 times real time, as RogControl's
    // Statistics page does. A DispatcherTimer moves Workspace's cursor; each tick only redraws the cursor layer and the
    // values table (Workspace.ReplayTo), and the window scrolls on when the cursor leaves it. Esc or a right click (which
    // free the cursor) stop it, and so does the end of the data.
    public sealed class Replay
    {
        public static readonly int[] Speeds = { 1, 5, 20, 60 };

        readonly Workspace _ws;
        readonly DispatcherTimer _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
        readonly Stopwatch _clock = new Stopwatch();
        double _from, _t;

        public bool Playing { get { return _timer.IsEnabled; } }
        public int Speed { get; set; }

        // Started, stopped or a new speed (the toolbar's button shows play or pause, the speed buttons the speed).
        public event Action Changed;

        public Replay(Workspace ws)
        {
            _ws = ws;
            Speed = Array.IndexOf(Speeds, ws.S.ReplaySpeed) >= 0 ? ws.S.ReplaySpeed : 5;
            _timer.Tick += (s, a) => Tick();
            ws.Rebuild += () => { if (Playing && ws.Runs.Count == 0) Stop(); };
        }

        public void Toggle() { if (Playing) Stop(); else Start(); }

        public void Start()
        {
            if (_ws.Runs.Count == 0) { _ws.Say(Loc.T("Open a recording first, then press play.")); return; }
            double lo, hi;
            _ws.DataRange(out lo, out hi);
            // From the cursor when there is one in the data, else from the left edge of the window.
            double t = _ws.Cursor.HasValue ? _ws.Cursor.Value : _ws.XMin;
            if (t < lo || t >= hi - 0.01) t = Math.Max(lo, Math.Min(_ws.XMin, hi));
            if (t >= hi - 0.01) t = lo;
            _from = _t = t;
            _clock.Restart();
            _ws.ReplayTo(t);
            _timer.Start();
            Fire();
            _ws.Say(Loc.F("Playing at {0}× — press pause, Esc or right-click a graph to stop.", Speed));
        }

        public void Stop()
        {
            if (!_timer.IsEnabled) return;
            _timer.Stop();
            _clock.Stop();
            // The "Playing at…" line would stay in the status bar after the replay ended.
            _ws.Say("");
            Fire();
        }

        // A new speed takes effect from where the cursor is now. Changed fires so the toolbar's speed buttons follow a
        // speed set from elsewhere.
        public void SetSpeed(int speed)
        {
            if (Speed == speed) return;
            Speed = speed;
            _ws.S.ReplaySpeed = speed;
            _ws.S.Save();
            if (Playing) { _from = _t; _clock.Restart(); _ws.Say(Loc.F("Playing at {0}× — press pause, Esc or right-click a graph to stop.", Speed)); }
            Fire();
        }

        void Tick()
        {
            // The cursor was freed (Esc, right click) or the runs were closed: stop.
            if (!_ws.Pinned || !_ws.Cursor.HasValue || _ws.Runs.Count == 0) { Stop(); return; }
            // Moved by hand (arrow keys, a click): go on from there.
            if (Math.Abs(_ws.Cursor.Value - _t) > 1e-6) { _from = _ws.Cursor.Value; _clock.Restart(); }
            double lo, hi;
            _ws.DataRange(out lo, out hi);
            _t = _from + _clock.Elapsed.TotalSeconds * Speed;
            if (_t >= hi) { _t = hi; _ws.ReplayTo(_t); Stop(); _ws.Say(Loc.T("Replay reached the end of the runs.")); return; }
            _ws.ReplayTo(_t);
        }

        void Fire() { var h = Changed; if (h != null) h(); }
    }
}
