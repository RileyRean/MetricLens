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
        readonly string _path;
        long _pos;
        Encoding _enc;
        bool _headerDone, _magic;
        char _sep = ',';
        Fmt _fmt = Fmt.Unknown;
        int _timeCol, _dateCol = -1, _eventCol = -1, _modeCol = -1, _busyCol = -1;
        SeriesData[] _cols = new SeriesData[0];
        float[] _vals = new float[0];
        readonly Dictionary<int, SeriesInfo> _metaSeries = new Dictionary<int, SeriesInfo>();
        string _busyPrev = "";
        double _lastT = double.NegativeInfinity;
        int _badRows;
        // Generic logs with a seconds column instead of a time.
        static readonly DateTime SecondsBase = new DateTime(2000, 1, 1);
        bool _secondsTime;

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
                fs.Seek(_pos, SeekOrigin.Begin);
                var buf = new byte[1 << 20];
                int carry = 0;
                while (true)
                {
                    if (carry == buf.Length) Array.Resize(ref buf, buf.Length * 2);
                    int n = fs.Read(buf, carry, buf.Length - carry);
                    if (n <= 0) break;
                    int total = carry + n;
                    if (_enc == null) _enc = DetectEncoding(buf, 0, total);
                    int last = Array.LastIndexOf(buf, (byte)'\n', total - 1, total);
                    if (last < 0) { carry = total; continue; }
                    Process(_enc.GetString(buf, 0, last + 1));
                    _pos += last + 1;
                    carry = total - (last + 1);
                    Buffer.BlockCopy(buf, last + 1, buf, 0, carry);
                }
                if (final && carry > 0)
                {
                    if (_enc == null) _enc = DetectEncoding(buf, 0, carry);
                    Process(_enc.GetString(buf, 0, carry));
                    _pos += carry;
                }
            }
            return Rec.Count != before || Rec.Markers.Count != markers;
        }

        static Encoding DetectEncoding(byte[] b, int start, int count)
        {
            try
            {
                new UTF8Encoding(false, true).GetString(b, start, Math.Min(count, 1 << 16));
                return new UTF8Encoding(false);
            }
            catch (DecoderFallbackException)
            {
                // HWiNFO and older tools write the Windows ANSI code page; Latin-1 keeps "°" and most names.
                return Encoding.Latin1;
            }
            catch (ArgumentException)
            {
                // The sample may cut a character in two at its end; the text is UTF-8 anyway.
                return new UTF8Encoding(false);
            }
        }

        void Process(string text)
        {
            int i = 0;
            while (i < text.Length)
            {
                int nl = text.IndexOf('\n', i);
                int end = nl < 0 ? text.Length : nl;
                int len = end - i;
                if (len > 0 && text[end - 1] == '\r') len--;
                if (len > 0) Line(text.Substring(i, len));
                i = end + 1;
            }
        }

        void Line(string line)
        {
            if (!_headerDone)
            {
                if (line.StartsWith("sep=", StringComparison.OrdinalIgnoreCase)) { if (line.Length > 4) _sep = line[4]; return; }
                if (line.StartsWith("#")) { Meta(line); return; }
                Header(line);
                return;
            }
            if (line.StartsWith("#")) { Meta(line); return; }
            Row(line);
        }

        // ---------- metadata ----------

        void Meta(string line)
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
            var h = Csv.Split(line, _sep);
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
            else if (h.Count > 2 && Eq(h[0], "time") && h.Contains("busy") && h.Contains("mode"))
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

        string _timeText, _dateText, _eventText, _modeText, _busyText;

        void Row(string line)
        {
            for (int k = 0; k < _vals.Length; k++) _vals[k] = float.NaN;
            _timeText = _dateText = _eventText = _modeText = _busyText = null;
            bool any = false;
            int col = 0, i = 0, n = line.Length;
            while (i <= n)
            {
                ReadOnlySpan<char> cell;
                string quoted = null;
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
                    quoted = sb.ToString();
                    cell = quoted.AsSpan();
                }
                else
                {
                    int j = line.IndexOf(_sep, i);
                    if (j < 0) j = n;
                    cell = line.AsSpan(i, j - i);
                    i = j;
                }

                if (col == _timeCol) _timeText = quoted ?? cell.ToString();
                else if (col == _dateCol) _dateText = quoted ?? cell.ToString();
                else if (col == _eventCol) _eventText = quoted ?? cell.ToString();
                else if (col == _modeCol) _modeText = quoted ?? cell.ToString();
                else if (col == _busyCol) _busyText = quoted ?? cell.ToString();
                else if (col < _cols.Length && _cols[col] != null)
                {
                    float v;
                    var t = cell.Trim();
                    if (t.Length > 0)
                    {
                        if (float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) { _vals[col] = v; any = true; }
                        else if (t.Equals("Yes", StringComparison.OrdinalIgnoreCase)) { _vals[col] = 1; any = true; }
                        else if (t.Equals("No", StringComparison.OrdinalIgnoreCase)) { _vals[col] = 0; any = true; }
                    }
                }
                col++;
                i++;
            }

            DateTime time;
            if (!ParseTime(out time)) { _badRows++; return; }
            if (Rec.Start == DateTime.MinValue) Rec.Start = time;
            double tsec = (time - Rec.Start).TotalSeconds;
            // The clock went back (daylight saving, a time sync): keep the order, the graphs need it.
            if (tsec < _lastT) tsec = _lastT;

            string ev = (_eventText ?? "").Trim();
            if (ev.Length > 0) AddMarker(time, tsec, ev);
            if (_fmt == Fmt.RogControl)
            {
                string busy = (_busyText ?? "").Trim();
                if (busy != _busyPrev)
                {
                    if (_busyPrev.Length > 0) AddMarker(time, tsec, "end: " + _busyPrev);
                    if (busy.Length > 0) AddMarker(time, tsec, "start: " + busy);
                    _busyPrev = busy;
                }
            }
            // An event row of a MetricLens file carries no values.
            if (!any && ev.Length > 0) return;

            _lastT = tsec;
            Rec.T.Add(tsec);
            for (int c = 0; c < _cols.Length; c++)
                if (_cols[c] != null) _cols[c].Values.Add(_vals[c]);
        }

        void AddMarker(DateTime time, double t, string text)
        {
            Rec.Markers.Add(new Marker { Time = time, T = t, Text = text, Kind = Marker.KindOf(text) });
        }

        static readonly string[] ExactFormats =
        {
            RecordingWriter.TimeFormat, "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss.fff", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss.ffffff"
        };

        static readonly string[] HwinfoFormats =
        {
            "d.M.yyyy H:m:s.fff", "d.M.yyyy H:m:s", "d.M.yyyy H:m:s.ff", "d.M.yyyy H:m:s.f",
            "yyyy-M-d H:m:s.fff", "yyyy-M-d H:m:s", "M/d/yyyy H:m:s.fff", "M/d/yyyy H:m:s", "M/d/yyyy h:m:s.fff tt", "M/d/yyyy h:m:s tt",
            "d/M/yyyy H:m:s.fff", "d/M/yyyy H:m:s"
        };

        bool ParseTime(out DateTime t)
        {
            t = DateTime.MinValue;
            string s = (_timeText ?? "").Trim();
            if (s.Length == 0) return false;
            var inv = CultureInfo.InvariantCulture;
            if (_fmt == Fmt.HWiNFO)
            {
                string d = (_dateText ?? "").Trim();
                return DateTime.TryParseExact(d + " " + s, HwinfoFormats, inv, DateTimeStyles.AllowWhiteSpaces, out t);
            }
            if (!_secondsTime && DateTime.TryParseExact(s, ExactFormats, inv, DateTimeStyles.None, out t)) return true;
            if (_fmt != Fmt.Generic) return false;
            double sec;
            if ((_secondsTime || Rec.Count == 0) && double.TryParse(s, NumberStyles.Float, inv, out sec))
            {
                _secondsTime = true;
                t = SecondsBase.AddSeconds(sec);
                return true;
            }
            if (_secondsTime) return false;
            return DateTime.TryParse(s, inv, DateTimeStyles.AllowWhiteSpaces, out t)
                || DateTime.TryParse(s, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out t);
        }
    }
}
