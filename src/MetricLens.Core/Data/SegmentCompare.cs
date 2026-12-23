using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MetricLens.Collector;

namespace MetricLens.Data
{
    // One run for SegmentComparison.Of. Limits, Summary and Parts are worked out when they are not given.
    public sealed class SegmentInput
    {
        public string Letter = "";
        public Recording Rec;
        public RunSummary Summary;
        public LimitReport Limits;
        public List<Segment> Parts;
        public double? Score;
        public string ScoreUnit = "";
    }

    // What one run did in one test.
    public sealed class SegmentCell
    {
        public Segment Part;
        // Averages by key (SegmentComparison.Keys).
        public readonly Dictionary<string, double> Avg = new Dictionary<string, double>();
        // Seconds held back by a limit in this test, and why; NaN when the run has nothing that tells.
        public double LimitSeconds = double.NaN;
        public string LimitReasons = "";

        public double Get(string key) { double v; return Avg.TryGetValue(key, out v) ? v : double.NaN; }
    }

    public sealed class SegmentRow
    {
        public string Name = "";
        public SegmentKind Kind;
        // One per run of the comparison; null where the run does not have this test.
        public SegmentCell[] Cells;
        // One per run: what differs from the first run in words, "" for the first run and where there is nothing to say.
        public string[] Findings;
    }

    // Runs of the same benchmark compared test by test: which part of one run belongs to which part of the other, the
    // averages of each part, and in words what changed against the first run. Runs of another benchmark are left out
    // (Skipped). Texts are English, like the other results Core makes.
    public sealed class SegmentComparison
    {
        public sealed class Column
        {
            public string Key, Label, Unit, Type;
        }

        public static readonly Column[] Keys =
        {
            new Column { Key = "fps", Label = "Frame rate", Unit = "FPS", Type = Units.FrameRate },
            new Column { Key = "gpu.clock", Label = "GPU clock", Unit = "MHz", Type = "Clock" },
            new Column { Key = "gpu.temp", Label = "GPU temp", Unit = "°C", Type = "Temperature" },
            new Column { Key = "gpu.power", Label = "GPU power", Unit = "W", Type = "Power" },
            new Column { Key = "cpu.clock", Label = "CPU clock", Unit = "MHz", Type = "Clock" },
            new Column { Key = "cpu.temp", Label = "CPU temp", Unit = "°C", Type = "Temperature" },
            new Column { Key = "cpu.power", Label = "CPU power", Unit = "W", Type = "Power" },
        };

        // The differences worth a word. Two runs of the same PC differ by a percent or so without any change.
        const double SpeedPercent = 1, ClockPercent = 1, PowerPercent = 3, Degrees = 1.5, LimitSeconds = 3;

        // The runs that are compared (the first one is what the others are compared with) and the ones left out.
        public readonly List<SegmentInput> Runs = new List<SegmentInput>();
        public readonly List<SegmentInput> Skipped = new List<SegmentInput>();
        public readonly List<SegmentRow> Rows = new List<SegmentRow>();
        // The columns some run has values for.
        public List<Column> Columns = new List<Column>();
        // One line per compared run: its score, or its frame rate, and where the difference is largest.
        public readonly List<string> Headlines = new List<string>();

        public bool Any { get { return Rows.Count > 0; } }

        public static SegmentComparison Of(IList<SegmentInput> runs)
        {
            var c = new SegmentComparison();
            if (runs == null || runs.Count == 0 || runs[0].Rec == null) return c;
            foreach (var r in runs)
            {
                if (r.Rec == null) continue;
                r.Parts = r.Parts ?? Segments.Find(r.Rec);
                if (c.Runs.Count == 0 || (Segments.SameTest(c.Runs[0].Rec, r.Rec) && r.Parts.Count > 0)) c.Runs.Add(r); else c.Skipped.Add(r);
            }
            var first = c.Runs[0];
            if (first.Parts.Count == 0) return c;
            foreach (var r in c.Runs) r.Summary = r.Summary ?? RunSummary.Of(r.Rec);
            var maps = c.Runs.Select(r => ReferenceEquals(r, first) ? Enumerable.Range(0, first.Parts.Count).ToArray() : Segments.Match(first.Parts, r.Parts)).ToList();
            for (int p = 0; p < first.Parts.Count; p++)
            {
                var row = new SegmentRow { Name = first.Parts[p].Name, Kind = first.Parts[p].Kind, Cells = new SegmentCell[c.Runs.Count], Findings = new string[c.Runs.Count] };
                for (int i = 0; i < c.Runs.Count; i++)
                {
                    int at = maps[i][p];
                    row.Cells[i] = at >= 0 ? CellOf(c.Runs[i], c.Runs[i].Parts[at]) : null;
                    row.Findings[i] = i == 0 ? "" : row.Cells[i] == null ? "not found in this run" : Words(row, i);
                }
                c.Rows.Add(row);
            }
            c.Columns = Keys.Where(k => c.Rows.Any(r => r.Cells.Any(x => x != null && !double.IsNaN(x.Get(k.Key))))).ToList();
            for (int i = 1; i < c.Runs.Count; i++) c.Headlines.Add(c.Headline(i));
            return c;
        }

        static SegmentCell CellOf(SegmentInput r, Segment part)
        {
            var cell = new SegmentCell { Part = part };
            // The first and the last sample are half in the loading before and after the test.
            double step = r.Rec.TypicalStep(), from = part.From, to = part.To;
            if (part.Seconds > step * 6) { from += step; to -= step; }
            foreach (var k in Keys)
            {
                var h = k.Key == "fps" ? null : r.Summary.Get(k.Key);
                var s = r.Rec.Get(k.Key == "fps" ? FrameSeries.Fps : h != null ? h.SeriesId : null);
                // The headline sensor in another unit (°F in an imported log) does not fit this table's unit.
                if (s == null || (h != null && !string.Equals(h.Unit, k.Unit, StringComparison.OrdinalIgnoreCase))) continue;
                var st = SeriesStats.Of(r.Rec, s, from, to);
                if (st.Ok) cell.Avg[k.Key] = st.Avg;
            }
            if (r.Limits != null && r.Limits.Sources.Count > 0)
            {
                cell.LimitSeconds = r.Limits.Seconds(part.From, part.To);
                cell.LimitReasons = r.Limits.Reasons(part.From, part.To);
            }
            return cell;
        }

        // ---------- words ----------

        static double Percent(double v, double of) { return double.IsNaN(v) || double.IsNaN(of) || Math.Abs(of) < 1e-9 ? double.NaN : (v - of) / Math.Abs(of) * 100; }

        static string Pct(double p) { return Math.Abs(p).ToString("0.0", CultureInfo.CurrentCulture) + " %"; }

        // "3.1 % faster (64.0 against 62.1 FPS), GPU clock 45 MHz higher, GPU 4 °C cooler, GPU draws 12 W less": the frame rate
        // first, then the clock, temperature and power of the part under test, then a limit one of the two ran into.
        static string Words(SegmentRow row, int run)
        {
            var a = row.Cells[0];
            var b = row.Cells[run];
            var c = CultureInfo.CurrentCulture;
            var parts = new List<string>();
            double p = Percent(b.Get("fps"), a.Get("fps"));
            if (Math.Abs(p) >= SpeedPercent)
                parts.Add(Pct(p) + (p > 0 ? " faster (" : " slower (") + ResultFormat.Value(b.Get("fps"), Units.FrameRate, c) + " against " + ResultFormat.Value(a.Get("fps"), Units.FrameRate, c) + " FPS)");
            else if (!double.IsNaN(p)) parts.Add("the same speed (within " + SpeedPercent.ToString("0", c) + " %)");
            int speed = parts.Count;
            string dev = row.Kind == SegmentKind.Graphics ? "gpu" : "cpu", name = dev.ToUpperInvariant();
            double d = b.Get(dev + ".clock") - a.Get(dev + ".clock");
            if (Math.Abs(Percent(b.Get(dev + ".clock"), a.Get(dev + ".clock"))) >= ClockPercent) parts.Add(name + " clock " + Math.Abs(d).ToString("0", c) + " MHz " + (d > 0 ? "higher" : "lower"));
            d = b.Get(dev + ".temp") - a.Get(dev + ".temp");
            if (Math.Abs(d) >= Degrees) parts.Add(name + " " + Math.Abs(d).ToString("0", c) + " °C " + (d > 0 ? "hotter" : "cooler"));
            d = b.Get(dev + ".power") - a.Get(dev + ".power");
            if (Math.Abs(d) >= 1 && Math.Abs(Percent(b.Get(dev + ".power"), a.Get(dev + ".power"))) >= PowerPercent) parts.Add(name + " draws " + Math.Abs(d).ToString("0", c) + " W " + (d > 0 ? "more" : "less"));
            d = b.LimitSeconds - a.LimitSeconds;
            if (Math.Abs(d) >= LimitSeconds)
            {
                var more = d > 0 ? b : a;
                parts.Add("held back by a limit for " + ResultFormat.Duration(b.LimitSeconds, c) + " instead of " + ResultFormat.Duration(a.LimitSeconds, c) + (more.LimitReasons.Length > 0 ? " (" + more.LimitReasons + ")" : ""));
            }
            if (parts.Count == speed)
            {
                bool sensors = !double.IsNaN(b.Get(dev + ".clock") - a.Get(dev + ".clock")) || !double.IsNaN(b.Get(dev + ".temp") - a.Get(dev + ".temp")) || !double.IsNaN(b.Get(dev + ".power") - a.Get(dev + ".power"));
                if (sensors) parts.Add("no clear difference in " + name + " clock, temperature or power");
            }
            return string.Join(", ", parts);
        }

        string Headline(int run)
        {
            var a = Runs[0];
            var b = Runs[run];
            var c = CultureInfo.CurrentCulture;
            string s;
            double p = a.Score.HasValue && b.Score.HasValue && string.Equals(a.ScoreUnit ?? "", b.ScoreUnit ?? "", StringComparison.OrdinalIgnoreCase) ? Percent(b.Score.Value, a.Score.Value) : double.NaN;
            if (!double.IsNaN(p))
                s = (Math.Abs(p) < 0.05 ? b.Letter + " scored the same as " + a.Letter : b.Letter + " scored " + Pct(p) + (p > 0 ? " higher" : " lower") + " than " + a.Letter)
                    + " (" + Scores.Format(b.Score.Value) + " against " + Scores.Format(a.Score.Value) + (string.IsNullOrEmpty(b.ScoreUnit) ? "" : " " + b.ScoreUnit) + ").";
            else s = "";
            // The test with the largest difference in frame rate, or in the clock of the part under test when a run has none.
            string what = "";
            double most = 0;
            bool frames = Rows.Any(r => r.Cells[run] != null && !double.IsNaN(Percent(r.Cells[run].Get("fps"), r.Cells[0].Get("fps"))));
            foreach (var r in Rows)
            {
                if (r.Cells[run] == null) continue;
                string dev = r.Kind == SegmentKind.Graphics ? "gpu" : "cpu", key = frames ? "fps" : dev + ".clock";
                double q = Percent(r.Cells[run].Get(key), r.Cells[0].Get(key));
                if (double.IsNaN(q) || Math.Abs(q) <= Math.Abs(most)) continue;
                most = q;
                what = r.Name + " (" + (frames ? "" : dev.ToUpperInvariant() + " clock ") + (q > 0 ? "+" : "−") + Pct(q) + ")";
            }
            string big = Math.Abs(most) >= SpeedPercent ? (Rows.Count > 1 ? "The largest difference between " + a.Letter + " and " + b.Letter + " is in " + what + "."
                    : b.Letter + " against " + a.Letter + ": " + what + ".")
                : what.Length > 0 ? b.Letter + (frames ? " ran as fast as " : " held the same clocks as ") + a.Letter + " in every test, within " + SpeedPercent.ToString("0", c) + " %." : "";
            return (s + " " + big).Trim();
        }

        // ---------- table ----------

        // One row per test and run, for the clipboard, CSV and the report. The last column says in words what changed.
        public ResultTable Table(CultureInfo c = null)
        {
            c = c ?? CultureInfo.CurrentCulture;
            bool limits = Rows.Any(r => r.Cells.Any(x => x != null && !double.IsNaN(x.LimitSeconds)));
            var head = new List<string> { "Test", "Run", "Length" };
            head.AddRange(Columns.Select(k => k.Label + " (" + k.Unit + ")"));
            if (limits) head.Add("At limit");
            if (Runs.Count > 1) head.Add("Against " + Runs[0].Letter);
            var t = new ResultTable(head.ToArray()) { Title = "MetricLens test by test" };
            foreach (var r in Rows)
                for (int i = 0; i < Runs.Count; i++)
                {
                    var x = r.Cells[i];
                    var line = new List<string> { r.Name, Runs[i].Letter, x != null ? ResultFormat.Duration(x.Part.Seconds, c) : "" };
                    line.AddRange(Columns.Select(k => x == null || double.IsNaN(x.Get(k.Key)) ? "" : ResultFormat.Value(x.Get(k.Key), k.Type, c)));
                    if (limits) line.Add(x == null || double.IsNaN(x.LimitSeconds) ? "" : ResultFormat.Duration(x.LimitSeconds, c));
                    if (Runs.Count > 1) line.Add(r.Findings[i]);
                    t.Add(line.ToArray());
                }
            return t;
        }

        // ---------- lining up ----------

        // How many seconds run i (its view time = its recording time - anchor + offset) must be shifted so that its part in
        // this row starts when the first run's does; NaN when it does not have the part.
        public double OffsetAt(int row, int run, double firstAnchor, double firstOffset, double anchor)
        {
            var a = Rows[row].Cells[0];
            var b = Rows[row].Cells[run];
            return b == null ? double.NaN : Math.Round(a.Part.From - firstAnchor + firstOffset - (b.Part.From - anchor), 3);
        }
    }
}
