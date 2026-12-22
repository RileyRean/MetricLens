using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MetricLens.Data
{
    // The few numbers that tell how a run went, like a benchmark's result screen: CPU and GPU temperature, power and
    // clock and the fan, each as average and peak over the benchmark itself (from its start marker to its end marker;
    // the whole recording when it has none). Used by the home page, the result cards and the compare header, so every
    // place shows the same numbers for a run.
    public sealed class Headline
    {
        public string Key = "";      // cpu.temp, cpu.power, cpu.clock, gpu.temp, gpu.power, gpu.clock, fan
        public string Label = "";    // "CPU temperature"
        public string Short = "";    // "CPU temp"
        public string Unit = "";
        public string Type = "";     // Temperature, Power, Clock, Fan (decides the number format)
        public string SeriesId = "";
        public SeriesStats Stats;
    }

    public sealed class RunSummary
    {
        // The benchmark window in seconds of the recording.
        public double From, To;
        public bool HasBenchmark;
        public string Benchmark = "";
        public List<Headline> Items = new List<Headline>();
        // Hardware errors (WHEA markers) and alerts in the whole recording, and RogControl's settings when the capture
        // started (its rog.* meta lines, labelled: RogControlState.Describe).
        public int HardwareErrors, Alerts;
        // From the summary lines of a capture with frame times ("# frames.avg_fps,..."); NaN without.
        public double AvgFps = double.NaN, Low1Fps = double.NaN;
        public List<KeyValuePair<string, string>> RogControl = new List<KeyValuePair<string, string>>();

        public double Seconds { get { return Math.Max(0, To - From); } }

        // The headline with this key, or null.
        public Headline Get(string key) { return Items.FirstOrDefault(h => h.Key == key); }

        static readonly string[][] Slots =
        {
            // key, category, type, label, short label, name words that make a series the preferred one
            new[] { "cpu.temp", Units.Cpu, "Temperature", "CPU temperature", "CPU temp", "package|tctl|tdie|cpu" },
            new[] { "cpu.power", Units.Cpu, "Power", "CPU power", "CPU power", "package|cpu" },
            new[] { "cpu.clock", Units.Cpu, "Clock", "CPU clock", "CPU clock", "average|(avg)" },
            new[] { "gpu.temp", Units.Gpu, "Temperature", "GPU temperature", "GPU temp", "gpu core|core|gpu" },
            new[] { "gpu.power", Units.Gpu, "Power", "GPU power", "GPU power", "package|board|gpu power|gpu" },
            new[] { "gpu.clock", Units.Gpu, "Clock", "GPU clock", "GPU clock", "gpu core|core" },
            new[] { "fan", "", "Fan", "Fan speed", "Fan", "cpu|fan" },
        };

        // Loads are not results of a run (a benchmark loads what it loads) but tell what the PC does now: live tiles only.
        static readonly string[][] LoadSlots =
        {
            new[] { "cpu.load", Units.Cpu, "Load", "CPU load", "CPU load", "total|cpu" },
            new[] { "gpu.load", Units.Gpu, "Load", "GPU load", "GPU load", "gpu core|core|d3d 3d|gpu" },
        };

        // The headline series of a recording without a benchmark window and without statistics, for current values (the
        // home page's live tiles): the same choice as Of, plus CPU and GPU load when loads is set. The GPU is the one with
        // the most load over the last `recent` seconds. Stats stays empty; Last gives the newest value of each.
        public static List<Headline> Series(Recording rec, bool loads = false, double recent = 120)
        {
            if (rec == null || rec.Count == 0) return new List<Headline>();
            double to = rec.Duration;
            return SeriesOver(rec, loads, Math.Max(0, to - recent), to);
        }

        // The same with the GPU that had the most load between two times of the recording.
        internal static List<Headline> SeriesOver(Recording rec, bool loads, double from, double to)
        {
            var list = new List<Headline>();
            string gpuHw = BusiestGpu(rec, from, to);
            foreach (var slot in loads ? Slots.Concat(LoadSlots) : Slots)
            {
                var s = Pick(rec, slot[1], slot[2], slot[5], slot[1] == Units.Gpu ? gpuHw : null);
                if (s == null) continue;
                list.Add(new Headline { Key = slot[0], Label = slot[3], Short = slot[4], Unit = s.Info.Unit ?? "", Type = slot[2], SeriesId = s.Info.Id });
            }
            return list;
        }

        // The newest value of a series that is not a gap, looking back at most `back` samples; NaN when there is none.
        public static double Last(Recording rec, string seriesId, int back = 10)
        {
            var s = rec != null ? rec.Get(seriesId) : null;
            if (s == null) return double.NaN;
            for (int i = s.Values.Count - 1, n = 0; i >= 0 && n < back; i--, n++)
                if (!float.IsNaN(s.Values[i])) return s.Values[i];
            return double.NaN;
        }

        public static RunSummary Of(Recording rec)
        {
            var r = new RunSummary();
            if (rec == null) return r;
            r.HardwareErrors = Count(rec, MarkerKind.Whea);
            r.Alerts = Count(rec, MarkerKind.Alert);
            r.RogControl = RogControlState.Describe(rec.Meta);
            r.AvgFps = Number(rec, "frames.avg_fps");
            r.Low1Fps = Number(rec, "frames.low1");
            if (rec.Count == 0) return r;
            Window(rec, out r.From, out r.To, out r.HasBenchmark, out r.Benchmark);
            // No sample between the markers (a start marker at the very end, or start and end with nothing between):
            // the whole recording rather than no numbers at all.
            int first = rec.LowerBound(r.From);
            if (first >= rec.Count || rec.T[first] > r.To) { r.From = 0; r.To = rec.Duration; r.HasBenchmark = false; }
            string gpuHw = BusiestGpu(rec, r.From, r.To);
            foreach (var slot in Slots)
            {
                var s = Pick(rec, slot[1], slot[2], slot[5], slot[1] == Units.Gpu ? gpuHw : null);
                if (s == null) continue;
                var st = SeriesStats.Of(rec, s, r.From, r.To);
                if (!st.Ok) continue;
                r.Items.Add(new Headline { Key = slot[0], Label = slot[3], Short = slot[4], Unit = s.Info.Unit ?? "", Type = slot[2], SeriesId = s.Info.Id, Stats = st });
            }
            return r;
        }

        static double Number(Recording rec, string key)
        {
            string v;
            double d;
            return rec.Meta.TryGetValue(key, out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d) && !double.IsInfinity(d) ? d : double.NaN;
        }

        // How many markers of this kind a recording has ("whea: 5 more hardware errors ..." counts as 5).
        public static int Count(Recording rec, MarkerKind kind)
        {
            int n = 0;
            if (rec == null) return 0;
            foreach (var m in rec.Markers)
            {
                if (m.Kind != kind) continue;
                int more;
                string t = m.Text ?? "";
                int sp = t.IndexOf(' ', 6);
                if (kind == MarkerKind.Whea && t.IndexOf("more hardware errors", StringComparison.OrdinalIgnoreCase) > 0 && sp > 6
                    && int.TryParse(t.Substring(6, sp - 6), out more) && more > 0) n += more;
                else n++;
            }
            return n;
        }

        // "3 hardware errors", "1 hardware error", "" for none.
        public static string ErrorsText(int n) { return n <= 0 ? "" : n == 1 ? "1 hardware error" : n + " hardware errors"; }

        // From the first benchmark start marker to the end marker after it (or the end of the recording).
        public static void Window(Recording rec, out double from, out double to, out bool bench, out string name)
        {
            from = 0;
            to = rec.Duration;
            bench = false;
            name = rec.Benchmark ?? "";
            var start = rec.Markers.FirstOrDefault(m => m.Kind == MarkerKind.Start);
            if (start == null) return;
            bench = true;
            from = start.T;
            var end = EndOf(rec, start);
            if (end != null) to = end.T;
            // "start: Cinebench R23 (Cinebench)" -> "Cinebench R23"
            if (name.Length == 0) name = Bare(NameOf(start));
        }

        // The end marker of a benchmark's start marker. Two benchmarks can overlap in one capture ("start: A", "start: B",
        // "end: B", "end: A"), so the first end with the same name counts. Files whose ends are named otherwise: the first
        // end that belongs to no other start. Null when there is none (the benchmark ran until the file ended).
        public static Marker EndOf(Recording rec, Marker start)
        {
            var ends = rec.Markers.Where(m => m.Kind == MarkerKind.End && m.T > start.T).ToList();
            return ends.FirstOrDefault(m => SameName(start, m))
                ?? ends.FirstOrDefault(m => !rec.Markers.Any(o => o.Kind == MarkerKind.Start && !ReferenceEquals(o, start) && SameName(o, m)));
        }

        // The text after "start:" or "end:", and the same without a "(process)" or "(collector stopped)" at its end.
        static string NameOf(Marker m) { string t = m.Text ?? ""; return t.Substring(t.IndexOf(':') + 1).Trim(); }
        static string Bare(string name) { int p = name.LastIndexOf(" (", StringComparison.Ordinal); return p > 0 ? name.Substring(0, p) : name; }

        // "start: 3DMark (3DMarkTimeSpy)" -> "3DMark".
        internal static string BareName(Marker m) { return Bare(NameOf(m)); }

        static bool SameName(Marker start, Marker end)
        {
            string s = NameOf(start), e = NameOf(end);
            return Eq(s, e) || Eq(Bare(s), e) || Eq(s, Bare(e)) || Eq(Bare(s), Bare(e));
        }

        static bool Eq(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        // The GPU that worked hardest during the window (a laptop has an integrated one too), by its load sensors.
        static string BusiestGpu(Recording rec, double from, double to)
        {
            string best = null;
            double most = double.MinValue;
            foreach (var g in rec.Series.Where(s => Units.Category(s.Info) == Units.Gpu && s.Info.Type == "Load").GroupBy(s => s.Info.Hardware ?? ""))
            {
                double avg = g.Select(s => SeriesStats.Of(rec, s, from, to)).Where(x => x.Ok).Select(x => x.Avg).DefaultIfEmpty(double.MinValue).Max();
                if (avg > most) { most = avg; best = g.Key; }
            }
            return best;
        }

        static SeriesData Pick(Recording rec, string category, string type, string words, string hardware)
        {
            var list = rec.Series.Where(s => s.Info.Type == type
                && (category.Length == 0 || Units.Category(s.Info) == category)
                && (hardware == null || string.Equals(s.Info.Hardware ?? "", hardware, StringComparison.Ordinal))).ToList();
            if (list.Count == 0) return null;
            // A custom sensor is one only when the run has nothing else: it can be any sum or ratio of others.
            var own = list.Where(s => !(s.Info.Id ?? "").StartsWith(CustomSensorDef.IdPrefix, StringComparison.OrdinalIgnoreCase)).ToList();
            if (own.Count > 0) list = own;
            // Values the collector computes (/derived/: the average and the fastest core clock) come first; among the
            // candidates, the first name with a preferred word (in the order the words are listed), then the first one.
            var derived = list.Where(s => (s.Info.Id ?? "").StartsWith("/derived/", StringComparison.OrdinalIgnoreCase)).ToList();
            if (derived.Count > 0) list = derived;
            foreach (var w in words.Split('|'))
            {
                var hit = list.FirstOrDefault(s => (s.Info.Name ?? "").IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
                if (hit != null) return hit;
            }
            return list[0];
        }
    }
}
