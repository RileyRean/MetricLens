using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MetricLens.Data;

namespace MetricLens.Collector
{
    // The collector: reads the chosen sensors at every poll and writes them to the session file (one per collector start,
    // so normally one per boot). While a benchmark runs it also writes a capture: the last PreRollSeconds from memory,
    // the benchmark, and PostRollSeconds after it ended. Both files survive a crash (see RecordingWriter).
    public sealed class CollectorEngine : IDisposable
    {
        sealed class Capture
        {
            public RecordingWriter W;
            public string Name = "";
            public bool Manual;
            public DateTime? IdleSince;
            public DateTime? RunningSince;
            public double BenchSeconds;
        }

        readonly Func<CollectorSettings, ISensorSource> _open;
        readonly Func<IEnumerable<string>> _processes;
        public Func<DateTime> Now = () => DateTime.Now;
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
        // captures\ and kept\. Returns null when it may be used, else a short reason. The service sets a Windows version that
        // also checks and sets the folder's permissions (MetricLens.Collector's Program.cs); the default refuses links.
        public Func<string, string> PrepareFolder = PrepareDefault;
        // A refresh-catalog request is honoured at most this often: any user may drop one into the commands folder, and
        // each one reads every sensor of every device.
        public double CatalogRequestSeconds = 60;
        bool _pawnAtOpen, _catalogAskLogged;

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
        readonly Queue<KeyValuePair<DateTime, float[]>> _ring = new Queue<KeyValuePair<DateTime, float[]>>();
        readonly BenchmarkWatcher _bench = new BenchmarkWatcher();
        DateTime _started, _lastScan, _lastState, _lastCatalog, _lastPawnCheck, _lastCommands, _lastRetention, _lastRotate, _lastError;
        string _message = "";
        bool _sessionBroken;

        public CollectorEngine(Func<CollectorSettings, ISensorSource> open, Func<IEnumerable<string>> processes)
        {
            _open = open;
            _processes = processes ?? BenchmarkWatcher.ProcessNames;
        }

        public int IntervalMs { get { return _s != null ? _s.IntervalMs : 1000; } }
        public string SessionPath { get { return _session != null ? _session.Path : ""; } }
        public string CapturePath { get { return _cap != null ? _cap.W.Path : ""; } }
        public IList<SensorInfo> Columns { get { return _cols; } }
        public string RecordingsBase { get { return _base; } }

        public void Start()
        {
            _started = Now();
            Directory.CreateDirectory(Paths.Root);
            Directory.CreateDirectory(Paths.Commands);
            _settingsPath = Paths.Settings;
            bool existed = File.Exists(_settingsPath);
            _s = CollectorSettings.Load();
            if (!existed) _s.Save();
            _settingsWrite = SettingsTime();
            MarkPrevious();
            OpenSensors();
            OpenSession("");
            WriteCatalog();
            WriteState(true);
            _lastScan = _lastCatalog = _lastPawnCheck = _lastState = _lastRotate = _started;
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

        void OpenSensors()
        {
            if (_src != null) { try { _src.Dispose(); } catch { } }
            _src = _open(_s);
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

        // PawnIO was installed while the collector ran: open the sensors again (LibreHardwareMonitor looks for the driver
        // only when it opens) and start a new session file with the CPU sensors in it. No restart needed.
        void PawnIoArrived()
        {
            if (_pawnAtOpen || !_s.Cpu || !PawnIoInstalled()) return;
            Log.Info("PawnIO was installed; opening the sensors again.");
            OpenSensors();
            OpenSession("PawnIO installed");
            WriteCatalog();
        }

        void ChooseColumns()
        {
            _cols = _src.All.Where(_s.IsRecorded).ToList();
            _src.Select(_cols);
            _colKey = _s.ColumnsKey();
            _ring.Clear();
            _spare = null;
        }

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

        // Creates the folder and its subfolders and refuses links on the way (enough where no permissions are set: tests).
        public static string PrepareDefault(string baseDir)
        {
            const string link = "It holds a link to another place, or is inside one.";
            if (Paths.HasLinkInChain(baseDir)) return link;
            try
            {
                Directory.CreateDirectory(baseDir);
                Directory.CreateDirectory(Paths.SessionsIn(baseDir));
                Directory.CreateDirectory(Paths.CapturesIn(baseDir));
                Directory.CreateDirectory(Paths.KeptIn(baseDir));
            }
            catch (Exception ex) { return "It could not be created (" + ex.Message + ")."; }
            // Again now that they exist: a subfolder may have been a link already.
            return Paths.HasLinkInChain(baseDir) ? link : null;
        }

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
            yield return new KeyValuePair<string, string>("interval_ms", _s.IntervalMs.ToString());
            yield return new KeyValuePair<string, string>("collector", Version);
            foreach (var h in _src.All.Select(x => x.Hardware).Where(x => x.Length > 0).Distinct())
                yield return new KeyValuePair<string, string>("hardware", h);
        }

        void OpenSession(string reason)
        {
            if (_cap != null) FinishCapture(reason.Length > 0 ? reason : "clean", true);
            if (_session != null) { _session.Close(reason.Length > 0 ? reason : "clean"); _session = null; }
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
            string path = NewPath(dir, Now().ToString("yyyy-MM-dd HH-mm-ss"));
            try
            {
                var meta = CommonMeta().ToList();
                if (reason.Length > 0) meta.Add(new KeyValuePair<string, string>("reason", reason));
                _session = new RecordingWriter(path, "session", _cols.Select(c => c.ToSeries()).ToList(), meta, _s.FlushToDiskSeconds);
                _sessionBroken = false;
            }
            catch (Exception ex)
            {
                _session = null;
                _sessionBroken = true;
                _message = "The session file could not be created: " + ex.Message;
                Log.Error(_message);
            }
        }

        public void Tick()
        {
            var now = Now();
            try
            {
                ReloadSettings();
                if (_sessionBroken && (now - _lastRotate).TotalSeconds > 30) { _lastRotate = now; OpenSession("write error"); }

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
                    try { _session.Write(now, row); }
                    catch (Exception ex)
                    {
                        Log.Error("Writing the session failed, a new file is started: " + ex.Message);
                        try { _session.Close("write error"); } catch { }
                        _session = null;
                        _sessionBroken = true;
                    }
                }
                _ring.Enqueue(new KeyValuePair<DateTime, float[]>(now, row));
                while (_ring.Count > 0 && (now - _ring.Peek().Key).TotalSeconds > _s.PreRollSeconds) _spare = _ring.Dequeue().Value;
                // No lambda here: a captured local would cost an allocation at every poll.
                if (_cap != null)
                {
                    try { _cap.W.Write(now, row); }
                    catch (Exception ex) { CaptureFailed(ex); }
                }

                if ((now - _lastCommands).TotalSeconds >= CommandSeconds)
                {
                    _lastCommands = now;
                    foreach (var cmd in CollectorCommand.Take(10)) Handle(cmd, now);
                }

                if ((now - _lastScan).TotalSeconds >= ScanSeconds)
                {
                    _lastScan = now;
                    foreach (var ch in _bench.Scan(_s.Benchmarks, _processes())) Benchmark(ch, now);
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
                    Retention.Run(_s, new[] { SessionPath, CapturePath }, now, _base);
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
            if (t == _settingsWrite) return;
            _settingsWrite = t;
            var s = CollectorSettings.Load();
            bool hw = s.HardwareKey() != _hwKey;
            bool cols = s.ColumnsKey() != _colKey;
            bool folderText = !string.Equals(s.RecordingsFolder, _s.RecordingsFolder, StringComparison.Ordinal);
            bool folder = folderText && !Paths.SameFolder(Paths.RecordingsBase(s), _base);
            _s = s;
            Log.Info("Settings changed" + (hw ? " (hardware)" : cols ? " (sensors)" : "") + (folderText ? " (recordings folder: " + (s.RecordingsFolder.Length > 0 ? s.RecordingsFolder : "default") + ")" : ""));
            if (hw) OpenSensors();
            if (hw || cols || folder) OpenSession(folder ? "folder changed" : "settings changed");
            // Same folder in effect (for example another folder that cannot be used either): only the message changes,
            // unless the check now gives another folder.
            else if (folderText && !Paths.SameFolder(ChooseBase(), _base)) OpenSession("folder changed");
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

        void Benchmark(BenchmarkChange ch, DateTime now)
        {
            string text = ch.Started ? "start: " + ch.Name + " (" + ch.Process + ")" : "end: " + ch.Name;
            Log.Info("Benchmark " + text);
            Event(now, text, false);
            if (ch.Started)
            {
                if (!_s.AutoCapture) return;
                if (_cap == null) StartCapture(ch.Name, ch.Process, false, now);
                if (_cap == null) return;
                SafeCapture(c => c.W.Event(now, text));
                _cap.IdleSince = null;
                if (!_cap.RunningSince.HasValue) _cap.RunningSince = now;
            }
            else if (_cap != null)
            {
                SafeCapture(c => c.W.Event(now, text));
                if (_cap != null && !_cap.Manual && _bench.Running.Count == 0)
                {
                    if (_cap.RunningSince.HasValue) _cap.BenchSeconds += (now - _cap.RunningSince.Value).TotalSeconds;
                    _cap.RunningSince = null;
                    _cap.IdleSince = now;
                }
            }
            WriteState(true);
        }

        void StartCapture(string name, string process, bool manual, DateTime now)
        {
            string dir = Paths.CapturesIn(_base);
            if (LinkNow(dir)) { Log.Warn("Capture not started: " + dir + " is a link to another place now."); return; }
            string path = NewPath(dir, now.ToString("yyyy-MM-dd HH-mm-ss") + " " + Paths.Safe(name));
            try
            {
                var meta = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("benchmark", name),
                    new KeyValuePair<string, string>("process", process ?? ""),
                    new KeyValuePair<string, string>("pre_roll_s", _s.PreRollSeconds.ToString()),
                    new KeyValuePair<string, string>("post_roll_s", _s.PostRollSeconds.ToString())
                };
                meta.AddRange(CommonMeta());
                var w = new RecordingWriter(path, "capture", _cols.Select(c => c.ToSeries()).ToList(), meta, _s.FlushToDiskSeconds);
                foreach (var kv in _ring) w.Write(kv.Key, kv.Value);
                _cap = new Capture { W = w, Name = name, Manual = manual };
                Log.Info("Capture started: " + path + " (" + _ring.Count + " samples before the start)");
            }
            catch (Exception ex) { Log.Error("Capture not started: " + ex.Message); _cap = null; }
        }

        void FinishCapture(string note, bool forced)
        {
            var c = _cap;
            if (c == null) return;
            _cap = null;
            if (c.RunningSince.HasValue) c.BenchSeconds += (Now() - c.RunningSince.Value).TotalSeconds;
            c.W.Close(note);
            if (!c.Manual && !forced && c.BenchSeconds < _s.MinBenchmarkSeconds)
            {
                // By path, so only when that path still leads to the file just written.
                if (LinkNow(Path.GetDirectoryName(c.W.Path)) || !Paths.IsPlainFile(c.W.Path))
                    Log.Warn("Short capture of " + c.Name + " not deleted: its folder is a link to another place now.");
                else
                {
                    try { File.Delete(c.W.Path); } catch { }
                    Log.Info("Capture of " + c.Name + " deleted: the benchmark ran only " + c.BenchSeconds.ToString("0") + " s.");
                }
            }
            else Log.Info("Capture finished: " + c.W.Path);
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
            _cap = null;
        }

        void Event(DateTime now, string text, bool capture)
        {
            if (_session != null) { try { _session.Event(now, text); } catch (Exception ex) { Log.Warn("Event not written: " + ex.Message); } }
            if (capture && _cap != null) SafeCapture(c => c.W.Event(now, text));
        }

        void Handle(CollectorCommand cmd, DateTime now)
        {
            string text = (cmd.Text ?? "").Trim();
            if (text.Length > 200) text = text.Substring(0, 200);
            switch ((cmd.Command ?? "").ToLowerInvariant())
            {
                case CollectorCommand.Marker:
                    Event(now, text.Length > 0 ? text : "marker", true);
                    break;
                case CollectorCommand.CaptureStart:
                    string name = text.Length > 0 ? text : "Manual capture";
                    if (_cap == null) StartCapture(name, "", true, now);
                    Event(now, "start: " + name, true);
                    WriteState(true);
                    break;
                case CollectorCommand.CaptureStop:
                    if (_cap == null) break;
                    Event(now, "end: " + _cap.Name, true);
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
                Json.Write(Paths.Catalog, new SensorCatalog { Updated = Now(), Sensors = all });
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
                    Updated = Now(),
                    IntervalMs = _s.IntervalMs,
                    SessionPath = SessionPath,
                    SessionSamples = _session != null ? _session.Samples : 0,
                    Columns = _cols.Count,
                    CapturePath = CapturePath,
                    CaptureName = _cap != null ? _cap.Name : "",
                    Benchmarks = _bench.Running.Keys.ToList(),
                    RecordingsBase = _base,
                    Message = string.Join(" ", new[] { _message, _folderMessage }.Where(m => m.Length > 0))
                });
            }
            catch (Exception ex) { Log.Warn("State not written: " + ex.Message); }
        }

        public void Stop(string note)
        {
            if (_cap != null)
            {
                Event(Now(), "end: " + _cap.Name + " (collector stopped)", true);
                FinishCapture(note, true);
            }
            if (_session != null) { _session.Close(note); _session = null; }
            WriteState(false);
            Log.Info("Collector stopped (" + note + ").");
        }

        // Ends like a crash: files stay without their end line and the state still says running (tests only).
        internal void SimulateCrash()
        {
            if (_cap != null) { _cap.W.Abandon(); _cap = null; }
            if (_session != null) { _session.Abandon(); _session = null; }
        }

        public void Dispose()
        {
            if (_session != null || _cap != null) Stop("clean");
            if (_src != null) { try { _src.Dispose(); } catch { } _src = null; }
        }
    }
}
