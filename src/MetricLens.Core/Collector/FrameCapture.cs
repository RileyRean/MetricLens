using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using MetricLens.Data;
using MetricLens.Tools;

namespace MetricLens.Collector
{
    // The frame times of one capture: runs PresentMon for the game or benchmark process and reads its CSV from standard
    // output on a thread of its own. Each frame goes into the accumulator (the collector's tick takes one row of frame
    // series per poll), the frames side file (FrameLog) and the list for the summary at the end (FrameStats).
    //
    // PresentMon runs as SYSTEM (the collector's rights), so only the pinned build is started (PinnedTool.PresentMon,
    // checked through handles that do not follow links right before each start, and held open without write sharing
    // until it runs), by its full path, without a shell, with a fixed argument list. It starts an ETW trace session, which
    // outlives a killed process: each capture gets its own session name ("MetricLens_Frames_<collector pid>_<n>", so ending
    // one never ends the next), Stop ends it with --terminate_existing_session before it kills what is left of the process
    // tree, the collector's start ends every MetricLens_Frames_ session a crash left behind (EndLeftovers, through
    // logman's list), and the process is in a job object that Windows kills when the collector goes away.
    public sealed class FrameCapture : IDisposable
    {
        public const string SessionPrefix = "MetricLens_Frames_";
        static int _sessions;
        public string SessionName { get; private set; } = "";

        // A new session name for this collector process.
        public static string NewSessionName()
        {
            return SessionPrefix + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "_" + Interlocked.Increment(ref _sessions).ToString(CultureInfo.InvariantCulture);
        }
        // Frames kept in memory for the summary (about 4 MB per million frames).
        public const int MaxFrames = FrameLog.MaxFrames;

        public readonly FrameAccumulator Acc = new FrameAccumulator();
        readonly PresentMonCsv _csv = new PresentMonCsv();
        readonly object _sync = new object();
        readonly List<float> _all = new List<float>();
        double _latSum, _inSum;
        long _latCount, _inCount;
        FrameLogWriter _log;
        readonly double _offset;
        double _cumulative;
        bool _finished, _sealed;
        Process _proc;
        ProcessJob _job;
        // PresentMon's checked files, held without write or delete sharing while it runs (rule 12); closed by Stop.
        List<ToolFile> _held;
        Thread _outThread, _errThread;
        public string FramesPath { get; private set; }
        public string Process { get; private set; }
        public long Frames { get { lock (_sync) return _all.Count; } }

        // offsetSeconds: from the capture's first sample to the start of PresentMon (the frames' times count from there).
        public FrameCapture(string framesPath, double offsetSeconds, int flushToDiskSeconds)
        {
            FramesPath = framesPath;
            _offset = offsetSeconds;
            if (!string.IsNullOrEmpty(framesPath)) _log = new FrameLogWriter(framesPath, flushToDiskSeconds);
        }

        // ---------- arguments ----------

        // A process name PresentMon may be given: a plain file name of letters, digits and " ._-()+", ending in .exe (added
        // when missing), at most 100 characters. Null when the name cannot be used (wildcards, paths, quotes).
        public static string SafeProcessName(string process)
        {
            string p = (process ?? "").Trim();
            if (p.Length == 0) return null;
            if (!p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) p += ".exe";
            if (p.Length > 100 || p.StartsWith(".") || p.StartsWith("-")) return null;
            foreach (char c in p)
                if (!(char.IsLetterOrDigit(c) || c == ' ' || c == '.' || c == '_' || c == '-' || c == '(' || c == ')' || c == '+')) return null;
            return p;
        }

        // The arguments for recording one process (by name, or by id when processId > 0) to standard output.
        public static List<string> Arguments(string processName, int processId, string sessionName)
        {
            if (!IsOurSession(sessionName)) throw new ArgumentException("Not a MetricLens session name: " + sessionName);
            var a = new List<string>();
            if (processId > 0) { a.Add("--process_id"); a.Add(processId.ToString(CultureInfo.InvariantCulture)); }
            else
            {
                string p = SafeProcessName(processName);
                if (p == null) throw new ArgumentException("Not a usable process name: " + processName);
                a.Add("--process_name"); a.Add(p);
            }
            a.Add("--output_stdout");
            a.Add("--no_console_stats");
            a.Add("--stop_existing_session");
            a.Add("--session_name"); a.Add(sessionName);
            return a;
        }

        // Ends a session of ours that is still there (a crash, a killed PresentMon).
        public static List<string> TerminateArguments(string sessionName)
        {
            if (!IsOurSession(sessionName)) throw new ArgumentException("Not a MetricLens session name: " + sessionName);
            return new List<string> { "--terminate_existing_session", "--session_name", sessionName };
        }

        // MetricLens_Frames_ followed by digits and underscores only.
        public static bool IsOurSession(string name)
        {
            if (name == null || !name.StartsWith(SessionPrefix, StringComparison.Ordinal) || name.Length == SessionPrefix.Length || name.Length > 64) return false;
            for (int i = SessionPrefix.Length; i < name.Length; i++) if (!(name[i] >= '0' && name[i] <= '9') && name[i] != '_') return false;
            return true;
        }

        // A session this collector process started (NewSessionName).
        public static bool IsThisProcess(string name)
        {
            return name != null && name.StartsWith(SessionPrefix + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "_", StringComparison.Ordinal);
        }

        // The MetricLens sessions in the output of "logman query -ets" (the session name is the first word of a line).
        public static List<string> OurSessions(string logmanOutput)
        {
            var list = new List<string>();
            foreach (var raw in (logmanOutput ?? "").Split('\n'))
            {
                string line = raw.Trim();
                int sp = line.IndexOfAny(new[] { ' ', '\t' });
                string first = sp < 0 ? line : line.Substring(0, sp);
                if (IsOurSession(first) && !list.Contains(first)) list.Add(first);
                if (list.Count >= 50) break;
            }
            return list;
        }

        // ---------- start and stop ----------

        // Starts PresentMon for a process. Null (and why) when it is not downloaded, does not match its pin, or did not start.
        public static FrameCapture Start(string processName, string framesPath, double offsetSeconds, int flushSeconds, out string why)
        {
            why = null;
            if (!OperatingSystem.IsWindows()) { why = "PresentMon runs only on Windows."; return null; }
            List<string> args;
            string session = NewSessionName();
            try { args = Arguments(processName, 0, session); }
            catch (Exception ex) { why = ex.Message; return null; }
            var pin = PinnedTool.PresentMon;
            var held = new List<ToolFile>();
            FrameCapture fc = null;
            try
            {
                why = pin.VerifyAndHold(held);
                if (why != null) return null;
                fc = new FrameCapture(framesPath, offsetSeconds, flushSeconds) { Process = processName, SessionName = session };
                fc._held = held;
                var psi = StartInfo(pin, args);
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                fc._job = ProcessJob.Create();
                fc._proc = System.Diagnostics.Process.Start(psi);
                if (fc._proc == null) { why = "PresentMon did not start."; fc.Dispose(); return null; }
                if (fc._job != null) fc._job.Add(fc._proc);
                var proc = fc._proc;
                // Taken here, not on the threads: Stop may dispose the process before a thread gets to run.
                Stream output = proc.StandardOutput.BaseStream, errors = proc.StandardError.BaseStream;
                fc._outThread = new Thread(() => fc.PumpSafe(output)) { IsBackground = true, Name = "PresentMon output" };
                fc._errThread = new Thread(() => ReadErrors(errors)) { IsBackground = true, Name = "PresentMon errors" };
                fc._outThread.Start();
                fc._errThread.Start();
                Log.Info("PresentMon " + pin.Version + " records frame times of " + processName + " to " + framesPath);
                return fc;
            }
            catch (Exception ex)
            {
                why = "PresentMon could not be started: " + ex.Message;
                if (fc != null) fc.Stop();
                return null;
            }
            finally
            {
                // On success the files stay held until Stop; otherwise Stop or Dispose above already closed them.
                if (fc == null || fc._proc == null) { foreach (var h in held) h.Dispose(); held.Clear(); }
            }
        }

        static ProcessStartInfo StartInfo(PinnedTool pin, List<string> args)
        {
            var psi = new ProcessStartInfo(pin.ExePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = pin.Dir,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            return psi;
        }

        // At the collector's start: ends every MetricLens trace session the last run left (a crash of the collector or of
        // Windows' service host). It runs on a worker, so a capture of this run may have started: its session stays (its name
        // has this process's id). logman by its full System32 path.
        public static void EndLeftovers()
        {
            if (!OperatingSystem.IsWindows() || !Directory.Exists(PinnedTool.PresentMon.Dir)) return;
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "logman.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                psi.ArgumentList.Add("query");
                psi.ArgumentList.Add("-ets");
                string text;
                using (var p = System.Diagnostics.Process.Start(psi))
                {
                    if (p == null) return;
                    p.StandardError.BaseStream.CopyToAsync(Stream.Null);
                    var buf = new char[256 * 1024];
                    int n = 0, r;
                    while (n < buf.Length && (r = p.StandardOutput.Read(buf, n, buf.Length - n)) > 0) n += r;
                    text = new string(buf, 0, n);
                    if (!p.WaitForExit(5000)) { try { p.Kill(true); } catch { } }
                }
                foreach (var name in OurSessions(text))
                {
                    if (IsThisProcess(name)) continue;
                    Log.Info("Ending the frame time trace session " + name + " the last run left.");
                    CleanUp(name);
                }
            }
            catch (Exception ex) { Log.Warn("Left trace sessions not checked: " + ex.Message); }
        }

        // Ends one of our ETW sessions (after each capture, and leftovers). Waits at most 5 s.
        public static void CleanUp(string sessionName)
        {
            if (!OperatingSystem.IsWindows()) return;
            var pin = PinnedTool.PresentMon;
            if (!Directory.Exists(pin.Dir)) return;
            var held = new List<ToolFile>();
            try
            {
                string why = pin.VerifyAndHold(held);
                if (why != null) { Log.Warn("PresentMon not run: " + why); return; }
                var psi = StartInfo(pin, TerminateArguments(sessionName));
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (var p = System.Diagnostics.Process.Start(psi))
                {
                    if (p == null) return;
                    foreach (var h in held) h.Dispose();
                    held.Clear();
                    // Read so a full pipe cannot block it; the text is not needed.
                    p.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
                    p.StandardError.BaseStream.CopyToAsync(Stream.Null);
                    if (!p.WaitForExit(5000)) { try { p.Kill(true); } catch { } }
                }
            }
            catch (Exception ex) { Log.Warn("PresentMon session clean-up failed: " + ex.Message); }
            finally { foreach (var h in held) h.Dispose(); }
        }

        // Ends the recording: the ETW session first (PresentMon then exits on its own), then whatever still runs of the
        // process tree; waits for the reader, closes the side file. Never throws; safe to call twice.
        public void Stop()
        {
            var p = _proc;
            _proc = null;
            if (p != null)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        CleanUp(SessionName);
                        if (!p.WaitForExit(3000)) { p.Kill(true); p.WaitForExit(2000); }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("PresentMon stop: " + ex.Message);
                    try { p.Kill(true); } catch { }
                }
                try { p.Dispose(); } catch { }
            }
            if (_outThread != null && !_outThread.Join(3000)) Log.Warn("PresentMon output reader did not end.");
            if (_errThread != null) _errThread.Join(1000);
            _outThread = _errThread = null;
            if (_job != null) { _job.Dispose(); _job = null; }
            var held = _held;
            _held = null;
            if (held != null) foreach (var h in held) { try { h.Dispose(); } catch { } }
            lock (_sync)
            {
                _finished = true;
                if (_log != null) { _log.Dispose(); _log = null; }
            }
        }

        public void Dispose() { Stop(); }

        // ---------- reading ----------

        void PumpSafe(Stream s)
        {
            try { Pump(s); }
            catch (Exception ex) { if (!_finished) Log.Warn("PresentMon output not read: " + ex.Message); }
        }

        // Reads PresentMon's CSV until the stream ends (also used by the tests with a file's bytes).
        public void Pump(Stream s)
        {
            var split = new LineSplitter(PresentMonCsv.MaxLine);
            var buf = new byte[16 * 1024];
            int r;
            while ((r = s.Read(buf, 0, buf.Length)) > 0)
            {
                lock (_sync)
                {
                    if (_finished) return;
                    split.Feed(new ReadOnlySpan<byte>(buf, 0, r), OnLine);
                    try { if (_log != null) _log.Commit(); }
                    catch (Exception ex) { Log.Warn("Frame times not written: " + ex.Message); try { _log.Dispose(); } catch { } _log = null; }
                }
            }
            if (split.TooLong > 0) Log.Warn("PresentMon: " + split.TooLong + " lines longer than " + PresentMonCsv.MaxLine + " bytes skipped.");
        }

        // Takes no more frames: called when the capture closes, right before its summary is written, so the summary in
        // the recording and the side file hold the same frames (PresentMon is stopped afterwards on a worker and may still
        // print a few; they are read and dropped). Commits what the side file has so far.
        public void Seal()
        {
            lock (_sync)
            {
                _sealed = true;
                try { if (_log != null) _log.Commit(); }
                catch (Exception ex) { Log.Warn("Frame times not written: " + ex.Message); try { _log.Dispose(); } catch { } _log = null; }
            }
        }

        void OnLine(ReadOnlySpan<byte> line)
        {
            if (_sealed) return;
            PresentMonFrame f;
            if (!_csv.Line(line, out f)) return;
            Acc.Add(f.FrameTimeMs, f.LatencyMs, f.InputLatencyMs);
            _cumulative += f.FrameTimeMs / 1000.0;
            double t = _offset + (double.IsNaN(f.Time) ? _cumulative : f.Time);
            if (_all.Count < MaxFrames) _all.Add((float)f.FrameTimeMs);
            if (!double.IsNaN(f.LatencyMs)) { _latSum += f.LatencyMs; _latCount++; }
            if (!double.IsNaN(f.InputLatencyMs)) { _inSum += f.InputLatencyMs; _inCount++; }
            if (_log != null && _log.Frames < MaxFrames) _log.Add(t, f.FrameTimeMs, f.LatencyMs, f.InputLatencyMs);
        }

        static void ReadErrors(Stream s)
        {
            try
            {
                int lines = 0;
                var split = new LineSplitter(512);
                var buf = new byte[4096];
                int r;
                while ((r = s.Read(buf, 0, buf.Length)) > 0)
                    split.Feed(new ReadOnlySpan<byte>(buf, 0, r), line =>
                    {
                        if (line.Length == 0 || lines >= 20) return;
                        lines++;
                        Log.Warn("PresentMon: " + Csv.Text(System.Text.Encoding.ASCII.GetString(line)));
                    });
            }
            catch { }
        }

        // ---------- summary ----------

        // The statistics of every frame so far (after Stop: of the whole capture).
        public FrameStats Stats()
        {
            float[] copy;
            lock (_sync) copy = _all.ToArray();
            return FrameStats.Of(copy);
        }

        public double LatencyAvg { get { lock (_sync) return _latCount > 0 ? _latSum / _latCount : double.NaN; } }
        public double InputLatencyAvg { get { lock (_sync) return _inCount > 0 ? _inSum / _inCount : double.NaN; } }

        // The "# key,value" lines a capture gets when it ends.
        public static List<KeyValuePair<string, string>> SummaryMeta(FrameStats st, double latencyAvg, double inputLatencyAvg = double.NaN)
        {
            var m = new List<KeyValuePair<string, string>>();
            Func<double, string> n = v => double.IsNaN(v) || double.IsInfinity(v) ? "" : v.ToString("0.##", CultureInfo.InvariantCulture);
            m.Add(new KeyValuePair<string, string>("frames.count", st.Count.ToString(CultureInfo.InvariantCulture)));
            if (st.Ok)
            {
                m.Add(new KeyValuePair<string, string>("frames.avg_fps", n(st.AvgFps)));
                m.Add(new KeyValuePair<string, string>("frames.low1", n(st.Low1)));
                m.Add(new KeyValuePair<string, string>("frames.low01", n(st.Low01)));
            }
            if (!double.IsNaN(latencyAvg)) m.Add(new KeyValuePair<string, string>("frames.latency_avg_ms", n(latencyAvg)));
            if (!double.IsNaN(inputLatencyAvg)) m.Add(new KeyValuePair<string, string>("frames.input_latency_avg_ms", n(inputLatencyAvg)));
            m.Add(new KeyValuePair<string, string>("frames.source", "PresentMon " + PinnedTool.PresentMon.Version));
            return m;
        }
    }
}
