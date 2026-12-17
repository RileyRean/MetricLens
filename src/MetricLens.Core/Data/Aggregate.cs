using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace MetricLens.Data
{
    // One run that goes into an aggregate: its recording and the benchmark's own score, when one is known (RunMeta.Score).
    public sealed class AggregateInput
    {
        public Recording Rec;
        public double? Score;
        public string ScoreUnit = "";
        public string Name = "";

        public string Title { get { return Name.Length > 0 ? Name : Rec != null ? Rec.Title : ""; } }
    }

    // How a run compares with the others: its benchmark-window averages and why it is an outlier, if it is one.
    public sealed class AggregateRun
    {
        public AggregateInput Input;
        public RunSummary Summary;
        public bool Outlier;
        public string Why = "";
        // Its largest deviation from the median, in percent (0 when it could not be judged).
        public double Deviation;
    }

    // Worst run / best run in percent, like 3DMark's frame rate stability: 97 % or more passes.
    public sealed class StabilityFigure
    {
        public const double PassPercent = 97;

        public string Key = "";     // score, fps, cpu.clock, gpu.clock
        public string Label = "";
        public string Unit = "";
        public double Worst, Best, Percent;
        public string WorstRun = "", BestRun = "";

        public bool Passes { get { return Percent >= PassPercent; } }
    }

    public sealed class AggregateResult
    {
        // The averaged run: Name "Average of N runs", Kind "aggregate", time 0 is the benchmark start of every run.
        public Recording Average;
        // The envelope: the lowest and the highest value of each series at each moment (same ids and times as Average).
        public Recording Min, Max;
        public List<AggregateRun> Runs = new List<AggregateRun>();
        public List<StabilityFigure> Stability = new List<StabilityFigure>();
        public double Step;
        // The average score of the runs that have one, or null.
        public double? Score;
        public string ScoreUnit = "";

        public int Count { get { return Runs.Count; } }
    }

    // Builds one averaged run from several runs of the same benchmark:
    //   1. Alignment: each run's time 0 is its first benchmark start marker (the start of the recording when it has none).
    //   2. A common time grid: the step is the median of the runs' typical steps; the grid covers the time that at least
    //      half of the runs have data for (so one run with a longer pre-roll does not make a noisy tail).
    //   3. Resampling: each run's value at a grid time is interpolated linearly between its two samples around it (when both
    //      are readings and no more than 3 typical steps apart), else the nearest sample within half a step, else no reading.
    //   4. Per series id (the union of the runs' series), the average over the runs that have a reading at that time;
    //      NaN where none has. Min and Max of the same readings give the envelope.
    // Outlier rule (needs 3 runs or more): a run whose benchmark-window average of a main metric (RunSummary: CPU/GPU
    // temperature, power and clock) differs from the median of the runs by more than the threshold (5 % by default),
    // or whose score does, is an outlier. With fewer runs there is no meaningful median and nothing is marked.
    // Stability: worst / best in percent of the score when every run has one, of the average FPS over the benchmark when
    // every run has /derived/frames/fps, and of the average CPU and GPU clock.
    public static class Aggregate
    {
        public const string Kind = "aggregate";
        public const string FpsId = "/derived/frames/fps";
        public const double DefaultThreshold = 0.05;
        public const int MaxRuns = 50;
        // At most this many grid points (about 14 hours at one per second); a longer range gets a larger step, so three
        // recordings (average, min, max) of 150 sensors stay under about 90 MB.
        public const int MaxPoints = 50000;
        static readonly string[] OutlierKeys = { "cpu.temp", "cpu.power", "cpu.clock", "gpu.temp", "gpu.power", "gpu.clock" };

        public static AggregateResult Build(IList<AggregateInput> inputs, double threshold = DefaultThreshold)
        {
            var list = (inputs ?? new AggregateInput[0]).Where(i => i != null && i.Rec != null && i.Rec.Count > 0).Take(MaxRuns).ToList();
            if (list.Count == 0) throw new ArgumentException("No runs with samples to combine.");
            var res = new AggregateResult();

            // ---------- alignment and grid ----------
            int n = list.Count;
            var anchors = list.Select(AnchorOf).ToArray();
            double step = Median(list.Select(i => i.Rec.TypicalStep()).ToList());
            if (!(step > 0)) step = 1;
            // Coverage: from the k-th earliest start to the k-th latest end, where k is half of the runs (rounded up).
            int k = (n + 1) / 2;
            var starts = list.Select((i, x) => -anchors[x]).OrderBy(v => v).ToList();
            var ends = list.Select((i, x) => i.Rec.Duration - anchors[x]).OrderByDescending(v => v).ToList();
            double from = starts[k - 1], to = ends[k - 1];
            if (to < from) to = from;
            if ((to - from) / step > MaxPoints) step = (to - from) / MaxPoints;
            int points = (int)Math.Floor((to - from) / step + 1e-9) + 1;
            res.Step = step;

            // ---------- series: the union by id, in the order they first appear ----------
            var infos = new List<SeriesInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var i in list)
                foreach (var s in i.Rec.Series)
                    if (seen.Add(s.Info.Id)) infos.Add(Copy(s.Info));

            var avg = NewRecording(list, "Average of " + n + " runs");
            var min = NewRecording(list, "Min of " + n + " runs");
            var max = NewRecording(list, "Max of " + n + " runs");
            foreach (var r in new[] { avg, min, max })
                for (int p = 0; p < points; p++) r.T.Add(p * step);

            var cursor = new int[n];
            var sum = new double[points];
            var cnt = new int[points];
            var lo = new float[points];
            var hi = new float[points];
            foreach (var info in infos)
            {
                Array.Clear(sum, 0, points);
                Array.Clear(cnt, 0, points);
                for (int p = 0; p < points; p++) { lo[p] = float.MaxValue; hi[p] = float.MinValue; }
                for (int x = 0; x < n; x++)
                {
                    var rec = list[x].Rec;
                    var data = rec.Get(info.Id);
                    if (data == null) continue;
                    double rstep = rec.TypicalStep();
                    int idx = 0;
                    for (int p = 0; p < points; p++)
                    {
                        double t = from + p * step + anchors[x];
                        while (idx < rec.Count && rec.T[idx] < t) idx++;
                        double v = Sample(rec, data, idx, t, rstep);
                        if (double.IsNaN(v)) continue;
                        sum[p] += v;
                        cnt[p]++;
                        if (v < lo[p]) lo[p] = (float)v;
                        if (v > hi[p]) hi[p] = (float)v;
                    }
                }
                var a = Add(avg, info);
                var mn = Add(min, info);
                var mx = Add(max, info);
                for (int p = 0; p < points; p++)
                {
                    bool ok = cnt[p] > 0;
                    a.Values.Add(ok ? (float)(sum[p] / cnt[p]) : float.NaN);
                    mn.Values.Add(ok ? lo[p] : float.NaN);
                    mx.Values.Add(ok ? hi[p] : float.NaN);
                }
            }

            // ---------- markers: the benchmark start at the aligned 0, its end at the median end ----------
            var startTimes = new List<double>();
            var endTimes = new List<double>();
            foreach (var i in list)
            {
                var st = i.Rec.Markers.FirstOrDefault(m => m.Kind == MarkerKind.Start);
                if (st == null) continue;
                var en = i.Rec.Markers.FirstOrDefault(m => m.Kind == MarkerKind.End && m.T > st.T);
                if (en != null) endTimes.Add(en.T - st.T);
                startTimes.Add(0);
            }
            string bench = Benchmark(list);
            foreach (var r in new[] { avg, min, max })
            {
                if (startTimes.Count > 0 && -from <= (points - 1) * step + 1e-9 && -from >= -1e-9)
                    r.Markers.Add(new Marker { T = -from, Time = r.Start.AddSeconds(-from), Text = "start: " + (bench.Length > 0 ? bench : "benchmark"), Kind = MarkerKind.Start });
                if (endTimes.Count > 0)
                {
                    double e = Median(endTimes) - from;
                    if (e >= 0 && e <= (points - 1) * step + 1e-9)
                        r.Markers.Add(new Marker { T = e, Time = r.Start.AddSeconds(e), Text = "end: " + (bench.Length > 0 ? bench : "benchmark"), Kind = MarkerKind.End });
                }
                r.HasEnd = true;
                r.EndNote = "clean";
            }
            res.Average = avg;
            res.Min = min;
            res.Max = max;

            // ---------- outliers ----------
            foreach (var i in list) res.Runs.Add(new AggregateRun { Input = i, Summary = RunSummary.Of(i.Rec) });
            MarkOutliers(res.Runs, threshold);

            // ---------- score and stability ----------
            var scored = list.Where(i => i.Score.HasValue && !double.IsNaN(i.Score.Value) && !double.IsInfinity(i.Score.Value)).ToList();
            if (scored.Count > 0)
            {
                res.Score = scored.Average(i => i.Score.Value);
                res.ScoreUnit = scored.Select(i => i.ScoreUnit ?? "").FirstOrDefault(u => u.Length > 0) ?? "";
            }
            res.Stability = Stability(res.Runs);
            return res;
        }

        // A run's time 0: its first benchmark start marker, else the start of the recording.
        public static double AnchorOf(AggregateInput i)
        {
            var st = i.Rec.Markers.FirstOrDefault(m => m.Kind == MarkerKind.Start);
            return st != null ? st.T : 0;
        }

        // The value of data at time t; idx is the first sample at or after t.
        static double Sample(Recording rec, SeriesData data, int idx, double t, double rstep)
        {
            var v = data.Values;
            int n = Math.Min(rec.Count, v.Count);
            if (n == 0) return double.NaN;
            if (idx < n && Math.Abs(rec.T[idx] - t) < 1e-9) return v[idx];
            if (idx > 0 && idx < n)
            {
                double t0 = rec.T[idx - 1], t1 = rec.T[idx];
                float a = v[idx - 1], b = v[idx];
                if (!float.IsNaN(a) && !float.IsNaN(b) && t1 - t0 <= rstep * 3 && t1 > t0)
                    return a + (b - a) * (t - t0) / (t1 - t0);
            }
            // The nearest sample within half a step.
            int best = -1;
            double bd = double.MaxValue;
            foreach (int j in new[] { idx - 1, idx })
            {
                if (j < 0 || j >= n) continue;
                double d = Math.Abs(rec.T[j] - t);
                if (d < bd) { bd = d; best = j; }
            }
            if (best >= 0 && bd <= rstep / 2 + 1e-9) return v[best];
            return double.NaN;
        }

        // Marks outliers (see the class comment). Needs 3 runs or more.
        public static void MarkOutliers(List<AggregateRun> runs, double threshold = DefaultThreshold)
        {
            foreach (var r in runs) { r.Outlier = false; r.Why = ""; r.Deviation = 0; }
            if (runs.Count < 3) return;
            if (!(threshold > 0)) threshold = DefaultThreshold;
            var checks = new List<Tuple<string, Func<AggregateRun, double>>>();
            checks.Add(Tuple.Create("score", (Func<AggregateRun, double>)(r => r.Input.Score ?? double.NaN)));
            foreach (var key in OutlierKeys)
            {
                string k = key;
                checks.Add(Tuple.Create(k, (Func<AggregateRun, double>)(r =>
                {
                    var h = r.Summary != null ? r.Summary.Get(k) : null;
                    return h != null && h.Stats.Ok ? h.Stats.Avg : double.NaN;
                })));
            }
            foreach (var c in checks)
            {
                var vals = runs.Select(c.Item2).ToList();
                var ok = vals.Where(v => !double.IsNaN(v) && !double.IsInfinity(v)).ToList();
                if (ok.Count < 3) continue;
                double med = Median(ok);
                if (Math.Abs(med) < 1e-9) continue;
                for (int i = 0; i < runs.Count; i++)
                {
                    double v = vals[i];
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    double dev = Math.Abs(v - med) / Math.Abs(med);
                    if (dev * 100 > runs[i].Deviation) runs[i].Deviation = dev * 100;
                    if (dev <= threshold) continue;
                    runs[i].Outlier = true;
                    string label = c.Item1 == "score" ? "score" : Label(c.Item1);
                    string part = label + " " + (v > med ? "+" : "−") + (dev * 100).ToString("0.#", CultureInfo.InvariantCulture) + " % from the median";
                    runs[i].Why = runs[i].Why.Length > 0 ? runs[i].Why + ", " + part : part;
                }
            }
        }

        static string Label(string key)
        {
            switch (key)
            {
                case "cpu.temp": return "CPU temperature";
                case "cpu.power": return "CPU power";
                case "cpu.clock": return "CPU clock";
                case "gpu.temp": return "GPU temperature";
                case "gpu.power": return "GPU power";
                case "gpu.clock": return "GPU clock";
            }
            return key;
        }

        // Stability figures for the runs (see the class comment); each only when every run has the value.
        public static List<StabilityFigure> Stability(List<AggregateRun> runs)
        {
            var list = new List<StabilityFigure>();
            if (runs.Count < 2) return list;
            Add(list, runs, "score", "Score", runs.Select(r => r.Input.ScoreUnit ?? "").FirstOrDefault(u => u.Length > 0) ?? "", r => r.Input.Score ?? double.NaN);
            Add(list, runs, "fps", "Average FPS", "FPS", r =>
            {
                var s = r.Input.Rec.Get(FpsId);
                if (s == null) return double.NaN;
                var st = SeriesStats.Of(r.Input.Rec, s, r.Summary.From, r.Summary.To);
                return st.Ok ? st.Avg : double.NaN;
            });
            Add(list, runs, "cpu.clock", "Average CPU clock", "MHz", r => HeadAvg(r, "cpu.clock"));
            Add(list, runs, "gpu.clock", "Average GPU clock", "MHz", r => HeadAvg(r, "gpu.clock"));
            return list;
        }

        static double HeadAvg(AggregateRun r, string key)
        {
            var h = r.Summary != null ? r.Summary.Get(key) : null;
            return h != null && h.Stats.Ok ? h.Stats.Avg : double.NaN;
        }

        static void Add(List<StabilityFigure> list, List<AggregateRun> runs, string key, string label, string unit, Func<AggregateRun, double> get)
        {
            var vals = runs.Select(get).ToList();
            if (vals.Any(v => double.IsNaN(v) || double.IsInfinity(v) || v <= 0)) return;
            int wi = 0, bi = 0;
            for (int i = 1; i < vals.Count; i++)
            {
                if (vals[i] < vals[wi]) wi = i;
                if (vals[i] > vals[bi]) bi = i;
            }
            list.Add(new StabilityFigure
            {
                Key = key, Label = label, Unit = unit, Worst = vals[wi], Best = vals[bi], Percent = vals[wi] / vals[bi] * 100,
                WorstRun = runs[wi].Input.Title, BestRun = runs[bi].Input.Title
            });
        }

        public static double Median(List<double> v)
        {
            if (v == null || v.Count == 0) return double.NaN;
            var s = v.OrderBy(x => x).ToList();
            int m = s.Count / 2;
            return s.Count % 2 == 1 ? s[m] : (s[m - 1] + s[m]) / 2;
        }

        static string Benchmark(List<AggregateInput> list)
        {
            var names = list.Select(i =>
            {
                double f, t; bool b; string name;
                RunSummary.Window(i.Rec, out f, out t, out b, out name);
                return name ?? "";
            }).Where(x => x.Length > 0).ToList();
            return names.GroupBy(x => x, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "";
        }

        static Recording NewRecording(List<AggregateInput> list, string name)
        {
            var r = new Recording
            {
                Name = name, Kind = Kind, Format = "MetricLens", Benchmark = Benchmark(list),
                Start = list.Select(i => i.Rec.Start).Where(d => d != DateTime.MinValue).DefaultIfEmpty(DateTime.Now).Max()
            };
            r.Meta["kind"] = Kind;
            r.Meta["aggregate"] = list.Count.ToString(CultureInfo.InvariantCulture);
            r.Meta["sources"] = Sources(list);
            if (r.Benchmark.Length > 0) r.Meta["benchmark"] = r.Benchmark;
            foreach (var h in list.SelectMany(i => i.Rec.HardwareNames).Distinct(StringComparer.OrdinalIgnoreCase)) r.HardwareNames.Add(h);
            return r;
        }

        // "a.csv; b.csv; c.csv", the file names of the runs (titles for runs without a file).
        public static string Sources(IEnumerable<AggregateInput> list)
        {
            return string.Join("; ", list.Select(i => !string.IsNullOrEmpty(i.Rec.Path) ? Path.GetFileName(i.Rec.Path) : i.Title).Select(s => s.Replace(";", ",")));
        }

        static SeriesInfo Copy(SeriesInfo s)
        {
            return new SeriesInfo { Id = s.Id, Name = s.Name, Hardware = s.Hardware, Type = s.Type, Unit = s.Unit };
        }

        static SeriesData Add(Recording r, SeriesInfo info)
        {
            var s = new SeriesData { Info = Copy(info) };
            r.Series.Add(s);
            r.ById[s.Info.Id] = s;
            return s;
        }

        // Saves an aggregate as a new MetricLens recording through RecordingWriter (never over an existing file), with
        // "# aggregate,<count>" and "# sources,<names>". The times are the aggregate's start plus its seconds.
        public static void Save(Recording agg, string path)
        {
            if (agg == null || agg.Count == 0) throw new ArgumentException("Nothing to save.");
            var cols = agg.Series.Select(s => s.Info).ToList();
            var meta = new List<KeyValuePair<string, string>>();
            string v;
            if (agg.Benchmark.Length > 0) meta.Add(new KeyValuePair<string, string>("benchmark", agg.Benchmark));
            meta.Add(new KeyValuePair<string, string>("aggregate", agg.Meta.TryGetValue("aggregate", out v) ? v : "0"));
            meta.Add(new KeyValuePair<string, string>("sources", agg.Meta.TryGetValue("sources", out v) ? v : ""));
            meta.Add(new KeyValuePair<string, string>("interval_ms", Math.Round(agg.TypicalStep() * 1000).ToString(CultureInfo.InvariantCulture)));
            var start = agg.Start == DateTime.MinValue ? DateTime.Now : agg.Start;
            using (var w = new RecordingWriter(path, Kind, cols, meta, 0))
            {
                var row = new float[cols.Count];
                int m = 0;
                var markers = agg.Markers.OrderBy(x => x.T).ToList();
                for (int i = 0; i < agg.Count; i++)
                {
                    double t = agg.T[i];
                    while (m < markers.Count && markers[m].T <= t + 1e-9) { w.Event(start.AddSeconds(markers[m].T), markers[m].Text); m++; }
                    for (int c = 0; c < cols.Count; c++)
                    {
                        var vals = agg.Series[c].Values;
                        row[c] = i < vals.Count ? vals[i] : float.NaN;
                    }
                    w.Write(start.AddSeconds(t), row);
                }
                for (; m < markers.Count; m++) w.Event(start.AddSeconds(markers[m].T), markers[m].Text);
                w.Close("clean");
            }
        }
    }
}
