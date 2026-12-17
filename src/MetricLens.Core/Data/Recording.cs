using System;
using System.Collections.Generic;
using System.IO;

namespace MetricLens.Data
{
    // What a series is: the same sensor has the same Id in every MetricLens recording, so runs can be compared by Id.
    public sealed class SeriesInfo
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Hardware { get; set; } = "";
        public string Type { get; set; } = "Value";
        public string Unit { get; set; } = "";

        public string Group { get { return Type + "|" + Unit; } }
        public string GroupTitle { get { return Units.GroupTitle(Type, Unit); } }
        public string FullName { get { return Hardware.Length > 0 ? Hardware + " / " + Name : Name; } }
        public override string ToString() { return FullName + (Unit.Length > 0 ? " [" + Unit + "]" : ""); }
    }

    public sealed class SeriesData
    {
        public SeriesInfo Info;
        // One value per sample, NaN where the sensor gave no reading.
        public readonly List<float> Values = new List<float>();
    }

    // Start/End: a benchmark began or ended. Whea: a WHEA-Logger hardware error the collector saw in the System log
    // ("whea: 19 Corrected hardware error ..."). Alert: an alert rule fired ("alert: CPU above 95 °C for 10 s").
    // Note: anything else (a marker the user added). The kind is decided by the text prefix only, so old files keep loading.
    public enum MarkerKind { Note, Start, End, Whea, Alert }

    // An event in a recording: a benchmark started or ended, or a marker the user added.
    public sealed class Marker
    {
        public DateTime Time;
        public double T;
        public string Text = "";
        public MarkerKind Kind;

        public static MarkerKind KindOf(string text)
        {
            string t = (text ?? "").TrimStart();
            if (t.StartsWith("start:", StringComparison.OrdinalIgnoreCase)) return MarkerKind.Start;
            if (t.StartsWith("end:", StringComparison.OrdinalIgnoreCase)) return MarkerKind.End;
            if (t.StartsWith("whea:", StringComparison.OrdinalIgnoreCase)) return MarkerKind.Whea;
            if (t.StartsWith("alert:", StringComparison.OrdinalIgnoreCase)) return MarkerKind.Alert;
            return MarkerKind.Note;
        }
    }

    // A loaded log: sample times as seconds since the first sample, one value list per series, and events.
    // It can grow while it is shown (the collector's current session is read again every second).
    public sealed class Recording
    {
        public string Path = "";
        public string Name = "";
        // MetricLens, RogControl, HWiNFO or CSV.
        public string Format = "CSV";
        // session, capture or import.
        public string Kind = "import";
        public string Benchmark = "";
        public readonly Dictionary<string, string> Meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> HardwareNames = new List<string>();

        public DateTime Start = DateTime.MinValue;
        public readonly List<double> T = new List<double>();
        public readonly List<SeriesData> Series = new List<SeriesData>();
        public readonly Dictionary<string, SeriesData> ById = new Dictionary<string, SeriesData>(StringComparer.OrdinalIgnoreCase);
        public readonly List<Marker> Markers = new List<Marker>();

        // MetricLens files end with "# end,<note>" when closed properly; a file without it ended in a crash
        // (or is still being written).
        public bool HasEnd;
        public string EndNote = "";

        public int Count { get { return T.Count; } }
        public double Duration { get { return T.Count > 0 ? T[T.Count - 1] : 0; } }
        public DateTime TimeAt(double t) { return Start.AddSeconds(t); }

        public SeriesData Get(string id)
        {
            SeriesData s;
            return id != null && ById.TryGetValue(id, out s) ? s : null;
        }

        internal SeriesData AddSeries(SeriesInfo info)
        {
            string id = info.Id;
            int n = 2;
            while (ById.ContainsKey(info.Id)) info.Id = id + "#" + n++;
            var s = new SeriesData { Info = info };
            for (int i = 0; i < T.Count; i++) s.Values.Add(float.NaN);
            Series.Add(s);
            ById[info.Id] = s;
            return s;
        }

        // Index of the first sample at or after t.
        public int LowerBound(double t)
        {
            int lo = 0, hi = T.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (T[mid] < t) lo = mid + 1; else hi = mid;
            }
            return lo;
        }

        // Index of the sample nearest to t, or -1 when there are none.
        public int Nearest(double t)
        {
            if (T.Count == 0) return -1;
            int i = LowerBound(t);
            if (i >= T.Count) return T.Count - 1;
            if (i > 0 && t - T[i - 1] < T[i] - t) return i - 1;
            return i;
        }

        // The typical time between samples (median of the first gaps), used to decide where a line breaks.
        // Cached: the viewer asks at every mouse move; it changes only while the first 200 samples arrive.
        double _step = double.NaN;
        int _stepCount = -1;

        public double TypicalStep()
        {
            int n = Math.Min(T.Count - 1, 200);
            if (n <= 0) return 1;
            if (_stepCount == n) return _step;
            var gaps = new double[n];
            for (int i = 0; i < n; i++) gaps[i] = T[i + 1] - T[i];
            Array.Sort(gaps);
            double g = gaps[n / 2];
            _step = g > 0 ? g : 1;
            _stepCount = n;
            return _step;
        }

        public string Title
        {
            get
            {
                if (Name.Length > 0) return Name;
                return System.IO.Path.GetFileNameWithoutExtension(Path ?? "");
            }
        }
    }
}
