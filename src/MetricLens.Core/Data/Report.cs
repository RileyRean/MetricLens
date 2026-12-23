using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MetricLens.Data
{
    // One run for a report: its recording, how it is named, and how it lines up on the shared time axis (as in Compare:
    // view seconds = recording seconds - Anchor + Offset).
    public sealed class ReportRunInput
    {
        public Recording Rec;
        public string Letter = "A";
        public string Label = "";
        public double? Score;
        public string ScoreUnit = "";
        public double Anchor, Offset;
    }

    public sealed class ReportRun
    {
        public string Letter = "", Name = "", Label = "", Benchmark = "", Kind = "", ScoreUnit = "";
        public DateTime Date;
        public double Seconds, BenchSeconds;
        public bool HasBenchmark;
        public double? Score;
    }

    // Average and peak of one sensor for each run, over each run's benchmark (the whole recording when it has none).
    public sealed class ReportMetric
    {
        public string Id = "", Label = "", Unit = "", Type = "";
        public double[] Avg = new double[0], Peak = new double[0];
    }

    public struct ReportPoint
    {
        public double X, Y;
        public ReportPoint(double x, double y) { X = x; Y = y; }
    }

    // One small graph: one sensor, a line per run (pieces between gaps), in view seconds.
    public sealed class ReportGraph
    {
        public string Id = "", Title = "", Unit = "", Color = "#338CED";
        public double XMin, XMax, YMin, YMax;
        // Per run (same order as the report's runs): the line's pieces.
        public List<List<List<ReportPoint>>> Lines = new List<List<List<ReportPoint>>>();
    }

    public sealed class ReportModel
    {
        public string Title = "MetricLens report";
        public DateTime Generated = DateTime.Now;
        public string RangeNote = "";
        public List<ReportRun> Runs = new List<ReportRun>();
        public List<ReportMetric> Metrics = new List<ReportMetric>();
        public List<ReportGraph> Graphs = new List<ReportGraph>();
        // The benchmark's tests compared run by run; null or empty when none were found.
        public SegmentComparison Tests;
    }

    // A side-by-side summary of chosen runs and sensors: the model (shared by the viewer's picture and the HTML file) and
    // the HTML itself, one self-contained file: inline style and SVG graphs, every text escaped, no scripts, no links, no
    // external resources (a Content-Security-Policy that allows none of them).
    public static class Report
    {
        public const int MaxRuns = 8, MaxSeries = 40, DefaultPoints = 360;
        // The chart colour slots (Ui.Slots in the viewer), for a series without a chosen colour.
        public static readonly string[] Palette = { "#338CED", "#E76624", "#00A888", "#D28E05", "#E24D8B", "#0AAC23", "#9887EF", "#EB6263" };
        // Line styles of runs A, B, C, D as in the overlay: solid, dashed, dotted, dash-dot.
        static readonly string[] Dashes = { "", "6 3", "1.5 3", "8 3 2 3" };

        // seriesIds: the sensors, in order. viewFrom/viewTo: the graphs' time range in view seconds (NaN: every run whole).
        public static ReportModel Build(IList<ReportRunInput> runs, IList<string> seriesIds, double viewFrom, double viewTo,
            Func<string, string> colorOf = null, int points = DefaultPoints)
        {
            var m = new ReportModel();
            var list = (runs ?? new ReportRunInput[0]).Where(r => r != null && r.Rec != null).Take(MaxRuns).ToList();
            var ids = (seriesIds ?? new string[0]).Where(i => !string.IsNullOrEmpty(i)).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxSeries).ToList();
            var sums = list.Select(r => RunSummary.Of(r.Rec)).ToList();
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                var s = sums[i];
                m.Runs.Add(new ReportRun
                {
                    Letter = r.Letter ?? "", Name = r.Rec.Title, Label = r.Label ?? "", Benchmark = s.Benchmark ?? "", Kind = r.Rec.Kind ?? "",
                    Date = r.Rec.Start, Seconds = r.Rec.Duration, BenchSeconds = s.Seconds, HasBenchmark = s.HasBenchmark,
                    Score = r.Score, ScoreUnit = r.ScoreUnit ?? ""
                });
            }
            if (double.IsNaN(viewFrom) || double.IsNaN(viewTo) || viewTo <= viewFrom)
            {
                viewFrom = list.Count > 0 ? list.Min(r => -r.Anchor + r.Offset) : 0;
                viewTo = list.Count > 0 ? list.Max(r => r.Rec.Duration - r.Anchor + r.Offset) : 1;
                if (viewTo <= viewFrom) viewTo = viewFrom + 1;
            }
            m.RangeNote = "Averages and peaks over each run's benchmark (start to end marker; the whole recording when it has none). Graphs from "
                + Dur(viewFrom) + " to " + Dur(viewTo) + " (time 0 = each run's alignment point).";

            int slot = 0;
            foreach (var id in ids)
            {
                SeriesInfo info = null;
                foreach (var r in list) { var d = r.Rec.Get(id); if (d != null) { info = d.Info; break; } }
                if (info == null) continue;
                var metric = new ReportMetric
                {
                    Id = id, Label = info.FullName, Unit = info.Unit ?? "", Type = info.Type ?? "",
                    Avg = new double[list.Count], Peak = new double[list.Count]
                };
                var graph = new ReportGraph
                {
                    Id = id, Title = info.FullName, Unit = info.Unit ?? "", XMin = viewFrom, XMax = viewTo,
                    Color = SafeColor(colorOf != null ? colorOf(id) : null) ?? Palette[slot % Palette.Length]
                };
                slot++;
                double lo = double.MaxValue, hi = double.MinValue;
                for (int i = 0; i < list.Count; i++)
                {
                    var r = list[i];
                    var d = r.Rec.Get(id);
                    var st = d != null ? SeriesStats.Of(r.Rec, d, sums[i].From, sums[i].To) : default(SeriesStats);
                    metric.Avg[i] = d != null && st.Ok ? st.Avg : double.NaN;
                    metric.Peak[i] = d != null && st.Ok ? st.Max : double.NaN;
                    var pieces = d != null ? Line(r, d, viewFrom, viewTo, Math.Max(10, points)) : new List<List<ReportPoint>>();
                    foreach (var piece in pieces)
                        foreach (var p in piece) { if (p.Y < lo) lo = p.Y; if (p.Y > hi) hi = p.Y; }
                    graph.Lines.Add(pieces);
                }
                if (lo == double.MaxValue) { lo = 0; hi = 1; }
                if (hi - lo < 1e-9) { lo -= 0.5; hi += 0.5; }
                double pad = (hi - lo) * 0.06;
                graph.YMin = lo >= 0 && lo - pad < 0 ? 0 : lo - pad;
                graph.YMax = hi + pad;
                m.Metrics.Add(metric);
                m.Graphs.Add(graph);
            }
            return m;
        }

        // The run's line between from and to (view seconds): about two points per column (the column's lowest and highest
        // reading in time order, so peaks stay), broken where there is no reading or a gap of more than 3 steps.
        static List<List<ReportPoint>> Line(ReportRunInput r, SeriesData d, double from, double to, int columns)
        {
            var rec = r.Rec;
            var pieces = new List<List<ReportPoint>>();
            double a = from + r.Anchor - r.Offset, b = to + r.Anchor - r.Offset;
            int i0 = Math.Max(0, rec.LowerBound(a) - 1), i1 = Math.Min(rec.Count, Math.Min(d.Values.Count, rec.LowerBound(b) + 1));
            if (i1 <= i0) return pieces;
            double width = (b - a) / columns, gap = rec.TypicalStep() * 3;
            List<ReportPoint> cur = null;
            int col = int.MinValue;
            int loI = -1, hiI = -1;
            double lastT = double.NaN;
            Action flush = () =>
            {
                if (loI < 0 || cur == null) return;
                int f = Math.Min(loI, hiI), s = Math.Max(loI, hiI);
                cur.Add(new ReportPoint(rec.T[f] - r.Anchor + r.Offset, d.Values[f]));
                if (s != f) cur.Add(new ReportPoint(rec.T[s] - r.Anchor + r.Offset, d.Values[s]));
                loI = hiI = -1;
            };
            for (int i = i0; i < i1; i++)
            {
                float v = d.Values[i];
                double t = rec.T[i];
                if (float.IsNaN(v) || float.IsInfinity(v) || (!double.IsNaN(lastT) && t - lastT > gap))
                {
                    flush();
                    if (cur != null && cur.Count > 0) pieces.Add(cur);
                    cur = null;
                    col = int.MinValue;
                    if (float.IsNaN(v) || float.IsInfinity(v)) { lastT = double.NaN; continue; }
                }
                lastT = t;
                int c = (int)Math.Floor((t - a) / width);
                if (cur == null) cur = new List<ReportPoint>();
                if (c != col) { flush(); col = c; }
                if (loI < 0 || v < d.Values[loI]) loI = i;
                if (hiI < 0 || v > d.Values[hiI]) hiI = i;
            }
            flush();
            if (cur != null && cur.Count > 0) pieces.Add(cur);
            return pieces;
        }

        // ---------- HTML ----------

        // Text for HTML: & < > " ' escaped, control characters (other than none) dropped, so nothing in a recording's
        // names or the user's labels can make markup.
        public static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 16);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\'': sb.Append("&#39;"); break;
                    default:
                        if (char.IsControl(c)) sb.Append(' ');
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        // A colour as #RRGGBB only (anything else could carry markup into an attribute), else null.
        public static string SafeColor(string c)
        {
            if (string.IsNullOrEmpty(c)) return null;
            if (c.Length == 9 && c[0] == '#') c = "#" + c.Substring(3); // #AARRGGBB from WPF
            if (c.Length != 7 || c[0] != '#') return null;
            for (int i = 1; i < 7; i++) if (!Uri.IsHexDigit(c[i])) return null;
            return c.ToUpperInvariant();
        }

        static string N(double v, string fmt = "0.##")
        {
            return double.IsNaN(v) || double.IsInfinity(v) ? "–" : v.ToString(fmt, CultureInfo.InvariantCulture);
        }

        // A value with as many decimals as makes sense for its size.
        public static string Num(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "–";
            double a = Math.Abs(v);
            return v.ToString(a >= 1000 ? "0" : a >= 10 ? "0.#" : a >= 1 ? "0.##" : "0.###", CultureInfo.InvariantCulture);
        }

        public static string Dur(double sec)
        {
            if (double.IsNaN(sec) || double.IsInfinity(sec) || Math.Abs(sec) > 9e11) return "–";
            string sign = sec < 0 ? "-" : "";
            var t = TimeSpan.FromSeconds(Math.Abs(sec));
            return sign + (t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" + t.ToString("mm\\:ss") : ((int)t.TotalMinutes) + ":" + t.ToString("ss"));
        }

        // The report's numbers as a table (one column per run, one row per value) for CSV: plain numbers in the invariant
        // culture so any spreadsheet reads them, no graphs. Text goes through ResultTable's CSV guard against formulas.
        public static ResultTable Table(ReportModel m)
        {
            var inv = CultureInfo.InvariantCulture;
            var t = new ResultTable(new[] { "" }.Concat(m.Runs.Select(r => r.Label.Length > 0 ? r.Letter + " · " + r.Label : r.Letter + " · " + r.Name)).ToArray()) { Title = m.Title };
            Func<Func<ReportRun, string>, string, string[]> row = (f, name) => new[] { name }.Concat(m.Runs.Select(f)).ToArray();
            Func<double, string> num = v => double.IsNaN(v) || double.IsInfinity(v) ? "" : Math.Round(v, 3).ToString("0.###", inv);
            t.Rows.Add(row(r => r.Benchmark, "Benchmark"));
            t.Rows.Add(row(r => r.Date.ToString("yyyy-MM-dd HH:mm", inv), "Date"));
            t.Rows.Add(row(r => num(r.HasBenchmark ? r.BenchSeconds : r.Seconds), "Length (s)"));
            if (m.Runs.Any(r => r.Score.HasValue))
                t.Rows.Add(row(r => r.Score.HasValue ? num(r.Score.Value) + (r.ScoreUnit.Length > 0 ? " " + r.ScoreUnit : "") : "", "Score"));
            foreach (var mt in m.Metrics)
            {
                string name = mt.Label + (mt.Unit.Length > 0 ? " [" + mt.Unit + "]" : "");
                t.Rows.Add(new[] { name + " avg" }.Concat(m.Runs.Select((r, i) => i < mt.Avg.Length ? num(mt.Avg[i]) : "")).ToArray());
                t.Rows.Add(new[] { name + " peak" }.Concat(m.Runs.Select((r, i) => i < mt.Peak.Length ? num(mt.Peak[i]) : "")).ToArray());
            }
            return t;
        }

        public static string Csv(ReportModel m) { return Table(m).ToCsv(); }

        public static string Html(ReportModel m)
        {
            var h = new StringBuilder(64 * 1024);
            h.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n");
            h.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">\n");
            h.Append("<meta name=\"generator\" content=\"MetricLens\">\n");
            h.Append("<title>").Append(Esc(m.Title)).Append("</title>\n<style>\n");
            h.Append("body{font-family:'Segoe UI',system-ui,sans-serif;background:#fff;color:#1b1b1f;margin:24px;max-width:1200px}\n");
            h.Append("h1{font-size:22px;margin:0 0 4px}h2{font-size:16px;margin:22px 0 8px}p.note{color:#666;font-size:12px;margin:2px 0}\n");
            h.Append("table{border-collapse:collapse;font-size:13px;font-variant-numeric:tabular-nums}th,td{border-bottom:1px solid #ddd;padding:4px 10px;text-align:left}\n");
            h.Append("td.n{text-align:right}th{background:#f3f3f5}.badge{display:inline-block;min-width:18px;text-align:center;border:1px solid #888;border-radius:4px;font-weight:bold;font-size:12px}\n");
            h.Append(".graphs{display:flex;flex-wrap:wrap;gap:12px}.graph{border:1px solid #ddd;border-radius:6px;padding:8px}.graph h3{font-size:13px;margin:0 0 4px}\n");
            h.Append(".legend{font-size:11px;color:#444}\n</style>\n</head>\n<body>\n");
            h.Append("<h1>").Append(Esc(m.Title)).Append("</h1>\n");
            h.Append("<p class=\"note\">Made by MetricLens on ").Append(Esc(m.Generated.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))).Append(". ")
                .Append(Esc(m.RangeNote)).Append("</p>\n");

            // Runs
            h.Append("<h2>Runs</h2>\n<table class=\"runs\">\n<tr><th>Run</th><th>Name</th><th>Label</th><th>Date</th><th>Benchmark</th><th>Length</th><th>Score</th></tr>\n");
            foreach (var r in m.Runs)
            {
                h.Append("<tr><td><span class=\"badge\">").Append(Esc(r.Letter)).Append("</span></td><td>").Append(Esc(r.Name)).Append("</td><td>").Append(Esc(r.Label))
                    .Append("</td><td>").Append(r.Date == DateTime.MinValue ? "–" : Esc(r.Date.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)))
                    .Append("</td><td>").Append(Esc(r.Benchmark.Length > 0 ? r.Benchmark : "–"))
                    .Append("</td><td class=\"n\">").Append(Esc(Dur(r.HasBenchmark ? r.BenchSeconds : r.Seconds))).Append(r.HasBenchmark ? " (benchmark)" : "")
                    .Append("</td><td class=\"n\">").Append(r.Score.HasValue ? Esc(Num(r.Score.Value) + (r.ScoreUnit.Length > 0 ? " " + r.ScoreUnit : "")) : "–")
                    .Append("</td></tr>\n");
            }
            h.Append("</table>\n");

            // Test by test
            if (m.Tests != null && m.Tests.Any)
            {
                h.Append("<h2>Test by test</h2>\n");
                foreach (var line in m.Tests.Headlines) h.Append("<p>").Append(Esc(line)).Append("</p>\n");
                var t = m.Tests.Table(CultureInfo.InvariantCulture);
                bool words = m.Tests.Runs.Count > 1;
                h.Append("<table class=\"tests\">\n<tr>").Append(string.Concat(t.Columns.Select(x => "<th>" + Esc(x) + "</th>"))).Append("</tr>\n");
                foreach (var row in t.Rows)
                    h.Append("<tr>").Append(string.Concat(row.Select((x, i) => (i < 2 || (words && i == row.Length - 1) ? "<td>" : "<td class=\"n\">") + Esc(x) + "</td>"))).Append("</tr>\n");
                h.Append("</table>\n");
            }

            // Metrics
            if (m.Metrics.Count > 0)
            {
                h.Append("<h2>Sensors</h2>\n<table class=\"metrics\">\n<tr><th>Sensor</th><th>Unit</th>");
                foreach (var r in m.Runs) h.Append("<th>").Append(Esc(r.Letter)).Append(" avg</th><th>").Append(Esc(r.Letter)).Append(" peak</th>");
                h.Append("</tr>\n");
                foreach (var x in m.Metrics)
                {
                    h.Append("<tr><td>").Append(Esc(x.Label)).Append("</td><td>").Append(Esc(x.Unit)).Append("</td>");
                    for (int i = 0; i < m.Runs.Count; i++)
                        h.Append("<td class=\"n\">").Append(Esc(Num(i < x.Avg.Length ? x.Avg[i] : double.NaN))).Append("</td><td class=\"n\">")
                            .Append(Esc(Num(i < x.Peak.Length ? x.Peak[i] : double.NaN))).Append("</td>");
                    h.Append("</tr>\n");
                }
                h.Append("</table>\n");
            }

            // Graphs
            if (m.Graphs.Count > 0)
            {
                h.Append("<h2>Graphs</h2>\n<div class=\"legend\">");
                for (int i = 0; i < m.Runs.Count; i++)
                {
                    h.Append("<svg width=\"28\" height=\"8\" role=\"img\"><line x1=\"0\" y1=\"4\" x2=\"28\" y2=\"4\" stroke=\"#444\" stroke-width=\"2\"");
                    string dash = Dashes[i % Dashes.Length];
                    if (dash.Length > 0) h.Append(" stroke-dasharray=\"").Append(dash).Append('"');
                    h.Append("/></svg> ").Append(Esc(m.Runs[i].Letter + (m.Runs[i].Label.Length > 0 ? " " + m.Runs[i].Label : " " + m.Runs[i].Name))).Append(" &nbsp; ");
                }
                h.Append("</div>\n<div class=\"graphs\">\n");
                foreach (var g in m.Graphs) Svg(h, g);
                h.Append("</div>\n");
            }
            h.Append("</body>\n</html>\n");
            return h.ToString();
        }

        const double W = 360, H = 150, L = 46, R = 8, T = 8, B = 20;

        static void Svg(StringBuilder h, ReportGraph g)
        {
            string color = SafeColor(g.Color) ?? Palette[0];
            h.Append("<div class=\"graph\"><h3>").Append(Esc(g.Title)).Append(g.Unit.Length > 0 ? " (" + Esc(g.Unit) + ")" : "").Append("</h3>\n");
            h.Append("<svg width=\"").Append(N(W)).Append("\" height=\"").Append(N(H)).Append("\" viewBox=\"0 0 ").Append(N(W)).Append(' ').Append(N(H)).Append("\">\n");
            double pw = W - L - R, ph = H - T - B;
            Func<double, double> x = t => L + (t - g.XMin) / (g.XMax - g.XMin) * pw;
            Func<double, double> y = v => T + (g.YMax - v) / (g.YMax - g.YMin) * ph;
            h.Append("<rect x=\"").Append(N(L)).Append("\" y=\"").Append(N(T)).Append("\" width=\"").Append(N(pw)).Append("\" height=\"").Append(N(ph)).Append("\" fill=\"none\" stroke=\"#ccc\"/>\n");
            for (int k = 0; k <= 2; k++)
            {
                double v = g.YMin + (g.YMax - g.YMin) * k / 2;
                double yy = y(v);
                h.Append("<line x1=\"").Append(N(L)).Append("\" y1=\"").Append(N(yy)).Append("\" x2=\"").Append(N(L + pw)).Append("\" y2=\"").Append(N(yy)).Append("\" stroke=\"#eee\"/>");
                h.Append("<text x=\"").Append(N(L - 4)).Append("\" y=\"").Append(N(yy + 4)).Append("\" font-size=\"10\" text-anchor=\"end\" fill=\"#666\">").Append(Esc(Num(v))).Append("</text>\n");
            }
            h.Append("<text x=\"").Append(N(L)).Append("\" y=\"").Append(N(H - 5)).Append("\" font-size=\"10\" fill=\"#666\">").Append(Esc(Dur(g.XMin))).Append("</text>");
            h.Append("<text x=\"").Append(N(L + pw)).Append("\" y=\"").Append(N(H - 5)).Append("\" font-size=\"10\" text-anchor=\"end\" fill=\"#666\">").Append(Esc(Dur(g.XMax))).Append("</text>\n");
            for (int i = 0; i < g.Lines.Count; i++)
            {
                string dash = Dashes[i % Dashes.Length];
                foreach (var piece in g.Lines[i])
                {
                    if (piece.Count == 0) continue;
                    h.Append("<polyline fill=\"none\" stroke=\"").Append(color).Append("\" stroke-width=\"1.4\"");
                    if (dash.Length > 0) h.Append(" stroke-dasharray=\"").Append(dash).Append('"');
                    h.Append(" points=\"");
                    foreach (var p in piece) h.Append(N(x(p.X), "0.#")).Append(',').Append(N(y(p.Y), "0.#")).Append(' ');
                    if (piece.Count == 1) h.Append(N(x(piece[0].X) + 1, "0.#")).Append(',').Append(N(y(piece[0].Y), "0.#"));
                    h.Append("\"/>\n");
                }
            }
            h.Append("</svg></div>\n");
        }
    }
}
