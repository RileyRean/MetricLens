using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MetricLens.Data
{
    // Numbers as the result column and the exports write them.
    public static class ResultFormat
    {
        // Decimals per sensor type (the viewer's tables use the same, so a copied table reads like the screen).
        public static int Decimals(string type)
        {
            switch (type)
            {
                case "Temperature": case "Power": case "Data": case "FrameRate": return 1;
                case "FrameTime": return 2;
                case "Voltage": return 3;
                case "Current": return 2;
                case "Clock": case "Load": case "Control": case "Level": case "Fan": case "Frequency": case "Humidity": return 0;
                default: return -1;
            }
        }

        public static string Value(double v, string type, CultureInfo c = null)
        {
            c = c ?? CultureInfo.CurrentCulture;
            if (double.IsNaN(v) || double.IsInfinity(v)) return "–";
            int d = Decimals(type);
            if (d >= 0) return v.ToString("F" + d, c);
            double a = Math.Abs(v);
            return v.ToString(a >= 1000 ? "0" : a >= 10 ? "0.#" : a >= 1 ? "0.##" : "0.###", c);
        }

        // "1 m 20 s", "45 s", "1 h 05 m", "0 s".
        public static string Duration(double sec, CultureInfo c = null)
        {
            if (double.IsNaN(sec) || double.IsInfinity(sec)) return "–";
            long s = (long)Math.Round(Math.Max(0, sec));
            if (s < 60) return s + " s";
            if (s < 3600) return (s / 60) + " m " + (s % 60) + " s";
            return (s / 3600) + " h " + ((s % 3600) / 60).ToString("00", CultureInfo.InvariantCulture) + " m";
        }

        // "12.4 Wh"; below 1 Wh with two decimals.
        public static string Wh(double wh, CultureInfo c = null)
        {
            c = c ?? CultureInfo.CurrentCulture;
            if (double.IsNaN(wh) || double.IsInfinity(wh)) return "–";
            return wh.ToString(Math.Abs(wh) < 1 ? "0.00" : "0.0", c) + " Wh";
        }

        // "+4 °C", "−180 MHz" (a real minus sign), "±0 W" when it rounds to zero.
        public static string Signed(double v, int decimals, string unit, CultureInfo c = null)
        {
            c = c ?? CultureInfo.CurrentCulture;
            if (double.IsNaN(v) || double.IsInfinity(v)) return "–";
            string mag = Math.Abs(v).ToString("F" + Math.Max(0, decimals), c);
            double shown;
            bool zero = double.TryParse(mag, NumberStyles.Float, c, out shown) && shown == 0;
            string sign = zero ? "±" : v > 0 ? "+" : "−";
            return sign + mag + (string.IsNullOrEmpty(unit) ? "" : " " + unit);
        }
    }

    // A small table (the compare header's results, the visible range table) as plain text, Markdown or CSV, for the
    // clipboard and for files.
    public sealed class ResultTable
    {
        public string Title = "";
        public readonly List<string> Columns = new List<string>();
        public readonly List<string[]> Rows = new List<string[]>();
        // Columns after the first are numbers: right-aligned in text and Markdown.
        public bool NumbersRight = true;

        // Longest text taken per cell (a run note pasted into a label must not blow up a table).
        public const int MaxCell = 200;

        public ResultTable(params string[] columns) { Columns.AddRange(columns); }

        public void Add(params string[] cells)
        {
            var row = new string[Columns.Count];
            for (int i = 0; i < row.Length; i++) row[i] = i < cells.Length ? Clean(cells[i]) : "";
            Rows.Add(row);
        }

        static string Clean(string s)
        {
            s = Csv.Text(s ?? "").Trim();
            return s.Length > MaxCell ? s.Substring(0, MaxCell - 1) + "…" : s;
        }

        // Columns padded with spaces (for a text editor or a chat with a fixed font), a title line first when set.
        public string ToText()
        {
            var w = Widths();
            var sb = new StringBuilder();
            if (Title.Length > 0) sb.Append(Title).Append("\r\n");
            Line(sb, Columns.Select(Clean).ToArray(), w);
            foreach (var r in Rows) Line(sb, r, w);
            return sb.ToString();
        }

        void Line(StringBuilder sb, string[] cells, int[] w)
        {
            var parts = new string[cells.Length];
            for (int i = 0; i < cells.Length; i++)
                parts[i] = i > 0 && NumbersRight ? cells[i].PadLeft(w[i]) : cells[i].PadRight(w[i]);
            sb.Append(string.Join("  ", parts).TrimEnd()).Append("\r\n");
        }

        int[] Widths()
        {
            var w = new int[Columns.Count];
            for (int i = 0; i < w.Length; i++)
            {
                w[i] = Clean(Columns[i]).Length;
                foreach (var r in Rows) w[i] = Math.Max(w[i], r[i].Length);
            }
            return w;
        }

        // A GitHub Markdown table; | in a cell is escaped.
        public string ToMarkdown()
        {
            var sb = new StringBuilder();
            if (Title.Length > 0) sb.Append("**").Append(Md(Title)).Append("**\r\n\r\n");
            sb.Append("| ").Append(string.Join(" | ", Columns.Select(c => Md(Clean(c))))).Append(" |\r\n");
            sb.Append("|").Append(string.Join("|", Columns.Select((c, i) => i > 0 && NumbersRight ? " ---: " : " --- "))).Append("|\r\n");
            foreach (var r in Rows) sb.Append("| ").Append(string.Join(" | ", r.Select(Md))).Append(" |\r\n");
            return sb.ToString();
        }

        static string Md(string s)
        {
            s = (s ?? "").Replace("\\", "\\\\").Replace("|", "\\|");
            return s.Length == 0 ? " " : s;
        }

        // CSV with a comma, quotes where needed, and text Excel would take for a formula (=, +, -, @ first) behind a ',
        // except plain numbers ("-12.5" stays a number).
        public string ToCsv()
        {
            var sb = new StringBuilder();
            sb.Append(string.Join(",", Columns.Select(CsvCell))).Append("\r\n");
            foreach (var r in Rows) sb.Append(string.Join(",", r.Select(CsvCell))).Append("\r\n");
            return sb.ToString();
        }

        public static string CsvCell(string s)
        {
            s = Clean(s);
            if (s.Length > 0 && "=+-@".IndexOf(s[0]) >= 0)
            {
                double d;
                if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) && !double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out d))
                    s = "'" + s;
            }
            bool quote = s.IndexOfAny(new[] { ',', '"', ';', '\n', '\r' }) >= 0 || (s.Length > 0 && (s[0] == ' ' || s[s.Length - 1] == ' '));
            return quote ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }

        // ---------- the compare header's results ----------

        // One column per run: who it is, then its averages (peak for the first run), time at a limit, energy and heat soak.
        public static ResultTable Results(IList<RunColumn> runs, CultureInfo c = null)
        {
            c = c ?? CultureInfo.CurrentCulture;
            var t = new ResultTable(new[] { "" }.Concat(runs.Select(r => r.Heading)).ToArray());
            t.Add(new[] { "Benchmark" }.Concat(runs.Select(r => r.Name)).ToArray());
            t.Add(new[] { "Recorded" }.Concat(runs.Select(r => r.Start.Year > 2000 ? r.Start.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "")).ToArray());
            t.Add(new[] { "Length" }.Concat(runs.Select(r => r.Analysis != null && r.Analysis.Summary != null ? ResultFormat.Duration(r.Analysis.Summary.Seconds, c) : "")).ToArray());
            var keys = new List<Headline>();
            foreach (var r in runs)
                if (r.Analysis != null && r.Analysis.Summary != null)
                    foreach (var h in r.Analysis.Summary.Items)
                        if (!keys.Any(k => k.Key == h.Key)) keys.Add(h);
            foreach (var k in keys)
            {
                t.Add(new[] { k.Short + " avg" + (k.Unit.Length > 0 ? " (" + k.Unit + ")" : "") }.Concat(runs.Select(r => Stat(r, k.Key, false, c))).ToArray());
                t.Add(new[] { k.Short + " peak" + (k.Unit.Length > 0 ? " (" + k.Unit + ")" : "") }.Concat(runs.Select(r => Stat(r, k.Key, true, c))).ToArray());
            }
            t.Add(new[] { "Time at limit" }.Concat(runs.Select(r => r.Analysis != null ? r.Analysis.LimitText(c) : "")).ToArray());
            t.Add(new[] { "Energy" }.Concat(runs.Select(r => r.Analysis != null ? r.Analysis.EnergyText(c) : "")).ToArray());
            t.Add(new[] { "Heat soak" }.Concat(runs.Select(r => r.Analysis != null ? r.Analysis.SoakText(null, c) : "")).ToArray());
            if (runs.Any(r => r.Score.Length > 0)) t.Add(new[] { "Score" }.Concat(runs.Select(r => r.Score)).ToArray());
            return t;
        }

        static string Stat(RunColumn r, string key, bool peak, CultureInfo c)
        {
            var h = r.Analysis != null && r.Analysis.Summary != null ? r.Analysis.Summary.Get(key) : null;
            if (h == null) return "";
            return ResultFormat.Value(peak ? h.Stats.Max : h.Stats.Avg, h.Type, c);
        }
    }

    // One run's column for ResultTable.Results.
    public sealed class RunColumn
    {
        public string Letter = "";
        public string Label = "";
        public string Name = "";
        public string Score = "";
        public DateTime Start;
        public RunAnalysis Analysis;

        // "A", or "A · CO -20" with a label.
        public string Heading { get { return RunLabel.WithLetter(Letter, Label); } }
    }
}
