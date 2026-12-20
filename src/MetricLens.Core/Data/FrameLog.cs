using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MetricLens.Data
{
    // The raw frame times of a capture, in a side file next to it: "<capture>.csv.frames.csv". One line per frame:
    //   # MetricLens frames,1
    //   t_s,frametime_ms,latency_ms,input_latency_ms
    //   12.345,16.67,24.1,31.5     (seconds since the capture started, the frame time, the display latency or empty, and
    //                               the input latency; the last column is left out when there is none, as in older files)
    // The collector writes it while the capture runs (append only, handed to Windows after every batch, forced to the
    // disk every few seconds; a line without its line break at the end was cut by a crash and is not read). Recordings are
    // never rewritten, so this lives beside the capture like RunMeta's notes; Library's Keep, Unkeep, Rename and MoveAll
    // move it with its recording, and Retention and the viewer's Delete delete it with its recording (Library.MoveSideFiles,
    // Library.DeleteSideFiles: the only way side files are moved or deleted).
    public static class FrameLog
    {
        public const string Suffix = ".frames.csv";
        public const string Magic = "# MetricLens frames,1";
        public const string Header = "t_s,frametime_ms,latency_ms,input_latency_ms";
        // Limits when reading: lines (a frame line is about 20 bytes), frames (about 10 h at 144 FPS) and file size.
        public const int MaxLine = 256;
        public const int MaxFrames = 5_000_000;
        public const long MaxBytes = 256L * 1024 * 1024;

        public static string PathFor(string recordingPath) { return recordingPath + Suffix; }

        public static bool Exists(string recordingPath)
        {
            try { return !string.IsNullOrEmpty(recordingPath) && File.Exists(PathFor(recordingPath)); } catch { return false; }
        }

        // Reads a side file (off the UI thread). Never throws; an empty FrameData when there is none or it cannot be used.
        public static FrameData Read(string recordingPath)
        {
            var d = new FrameData();
            try
            {
                string p = PathFor(recordingPath);
                if (!File.Exists(p) || !Paths.IsPlainFile(p)) return d;
                using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    return Read(fs);
            }
            catch (Exception ex)
            {
                Log.Warn("Frame times not read for " + recordingPath + ": " + ex.Message);
                return d;
            }
        }

        public static FrameData Read(Stream s)
        {
            var d = new FrameData();
            var split = new LineSplitter(MaxLine);
            bool first = true;
            split.ReadAll(s, MaxBytes, line =>
            {
                if (first)
                {
                    first = false;
                    d.Valid = line.SequenceEqual(Encoding.ASCII.GetBytes(Magic));
                    return;
                }
                if (!d.Valid || line.Length == 0 || line[0] == '#' || line[0] == 't' || d.FrameTimes.Count >= MaxFrames) return;
                float t, ft, lat, input;
                if (!ParseLine(line, out t, out ft, out lat, out input)) { d.Bad++; return; }
                d.T.Add(t);
                d.FrameTimes.Add(ft);
                d.Latency.Add(lat);
                d.InputLatency.Add(input);
            });
            d.TooLong = split.TooLong;
            if (d.FrameTimes.Count >= MaxFrames) d.Capped = true;
            return d;
        }

        // "12.345,16.67,24.1,31.5", "12.345,16.67,24.1" (no input latency, and every older file) or "12.345,16.67," (no latency).
        internal static bool ParseLine(ReadOnlySpan<byte> line, out float t, out float ft, out float lat, out float input)
        {
            t = ft = lat = input = float.NaN;
            int a = line.IndexOf((byte)',');
            if (a <= 0) return false;
            var rest = line.Slice(a + 1);
            int b = rest.IndexOf((byte)',');
            var ftSpan = b < 0 ? rest : rest.Slice(0, b);
            var latSpan = b < 0 ? ReadOnlySpan<byte>.Empty : rest.Slice(b + 1);
            int c = latSpan.IndexOf((byte)',');
            var inSpan = c < 0 ? ReadOnlySpan<byte>.Empty : latSpan.Slice(c + 1);
            if (c >= 0) latSpan = latSpan.Slice(0, c);
            double v;
            int used;
            if (!Utf8Parser.TryParse(line.Slice(0, a), out v, out used) || used != a || double.IsNaN(v) || double.IsInfinity(v)) return false;
            t = (float)v;
            if (!Utf8Parser.TryParse(ftSpan, out v, out used) || used != ftSpan.Length || !(v > 0) || double.IsInfinity(v)) return false;
            ft = (float)v;
            if (latSpan.Length > 0 && Utf8Parser.TryParse(latSpan, out v, out used) && used == latSpan.Length && !double.IsInfinity(v)) lat = (float)v;
            if (inSpan.Length > 0 && Utf8Parser.TryParse(inSpan, out v, out used) && used == inSpan.Length && !double.IsInfinity(v)) input = (float)v;
            return true;
        }

        public static string Line(double t, double ft, double lat, double input = double.NaN)
        {
            Func<double, string> n = v => double.IsNaN(v) || double.IsInfinity(v) ? "" : v.ToString("0.###", CultureInfo.InvariantCulture);
            string s = n(t) + "," + n(ft) + "," + n(lat);
            // The input latency column only when there is one: lines without input stay as older files have them.
            return double.IsNaN(input) || double.IsInfinity(input) ? s : s + "," + n(input);
        }
    }

    public sealed class FrameData
    {
        public bool Valid, Capped;
        public long Bad, TooLong;
        public readonly List<float> T = new List<float>();
        public readonly List<float> FrameTimes = new List<float>();
        public readonly List<float> Latency = new List<float>();
        public readonly List<float> InputLatency = new List<float>();
        public int Count { get { return FrameTimes.Count; } }
    }

    // Writes a frames side file: created new (never an existing file), append only. Not thread-safe: one writer thread.
    public sealed class FrameLogWriter : IDisposable
    {
        readonly FileStream _fs;
        readonly StringBuilder _buf = new StringBuilder(64 * 1024);
        readonly int _flushSeconds;
        // Environment.TickCount64 (monotonic): a clock set back must not stop the flushes to the disk.
        long _lastDisk = Environment.TickCount64;
        public string Path { get; private set; }
        public long Frames { get; private set; }

        public FrameLogWriter(string path, int flushToDiskSeconds)
        {
            Path = path;
            _flushSeconds = Math.Max(0, flushToDiskSeconds);
            _fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete, 4096, FileOptions.None);
            var head = Encoding.ASCII.GetBytes(FrameLog.Magic + "\r\n" + FrameLog.Header + "\r\n");
            _fs.Write(head, 0, head.Length);
            _fs.Flush(true);
        }

        public void Add(double t, double ft, double lat, double input = double.NaN)
        {
            _buf.Append(FrameLog.Line(t, ft, lat, input)).Append("\r\n");
            Frames++;
        }

        // Hands the lines so far to Windows (a crash of the collector loses nothing), and to the disk every few seconds.
        public void Commit()
        {
            if (_buf.Length > 0)
            {
                var b = Encoding.ASCII.GetBytes(_buf.ToString());
                _buf.Clear();
                _fs.Write(b, 0, b.Length);
                _fs.Flush(false);
            }
            long now = Environment.TickCount64;
            if (_flushSeconds == 0 || now - _lastDisk >= _flushSeconds * 1000L)
            {
                _fs.Flush(true);
                _lastDisk = now;
            }
        }

        public void Dispose()
        {
            try { Commit(); _fs.Flush(true); } catch { }
            try { _fs.Dispose(); } catch { }
        }
    }
}
