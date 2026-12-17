using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MetricLens.Data
{
    // Reads a log into a Recording. It understands:
    //   - MetricLens recordings (sessions and captures, with sensor ids, events and the end line);
    //   - RogControl statistics recordings (time, mode, busy, ... core1_mhz ...; game and heavy-work changes become markers);
    //   - HWiNFO CSV logs (Date and Time columns, "Name [unit]" headers, ANSI text);
    //   - any CSV whose first column is a time (or seconds) and whose headers carry the unit as "Name [unit]" or "Name (unit)".
    // ReadMore can be called again while the file grows: it reads only the complete new lines.
    public sealed class RecordingReader
    {
        enum Fmt { Unknown, MetricLens, RogControl, HWiNFO, Generic }

        public readonly Recording Rec = new Recording();
        string _path;
        long _pos;
        Encoding _enc;
        bool _headerDone, _magic;
        char _sep = ',';
        bool _sepLine;
        Fmt _fmt = Fmt.Unknown;
        int _timeCol, _dateCol = -1, _eventCol = -1, _modeCol = -1, _busyCol = -1;
        SeriesData[] _cols = new SeriesData[0];
        float[] _vals = new float[0];
        readonly Dictionary<int, SeriesInfo> _metaSeries = new Dictionary<int, SeriesInfo>();
        string _busyPrev = "";
        double _lastT = double.NegativeInfinity;
        // Whether the last line read was a sample (for "# cut": the crash cut that line).
        bool _lastWasSample;
        // Seconds added to every row since the clock went back (daylight saving, a time sync), so T keeps increasing.
        double _shift;
        int _badRows;
        // Read buffer and its decoded text, kept between calls (the live view reads every second).
        byte[] _buf;
        char[] _chars;
        // Room for the rest of the file was made once (no list growing by doubling while a large file loads).
        bool _sized;
        // A line longer than MaxLineBytes is being dropped (up to its line break, also over later calls).
        bool _skipLine;
        // Generic logs with only a time of day: the day of the first row, a day more each time the time goes back past midnight.
        DateTime _day;
        TimeSpan _lastTimeOfDay;
        bool _timeOnly;
        // Generic logs with a seconds column instead of a time.
        static readonly DateTime SecondsBase = new DateTime(2000, 1, 1);
        // The seconds a time of SecondsBase plus seconds can go back and ahead (with a day to spare for later arithmetic).
        static readonly double MaxSecondsBack = (SecondsBase - DateTime.MinValue).TotalSeconds - 86400;
        static readonly double MaxSecondsAhead = (DateTime.MaxValue - SecondsBase).TotalSeconds - 86400;
        bool _secondsTime;

        // Tail mode (live tiles that need only the latest values): the first read takes the head of the file and then only
        // its last TailBytes, and only the last KeepLast samples are kept in memory. 0: everything (the default).
        public long TailBytes;
        public int KeepLast;

        // Limits on what the contents of a file can make the reader allocate: the longest line it keeps in memory (a longer
        // one is dropped as a bad row), the most columns of a header, and the most memory the first guess at the size of
        // the value lists may take (they still grow as usual when the file really has more samples).
        internal const int MaxLineBytes = 4 << 20;
        internal const int MaxColumns = 4096;
        internal const long ReserveBudgetBytes = 512L << 20;

        // The size of the read buffer (tests: it never grows past MaxLineBytes).
        internal int BufferBytes { get { return _buf == null ? 0 : _buf.Length; } }

        public RecordingReader(string path)
        {
            _path = path;
            Rec.Path = path;
            Rec.Name = System.IO.Path.GetFileNameWithoutExtension(path);
        }

        public static Recording Load(string path)
        {
            var r = new RecordingReader(path);
            r.ReadMore(true);
            if (!r._headerDone) throw new InvalidDataException("The file has no header line.");
            if (r.Rec.Count == 0 && r._badRows > 0) throw new InvalidDataException("No line of the file starts with a time this program understands.");
            return r.Rec;
        }

        // Reads the lines added since the last call. Returns true when samples or events were added.
        // final: also read a last line without a line break (a finished file); otherwise it waits for the rest of it.
        // The file was moved (kept, renamed): later reads follow it.
        public void MovedTo(string path)
        {
            _path = path;
            Rec.Path = path;
        }

        public bool ReadMore(bool final = false)
        {
            int before = Rec.Count, markers = Rec.Markers.Count;
            using (var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length <= _pos) return false;
                if (_pos == 0 && fs.Length >= 3)
                {
                    // Skip a UTF-8 byte order mark.
                    var bom = new byte[3];
                    if (fs.Read(bom, 0, 3) == 3 && bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF) _pos = 3;
                }
                // Tail mode: a large backlog (the first read, or after the reader was not asked for a while) is skipped.
                if (TailBytes > 0 && fs.Length - _pos > TailBytes * 2)
                {
                    if (!_headerDone) SkipToTail(fs); else JumpTo(fs, fs.Length - TailBytes);
                }
                fs.Seek(_pos, SeekOrigin.Begin);
                if (_buf == null) _buf = new byte[1 << 20];
                var buf = _buf;
                int carry = 0;
                while (true)
                {
                    if (carry == buf.Length)
                    {
                        if (buf.Length < MaxLineBytes) { Array.Resize(ref buf, Math.Min(buf.Length * 2, MaxLineBytes)); _buf = buf; }
                        else
                        {
                            // No line break in MaxLineBytes: not a line of any log this reader knows. Drop it up to its
                            // line break (a bad row) instead of growing the buffer without end.
                            _pos += carry;
                            carry = 0;
                            _skipLine = true;
                            _lastWasSample = false;
                            _badRows++;
                        }
                    }
                    int n = fs.Read(buf, carry, buf.Length - carry);
                    if (n <= 0) break;
                    int total = carry + n;
                    if (_skipLine)
                    {
                        // carry is 0 here: everything before was dropped.
                        int nl = Array.IndexOf(buf, (byte)'\n', 0, total);
                        if (nl < 0) { _pos += total; continue; }
                        _skipLine = false;
                        _pos += nl + 1;
                        total -= nl + 1;
                        Buffer.BlockCopy(buf, nl + 1, buf, 0, total);
                        if (total == 0) continue;
                    }
                    if (_enc == null) _enc = DetectEncoding(buf, 0, total);
                    int last = Array.LastIndexOf(buf, (byte)'\n', total - 1, total);
                    if (last < 0) { carry = total; continue; }
                    Process(Decode(buf, last + 1));
                    if (KeepLast > 0 && Rec.Count > KeepLast * 2) Trim(Rec.Count - KeepLast);
                    _pos += last + 1;
                    if (!_sized && KeepLast == 0) Reserve(fs.Length - _pos);
                    carry = total - (last + 1);
                    Buffer.BlockCopy(buf, last + 1, buf, 0, carry);
                }
                if (final && carry > 0 && !_skipLine)
                {
                    if (_enc == null) _enc = DetectEncoding(buf, 0, carry);
                    // A MetricLens line always ends with a line break: a last data row without one was cut off by a crash.
                    if (_fmt != Fmt.MetricLens || buf[0] == (byte)'#') Process(Decode(buf, carry));
                    _pos += carry;
                }
            }
            if (KeepLast > 0 && Rec.Count > KeepLast * 2) Trim(Rec.Count - KeepLast);
            return Rec.Count != before || Rec.Markers.Count != markers;
        }

        // Decodes the first count bytes of the buffer into the reused char buffer. The bytes always end at a line break (or
        // the end of the file), so no character is cut in two.
        ReadOnlySpan<char> Decode(byte[] buf, int count)
        {
            int max = _enc.GetMaxCharCount(count);
            if (_chars == null || _chars.Length < max) _chars = new char[Math.Max(max, 1 << 16)];
            int n = _enc.GetChars(buf, 0, count, _chars, 0);
            return new ReadOnlySpan<char>(_chars, 0, n);
        }

        // After the first block of samples: makes room for the samples still to come (estimated from the bytes per
        // sample so far), so a large file does not copy its value lists again each time they double.
        void Reserve(long bytesLeft)
        {
            if (Rec.Count < 100 || _pos <= 0) return;
            _sized = true;
            int cap = ReserveCapacity(Rec.Count, _pos, bytesLeft, Rec.Series.Count);
            if (cap <= Rec.Count) return;
            Rec.T.EnsureCapacity(cap);
            foreach (var s in Rec.Series) s.Values.EnsureCapacity(cap);
        }

        // How many samples to make room for: the estimate from the bytes per sample so far, but never more than eight times
        // the samples read (the rest of the file may be anything) and never more than ReserveBudgetBytes for the time list
        // and every value list together. The lists grow as usual past it.
        internal static int ReserveCapacity(int count, long bytesRead, long bytesLeft, int series)
        {
            if (count <= 0 || bytesRead <= 0 || bytesLeft <= 0) return count;
            double perRow = (double)bytesRead / count;
            double estimate = count + bytesLeft / perRow * 1.02 + 16;
            double cap = Math.Min(estimate, (double)count * 8 + 4096);
            cap = Math.Min(cap, ReserveBudgetBytes / (8.0 + 4.0 * Math.Max(series, 0)));
            cap = Math.Min(cap, int.MaxValue / 2);
            return cap > count ? (int)cap : count;
        }

        // Reads the head (up to the header row) from the start, then moves on to the first whole line of the last
        // TailBytes of the file.
        void SkipToTail(FileStream fs)
        {
            fs.Seek(_pos, SeekOrigin.Begin);
            var head = new byte[(int)Math.Min(1 << 20, fs.Length - _pos)];
            int n = 0;
            while (n < head.Length) { int r = fs.Read(head, n, head.Length - n); if (r <= 0) break; n += r; }
            if (_enc == null) _enc = DetectEncoding(head, 0, n);
            int start = 0;
            while (!_headerDone)
            {
                int nl = Array.IndexOf(head, (byte)'\n', start, n - start);
                if (nl < 0) return; // a head longer than 1 MB: read the whole file as usual
                int len = nl - start;
                if (len > 0 && head[nl - 1] == (byte)'\r') len--;
                if (len > 0) Line(_enc.GetString(head, start, len).AsSpan());
                start = nl + 1;
            }
            _pos += start;
            JumpTo(fs, fs.Length - TailBytes);
        }

        // Moves on to the first whole line at or after the byte offset (never back).
        void JumpTo(FileStream fs, long at)
        {
            if (at <= _pos) return;
            fs.Seek(at, SeekOrigin.Begin);
            int b;
            while ((b = fs.ReadByte()) >= 0) { at++; if (b == '\n') break; }
            _pos = at;
            _lastWasSample = false;
        }

        // Forgets the oldest samples (tail mode).
        void Trim(int drop)
        {
            Rec.T.RemoveRange(0, drop);
            foreach (var s in Rec.Series) if (s.Values.Count >= drop) s.Values.RemoveRange(0, drop);
        }

        internal static Encoding DetectEncoding(byte[] b, int start, int count)
        {
            count = Math.Min(count, 1 << 16);
            // The sample may cut a character in two at its end: leave out that last, incomplete one.
            count = CompleteUtf8(b, start, count);
            try
            {
                new UTF8Encoding(false, true).GetString(b, start, count);
                return new UTF8Encoding(false);
            }
            catch (ArgumentException)
            {
                // Not UTF-8 (DecoderFallbackException is an ArgumentException). HWiNFO and older tools write the Windows
                // ANSI code page; Latin-1 keeps "°" and most names.
                return Encoding.Latin1;
            }
        }

        // The number of bytes up to the end of the last complete UTF-8 sequence in b[start, start + count).
        static int CompleteUtf8(byte[] b, int start, int count)
        {
            // Looks back over at most three continuation bytes (10xxxxxx) for the lead byte of the last sequence.
            for (int back = 1; back <= 4 && back <= count; back++)
            {
                byte x = b[start + count - back];
                if ((x & 0xC0) == 0x80) continue;
                int need = x >= 0xF0 ? 4 : x >= 0xE0 ? 3 : x >= 0xC0 ? 2 : 1;
                return need > back ? count - back : count;
            }
            return count;
        }

        // Splits the text into lines without a string per line.
        void Process(ReadOnlySpan<char> text)
        {
            while (text.Length > 0)
            {
                int nl = text.IndexOf('\n');
                int end = nl < 0 ? text.Length : nl;
                int len = end;
                if (len > 0 && text[end - 1] == '\r') len--;
                if (len > 0) Line(text.Slice(0, len));
                text = nl < 0 ? ReadOnlySpan<char>.Empty : text.Slice(end + 1);
            }
        }

        void Line(ReadOnlySpan<char> line)
        {
            if (!_headerDone)
            {
                if (line.StartsWith("sep=", StringComparison.OrdinalIgnoreCase)) { if (line.Length > 4) { _sep = line[4]; _sepLine = true; } return; }
                if (line[0] == '#') { Meta(line.ToString(), false); return; }
                Header(line.ToString());
                return;
            }
            bool meta = line[0] == '#';
            bool wasSample = _lastWasSample;
            _lastWasSample = false;
            if (meta) { Meta(line.ToString(), wasSample); return; }
            Row(line);
        }

        // ---------- metadata ----------

        void Meta(string line, bool afterSample)
        {
            var c = Csv.Split(line.Substring(1).TrimStart(), ',');
            if (c.Count == 0) return;
            string key = c[0].Trim();
            string val = c.Count > 1 ? c[1] : "";
            if (key == RecordingWriter.Magic || key == RecordingWriter.LegacyMagic) { _magic = true; Rec.Format = "MetricLens"; return; }
            switch (key.ToLowerInvariant())
            {
                case "series":
                    int col;
                    if (c.Count >= 7 && int.TryParse(c[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out col))
                        _metaSeries[col] = new SeriesInfo { Id = c[2], Hardware = c[3], Type = c[4], Unit = c[5], Name = c[6] };
                    return;
                case "cut":
                    // Written by the crash marking when the last line had no line break: that row is cut short.
                    if (afterSample) DropLastSample();
                    return;
                case "end":
                    Rec.HasEnd = true;
                    Rec.EndNote = val;
                    return;
                case "kind": Rec.Kind = val; break;
                case "benchmark": Rec.Benchmark = val; break;
                case "hardware": if (val.Length > 0) Rec.HardwareNames.Add(val); break;
            }
            Rec.Meta[key] = val;
        }

        // ---------- header ----------

        void Header(string line)
        {
            // No sep= line: a header with semicolons and no commas is a semicolon file (Excel in many European locales).
            if (!_sepLine && line.IndexOf(';') >= 0 && line.IndexOf(',') < 0) _sep = ';';
            // Refuse a header with too many columns before splitting it (each column becomes a list of values). Separators in
            // quotes are counted too, so this first check leaves room; the exact one follows the split.
            int seps = 0;
            foreach (char ch in line) if (ch == _sep) seps++;
            if (seps > MaxColumns * 4) throw TooManyColumns(seps + 1);
            var h = Csv.Split(line, _sep);
            if (h.Count > MaxColumns) throw TooManyColumns(h.Count);
            for (int i = 0; i < h.Count; i++) h[i] = h[i].Trim();
            _cols = new SeriesData[h.Count];
            _vals = new float[h.Count];
            if (_magic)
            {
                _fmt = Fmt.MetricLens;
                _timeCol = 0;
                _eventCol = 1;
                for (int i = 2; i < h.Count; i++)
                {
                    SeriesInfo info;
                    if (!_metaSeries.TryGetValue(i, out info)) info = Infer(h[i], h[i]);
                    _cols[i] = Rec.AddSeries(info);
                }
            }
            else if (h.Count > 2 && Eq(h[0], "time") && h.Exists(x => Eq(x, "busy")) && h.Exists(x => Eq(x, "mode")))
            {
                _fmt = Fmt.RogControl;
                Rec.Format = "RogControl";
                _timeCol = 0;
                for (int i = 1; i < h.Count; i++)
                {
                    if (Eq(h[i], "mode")) { _modeCol = i; continue; }
                    if (Eq(h[i], "busy")) { _busyCol = i; continue; }
                    if (h[i].Length > 0) _cols[i] = Rec.AddSeries(RogColumn(h[i]));
                }
            }
            else if (h.Count > 2 && Eq(h[0], "Date") && Eq(h[1], "Time"))
            {
                _fmt = Fmt.HWiNFO;
                Rec.Format = "HWiNFO";
                _dateCol = 0;
                _timeCol = 1;
                for (int i = 2; i < h.Count; i++)
                    if (h[i].Length > 0) _cols[i] = Rec.AddSeries(Infer(h[i], "hwinfo:" + h[i]));
            }
            else
            {
                _fmt = Fmt.Generic;
                _timeCol = 0;
                for (int i = 1; i < h.Count; i++)
                {
                    if (Eq(h[i], "event") || Eq(h[i], "marker") || Eq(h[i], "note")) { _eventCol = i; continue; }
                    if (h[i].Length > 0) _cols[i] = Rec.AddSeries(Infer(h[i], h[i]));
                }
            }
            _headerDone = true;
        }

        static InvalidDataException TooManyColumns(int n)
        {
            return new InvalidDataException("The header line has " + (n > MaxColumns * 4 ? "more than " + MaxColumns * 4 : n.ToString(CultureInfo.InvariantCulture))
                + " columns; this program reads files with at most " + MaxColumns + ".");
        }

        static bool Eq(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        static SeriesInfo Infer(string header, string id)
        {
            string name, unit;
            Units.SplitHeader(header, out name, out unit);
            return new SeriesInfo { Id = id, Name = name, Unit = unit, Type = Units.TypeFor(unit, name) };
        }

        static readonly Dictionary<string, string> RogNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "cpu_temp_c", "CPU temperature" }, { "gpu_temp_c", "GPU temperature" }, { "fan_temp_c", "Fan control temperature" },
            { "cpu_load_pct", "CPU load" }, { "gpu_load_pct", "GPU load" }, { "cpu_clock_avg_mhz", "CPU clock, average core" },
            { "cpu_clock_max_mhz", "CPU clock, fastest core" }, { "cpu_power_w", "CPU package power" }, { "gpu_power_w", "GPU power" },
            { "cpu_fan_rpm", "CPU fan" }, { "gpu_fan_rpm", "GPU fan" }, { "mid_fan_rpm", "Mid fan" }, { "battery_pct", "Battery" }
        };

        // RogControl columns end with the unit: _c, _pct, _mhz, _w, _rpm; per-core columns are core<n>_<unit>.
        static SeriesInfo RogColumn(string col)
        {
            string unit = "", type = "Value";
            if (col.EndsWith("_c", StringComparison.OrdinalIgnoreCase)) { unit = "°C"; type = "Temperature"; }
            else if (col.EndsWith("_mhz", StringComparison.OrdinalIgnoreCase)) { unit = "MHz"; type = "Clock"; }
            else if (col.EndsWith("_w", StringComparison.OrdinalIgnoreCase)) { unit = "W"; type = "Power"; }
            else if (col.EndsWith("_rpm", StringComparison.OrdinalIgnoreCase)) { unit = "RPM"; type = "Fan"; }
            else if (col.EndsWith("_pct", StringComparison.OrdinalIgnoreCase)) { unit = "%"; type = col.StartsWith("battery", StringComparison.OrdinalIgnoreCase) ? "Level" : "Load"; }
            string name, hw = "";
            if (!RogNames.TryGetValue(col, out name))
            {
                name = col;
                if (col.StartsWith("core", StringComparison.OrdinalIgnoreCase))
                {
                    int us = col.IndexOf('_');
                    if (us > 4) { name = "Core " + col.Substring(4, us - 4); hw = "CPU cores"; }
                }
            }
            return new SeriesInfo { Id = "rog:" + col, Name = name, Hardware = hw, Type = type, Unit = unit };
        }

        // ---------- rows ----------

        void Row(ReadOnlySpan<char> line)
        {
            for (int k = 0; k < _vals.Length; k++) _vals[k] = float.NaN;
            ReadOnlySpan<char> timeText = default, dateText = default, eventText = default, busyText = default;
            bool any = false;
            int col = 0, i = 0, n = line.Length;
            while (i <= n)
            {
                ReadOnlySpan<char> cell;
                if (i < n && line[i] == '"')
                {
                    var sb = new StringBuilder();
                    i++;
                    while (i < n)
                    {
                        if (line[i] == '"')
                        {
                            if (i + 1 < n && line[i + 1] == '"') { sb.Append('"'); i += 2; continue; }
                            i++;
                            break;
                        }
                        sb.Append(line[i]);
                        i++;
                    }
                    while (i < n && line[i] != _sep) i++;
                    cell = sb.ToString().AsSpan();
                }
                else
                {
                    int j = line.Slice(i).IndexOf(_sep);
                    j = j < 0 ? n : i + j;
                    cell = line.Slice(i, j - i);
                    i = j;
                }

                if (col == _timeCol) timeText = cell;
                else if (col == _dateCol) dateText = cell;
                else if (col == _eventCol) eventText = cell;
                else if (col == _modeCol) { }
                else if (col == _busyCol) busyText = cell;
                else if (col < _cols.Length && _cols[col] != null)
                {
                    float v;
                    var t = cell.Trim();
                    if (t.Length > 0)
                    {
                        if (Num(t, out v)) { _vals[col] = v; any = true; }
                        else if (t.Equals("Yes", StringComparison.OrdinalIgnoreCase)) { _vals[col] = 1; any = true; }
                        else if (t.Equals("No", StringComparison.OrdinalIgnoreCase)) { _vals[col] = 0; any = true; }
                    }
                }
                col++;
                i++;
            }

            // A MetricLens row has every cell (an event row too): fewer means a crash cut it off, and its last value may be
            // cut as well ("38" of "3800").
            if (_fmt == Fmt.MetricLens && col < _cols.Length) return;

            DateTime time;
            if (!ParseTime(timeText, dateText, out time)) { _badRows++; return; }
            if (Rec.Start == DateTime.MinValue) Rec.Start = time;
            double tsec = (time - Rec.Start).TotalSeconds + _shift;
            // The clock went back (daylight saving, a time sync): go on one step after the last sample and keep that shift
            // for the rows after it, so the graphs keep their order and the hour after the change is not piled on one point.
            if (tsec < _lastT)
            {
                double next = _lastT + Rec.TypicalStep();
                _shift += next - tsec;
                tsec = next;
            }

            var ev = eventText.Trim();
            if (ev.Length > 0) AddMarker(time, tsec, ev.ToString());
            if (_fmt == Fmt.RogControl)
            {
                var busy = busyText.Trim();
                if (!busy.SequenceEqual(_busyPrev.AsSpan()))
                {
                    if (_busyPrev.Length > 0) AddMarker(time, tsec, "end: " + _busyPrev);
                    _busyPrev = busy.ToString();
                    if (_busyPrev.Length > 0) AddMarker(time, tsec, "start: " + _busyPrev);
                }
            }
            // An event row of a MetricLens file carries no values.
            if (!any && ev.Length > 0) return;

            _lastT = tsec;
            Rec.T.Add(tsec);
            for (int c = 0; c < _cols.Length; c++)
                if (_cols[c] != null) _cols[c].Values.Add(_vals[c]);
            _lastWasSample = true;
        }

        void DropLastSample()
        {
            int last = Rec.T.Count - 1;
            if (last < 0) return;
            Rec.T.RemoveAt(last);
            for (int c = 0; c < _cols.Length; c++)
                if (_cols[c] != null && _cols[c].Values.Count > last) _cols[c].Values.RemoveAt(last);
            _lastT = last > 0 ? Rec.T[last - 1] : double.NegativeInfinity;
        }

        void AddMarker(DateTime time, double t, string text)
        {
            Rec.Markers.Add(new Marker { Time = time, T = t, Text = text, Kind = Marker.KindOf(text) });
        }

        static readonly string[] ExactFormats =
        {
            RecordingWriter.TimeFormat, "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss.fff", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss.ffffff"
        };

        static readonly string[] TimeOnlyFormats = { @"h\:m\:s", @"h\:m\:s\.FFFFFFF", @"h\:m", @"h\:m\:s\,FFFFFFF" };

        // A number; with another separator than the comma (a European CSV), a decimal comma too. No string per value.
        bool Num(ReadOnlySpan<char> t, out float v)
        {
            if (FastFloat(t, out v) || float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return true;
            if (_sep == ',' || t.Length > 64 || t.IndexOf(',') < 0) return false;
            Span<char> copy = stackalloc char[t.Length];
            t.CopyTo(copy);
            copy.Replace(',', '.');
            return float.TryParse(copy, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        static readonly float[] Pow10 = { 1f, 10f, 100f, 1e3f, 1e4f, 1e5f, 1e6f, 1e7f, 1e8f, 1e9f, 1e10f };

        // Plain decimals ("-12", "45.125", the collector writes "0.###") without float.TryParse: the digits make an integer
        // below 2^24 and a power of ten up to 10^10, both exact in a float, so the one division is rounded correctly and
        // gives the same float as TryParse. Anything else (exponents, more digits, a decimal comma) goes to TryParse.
        internal static bool FastFloat(ReadOnlySpan<char> t, out float v)
        {
            v = 0;
            int i = 0, n = t.Length;
            bool neg = false;
            if (n > 0 && t[0] == '-') { neg = true; i = 1; }
            if (i >= n || n - i > 9) return false;
            int m = 0, digits = 0, frac = -1;
            for (; i < n; i++)
            {
                char c = t[i];
                if (c == '.')
                {
                    if (frac >= 0) return false;
                    frac = 0;
                    continue;
                }
                int d = c - '0';
                if ((uint)d > 9) return false;
                m = m * 10 + d;
                digits++;
                if (frac >= 0) frac++;
            }
            if (digits == 0 || m >= 1 << 24) return false;
            float f = frac > 0 ? m / Pow10[frac] : m;
            v = neg ? -f : f;
            return true;
        }

        static readonly string[] HwinfoFormats =
        {
            "d.M.yyyy H:m:s.fff", "d.M.yyyy H:m:s", "d.M.yyyy H:m:s.ff", "d.M.yyyy H:m:s.f",
            "yyyy-M-d H:m:s.fff", "yyyy-M-d H:m:s", "M/d/yyyy H:m:s.fff", "M/d/yyyy H:m:s", "M/d/yyyy h:m:s.fff tt", "M/d/yyyy h:m:s tt",
            "d/M/yyyy H:m:s.fff", "d/M/yyyy H:m:s"
        };

        bool ParseTime(ReadOnlySpan<char> timeText, ReadOnlySpan<char> dateText, out DateTime t)
        {
            t = DateTime.MinValue;
            var s = timeText.Trim();
            if (s.Length == 0) return false;
            var inv = CultureInfo.InvariantCulture;
            if (_fmt == Fmt.HWiNFO)
            {
                string d = dateText.Trim().ToString();
                return DateTime.TryParseExact(d + " " + s.ToString(), HwinfoFormats, inv, DateTimeStyles.AllowWhiteSpaces, out t);
            }
            if (!_secondsTime && !_timeOnly && (FastTime(s, out t) || DateTime.TryParseExact(s, ExactFormats, inv, DateTimeStyles.None, out t))) return true;
            if (_fmt != Fmt.Generic) return false;
            double sec;
            if ((_secondsTime || Rec.Count == 0) && double.TryParse(_sep != ',' ? s.ToString().Replace(',', '.') : s, NumberStyles.Float, inv, out sec))
            {
                // A number of seconds that does not fit a date (or is not a number) is a bad row, not an exception.
                if (!(sec > -MaxSecondsBack && sec < MaxSecondsAhead)) return false;
                _secondsTime = true;
                t = SecondsBase.AddSeconds(sec);
                return true;
            }
            if (_secondsTime) return false;
            // A time of day without a date: the day of the first row, and a day more whenever the time goes back by more
            // than 12 hours (the log went past midnight).
            TimeSpan tod;
            if ((_timeOnly || Rec.Count == 0) && TimeSpan.TryParseExact(s, TimeOnlyFormats, inv, out tod) && tod < TimeSpan.FromDays(1))
            {
                if (!_timeOnly) { _timeOnly = true; _day = DateTime.Today; }
                else if (tod < _lastTimeOfDay - TimeSpan.FromHours(12))
                {
                    if (_day >= DateTime.MaxValue.Date.AddDays(-1)) return false;
                    _day = _day.AddDays(1);
                }
                _lastTimeOfDay = tod;
                t = _day + tod;
                return true;
            }
            if (_timeOnly) return false;
            return DateTime.TryParse(s, inv, DateTimeStyles.AllowWhiteSpaces, out t)
                || DateTime.TryParse(s, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out t);
        }

        // RecordingWriter.TimeFormat ("yyyy-MM-dd HH:mm:ss.fff", every MetricLens row) read by hand: several times faster
        // than TryParseExact. Anything else (or an impossible date) is left to TryParseExact, so the result is the same.
        internal static bool FastTime(ReadOnlySpan<char> s, out DateTime t)
        {
            t = default;
            if (s.Length != 23 || s[4] != '-' || s[7] != '-' || s[10] != ' ' || s[13] != ':' || s[16] != ':' || s[19] != '.') return false;
            int y = D(s, 0, 4), mo = D(s, 5, 2), d = D(s, 8, 2), h = D(s, 11, 2), mi = D(s, 14, 2), sec = D(s, 17, 2), ms = D(s, 20, 3);
            if (y < 1 || mo < 1 || mo > 12 || d < 1 || h < 0 || h > 23 || mi < 0 || mi > 59 || sec < 0 || sec > 59 || ms < 0) return false;
            if (d > DateTime.DaysInMonth(y, mo)) return false;
            t = new DateTime(y, mo, d, h, mi, sec, ms);
            return true;
        }

        // The number of `count` digits at `at`, or -1 when one of them is not a digit.
        static int D(ReadOnlySpan<char> s, int at, int count)
        {
            int v = 0;
            for (int k = 0; k < count; k++)
            {
                int c = s[at + k] - '0';
                if ((uint)c > 9) return -1;
                v = v * 10 + c;
            }
            return v;
        }
    }
}
