using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MetricLens.Data
{
    // One run of a comparison of many: what it is and its numbers (RunSummary), without its samples.
    public sealed class ManyRun
    {
        public LibraryItem Item = new LibraryItem();
        public RunMeta Meta = new RunMeta();
        public RunSummary Summary = new RunSummary();

        // The label or the kept name, else the benchmark.
        public string Name { get { string l = RunLabel.Of(Meta, Item.Path); return l.Length > 0 ? l : Item.Title; } }
        public string ScoreUnit { get { return Meta.Score.HasValue ? Meta.ScoreUnit ?? "" : ""; } }
    }

    // A number every run can have.
    public sealed class ManyColumn
    {
        public string Key = "", Label = "", Unit = "", Type = "";
        // Differences in percent (scores, frame rates, clocks, power) or in the unit (temperatures: 5 % of a °C value means nothing).
        public bool InPercent = true;
        // Sorting starts with the lowest value (temperatures, power).
        public bool LowFirst;
    }

    // Many runs compared by their averages over the benchmark: a row per run, sorted by any number, each with its difference
    // to one run the user picks. There is no limit on the runs; the graphs of Compare are for up to four of them.
    public sealed class ManyRuns
    {
        public const string When = "when", Name = "name", Score = "score", PerWatt = "score.watt", Fps = "fps", Low1 = "fps.low1";

        public readonly List<ManyRun> Runs;
        public readonly List<ManyColumn> Columns = new List<ManyColumn>();
        // The run the others are compared with: the oldest at first (what was there before anything was changed).
        public ManyRun Baseline;
        // Runs of more than one benchmark: their scores and frame rates say nothing about each other.
        public readonly bool Mixed;

        public ManyRuns(IEnumerable<ManyRun> runs)
        {
            Runs = (runs ?? Enumerable.Empty<ManyRun>()).OrderBy(r => r.Item.Started).ThenBy(r => r.Item.Path, StringComparer.OrdinalIgnoreCase).ToList();
            Baseline = Runs.FirstOrDefault();
            Mixed = Runs.Any(r => !SameBenchmark(r, Runs[0]));
            var units = Runs.Where(r => r.Meta.Score.HasValue).Select(r => r.ScoreUnit).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string unit = units.Count == 1 ? units[0] : "";
            var all = new[]
            {
                new ManyColumn { Key = Score, Label = "Score", Unit = unit, Type = "Score" },
                new ManyColumn { Key = PerWatt, Label = "Per watt", Unit = unit.Length > 0 ? Scores.PerWattUnit(unit) : "", Type = "Score" },
                new ManyColumn { Key = Fps, Label = "Avg FPS", Unit = "FPS", Type = Units.FrameRate },
                new ManyColumn { Key = Low1, Label = "1% low", Unit = "FPS", Type = Units.FrameRate },
                Sensor("gpu.temp", "GPU temp", true), Sensor("gpu.power", "GPU power", true), Sensor("gpu.clock", "GPU clock", false),
                Sensor("cpu.temp", "CPU temp", true), Sensor("cpu.power", "CPU power", true), Sensor("cpu.clock", "CPU clock", false)
            };
            Columns.AddRange(all.Where(c => Runs.Any(r => !double.IsNaN(Value(r, c.Key)))));
        }

        ManyColumn Sensor(string key, string label, bool lowFirst)
        {
            var h = Runs.Select(r => r.Summary.Get(key)).FirstOrDefault(x => x != null);
            return new ManyColumn { Key = key, Label = label, Unit = h != null ? h.Unit : "", Type = h != null ? h.Type : "", InPercent = !key.EndsWith(".temp", StringComparison.Ordinal), LowFirst = lowFirst };
        }

        static bool SameBenchmark(ManyRun a, ManyRun b) { return string.Equals((a.Item.Benchmark ?? "").Trim(), (b.Item.Benchmark ?? "").Trim(), StringComparison.OrdinalIgnoreCase); }

        public static double Value(ManyRun r, string key)
        {
            switch (key)
            {
                case Score: return r.Meta.Score ?? double.NaN;
                case PerWatt: return Scores.PerWatt(r.Meta.Score, r.Summary);
                case Fps: return r.Summary.AvgFps;
                case Low1: return r.Summary.Low1Fps;
            }
            var h = r.Summary.Get(key);
            return h != null && h.Stats.Ok ? h.Stats.Avg : double.NaN;
        }

        // What this run has more or less than the baseline: percent, or the unit's own steps for temperatures. NaN for the
        // baseline itself, without a value, and for results of another benchmark or in another unit.
        public double Difference(ManyRun r, ManyColumn c)
        {
            if (Baseline == null || ReferenceEquals(r, Baseline)) return double.NaN;
            bool result = c.Key == Score || c.Key == PerWatt || c.Key == Fps || c.Key == Low1;
            if (result && !SameBenchmark(r, Baseline)) return double.NaN;
            if ((c.Key == Score || c.Key == PerWatt) && !string.Equals(r.ScoreUnit, Baseline.ScoreUnit, StringComparison.OrdinalIgnoreCase)) return double.NaN;
            double v = Value(r, c.Key), b = Value(Baseline, c.Key);
            if (double.IsNaN(v) || double.IsNaN(b)) return double.NaN;
            if (!c.InPercent) return v - b;
            return Math.Abs(b) < 1e-9 ? double.NaN : (v - b) / Math.Abs(b) * 100;
        }

        // "+3.1 %", "−5.2 °C", "" when there is nothing to compare.
        public string DifferenceText(ManyRun r, ManyColumn c, CultureInfo culture = null)
        {
            double d = Difference(r, c);
            return double.IsNaN(d) ? "" : ResultFormat.Signed(d, 1, c.InPercent ? "%" : c.Unit, culture);
        }

        public string Text(ManyRun r, ManyColumn c, CultureInfo culture = null)
        {
            double v = Value(r, c.Key);
            return c.Type == "Score" ? Scores.Format(v) : ResultFormat.Value(v, c.Type, culture);
        }

        // The unit of a score when the heading has none, because the runs' scores are in different units; else "".
        public string OwnUnit(ManyRun r, ManyColumn c) { return c.Key == Score && c.Unit.Length == 0 ? r.ScoreUnit : ""; }

        // The runs in the order of a number, of their time or of their name; runs without the number come last either way.
        public List<ManyRun> Sorted(string key, bool descending)
        {
            if (key == Name)
            {
                var byName = Runs.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                if (descending) byName.Reverse();
                return byName;
            }
            Func<ManyRun, double> of = r => key == When ? r.Item.Started.Ticks : Value(r, key);
            var with = Runs.Where(r => !double.IsNaN(of(r))).ToList();
            return (descending ? with.OrderByDescending(of) : with.OrderBy(of)).Concat(Runs.Where(r => double.IsNaN(of(r)))).ToList();
        }

        // A number a spreadsheet reads: no thousands separators, no dash for a missing one.
        string Plain(ManyRun r, ManyColumn c, CultureInfo culture)
        {
            double v = Value(r, c.Key);
            if (double.IsNaN(v)) return "";
            if (c.Type != "Score") return Text(r, c, culture);
            string unit = OwnUnit(r, c);
            return v.ToString("0.##", culture ?? CultureInfo.CurrentCulture) + (unit.Length > 0 ? " " + unit : "");
        }

        // The table for the clipboard and for files, in the order shown: each number, then its difference to the baseline.
        public ResultTable Table(IEnumerable<ManyRun> order, CultureInfo culture = null)
        {
            var t = new ResultTable(new[] { "Run", "Benchmark", "Recorded" }.Concat(Columns.SelectMany(c => new[]
            {
                c.Label + (c.Unit.Length > 0 ? " (" + c.Unit + ")" : ""), c.Label + " difference" + (c.InPercent ? " (%)" : c.Unit.Length > 0 ? " (" + c.Unit + ")" : "")
            })).ToArray());
            if (Baseline != null) t.Title = Runs.Count + " runs against " + Baseline.Name + ", " + Baseline.Item.Started.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            foreach (var r in order)
                t.Add(new[] { r.Name + (ReferenceEquals(r, Baseline) ? " (baseline)" : ""), r.Item.Benchmark, r.Item.Started.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) }
                    .Concat(Columns.SelectMany(c => new[] { Plain(r, c, culture), double.IsNaN(Difference(r, c)) ? "" : ResultFormat.Signed(Difference(r, c), 1, "", culture).Replace('−', '-').Replace("±", "") })).ToArray());
            return t;
        }
    }
}
