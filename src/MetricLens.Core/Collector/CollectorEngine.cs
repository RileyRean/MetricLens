using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MetricLens.Data;

namespace MetricLens.Collector
{
    // The collector: reads the chosen sensors at every poll and writes them to the session file (one per collector start,
    // and a new one when it is a day old). While a benchmark runs it also writes a capture: the last PreRollSeconds from
    // memory, the benchmark, and PostRollSeconds after it ended. Both files survive a crash (see RecordingWriter).
    // Files get the wall clock (Now); every interval is measured on a steady clock made from it (Steady), so a clock that
    // goes back (daylight saving ends, a time sync) does not stop the timed work, and one that jumps ahead (sleep, daylight
    // saving starts, a time sync) does not count the jump: an alert's seconds, a post-roll or a benchmark's length only
    // count the time the collector polled.
    public sealed class CollectorEngine : IDisposable
    {
        sealed class Capture
        {
            public RecordingWriter W;
            public string Name = "";
            public string Process = "";
            public bool Manual;
            // "game" for a game capture (GameWatcher), else "".
            public string Source = "";
            public DateTime? IdleSince;
            public DateTime? RunningSince;
            public double BenchSeconds;
            // Frame times (PresentMon) for this capture, and the row written with the frame series after the sensors.
            public FrameCapture Frames;
            public float[] Row;
        }

        readonly Func<CollectorSettings, ISensorSource> _open;
        readonly Func<IEnumerable<string>> _processes;
        public Func<DateTime> Now = () => DateTime.Now;
        // The UTC time written to state.json (CollectorState.UpdatedUtc), so the viewer's IsAlive does not depend on daylight
        // saving.
        public Func<DateTime> UtcNow = () => DateTime.UtcNow;
        // The most the steady clock moves between two polls (at least 3 intervals): a longer step of the wall clock (sleep,
        // daylight saving, a time sync) counts only this much.
        public double MaxStepSeconds = 5;
        public bool AsService;
        public string Version = "";
        // Seconds between benchmark scans, catalog writes, PawnIO checks and state writes (shorter in tests). The catalog
        // updates every sensor of every device (not only the recorded ones), so it is written rarely: at the start, every
        // 10 minutes and when the viewer asks (CollectorCommand.RefreshCatalog).
        public double ScanSeconds = 2, CatalogSeconds = 600, PawnIoSeconds = 60, StateSeconds = 5;
        // The commands folder is looked at no more often than this.
        public double CommandSeconds = 1;
        // Whether the PawnIO driver is installed (replaced in the tests).
        public Func<bool> PawnIoInstalled = PawnIo.IsInstalled;
        // Makes a chosen recordings folder (not the data folder) ready and safe for the service: creates it with sessions\,
        // captures\ and kept\. Returns null when it may be used, else a short reason. RecordingsFolder.Prepare: on Windows a
        // folder directly on a drive, created locked; elsewhere (tests) it refuses links. Tests may replace it.
        public Func<string, string> PrepareFolder = RecordingsFolder.Prepare;
        // A refresh-catalog request is honoured at most this often: the viewer sends one whenever its settings open, and
        // each one reads every sensor of every device.
        public double CatalogRequestSeconds = 60;
        // A session file this old is closed and a new one started ("new day"), after the capture if one is running, so no
        // file grows without end and the viewer never has to load more than a day.
        public double SessionHours = 24;
        // After the sensors could not be opened again, the settings are looked at again only after this long.
        public double SensorRetrySeconds = 60;
        // Starts frame time recording for a capture: (process, frames side file, seconds since the capture's first sample)
        // -> a running FrameCapture, or null with the reason in the log. Tests replace it; see FrameCapture.Start.
        public Func<string, string, double, FrameCapture> StartFrames;
        // FrameCapture.Stop runs on a worker (it waits for PresentMon to end its trace session); Stop waits for these.
        readonly List<System.Threading.Tasks.Task> _frameStops = new List<System.Threading.Tasks.Task>();
        string _framesNote = "";
        bool _pawnAtOpen, _catalogAskLogged;
        // Opens the WHEA event source (the System event log in the service; null: hardware errors are not watched).
        public Func<IWheaSource> OpenWhea;
        // Processes with their paths for game detection (null: GameWatcher.Processes, or the names from the constructor's
        // list without paths when one was given, as in the tests).
        public Func<IList<ProcInfo>> ProcessList;
        // RogControl's state file (RogControlState), read when a capture starts.
        public string RogStatePath = RogControlState.DefaultPath;
        readonly bool _ownProcesses;
        IWheaSource _whea;
        readonly WheaInbox _inbox = new WheaInbox();
        // The last WHEA event written (state.json), so the next start goes on after it.
        readonly WheaMark _wheaMark = new WheaMark();
        readonly AlertEvaluator _alerts = new AlertEvaluator();
        readonly GameWatcher _games = new GameWatcher();
        readonly List<CollectorNotice> _notices = new List<CollectorNotice>();
        string _alertsKey = "";

        CollectorSettings _s;
        DateTime _settingsWrite = DateTime.MinValue;
        string _settingsPath = "";
        string _hwKey = "", _colKey = "";
        ISensorSource _src;
        List<SensorInfo> _cols = new List<SensorInfo>();
        // A row the ring buffer no longer needs, reused for the next sample instead of a new array per poll.
        float[] _spare;
        // The recordings folder new files go to (Paths.RecordingsBase, or the data folder when that cannot be used).
        string _base = "";
        string _folderMessage = "";
        bool _catalogDue;
        RecordingWriter _session;
        Capture _cap;
        // A poll kept for the pre-roll: its wall time (written to files) and its steady time (for its age).
        struct RingRow
        {
            public DateTime Wall, At;
            public float[] Row;
        }
        readonly Queue<RingRow> _ring = new Queue<RingRow>();
        readonly BenchmarkWatcher _bench = new BenchmarkWatcher();
        // _wall: the wall clock at the last Clock(); _now: the steady clock then. All the _last... times are steady.
        DateTime _wall, _now, _wallPrev = DateTime.MinValue;
        TimeSpan _clockShift;
        DateTime _started, _lastScan, _lastState, _lastCatalog, _lastPawnCheck, _lastCommands, _lastRetention, _lastRotate, _lastError;
        DateTime _sessionOpened, _sessionOpenedWall, _sensorRetry = DateTime.MinValue;
        // What the sensors lack, why the session file is missing, and settings that cannot be read, for state.json.
        string _message = "", _fileMessage = "", _settingsMessage = "";
        bool _sessionBroken, _stopped;

        public CollectorEngine(Func<CollectorSettings, ISensorSource> open, Func<IEnumerable<string>> processes)
        {
            _open = open;
            _processes = processes ?? BenchmarkWatcher.ProcessNames;
            _ownProcesses = processes == null;
        }

        public int IntervalMs { get { return _s != null ? _s.IntervalMs : 1000; } }
        public string SessionPath { get { return _session != null ? _session.Path : ""; } }
        public string CapturePath { get { return _cap != null ? _cap.W.Path : ""; } }
        public IList<SensorInfo> Columns { get { return _cols; } }
        public string RecordingsBase { get { return _base; } }

        // The steady clock: the wall clock plus every step it went back so far, minus what it jumped ahead beyond
        // MaxStepSeconds. Never goes back, and moves at most that much between two polls.
        internal DateTime Steady(DateTime wall)
        {
            if (_wallPrev != DateTime.MinValue && wall < _wallPrev)
            {
                // Counted as one poll after the last one.
                _clockShift += (_wallPrev - wall) + TimeSpan.FromMilliseconds(IntervalMs);
                Log.Info("The clock went back by " + (_wallPrev - wall).TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s; the files keep the clock's time.");
            }
            else if (_wallPrev != DateTime.MinValue)
            {
                var most = TimeSpan.FromSeconds(Math.Max(MaxStepSeconds, 3 * IntervalMs / 1000.0));
                var step = wall - _wallPrev;
                if (step > most)
                {
                    // Sleep, daylight saving starting, a time sync: the files keep the clock's time (a gap), the timers
                    // count only the most one poll may take.
                    _clockShift -= step - most;
                    // The samples before the jump are not "the last seconds" any more: a capture starting now must not
                    // write them as its pre-roll (nor measure its frame offset from them).
                    _ring.Clear();
                    _spare = null;
                    Log.Info("The clock went ahead by " + step.TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s since the last poll (sleep or a time change); timers count "
                        + most.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture) + " s of it, the files keep the clock's time.");
                }
            }
            _wallPrev = wall;
            return wall + _clockShift;
        }

        void Clock()
        {
            _wall = Now();
            _now = Steady(_wall);
        }

        public void Start()
        {
            Clock();
            _started = _wall;
            Directory.CreateDirectory(Paths.Root);
            Directory.CreateDirectory(Paths.Commands);
            _settingsPath = Paths.Settings;
            bool existed = File.Exists(_settingsPath);
            _s = CollectorSettings.Load();
            if (!existed) _s.Save();
            _settingsWrite = SettingsTime();
            _games.Found = FoundGames.Load();
            MarkPrevious();
            OpenSensors(null);
            OpenSession("");
            SyncWhea();
            WriteCatalog();
            WriteState(true);
            // A trace session a crash of the last run left behind (PresentMon's ETW session outlives its process).
            if (OperatingSystem.IsWindows()) _frameStops.Add(System.Threading.Tasks.Task.Run(() => FrameCapture.EndLeftovers()));
            _lastScan = _lastCatalog = _lastPawnCheck = _lastState = _lastRotate = _now;
            _lastRetention = _lastCommands = DateTime.MinValue;
            Log.Info("Collector started: " + _cols.Count + " sensors every " + _s.IntervalMs + " ms to " + SessionPath);
        }

        // Checked at every poll: one call (a missing file gives a fixed time in 1601, so no File.Exists first).
        DateTime SettingsTime()
        {
            try { return File.GetLastWriteTimeUtc(_settingsPath); } catch { return DateTime.MinValue; }
        }

        // A session or capture the last run left open ended in a crash (of the PC, or of the collector).
        void MarkPrevious()
        {
            var old = CollectorState.Load();
            if (old == null) return;
            _wheaMark.RecordId = old.WheaRecordId;
            // No hardware error written so far: those since the last run was alive count (the one that ended it, above all).
            _wheaMark.TimeUtc = old.WheaRecordId > 0 ? old.WheaTimeUtc : old.UpdatedUtc;
            if (old.Alerts != null) _notices.AddRange(old.Alerts.Where(n => n != null).Take(CollectorNotice.Keep));
            const string note = "unexpected: the PC or the collector stopped without closing this file (found at the next start)";
            foreach (var p in new[] { old.SessionPath, old.CapturePath })
            {
                if (string.IsNullOrEmpty(p) || !File.Exists(p)) continue;
                string why = MayMark(p);
                if (why != null) { Log.Warn("Not marked: " + p + " (" + why + ")"); continue; }
                if (RecordingWriter.MarkUnexpectedEnd(p, note))
                    Log.Warn("The last run did not close " + p + "; marked as ended unexpectedly.");
            }
        }

        // Null when a file from state.json may get its end line: it is in sessions\ or captures\ of the data folder, or of
        // a recordings folder PrepareFolder accepts, with no link on the way.
        string MayMark(string path)
        {
            string full = Path.GetFullPath(path);
            string dir = Path.GetDirectoryName(full);
            string sub = Path.GetFileName(dir);
            if (!string.Equals(sub, "sessions", StringComparison.OrdinalIgnoreCase) && !string.Equals(sub, "captures", StringComparison.OrdinalIgnoreCase))
                return "not in a recordings folder";
            string b = Path.GetDirectoryName(dir);
            if (string.IsNullOrEmpty(b)) return "not in a recordings folder";
            if (Paths.SameFolder(b, Paths.Root)) return null;
            string why;
            if (!CollectorSettings.CheckRecordingsFolder(b, out why)) return why;
            why = Prepare(b);
            if (why != null) return why;
            return LinkNow(dir) ? "a link to another place" : null;
        }

        // Opens the sensor reader for _s. LibreHardwareMonitor keeps the driver and its locks in shared (static) state that
        // closing a reader tears down, so the old reader is closed first, never after the new one opened. If the new one
        // cannot be opened, the reader for fallback (the settings before) is opened again, or none at all (empty values,
        // tried again later), and false is returned. At the start, with no old reader, none at all (RetrySensors).
        bool OpenSensors(CollectorSettings fallback)
        {
            var old = _src;
            if (old != null) { _src = null; try { old.Dispose(); } catch { } }
            try { _src = _open(_s); }
            catch (Exception ex)
            {
                if (old == null)
                {
                    // At the start: record without sensors (empty files, but the service runs, state.json says why) and try
                    // again every SensorRetrySeconds (RetrySensors).
                    _src = new NoSensors();
                    _sensorRetry = _now.AddSeconds(SensorRetrySeconds);
                    _message = "The sensors could not be opened: " + ex.Message + " Tried again every " + SensorRetrySeconds.ToString("0", CultureInfo.InvariantCulture) + " s.";
                    Log.Error(_message);
                    return false;
                }
                Log.Error("The sensors could not be opened with the new settings: " + ex.Message);
                try { _src = _open(fallback ?? _s); Log.Info("The sensors are read with the earlier settings until the new ones work."); }
                catch (Exception again)
                {
                    _src = new NoSensors();
                    Log.Error("The sensors could not be opened at all; tried again later: " + again.Message);
                }
                try { _src.Select(_cols); } catch { }
                return false;
            }
            Opened();
            return true;
        }

        // A sensor reader for _s is open: what it lacks goes into the message.
        void Opened()
        {
            _hwKey = _s.HardwareKey();
            _pawnAtOpen = PawnIoInstalled();
            _message = "";
            if (_s.Cpu && !_src.HasCpuTemperature())
                _message = _pawnAtOpen
                    ? "No CPU temperature although PawnIO is installed. Restart Windows once after installing PawnIO; if it stays, see collector.log."
                    : "PawnIO driver not installed: no CPU temperatures, clocks or power. Install it in the viewer's Settings window, or: " + PawnIo.ManualCommand;
            Log.Info(PawnIo.Describe());
            if (_message.Length > 0) Log.Warn(_message);
        }

        // No sensor reader could be opened (at the start, or none at all after a settings change): try again every
        // SensorRetrySeconds with the settings in effect, and start a new session file with the sensors when it works.
        void RetrySensors()
        {
            if (!(_src is NoSensors) || _now < _sensorRetry) return;
            _sensorRetry = _now.AddSeconds(SensorRetrySeconds);
            ISensorSource src;
            try { src = _open(_s); }
            catch (Exception ex) { Throttled("The sensors could still not be opened: " + ex.Message, _now); return; }
            _src = src;
            Log.Info("The sensors could be opened now.");
            Opened();
            OpenSession("sensors opened");
            _catalogDue = true;
        }

        // PawnIO was installed while the collector ran: open the sensors again (LibreHardwareMonitor looks for the driver
        // only when it opens) and start a new session file with the CPU sensors in it. No restart needed.
        void PawnIoArrived()
        {
            if (_pawnAtOpen || !_s.Cpu || !PawnIoInstalled()) return;
            Log.Info("PawnIO was installed; opening the sensors again.");
            // Not opened: _pawnAtOpen stays false, so it is tried again at the next check.
            if (!OpenSensors(_s)) return;
            OpenSession("PawnIO installed");
            WriteCatalog();
        }

        void ChooseColumns()
        {
            var cols = _src.All.Where(_s.IsRecorded).ToList();
            // The pre-roll stays when the columns are the same (a new day, a folder change): a benchmark starting right
            // after still gets its lead-in. Other columns make the rows in memory useless.
            bool same = cols.Count == _cols.Count && cols.Select(c => c.Id).SequenceEqual(_cols.Select(c => c.Id), StringComparer.OrdinalIgnoreCase);
            _cols = cols;
            _src.Select(_cols);
            _colKey = _s.ColumnsKey();
            if (!same) { _ring.Clear(); _spare = null; }
            _alertsKey = "";
            BindAlerts();
        }

        // ---------- alerts and hardware errors ----------

        // Looks the rules' sensors up again when the rules or the columns changed.
        void BindAlerts()
        {
            string key = string.Join(";", (_s.Alerts ?? new List<AlertRule>()).Select(a => a.Enabled + "|" + a.Key + "|" + a.CooldownSeconds + "|" + a.Name)) + "#" + _colKey;
            if (key == _alertsKey) return;
            _alertsKey = key;
            _alerts.Bind(_s.Alerts, _cols);
            if (_alerts.Unbound.Count > 0) Log.Info("Alert rules without a recorded sensor (not checked): " + string.Join("; ", _alerts.Unbound));
        }

        // Starts or stops watching the event log for WHEA errors as the settings say.
        void SyncWhea()
        {
            bool want = _s.WatchWhea && OpenWhea != null;
            if (want && _whea == null)
            {
                try
                {
                    _whea = OpenWhea();
                    if (_whea != null)
                    {
                        _whea.Start(new WheaMark(_wheaMark.RecordId, _wheaMark.TimeUtc), _inbox.Add);
                        Log.Info("Watching the System event log for hardware errors (WHEA-Logger).");
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("Hardware errors are not watched: " + ex.Message);
                    try { if (_whea != null) _whea.Dispose(); } catch { }
                    _whea = null;
                    // Not tried again at every settings change: only after a restart or when switched off and on.
                }
            }
            else if (!want && _whea != null)
            {
                try { _whea.Dispose(); } catch { }
                _whea = null;
                Log.Info("Hardware errors are no longer watched.");
            }
        }

        // The WHEA events that came in since the last poll: an event in the session and the capture each (at most 20 per
        // poll; the rest waits), the "any hardware error" alerts, and the list in state.json.
        void DrainWhea()
        {
            WheaEvent e;
            int n = 0;
            while (n < 20 && _inbox.TryTake(out e))
            {
                n++;
                // Also back to a small record id after the System log was cleared (WheaMark.Advance).
                _wheaMark.Advance(e);
                string text = Whea.Format(e, _wall);
                Log.Warn("Hardware error: " + text);
                Event(text, true);
                Notice("whea", text);
                int fired = _alerts.Whea(_now);
                for (int i = 0; i < fired; i++) Alert(_alerts.Text(_alerts.Fired(i), text.Substring("whea: ".Length)));
            }
            int dropped = _inbox.TakeDropped();
            if (dropped > 0)
            {
                string text = "whea: " + dropped + " more hardware errors not listed (too many at once)";
                Log.Warn(text);
                Event(text, true);
                Notice("whea", text);
            }
            _lastState = DateTime.MinValue;
        }

        void FireAlerts(int count)
        {
            for (int i = 0; i < count; i++) Alert(_alerts.Text(_alerts.Fired(i)));
            // state.json at this poll, so the viewer can tell at once.
            _lastState = DateTime.MinValue;
        }

        void Alert(string text)
        {
            Log.Warn("Alert: " + text);
            Event(text, true);
            Notice("alert", text);
        }

        void Notice(string kind, string text)
        {
            _notices.Add(new CollectorNotice { Time = _wall, Kind = kind, Text = text });
            if (_notices.Count > CollectorNotice.Keep) _notices.RemoveRange(0, _notices.Count - CollectorNotice.Keep);
        }

        // The process list for this scan: with paths when games are captured.
        IList<ProcInfo> GameProcesses()
        {
            if (ProcessList != null) return ProcessList();
            if (_ownProcesses) return GameWatcher.Processes();
            var list = new List<ProcInfo>();
            foreach (var n in _processes()) list.Add(new ProcInfo(n));
            return list;
        }

        // What keeps an automatic capture open: benchmarks (only when they are captured at all) and the game.
        int Running() { return (_s.AutoCapture ? _bench.Running.Count : 0) + (_games.Running != null ? 1 : 0); }

        // The recordings folder for new files: the chosen one when it passes the check and PrepareFolder accepts it,
        // otherwise the data folder, with a message for the viewer (state.json) and the log.
        string ChooseBase()
        {
            string wanted = _s.RecordingsFolder ?? "";
            string why;
            _folderMessage = "";
            if (wanted.Length > 0 && !CollectorSettings.CheckRecordingsFolder(wanted, out why))
                _folderMessage = "The recordings folder " + wanted + " cannot be used: " + why + " Recording to " + Paths.Root + " instead.";
            else
            {
                string b = Paths.RecordingsBase(_s);
                if (Paths.SameFolder(b, Paths.Root)) return UseRoot();
                why = Prepare(b);
                if (why == null) return b;
                _folderMessage = "The recordings folder " + b + " cannot be used: " + why + " Recording to " + Paths.Root + " instead.";
            }
            Log.Warn(_folderMessage);
            return UseRoot();
        }

        string UseRoot()
        {
            string root = Paths.Root;
            try
            {
                Directory.CreateDirectory(Paths.SessionsIn(root));
                Directory.CreateDirectory(Paths.CapturesIn(root));
            }
            catch (Exception ex) { Log.Error("The data folder could not be created: " + ex.Message); }
            return root;
        }

        // PrepareFolder, never throwing.
        string Prepare(string baseDir)
        {
            try { return (PrepareFolder ?? PrepareDefault)(baseDir); }
            catch (Exception ex) { return "It could not be prepared (" + ex.Message + ")."; }
        }

        // The standard preparation (RecordingsFolder.Prepare): on Windows a folder directly on a drive, created locked.
        public static string PrepareDefault(string baseDir) { return RecordingsFolder.Prepare(baseDir); }

        // Whether a link turned up in a chosen recordings folder since it was prepared (a user may write there). Checked right
        // before each file is created, appended to or deleted there. The data folder is admin-only and not checked.
        static bool LinkNow(string dir)
        {
            string b = Path.GetDirectoryName(Path.GetFullPath(dir));
            if (b == null || Paths.SameFolder(b, Paths.Root)) return false;
            return Paths.HasLink(dir) || Paths.HasLinkInChain(b);
        }

        static string NewPath(string dir, string name)
        {
            string path = Path.Combine(dir, name + ".csv");
            for (int n = 2; File.Exists(path); n++) path = Path.Combine(dir, name + " (" + n + ").csv");
            return path;
        }

        IEnumerable<KeyValuePair<string, string>> CommonMeta()
        {
            yield return new KeyValuePair<string, string>("interval_ms", _s.IntervalMs.ToString(CultureInfo.InvariantCulture));
            yield return new KeyValuePair<string, string>("collector", Version);
            foreach (var h in _src.All.Select(x => x.Hardware).Where(x => x.Length > 0).Distinct())
                yield return new KeyValuePair<string, string>("hardware", h);
        }

        // Closes the session file (and a capture) and starts a new one. A capture that was still needed (a manual one, or a
        // benchmark that still runs) goes on in a new capture file with the same name; the pre-roll is gone with the old
        // columns, so it starts at once.
        void OpenSession(string reason)
        {
            var cap = _cap;
            if (_cap != null) FinishCapture(reason.Length > 0 ? reason : "clean", true);
            if (_session != null) { _session.Close(reason.Length > 0 ? reason : "clean"); _session = null; }
            OpenSessionFile(reason);
            if (cap != null && (cap.Manual || (_s.AutoCapture && _bench.Running.Count > 0) || (cap.Source == "game" && _games.Running != null))) ContinueCapture(cap, reason);
        }

        void ContinueCapture(Capture old, string reason)
        {
            StartCapture(old.Name, old.Process, old.Manual, old.Source);
            if (_cap == null) return;
            // The time the benchmark ran so far counts, so a continued capture is not deleted as too short.
            _cap.BenchSeconds = old.BenchSeconds;
            _cap.RunningSince = old.Manual ? (DateTime?)null : _now;
            string text = "start: " + old.Name + " (continued: " + (reason.Length > 0 ? reason : "new file") + ")";
            SafeCapture(c => c.W.Event(_wall, text));
            Log.Info("Capture of " + old.Name + " continues in " + CapturePath);
        }

        void OpenSessionFile(string reason)
        {
            _sessionOpened = _now;
            _sessionOpenedWall = _wall;
            ChooseColumns();
            _base = ChooseBase();
            string dir = Paths.SessionsIn(_base);
            if (LinkNow(dir))
            {
                // Tried again in 30 s, when ChooseBase refuses the folder and the data folder is used.
                _session = null;
                _sessionBroken = true;
                Log.Warn("Session not started: " + dir + " is a link to another place now.");
                return;
            }
            string path = NewPath(dir, _wall.ToString("yyyy-MM-dd HH-mm-ss"));
            try
            {
                var meta = CommonMeta().ToList();
                if (reason.Length > 0) meta.Add(new KeyValuePair<string, string>("reason", reason));
                _session = new RecordingWriter(path, "session", _cols.Select(c => c.ToSeries()).ToList(), meta, _s.FlushToDiskSeconds);
                _sessionBroken = false;
                _fileMessage = "";
            }
            catch (Exception ex)
            {
                _session = null;
                _sessionBroken = true;
                _fileMessage = "The session file could not be created: " + ex.Message + " Tried again every 30 s.";
                Log.Error(_fileMessage);
            }
        }

        public void Tick()
        {
            Clock();
            // now: steady, for every interval; wall: written to the files.
            var now = _now;
            var wall = _wall;
            try
            {
                ReloadSettings();
                RetrySensors();
                if (_sessionBroken && (now - _lastRotate).TotalSeconds > 30) { _lastRotate = now; OpenSession("write error"); }
                // A day-old session file is closed and a new one started, after the capture if one runs.
                if (_session != null && _cap == null && ((now - _sessionOpened).TotalHours >= SessionHours || (_wall - _sessionOpenedWall).TotalHours >= SessionHours))
                {
                    _lastRotate = now;
                    Log.Info("The session file is " + SessionHours.ToString("0", CultureInfo.InvariantCulture) + " hours old; starting a new one.");
                    OpenSession("new day");
                }

                // The row goes into the ring buffer (pre-roll), so it is a new array, or one the ring buffer let go of.
                float[] row = _spare != null && _spare.Length == _cols.Count ? _spare : new float[_cols.Count];
                _spare = null;
                Array.Fill(row, float.NaN);
                try { _src.Read(_cols, row); }
                catch (Exception ex)
                {
                    Array.Fill(row, float.NaN);
                    Throttled("Sensor read failed: " + ex.Message, now);
                }

                if (_session != null)
                {
                    try { _session.Write(wall, row); }
                    catch (Exception ex)
                    {
                        Log.Error("Writing the session failed, a new file is started: " + ex.Message);
                        try { _session.Close("write error"); } catch { }
                        _session = null;
                        _sessionBroken = true;
                    }
                }
                _ring.Enqueue(new RingRow { Wall = wall, At = now, Row = row });
                while (_ring.Count > 0 && (now - _ring.Peek().At).TotalSeconds > _s.PreRollSeconds) _spare = _ring.Dequeue().Row;
                // No lambda here: a captured local would cost an allocation at every poll.
                if (_cap != null)
                {
                    try
                    {
                        if (_cap.Frames == null) _cap.W.Write(wall, row);
                        else
                        {
                            // The frame series after the sensors, into the capture's own row (no new array per poll).
                            Array.Copy(row, _cap.Row, row.Length);
                            _cap.Frames.Acc.Take(_cap.Row, row.Length);
                            _cap.W.Write(wall, _cap.Row);
                        }
                    }
                    catch (Exception ex) { CaptureFailed(ex); }
                }
                if (_alerts.Count > 0)
                {
                    int fired = _alerts.Evaluate(row, now);
                    if (fired > 0) FireAlerts(fired);
                }
                if (!_inbox.IsEmpty) DrainWhea();

                if ((now - _lastCommands).TotalSeconds >= CommandSeconds)
                {
                    _lastCommands = now;
                    foreach (var cmd in CollectorCommand.Take(10)) Handle(cmd);
                }

                if ((now - _lastScan).TotalSeconds >= ScanSeconds)
                {
                    _lastScan = now;
                    if (_s.CaptureGames || _games.Running != null)
                    {
                        var procs = GameProcesses();
                        var names = new List<string>(procs.Count);
                        foreach (var p in procs) names.Add(p.Name);
                        var g = _games.Scan(_s, procs, now, _cap != null && !_cap.Manual && _cap.Source != "game");
                        if (g != null)
                        {
                            if (g.NewlyFound) SaveFound(g);
                            Benchmark(g, true);
                        }
                        // After the games: a game that gives way to a benchmark ends in its own capture first.
                        foreach (var ch in _bench.Scan(_s.Benchmarks, names)) Benchmark(ch, false);
                    }
                    else foreach (var ch in _bench.Scan(_s.Benchmarks, _processes())) Benchmark(ch, false);
                }
                if (_cap != null && !_cap.Manual && _cap.IdleSince.HasValue && (now - _cap.IdleSince.Value).TotalSeconds >= _s.PostRollSeconds)
                    FinishCapture("clean", false);

                if ((now - _lastPawnCheck).TotalSeconds >= PawnIoSeconds) { _lastPawnCheck = now; PawnIoArrived(); }
                if (_catalogDue || (now - _lastCatalog).TotalSeconds >= CatalogSeconds)
                {
                    _catalogDue = false;
                    _lastCatalog = now;
                    WriteCatalog();
                    NewSensors(now);
                }
                if ((now - _lastState).TotalSeconds >= StateSeconds) { _lastState = now; WriteState(true); }
                if ((now - _lastRetention).TotalHours >= 1)
                {
                    _lastRetention = now;
                    FolderBack();
                    Retention.Run(_s, new[] { SessionPath, CapturePath }, wall, _base);
                }
            }
            catch (Exception ex) { Throttled("Collector tick failed: " + ex, now); }
        }

        void Throttled(string m, DateTime now)
        {
            if ((now - _lastError).TotalSeconds < 60) return;
            _lastError = now;
            Log.Error(m);
        }

        void ReloadSettings()
        {
            var t = SettingsTime();
            if (t == _settingsWrite || _now < _sensorRetry) return;
            _settingsWrite = t;
            CollectorSettings s;
            if (!CollectorSettings.TryLoad(out s))
            {
                // Not the defaults instead: they would change what is recorded and where. Tried again in a minute.
                _settingsMessage = "settings.json could not be read; the earlier settings stay in use (see collector.log).";
                _settingsWrite = DateTime.MinValue;
                _sensorRetry = _now.AddSeconds(SensorRetrySeconds);
                return;
            }
            _settingsMessage = "";
            var before = _s;
            bool hw = s.HardwareKey() != _hwKey;
            bool cols = s.ColumnsKey() != _colKey;
            bool folderText = !string.Equals(s.RecordingsFolder, _s.RecordingsFolder, StringComparison.Ordinal);
            bool folder = folderText && !Paths.SameFolder(Paths.RecordingsBase(s), _base);
            _s = s;
            Log.Info("Settings changed" + (hw ? " (hardware)" : cols ? " (sensors)" : "") + (folderText ? " (recordings folder: " + (s.RecordingsFolder.Length > 0 ? s.RecordingsFolder : "default") + ")" : ""));
            if (hw && !OpenSensors(before))
            {
                // The old reader stays with the old settings; the new ones are tried again in a minute.
                _s = before;
                _settingsWrite = DateTime.MinValue;
                _sensorRetry = _now.AddSeconds(SensorRetrySeconds);
                return;
            }
            if (hw || cols || folder) OpenSession(folder ? "folder changed" : "settings changed");
            // Same folder in effect (for example another folder that cannot be used either): only the message changes,
            // unless the check now gives another folder.
            else if (folderText && !Paths.SameFolder(ChooseBase(), _base)) OpenSession("folder changed");
            BindAlerts();
            SyncWhea();
        }

        // The chosen folder could not be used at the last file change (a drive that was not there yet, a link): try it again
        // with the same checks, at most hourly and never during a capture, and move the session there when it works.
        void FolderBack()
        {
            if (_folderMessage.Length == 0 || _cap != null) return;
            string wanted = Paths.RecordingsBase(_s);
            if (Paths.SameFolder(wanted, _base) || Prepare(wanted) != null) return;
            Log.Info("The recordings folder " + wanted + " can be used now.");
            OpenSession("folder changed");
        }

        // Hardware that appeared after the start (a GPU that woke up, a USB device): its sensors start a new session file,
        // at most every 10 minutes and never during a capture.
        void NewSensors(DateTime now)
        {
            var known = new HashSet<string>(_cols.Select(c => c.Id), StringComparer.OrdinalIgnoreCase);
            int added = _src.All.Count(x => _s.IsRecorded(x) && !known.Contains(x.Id));
            if (added == 0 || _cap != null || (now - _lastRotate).TotalMinutes < 10) return;
            _lastRotate = now;
            Log.Info(added + " new sensors found; starting a new session file.");
            OpenSession("new sensors found");
        }

        // ---------- benchmarks and captures ----------

        // A game noticed by its load is kept for the next time (FoundGames).
        void SaveFound(BenchmarkChange g)
        {
            Log.Info("Game found by its load: " + g.Name + " (" + g.Process + ")");
            _games.Found.Games[_games.Found.Games.Count - 1].Found = _wall;
            try { _games.Found.Save(); }
            catch (Exception ex) { Log.Warn("Found games not saved: " + ex.Message); }
        }

        // A benchmark or (game) a game started or ended.
        void Benchmark(BenchmarkChange ch, bool game)
        {
            var now = _now;
            string text = ch.Started ? "start: " + ch.Name + " (" + ch.Process + ")" : "end: " + ch.Name;
            Log.Info((game ? "Game " : "Benchmark ") + text);
            Event(text, false);
            if (ch.Started)
            {
                if (!game && !_s.AutoCapture) return;
                // Another game (or the game after its launcher), or a benchmark, within the time after a game gets its own capture.
                if (_cap != null && _cap.Source == "game" && !_cap.Manual && _cap.IdleSince.HasValue && (_cap.Name != ch.Name || _cap.Process != ch.Process))
                    FinishCapture("clean", false);
                if (_cap == null) StartCapture(ch.Name, ch.Process, false, game ? "game" : "");
                if (_cap == null) return;
                SafeCapture(c => c.W.Event(_wall, text));
                _cap.IdleSince = null;
                if (!_cap.RunningSince.HasValue) _cap.RunningSince = now;
            }
            else if (_cap != null)
            {
                SafeCapture(c => c.W.Event(_wall, text));
                if (_cap != null && !_cap.Manual && Running() == 0)
                {
                    if (_cap.RunningSince.HasValue) _cap.BenchSeconds += (now - _cap.RunningSince.Value).TotalSeconds;
                    _cap.RunningSince = null;
                    _cap.IdleSince = now;
                }
            }
            WriteState(true);
        }

        void StartCapture(string name, string process, bool manual, string source = "")
        {
            string dir = Paths.CapturesIn(_base);
            if (LinkNow(dir)) { Log.Warn("Capture not started: " + dir + " is a link to another place now."); return; }
            string path = NewPath(dir, _wall.ToString("yyyy-MM-dd HH-mm-ss") + " " + Paths.Safe(name));
            RecordingWriter w = null;
            FrameCapture frames = null;
            try
            {
                frames = TryFrames(process, path);
                var series = _cols.Select(c => c.ToSeries()).ToList();
                if (frames != null) series.AddRange(FrameSeries.All());
                var meta = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("benchmark", name),
                    new KeyValuePair<string, string>("process", process ?? ""),
                    new KeyValuePair<string, string>("pre_roll_s", _s.PreRollSeconds.ToString(CultureInfo.InvariantCulture)),
                    new KeyValuePair<string, string>("post_roll_s", _s.PostRollSeconds.ToString(CultureInfo.InvariantCulture))
                };
                if (source == "game") meta.Add(new KeyValuePair<string, string>("source", "game"));
                meta.AddRange(CommonMeta());
                meta.AddRange(RogMeta());
                if (frames != null) meta.Add(new KeyValuePair<string, string>("frames", Path.GetFileName(frames.FramesPath)));
                w = new RecordingWriter(path, "capture", series, meta, _s.FlushToDiskSeconds);
                foreach (var r in _ring) w.Write(r.Wall, r.Row);
                _cap = new Capture { W = w, Name = name, Process = process ?? "", Manual = manual, Source = source ?? "", Frames = frames, Row = frames != null ? new float[series.Count] : null };
                Log.Info("Capture started: " + path + " (" + _ring.Count + " samples before the start" + (frames != null ? ", frame times of " + frames.Process : "") + ")");
            }
            catch (Exception ex)
            {
                Log.Error("Capture not started: " + ex.Message);
                if (w != null) { try { w.Close("write error"); } catch { } }
                // Without a capture file the frames side file PresentMon already writes would be left alone: deleted once
                // PresentMon let go of it.
                if (frames != null) StopFrames(frames, w == null ? path : null);
                _cap = null;
            }
        }

        // RogControl's settings now, as rog.* meta lines (none when it is off, or the file is missing or refused).
        List<KeyValuePair<string, string>> RogMeta()
        {
            if (!_s.ReadRogControl || string.IsNullOrEmpty(RogStatePath)) return new List<KeyValuePair<string, string>>();
            string why;
            var list = RogControlState.Read(RogStatePath, _wall.ToUniversalTime(), out why);
            if (why.Length > 0) Log.Info("RogControl's settings not added to the capture: " + RogStatePath + " " + why + ".");
            return list;
        }

        void FinishCapture(string note, bool forced)
        {
            var c = _cap;
            if (c == null) return;
            _cap = null;
            if (c.RunningSince.HasValue) c.BenchSeconds += (_now - c.RunningSince.Value).TotalSeconds;
            c.RunningSince = null;
            if (c.Frames != null)
            {
                // The summary of the frames so far; PresentMon is stopped on a worker (it takes a moment). Sealed first, so
                // frames that arrive meanwhile go neither into the side file nor anywhere else.
                try
                {
                    c.Frames.Seal();
                    var st = c.Frames.Stats();
                    foreach (var kv in FrameCapture.SummaryMeta(st, c.Frames.LatencyAvg, c.Frames.InputLatencyAvg)) c.W.Meta(kv.Key, kv.Value);
                    if (st.Ok) Log.Info("Frame times of " + c.Frames.Process + ": " + st.Count + " frames, " + st.AvgFps.ToString("0.#", CultureInfo.InvariantCulture) + " FPS average, 1% low " + st.Low1.ToString("0.#", CultureInfo.InvariantCulture) + ", 0.1% low " + st.Low01.ToString("0.#", CultureInfo.InvariantCulture));
                }
                catch (Exception ex) { Log.Warn("Frame summary not written: " + ex.Message); }
            }
            c.W.Close(note);
            if (!c.Manual && !forced && c.BenchSeconds < _s.MinBenchmarkSeconds)
            {
                // By path, so only when that path still leads to the file just written.
                if (LinkNow(Path.GetDirectoryName(c.W.Path)) || !Paths.IsPlainFile(c.W.Path))
                    Log.Warn("Short capture of " + c.Name + " not deleted: its folder is a link to another place now.");
                else
                {
                    try { File.Delete(c.W.Path); } catch { }
                    // The frames side file goes with it, once PresentMon let go of it.
                    if (c.Frames != null) { StopFrames(c.Frames, c.W.Path); c.Frames = null; }
                    Log.Info("Capture of " + c.Name + " deleted: the benchmark ran only " + c.BenchSeconds.ToString("0", CultureInfo.InvariantCulture) + " s.");
                }
            }
            else Log.Info("Capture finished: " + c.W.Path);
            if (c.Frames != null) StopFrames(c.Frames, null);
            WriteState(true);
        }

        void SafeCapture(Action<Capture> a)
        {
            try { a(_cap); }
            catch (Exception ex) { CaptureFailed(ex); }
        }

        void CaptureFailed(Exception ex)
        {
            Log.Error("Writing the capture failed: " + ex.Message);
            try { _cap.W.Close("write error"); } catch { }
            if (_cap.Frames != null) StopFrames(_cap.Frames, null);
            _cap = null;
        }

        // ---------- frame times ----------

        // Starts PresentMon for the capture's process when frame times are on and the process is known. Null otherwise.
        FrameCapture TryFrames(string process, string capturePath)
        {
            _framesNote = "";
            if (!_s.RecordFrames || string.IsNullOrWhiteSpace(process)) return null;
            if (FrameCapture.SafeProcessName(process) == null) { _framesNote = "no frame times: unusable process name"; Log.Warn("No frame times for " + process + ": not a usable process name."); return null; }
            // The side file goes next to the capture, so the same check as for the capture itself.
            if (LinkNow(Path.GetDirectoryName(capturePath))) return null;
            string framesPath = FrameLog.PathFor(capturePath);
            // The pre-roll comes first in the capture: frame times count from its first sample.
            double offset = _ring.Count > 0 ? Math.Max(0, (_now - _ring.Peek().At).TotalSeconds) : 0;
            try
            {
                if (StartFrames != null) return StartFrames(process, framesPath, offset);
                // Not downloaded: nothing to say (frame times are optional).
                if (!Directory.Exists(MetricLens.Tools.PinnedTool.PresentMon.Dir)) { _framesNote = "no frame times: PresentMon not downloaded"; return null; }
                string why;
                var fc = FrameCapture.Start(process, framesPath, offset, _s.FlushToDiskSeconds, out why);
                if (fc == null) { _framesNote = "no frame times: " + why; Log.Warn("No frame times for " + process + ": " + why); }
                return fc;
            }
            catch (Exception ex)
            {
                Log.Warn("No frame times for " + process + ": " + ex.Message);
                return null;
            }
        }

        // Stops PresentMon on a worker; deleteFor: also delete the frames side file of that (deleted) capture afterwards.
        void StopFrames(FrameCapture fc, string deleteFor)
        {
            _frameStops.RemoveAll(t => t.IsCompleted);
            _frameStops.Add(System.Threading.Tasks.Task.Run(() =>
            {
                fc.Stop();
                if (deleteFor != null) Library.DeleteSideFiles(deleteFor);
            }));
        }

        void WaitForFrames()
        {
            try { System.Threading.Tasks.Task.WaitAll(_frameStops.ToArray(), TimeSpan.FromSeconds(15)); } catch { }
            _frameStops.Clear();
        }

        // An event at the time of the last Clock() (the wall clock: files keep the clock's time).
        void Event(string text, bool capture)
        {
            var wall = _wall;
            if (_session != null) { try { _session.Event(wall, text); } catch (Exception ex) { Log.Warn("Event not written: " + ex.Message); } }
            if (capture && _cap != null) SafeCapture(c => c.W.Event(wall, text));
        }

        void Handle(CollectorCommand cmd)
        {
            var now = _now;
            // One line of text (the writer also takes line breaks out), without blanks around it.
            string text = Csv.Text(cmd.Text).Trim();
            if (text.Length > 200) text = text.Substring(0, 200).TrimEnd();
            switch ((cmd.Command ?? "").ToLowerInvariant())
            {
                case CollectorCommand.Marker:
                    Event(text.Length > 0 ? text : "marker", true);
                    break;
                case CollectorCommand.CaptureStart:
                    string name = text.Length > 0 ? text : "Manual capture";
                    // A process for frame times only when it is a plain program name (FrameCapture.SafeProcessName).
                    string proc = FrameCapture.SafeProcessName(cmd.Process) ?? "";
                    if (_cap == null) StartCapture(name, proc, true);
                    Event("start: " + name, true);
                    WriteState(true);
                    break;
                case CollectorCommand.CaptureStop:
                    if (_cap == null) break;
                    Event("end: " + _cap.Name, true);
                    FinishCapture("clean", true);
                    break;
                case CollectorCommand.RefreshCatalog:
                    // The catalog written in the last minute (by a request, the timer or the start) is fresh enough.
                    if ((now - _lastCatalog).TotalSeconds >= CatalogRequestSeconds)
                    {
                        _catalogDue = true;
                        _catalogAskLogged = false;
                    }
                    else if (!_catalogAskLogged)
                    {
                        _catalogAskLogged = true;
                        Log.Info("Sensor list request ignored: it is written at most once a minute on request.");
                    }
                    break;
            }
        }

        // ---------- files for the viewer ----------

        void WriteCatalog()
        {
            try
            {
                var all = _src.Snapshot();
                _src.Select(_cols);
                Json.Write(Paths.Catalog, new SensorCatalog { Updated = _wall, Sensors = all });
            }
            catch (Exception ex) { Log.Warn("Sensor list not written: " + ex.Message); }
        }

        void WriteState(bool running)
        {
            try
            {
                Json.Write(Paths.State, new CollectorState
                {
                    Running = running,
                    Pid = Environment.ProcessId,
                    Version = Version,
                    AsService = AsService,
                    Started = _started,
                    Updated = _wall,
                    UpdatedUtc = UtcNow(),
                    IntervalMs = _s.IntervalMs,
                    SessionPath = SessionPath,
                    SessionSamples = _session != null ? _session.Samples : 0,
                    Columns = _cols.Count,
                    CapturePath = CapturePath,
                    CaptureName = _cap != null ? _cap.Name : "",
                    Frames = _cap != null && _cap.Frames != null ? "frame times of " + _cap.Frames.Process + ": " + _cap.Frames.Frames + " frames" : _cap != null ? _framesNote : "",
                    Benchmarks = _bench.Running.Keys.ToList(),
                    RecordingsBase = _base,
                    Alerts = _notices.ToList(),
                    WheaRecordId = _wheaMark.RecordId,
                    WheaTimeUtc = _wheaMark.TimeUtc,
                    Game = _games.Running ?? "",
                    Message = string.Join(" ", new[] { _message, _fileMessage, _settingsMessage, _folderMessage }.Where(m => m.Length > 0))
                });
            }
            catch (Exception ex) { Log.Warn("State not written: " + ex.Message); }
        }

        public void Stop(string note)
        {
            // Never started (Start failed before the settings were read): there is nothing to close or to report.
            if (_s == null) return;
            _stopped = true;
            Clock();
            if (_whea != null) { try { _whea.Dispose(); } catch { } _whea = null; }
            if (_cap != null)
            {
                Event("end: " + _cap.Name + " (collector stopped)", true);
                FinishCapture(note, true);
            }
            if (_session != null) { _session.Close(note); _session = null; }
            WaitForFrames();
            WriteState(false);
            Log.Info("Collector stopped (" + note + ").");
        }

        // Ends like a crash: files stay without their end line and the state still says running (tests only).
        internal void SimulateCrash()
        {
            if (_cap != null) { _cap.W.Abandon(); if (_cap.Frames != null) _cap.Frames.Stop(); _cap = null; }
            if (_session != null) { _session.Abandon(); _session = null; }
            _stopped = true;
        }

        // Stops like Stop("clean") when Stop was not called, also without an open file (a session that could not be
        // created), so state.json says Running = false.
        public void Dispose()
        {
            if (_whea != null) { try { _whea.Dispose(); } catch { } _whea = null; }
            // The sensor driver is closed even when closing the files failed (a full disk).
            try { if (!_stopped) Stop("clean"); }
            finally { if (_src != null) { try { _src.Dispose(); } catch { } _src = null; } }
        }
    }

    // No sensors: used while none can be opened (every value is empty).
    sealed class NoSensors : ISensorSource
    {
        public List<SensorInfo> All { get; } = new List<SensorInfo>();
        public void Select(IList<SensorInfo> columns) { }
        public void Read(IList<SensorInfo> columns, float[] into) { }
        public List<SensorInfo> Snapshot() { return new List<SensorInfo>(); }
        public bool HasCpuTemperature() { return false; }
        public void Dispose() { }
    }
}
