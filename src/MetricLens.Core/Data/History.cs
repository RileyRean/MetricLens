using System;
using System.Collections.Generic;
using System.Linq;

namespace MetricLens.Data
{
    // One run of a benchmark on the History page: when, the score (or NaN), the averages over the benchmark window, and
    // what the user wrote about it.
    public sealed class HistoryPoint
    {
        public string Path = "";
        public DateTime Time;
        public double Score = double.NaN;
        public string ScoreUnit = "";
        public double PerWatt = double.NaN;
        public double CpuClock = double.NaN, GpuClock = double.NaN;
        public double CpuTemp = double.NaN, GpuTemp = double.NaN;
        // CPU + GPU power (Scores.AveragePower).
        public double Power = double.NaN;
        public string Label = "", Note = "";
        public List<string> Tags = new List<string>();

        // The short text next to the point: the label, else the first tag, else the start of the note.
        public string Caption
        {
            get
            {
                if (Label.Length > 0) return Label;
                if (Tags.Count > 0) return "#" + Tags[0];
                if (Note.Length > 0) return Note.Length > 24 ? Note.Substring(0, 24).TrimEnd() + "…" : Note;
                return "";
            }
        }
    }

    // The History page's numbers: every run of one benchmark over time. Worked out on a worker thread from the recordings
    // list, each run's summary (cached by the viewer by path, size and time) and its notes.
    public static class History
    {
        // Benchmarks with at least one run (captures and kept recordings with a "# benchmark," line), most runs first.
        public static List<string> Benchmarks(IEnumerable<LibraryItem> items)
        {
            return (items ?? Enumerable.Empty<LibraryItem>())
                .Where(IsRun)
                .GroupBy(x => x.Benchmark.Trim(), StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First().Benchmark.Trim())
                .ToList();
        }

        // Captures and kept runs with a benchmark; saved aggregates are not runs (Library.IsRun).
        internal static bool IsRun(LibraryItem x) { return Library.IsRun(x); }

        // The runs of one benchmark, oldest first. summary and meta may return null (not readable): the point still shows
        // with what is known.
        public static List<HistoryPoint> Build(IEnumerable<LibraryItem> items, string benchmark, Func<LibraryItem, RunSummary> summary, Func<LibraryItem, RunMeta> meta)
        {
            var list = new List<HistoryPoint>();
            if (string.IsNullOrWhiteSpace(benchmark)) return list;
            foreach (var it in (items ?? Enumerable.Empty<LibraryItem>()).Where(IsRun)
                .Where(x => string.Equals(x.Benchmark.Trim(), benchmark.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.Started))
            {
                var s = summary != null ? summary(it) : null;
                var m = meta != null ? meta(it) : null;
                var p = new HistoryPoint { Path = it.Path, Time = it.Started };
                if (s != null)
                {
                    p.CpuClock = Avg(s, "cpu.clock");
                    p.GpuClock = Avg(s, "gpu.clock");
                    p.CpuTemp = Avg(s, "cpu.temp");
                    p.GpuTemp = Avg(s, "gpu.temp");
                    p.Power = Scores.AveragePower(s);
                }
                if (m != null)
                {
                    if (m.Score.HasValue) { p.Score = m.Score.Value; p.ScoreUnit = m.ScoreUnit ?? ""; }
                    p.Label = m.Label ?? "";
                    p.Note = m.Note ?? "";
                    p.Tags = m.Tags ?? new List<string>();
                }
                if (s != null && m != null) p.PerWatt = Scores.PerWatt(m.Score, s);
                list.Add(p);
            }
            // One unit per chart (AI_README rule 6): scores in another unit than most runs have (an imported average FPS
            // next to typed points) are left out of the score charts.
            string unit = ScoreUnit(list);
            if (unit.Length > 0)
                foreach (var p in list)
                    if (!double.IsNaN(p.Score) && !string.Equals(p.ScoreUnit, unit, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Score = double.NaN;
                        p.PerWatt = double.NaN;
                    }
            return list;
        }

        static double Avg(RunSummary s, string key)
        {
            var h = s.Get(key);
            return h != null && h.Stats.Ok ? h.Stats.Avg : double.NaN;
        }

        // Whether the top chart shows scores (some run has one) or the average clocks.
        public static bool HasScores(IEnumerable<HistoryPoint> points)
        {
            return points != null && points.Any(p => !double.IsNaN(p.Score));
        }

        // The score unit most runs have ("points"), "" when none.
        public static string ScoreUnit(IEnumerable<HistoryPoint> points)
        {
            return (points ?? Enumerable.Empty<HistoryPoint>()).Where(p => !double.IsNaN(p.Score) && p.ScoreUnit.Length > 0)
                .GroupBy(p => p.ScoreUnit).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "";
        }
    }
}
