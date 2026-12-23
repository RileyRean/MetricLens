using System;
using System.Collections.Generic;
using System.Linq;
using MetricLens.Collector;

namespace MetricLens.Data
{
    // Graphics: the GPU was busy. Cpu: the CPU was busy and the GPU was not.
    public enum SegmentKind { Graphics, Cpu }

    // One test inside a benchmark run (3DMark's Graphics test 1, its CPU test, ...), in seconds of the recording.
    public sealed class Segment
    {
        public SegmentKind Kind;
        public double From, To;
        public string Name = "";
        public double Seconds { get { return Math.Max(0, To - From); } }
    }

    // Finds the tests inside a benchmark run and the same tests in another run.
    //
    // No benchmark tells MetricLens when its tests start, so they are read from the sensors: a test keeps the GPU or the
    // CPU busy, and between two tests, while the next one loads, both do little. The names are worked out from the order
    // the tests come in (3DMark: two graphics tests, then the CPU test, then in Fire Strike the combined test; one more
    // graphics part before them is the demo). An order that fits none of these is numbered instead ("Graphics part 1").
    public static class Segments
    {
        // Load in % from which the GPU or the CPU counts as busy, and the share of the run's high GPU power a busy GPU draws.
        const double BusyGpu = 60, BusyCpu = 60, PowerShare = 0.4;
        // A change shorter than this (a scene cut, one odd sample) does not end a test; a shorter test is not listed.
        const double Blip = 3, Shortest = 8;
        // 3DMark may start a new process for each test, which ends one benchmark and starts the next: starts of the same
        // benchmark this soon after an end belong to the same run.
        const double SameRunWithin = 120;

        // The benchmark program of a run: "3DMarkTimeSpy" (the capture's process), else the benchmark's name, "" for none.
        public static string TestOf(Recording rec)
        {
            string p;
            if (rec == null) return "";
            if (rec.Meta.TryGetValue("process", out p) && !string.IsNullOrWhiteSpace(p)) return p.Trim();
            double from, to;
            bool bench;
            string name;
            RunSummary.Window(rec, out from, out to, out bench, out name);
            return (name ?? "").Trim();
        }

        // Whether two runs are of the same benchmark, as far as the recordings say: the same program, or the same name when
        // one of them does not name its program (an average of runs, an imported log).
        public static bool SameTest(Recording a, Recording b)
        {
            if (a == null || b == null) return false;
            bool pa = HasProcess(a), pb = HasProcess(b);
            string x = pa && pb ? TestOf(a) : NameOf(a), y = pa && pb ? TestOf(b) : NameOf(b);
            return x.Length > 0 && string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
        }

        static bool HasProcess(Recording r) { string p; return r.Meta.TryGetValue("process", out p) && !string.IsNullOrWhiteSpace(p); }

        static string NameOf(Recording r)
        {
            double from, to;
            bool bench;
            string name;
            RunSummary.Window(r, out from, out to, out bench, out name);
            return (name ?? "").Trim();
        }

        // The tests of a run, in time order. Empty without a benchmark start marker or without load or power sensors.
        public static List<Segment> Find(Recording rec)
        {
            var list = new List<Segment>();
            if (rec == null || rec.Count < 2) return list;
            double from, to;
            List<double> cuts;
            if (!Window(rec, out from, out to, out cuts)) return list;
            int i0 = rec.LowerBound(from), i1 = rec.LowerBound(to);
            if (i1 - i0 < 3) return list;

            var heads = RunSummary.SeriesOver(rec, true, from, to);
            Func<string, SeriesData> get = key => { var h = heads.FirstOrDefault(x => x.Key == key); return h != null ? rec.Get(h.SeriesId) : null; };
            SeriesData gpuLoad = get("gpu.load"), gpuPower = get("gpu.power"), cpuLoad = get("cpu.load"), cpuPower = get("cpu.power");
            double gpuHigh = High(gpuPower, i0, i1), cpuHigh = High(cpuPower, i0, i1);

            // What each sample shows: 0 = neither busy, 1 = GPU, 2 = CPU. A gap in the data repeats the sample before it.
            var state = new int[i1 - i0];
            for (int i = i0; i < i1; i++)
            {
                double gl = At(gpuLoad, i), gp = At(gpuPower, i), cl = At(cpuLoad, i), cp = At(cpuPower, i);
                int before = i > i0 ? state[i - i0 - 1] : 0;
                if (double.IsNaN(gl) && double.IsNaN(gp) && double.IsNaN(cl) && double.IsNaN(cp)) { state[i - i0] = before; continue; }
                // Load says busy, power tells a loading screen (high load, little power) from a test. Without a load sensor
                // power alone decides, if the part ever draws much at all.
                bool gpu = !double.IsNaN(gl) ? gl >= BusyGpu && (double.IsNaN(gp) || double.IsNaN(gpuHigh) || gp >= gpuHigh * PowerShare) : gp >= gpuHigh * 0.6 && gpuHigh >= 30;
                bool cpu = !double.IsNaN(cl) ? cl >= BusyCpu : cp >= cpuHigh * 0.6 && cpuHigh >= 25;
                state[i - i0] = gpu ? 1 : cpu ? 2 : 0;
            }

            var spans = Spans(rec, state, i0, i1, to, cuts);
            Absorb(spans);
            foreach (var s in spans)
                if (s.State != 0 && s.To - s.From >= Shortest)
                    list.Add(new Segment { Kind = s.State == 1 ? SegmentKind.Graphics : SegmentKind.Cpu, From = s.From, To = s.To });
            Name(list, TestOf(rec), cpuLoad, rec);
            return list;
        }

        sealed class Span { public int State; public double From, To; public bool Cut; }

        // The benchmark's window (RunSummary.Window), longer when the same benchmark starts again right after its end, and
        // the times in it where a benchmark ended or started.
        static bool Window(Recording rec, out double from, out double to, out List<double> cuts)
        {
            bool bench;
            string name;
            cuts = new List<double>();
            RunSummary.Window(rec, out from, out to, out bench, out name);
            if (!bench) return false;
            var first = rec.Markers.First(m => m.Kind == MarkerKind.Start);
            string bare = RunSummary.BareName(first);
            foreach (var m in rec.Markers.Where(m => m.Kind == MarkerKind.Start && m.T > first.T).OrderBy(m => m.T))
            {
                if (m.T < to || m.T - to > SameRunWithin || !string.Equals(RunSummary.BareName(m), bare, StringComparison.OrdinalIgnoreCase)) continue;
                cuts.Add(to);
                cuts.Add(m.T);
                var end = RunSummary.EndOf(rec, m);
                to = end != null ? end.T : rec.Duration;
            }
            return to > from;
        }

        static double At(SeriesData s, int i) { return s != null && i < s.Values.Count ? s.Values[i] : double.NaN; }

        // The value a sensor is at or below in 95 % of the samples: its high level, without a single peak deciding it.
        static double High(SeriesData s, int i0, int i1)
        {
            if (s == null) return double.NaN;
            var v = new List<float>();
            for (int i = i0; i < Math.Min(i1, s.Values.Count); i++) if (!float.IsNaN(s.Values[i])) v.Add(s.Values[i]);
            if (v.Count == 0) return double.NaN;
            v.Sort();
            return v[(int)((v.Count - 1) * 0.95)];
        }

        static List<Span> Spans(Recording rec, int[] state, int i0, int i1, double to, List<double> cuts)
        {
            var list = new List<Span>();
            for (int i = i0; i < i1; i++)
            {
                double t = rec.T[i];
                var last = list.Count > 0 ? list[list.Count - 1] : null;
                bool cut = last != null && cuts.Any(c => c > rec.T[i - 1] && c <= t);
                if (last == null || cut || last.State != state[i - i0])
                {
                    if (last != null) last.To = t;
                    list.Add(new Span { State = state[i - i0], From = t, To = t, Cut = cut });
                }
            }
            if (list.Count > 0) list[list.Count - 1].To = to;
            return list;
        }

        // A short change between two stretches of the same kind is part of them; the shortest first. A span after a cut
        // starts something new and is never joined to the one before it.
        static void Absorb(List<Span> spans)
        {
            while (true)
            {
                int at = -1;
                for (int i = 1; i + 1 < spans.Count; i++)
                {
                    double len = spans[i].To - spans[i].From;
                    if (len >= Blip || spans[i - 1].State != spans[i + 1].State || spans[i].Cut || spans[i + 1].Cut) continue;
                    if (at < 0 || len < spans[at].To - spans[at].From) at = i;
                }
                if (at < 0) return;
                spans[at - 1].To = spans[at + 1].To;
                spans.RemoveRange(at, 2);
            }
        }

        // ---------- names ----------

        // 3DMark's benchmarks with one graphics test (a graphics part before it is the demo).
        static readonly string[] OneTest = { "PortRoyal", "SpeedWay", "SteelNomad", "SolarBay", "WildLife" };

        static void Name(List<Segment> list, string test, SeriesData cpuLoad, Recording rec)
        {
            if (list.Count == 0) return;
            bool mark = test.StartsWith("3DMark", StringComparison.OrdinalIgnoreCase);
            string flat = test.Replace(" ", "");
            bool one = mark && OneTest.Any(t => flat.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0);
            if (mark)
            {
                // A weak GPU is busy in the CPU test too: the last part is that test when the CPU works far harder in it.
                if (!one && list.Count >= 3 && list.Count <= 4 && list.All(s => s.Kind == SegmentKind.Graphics))
                {
                    var load = list.Select(s => SeriesStats.Of(rec, cpuLoad, s.From, s.To)).ToList();
                    int n = list.Count - 1;
                    if (load.All(x => x.Ok) && load[n].Avg >= 75 && load[n].Avg >= load.Take(n).Max(x => x.Avg) + 25) list[n].Kind = SegmentKind.Cpu;
                }
                string shape = string.Concat(list.Select(s => s.Kind == SegmentKind.Graphics ? "G" : "C"));
                string[] names = null;
                switch (shape)
                {
                    case "G": names = new[] { "Graphics test" }; break;
                    case "GG": names = one ? new[] { "Demo", "Graphics test" } : new[] { "Graphics test 1", "Graphics test 2" }; break;
                    case "GGC": names = new[] { "Graphics test 1", "Graphics test 2", "CPU test" }; break;
                    case "GGGC": names = new[] { "Demo", "Graphics test 1", "Graphics test 2", "CPU test" }; break;
                    case "GGCG": names = new[] { "Graphics test 1", "Graphics test 2", "CPU test", "Combined test" }; break;
                    case "GGGCG": names = new[] { "Demo", "Graphics test 1", "Graphics test 2", "CPU test", "Combined test" }; break;
                }
                // The stress test repeats one test: many graphics parts of the same length.
                if (names == null && list.Count >= 4 && list.All(s => s.Kind == SegmentKind.Graphics) && list.Min(s => s.Seconds) >= list.Max(s => s.Seconds) * 0.8)
                    names = list.Select((s, i) => "Loop " + (i + 1)).ToArray();
                if (names != null)
                {
                    for (int i = 0; i < list.Count; i++) list[i].Name = names[i];
                    return;
                }
            }
            foreach (var g in list.GroupBy(s => s.Kind))
            {
                string word = g.Key == SegmentKind.Graphics ? "Graphics part" : "CPU part";
                int n = 0, count = g.Count();
                foreach (var s in g) s.Name = count == 1 ? word : word + " " + (++n);
            }
        }

        // ---------- the same tests in two runs ----------

        // For every part of a, the index of the same part in b, or -1. The order stays: the pairing with the most parts of
        // the same kind wins, then the one whose names and lengths fit best (so a demo only one run has is left out).
        public static int[] Match(IList<Segment> a, IList<Segment> b)
        {
            int n = a.Count, m = b.Count;
            var best = new double[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--)
                for (int j = m - 1; j >= 0; j--)
                    best[i, j] = Math.Max(Math.Max(best[i + 1, j], best[i, j + 1]), Fit(a[i], b[j]) + best[i + 1, j + 1]);
            var map = Enumerable.Repeat(-1, n).ToArray();
            for (int i = 0, j = 0; i < n && j < m;)
            {
                double fit = Fit(a[i], b[j]);
                if (fit > 0 && best[i, j] <= fit + best[i + 1, j + 1] + 1e-9) { map[i] = j; i++; j++; }
                else if (best[i + 1, j] >= best[i, j + 1]) i++;
                else j++;
            }
            return map;
        }

        static double Fit(Segment a, Segment b)
        {
            if (a.Kind != b.Kind) return 0;
            double longer = Math.Max(a.Seconds, b.Seconds);
            return 1 + (longer > 0 ? 0.04 * Math.Min(a.Seconds, b.Seconds) / longer : 0) + (a.Name == b.Name ? 0.05 : 0);
        }
    }
}
