using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MetricLens.Data
{
    // Writes a MetricLens recording so it survives a crash:
    //   - every sample is handed to Windows at once (a crash of the collector loses nothing);
    //   - every FlushToDiskSeconds the file is forced to the disk itself (a PC crash or power loss loses at most that much);
    //   - "# end,<note>" is the last line only when the file was closed properly, so the viewer can tell a crash.
    //
    // Format (UTF-8, comma separated, invariant culture, opens in Excel):
    //   sep=,
    //   # MetricLens recording,1
    //   # kind,session            (or capture)
    //   # <key>,<value>           (started, benchmark, hardware, interval_ms, ...)
    //   # series,<column>,<id>,<hardware>,<type>,<unit>,<name>
    //   time,event,<column names>
    //   2026-12-14 13:45:10.123,,45.1,,3800,...      (empty cell = no reading)
    //   2026-12-14 13:45:11.000,start: 3DMark (3DMarkTimeSpy),,,...   (an event row has no values)
    //   # end,clean
    public sealed class RecordingWriter : IDisposable
    {
        public const string TimeFormat = "yyyy-MM-dd HH:mm:ss.fff";
        public const string Magic = "MetricLens recording";
        // The name of the first test builds (the program was called BenchLens); still read.
        public const string LegacyMagic = "BenchLens recording";

        readonly FileStream _fs;
        readonly StreamWriter _w;
        readonly int _columns;
        readonly int _flushSeconds;
        readonly StringBuilder _line = new StringBuilder(1024);
        // Environment.TickCount64 (monotonic): a clock set back must not stop the flushes to the disk.
        long _lastDiskFlush = Environment.TickCount64;
        bool _closed;

        public string Path { get; private set; }
        public int Samples { get; private set; }
        public DateTime Opened { get; private set; }

        public RecordingWriter(string path, string kind, IList<SeriesInfo> columns, IEnumerable<KeyValuePair<string, string>> meta, int flushToDiskSeconds)
        {
            Path = path;
            _columns = columns.Count;
            _flushSeconds = flushToDiskSeconds;
            Opened = DateTime.Now;
            // The whole head is made first and written at once, so a failure (a full disk) leaves at most that much behind.
            var head = new StringBuilder();
            head.Append("sep=,\r\n");
            head.Append("# " + Magic + ",1\r\n");
            head.Append("# kind," + Csv.Q(Csv.Cell(kind)) + "\r\n");
            head.Append("# started," + Opened.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture) + "\r\n");
            if (meta != null)
                foreach (var kv in meta) head.Append("# " + Csv.Q(Csv.Cell(kv.Key)) + "," + Csv.Q(Csv.Cell(kv.Value)) + "\r\n");
            for (int i = 0; i < columns.Count; i++)
            {
                var c = columns[i];
                // Ids are written as they are (runs are compared by id); only line breaks are taken out of the names.
                head.Append("# series," + (i + 2) + "," + Csv.Q(Csv.Text(c.Id)) + "," + Csv.Q(Csv.Text(c.Hardware)) + "," + Csv.Q(Csv.Text(c.Type)) + ","
                    + Csv.Q(Csv.Text(c.Unit)) + "," + Csv.Q(Csv.Text(c.Name)) + "\r\n");
            }
            head.Append("time,event");
            foreach (var c in columns) head.Append(',').Append(Csv.Q(Csv.Cell(c.FullName + (c.Unit.Length > 0 ? " [" + c.Unit + "]" : ""))));
            head.Append("\r\n");
            var bytes = new UTF8Encoding(false).GetBytes(head.ToString());

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            // FileShare.Read: the viewer shows the file while it is written. CreateNew: never overwrite a recording.
            _fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete, 4096, FileOptions.None);
            try
            {
                _fs.Write(bytes, 0, bytes.Length);
                _fs.Flush(true);
                _w = new StreamWriter(_fs, new UTF8Encoding(false), 4096);
                _w.NewLine = "\r\n";
            }
            catch
            {
                try { _fs.Dispose(); } catch { }
                RemovePartial(path, bytes.Length);
                throw;
            }
        }

        // The file this writer created could not get its head: delete it, but only while the path still leads to a plain
        // file no longer than that head (the folder may be writable by users, who could have put something else there).
        internal static void RemovePartial(string path, long maxBytes)
        {
            try
            {
                string dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
                if (Paths.HasLink(dir) || !Paths.IsPlainFile(path) || new FileInfo(path).Length > maxBytes) return;
                File.Delete(path);
            }
            catch (Exception ex) { Log.Warn("Could not remove the unfinished " + path + ": " + ex.Message); }
        }

        public void Write(DateTime time, IList<float> values)
        {
            if (_closed) return;
            // Formatted straight into the builder and the builder straight into the writer: no strings per value or per line
            // (the same text as time.ToString(TimeFormat) and Csv.Num).
            _line.Clear();
            _line.Append(CultureInfo.InvariantCulture, $"{time:yyyy-MM-dd HH:mm:ss.fff}").Append(',');
            for (int i = 0; i < _columns; i++)
            {
                _line.Append(',');
                float v = i < values.Count ? values[i] : float.NaN;
                if (!float.IsNaN(v) && !float.IsInfinity(v)) _line.Append(CultureInfo.InvariantCulture, $"{v:0.###}");
            }
            _w.Write(_line);
            _w.WriteLine();
            Samples++;
            Commit(false);
        }

        public void Event(DateTime time, string text)
        {
            if (_closed) return;
            _line.Clear();
            // Text from a command: no line breaks (they would make rows or a false end line), no Excel formula.
            _line.Append(time.ToString(TimeFormat, CultureInfo.InvariantCulture)).Append(',').Append(Csv.Q(Csv.Cell(text)));
            for (int i = 0; i < _columns; i++) _line.Append(',');
            _w.WriteLine(_line.ToString());
            Commit(true);
        }

        // A "# key,value" line after the samples (a summary written when a capture ends, such as frames.avg_fps). Readers
        // take metadata lines anywhere in the file.
        public void Meta(string key, string value)
        {
            if (_closed) return;
            // "end" and "cut" mean something to the reader; "series" too.
            string k = Csv.Cell(key ?? "").Trim();
            if (k.Length == 0 || k.Equals("end", StringComparison.OrdinalIgnoreCase) || k.Equals("cut", StringComparison.OrdinalIgnoreCase)
                || k.Equals("series", StringComparison.OrdinalIgnoreCase)) return;
            _w.WriteLine("# " + Csv.Q(k) + "," + Csv.Q(Csv.Cell(value ?? "")));
            Commit(true);
        }

        void Commit(bool toDisk)
        {
            _w.Flush();
            long now = Environment.TickCount64;
            if (toDisk || _flushSeconds == 0 || now - _lastDiskFlush >= _flushSeconds * 1000L)
            {
                _fs.Flush(true);
                _lastDiskFlush = now;
            }
        }

        public void Close(string note)
        {
            if (_closed) return;
            try
            {
                _w.WriteLine("# end," + Csv.Q(Csv.Cell(string.IsNullOrEmpty(note) ? "clean" : note)));
                Commit(true);
            }
            catch (Exception ex) { Log.Warn("Could not finish " + Path + ": " + ex.Message); }
            _closed = true;
            try { _w.Dispose(); } catch { }
        }

        public void Dispose() { Close("clean"); }

        // Lets go of the file without the end line, as a crash does (the tests use it: Windows keeps an open file
        // locked, a crashed process does not).
        internal void Abandon()
        {
            if (_closed) return;
            _closed = true;
            try { _w.Flush(); _fs.Dispose(); } catch { }
        }

        // Appends the end line to a file a crash left open, so it is not reported again. Only to a plain file that starts like
        // a recording: the path comes from state.json and may lie in a folder a user can write to, where it could have been
        // replaced by a link or by another file, and the collector runs as SYSTEM.
        public static bool MarkUnexpectedEnd(string path, string note)
        {
            try
            {
                if (!File.Exists(path) || !Paths.IsPlainFile(path) || HasEndLine(path)) return false;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                {
                    // Checked through the handle that writes, so the file cannot be swapped in between.
                    if (!Library.IsRecording(fs))
                    {
                        Log.Warn("Not marked: " + path + " is not a MetricLens recording.");
                        return false;
                    }
                    // A crash can leave half a line: start on a new line. When the file did not end with a line break, its last
                    // line was cut ("38" of "3800" fits the columns too): "# cut,1" tells the reader to drop that row.
                    // (A file the crash left empty has no head and stays as it is.)
                    fs.Seek(-1, SeekOrigin.End);
                    bool cut = fs.ReadByte() != '\n';
                    fs.Seek(0, SeekOrigin.End);
                    var b = Encoding.UTF8.GetBytes((cut ? "\r\n# cut,1" : "") + "\r\n# end," + Csv.Q(Csv.Cell(note)) + "\r\n");
                    fs.Write(b, 0, b.Length);
                    fs.Flush(true);
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Could not mark " + path + ": " + ex.Message);
                return false;
            }
        }

        // Reads the last few KB only.
        public static bool HasEndLine(string path) { string n; return ReadEndNote(path, out n); }

        public static bool ReadEndNote(string path, out string note)
        {
            note = "";
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long len = fs.Length;
                    // One byte more than the 4 KB looked at, so a line that starts right there still has the line break before it.
                    int n = (int)Math.Min(len, 4097);
                    long from = len - n;
                    fs.Seek(from, SeekOrigin.Begin);
                    var buf = new byte[n];
                    int read = 0;
                    while (read < n) { int r = fs.Read(buf, read, n - read); if (r <= 0) break; read += r; }
                    string tail = Encoding.UTF8.GetString(buf, 0, read);
                    // Only an end line counts: "# end," at the start of a line, never inside a cell of another line.
                    int at = tail.Length;
                    while (true)
                    {
                        at = at > 0 ? tail.LastIndexOf("# end,", at - 1, StringComparison.Ordinal) : -1;
                        if (at < 0) return false;
                        if (at > 0 ? tail[at - 1] == '\n' : from == 0) break;
                    }
                    string line = tail.Substring(at + 6);
                    int nl = line.IndexOfAny(new[] { '\r', '\n' });
                    if (nl >= 0) line = line.Substring(0, nl);
                    var cells = Csv.Split(line, ',');
                    note = cells.Count > 0 ? cells[0] : "";
                    return true;
                }
            }
            catch { return false; }
        }
    }

    public static class Csv
    {
        // Text for one line of a recording: control characters (line breaks, tabs) become spaces.
        public static string Text(string s)
        {
            s = s ?? "";
            int i = 0;
            while (i < s.Length && s[i] >= 0x20) i++;
            if (i == s.Length) return s;
            var c = s.ToCharArray();
            for (; i < c.Length; i++) if (c[i] < 0x20) c[i] = ' ';
            return new string(c);
        }

        // Text for a cell that may come from a user (marker, capture name): Text, and a cell that Excel would take for a
        // formula (=, +, - or @ first) starts with ' instead.
        public static string Cell(string s)
        {
            s = Text(s);
            string t = s.TrimStart();
            return t.Length > 0 && (t[0] == '=' || t[0] == '+' || t[0] == '-' || t[0] == '@') ? "'" + s : s;
        }

        public static string Q(string s)
        {
            s = s ?? "";
            return s.IndexOfAny(new[] { ',', '"', '\n', '\r', ';' }) >= 0 || (s.Length > 0 && (s[0] == ' ' || s[0] == '#'))
                ? "\"" + s.Replace("\"", "\"\"") + "\""
                : s;
        }

        public static string Num(float v)
        {
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }

        public static List<string> Split(string line, char sep)
        {
            var cells = new List<string>();
            var sb = new StringBuilder();
            bool q = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (q)
                {
                    if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else if (ch == '"') q = false;
                    else sb.Append(ch);
                }
                else if (ch == '"') q = true;
                else if (ch == sep) { cells.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(ch);
            }
            cells.Add(sb.ToString());
            return cells;
        }
    }
}
