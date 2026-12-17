using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MetricLens.Data;
using Xunit;

namespace MetricLens.Tests
{
    // Limit bands, energy, heat soak, range percentiles and the result exports.
    public class AnalysisTests
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // A recording with one sample a second; each series gets its values from f(t).
        static Recording Make(int seconds, params Tuple<SeriesInfo, Func<int, float>>[] cols)
        {
            var rec = new Recording { Start = new DateTime(2026, 12, 1, 10, 0, 0) };
            var data = cols.Select(c => rec.AddSeries(c.Item1)).ToList();
            for (int t = 0; t < seconds; t++)
            {
                rec.T.Add(t);
                for (int c = 0; c < cols.Length; c++) data[c].Values.Add(cols[c].Item2(t));
            }
            return rec;
        }

        static Tuple<SeriesInfo, Func<int, float>> Col(string id, string name, string type, string unit, Func<int, float> f, string hw = "")
        {
            return Tuple.Create(new SeriesInfo { Id = id, Name = name, Type = type, Unit = unit, Hardware = hw }, f);
        }

        static Tuple<SeriesInfo, Func<int, float>> CpuTemp(Func<int, float> f) { return Col("/intelcpu/0/temperature/0", "CPU Package", "Temperature", "°C", f, "Intel Core i9"); }
        static Tuple<SeriesInfo, Func<int, float>> CpuPower(Func<int, float> f) { return Col("/intelcpu/0/power/0", "CPU Package", "Power", "W", f, "Intel Core i9"); }
        static Tuple<SeriesInfo, Func<int, float>> CpuClock(Func<int, float> f) { return Col("/intelcpu/0/clock/1", "P-Core #1", "Clock", "MHz", f, "Intel Core i9"); }
        static Tuple<SeriesInfo, Func<int, float>> GpuTemp(string name, Func<int, float> f) { return Col("/gpu-nvidia/0/temperature/" + name.Length, name, "Temperature", "°C", f, "NVIDIA RTX"); }
        static Tuple<SeriesInfo, Func<int, float>> GpuPower(Func<int, float> f) { return Col("/gpu-nvidia/0/power/0", "GPU Package", "Power", "W", f, "NVIDIA RTX"); }

        static void AddMarker(Recording rec, double t, string text) { rec.Markers.Add(new Marker { T = t, Text = text, Kind = Marker.KindOf(text) }); }

        // ---------- limit bands ----------

        [Fact]
        public void CpuTemperatureAtThresholdMakesThermalBands()
        {
            // Hot from 10 to 19 and from 40 to 44 (inclusive): two bands, each sample lasting a second.
            var rec = Make(60, CpuTemp(t => (t >= 10 && t < 20) || (t >= 40 && t < 45) ? 95f : 80f));
            var r = Limits.Of(rec, new LimitSettings());
            Assert.Equal(2, r.Bands.Count);
            Assert.Equal(10, r.Bands[0].From);
            Assert.Equal(20, r.Bands[0].To);
            Assert.Equal(40, r.Bands[1].From);
            Assert.Equal(45, r.Bands[1].To);
            Assert.All(r.Bands, b => Assert.Equal(LimitReason.Thermal, b.Reason));
            Assert.Contains("CPU Package", r.Bands[0].Source);
            Assert.Equal(15, r.Seconds(0, 60), 6);
            Assert.Equal(9, r.Seconds(13, 42), 6);
            Assert.Equal("thermal", r.Reasons(0, 60));
        }

        [Fact]
        public void ThresholdsComeFromSettingsAndHotSpotHasItsOwn()
        {
            var rec = Make(30,
                GpuTemp("GPU Core", t => t < 10 ? 84f : 70f),
                GpuTemp("GPU Hot Spot", t => t >= 20 ? 99f : 80f));
            var r = Limits.Of(rec, new LimitSettings());
            Assert.Single(r.Bands);
            Assert.Equal(10, r.Seconds(0, 30), 6);
            // Lower hot spot threshold: the hot spot counts too.
            r = Limits.Of(rec, new LimitSettings { GpuHotSpot = 95 });
            Assert.Equal(20, r.Seconds(0, 30), 6);
            // Higher GPU threshold and temperatures off.
            Assert.False(Limits.Of(rec, new LimitSettings { GpuTemp = 90 }).Any);
            Assert.False(Limits.Of(rec, new LimitSettings { UseTemperatures = false, GpuHotSpot = 95 }).Any);
        }

        [Fact]
        public void FlagSensorsGiveReasonsAndValuesAreNotFlags()
        {
            LimitReason why;
            bool pct;
            Assert.True(Limits.IsFlag(new SeriesInfo { Name = "Thermal Throttling (HTC)", Type = "Value", Unit = "Yes/No" }, out why, out pct));
            Assert.Equal(LimitReason.Thermal, why);
            Assert.True(Limits.IsFlag(new SeriesInfo { Name = "Package/Ring Power Limit Exceeded", Type = "Value", Unit = "Yes/No" }, out why, out pct));
            Assert.Equal(LimitReason.Power, why);
            Assert.True(Limits.IsFlag(new SeriesInfo { Name = "EDC Limit", Type = "Load", Unit = "%" }, out why, out pct));
            Assert.Equal(LimitReason.Current, why);
            Assert.True(pct);
            Assert.True(Limits.IsFlag(new SeriesInfo { Name = "IA: PROCHOT", Type = "Value", Unit = "" }, out why, out pct));
            Assert.Equal(LimitReason.Thermal, why);
            Assert.True(Limits.IsFlag(new SeriesInfo { Name = "GPU Throttle Factor", Type = "Factor", Unit = "" }, out why, out pct));
            // Values with limit in the name, and NVIDIA's idle "limit", are not flags.
            Assert.False(Limits.IsFlag(new SeriesInfo { Name = "GPU Power Limit", Type = "Power", Unit = "W" }, out why, out pct));
            Assert.False(Limits.IsFlag(new SeriesInfo { Name = "Thermal Sensor High Limit", Type = "Temperature", Unit = "°C" }, out why, out pct));
            Assert.False(Limits.IsFlag(new SeriesInfo { Name = "Performance Limit - Utilization", Type = "Value", Unit = "Yes/No" }, out why, out pct));
            Assert.False(Limits.IsFlag(new SeriesInfo { Name = "CPU Package", Type = "Value", Unit = "" }, out why, out pct));
        }

        [Fact]
        public void FlagsAndTemperaturesMakeOverlappingBandsCountedOnce()
        {
            var rec = Make(40,
                Col("hwinfo:Power Limit Exceeded [Yes/No]", "Power Limit Exceeded", "Value", "Yes/No", t => t >= 5 && t < 25 ? 1f : 0f),
                CpuTemp(t => t >= 20 && t < 30 ? 96f : 70f));
            var r = Limits.Of(rec, new LimitSettings());
            Assert.Equal(2, r.Bands.Count);
            Assert.Equal(LimitReason.Power, r.Bands[0].Reason);
            Assert.Equal(LimitReason.Thermal, r.Bands[1].Reason);
            // 5..25 power and 20..30 thermal: 25 s at a limit, not 30.
            Assert.Equal(25, r.Seconds(0, 40), 6);
            Assert.Equal("power, thermal", r.Reasons(0, 40));
            Assert.DoesNotContain(Limits.Of(rec, new LimitSettings { UseFlags = false }).Bands, b => b.Reason == LimitReason.Power);
        }

        [Fact]
        public void GapsSplitBandsAndNaNIsNotALimit()
        {
            var rec = new Recording();
            var s = rec.AddSeries(new SeriesInfo { Id = "/amdcpu/0/temperature/2", Name = "Core (Tctl/Tdie)", Type = "Temperature", Unit = "°C" });
            // 1 s steps, a 60 s gap after t=4, a NaN at t=66.
            double[] ts = { 0, 1, 2, 3, 4, 64, 65, 66, 67 };
            float[] vs = { 96, 96, 96, 96, 96, 96, 96, float.NaN, 96 };
            for (int i = 0; i < ts.Length; i++) { rec.T.Add(ts[i]); s.Values.Add(vs[i]); }
            var r = Limits.Of(rec, new LimitSettings());
            Assert.Equal(3, r.Bands.Count);
            Assert.Equal(5, r.Bands[0].Seconds, 6);
            Assert.Equal(2, r.Bands[1].Seconds, 6);
            Assert.Equal(67, r.Bands[2].From);
        }

        [Fact]
        public void NoSourcesMeansNoLimitText()
        {
            var rec = Make(30, Col("/ram/load/0", "Memory", "Load", "%", t => 50f));
            var a = RunAnalysis.Of(rec, null, new LimitSettings());
            Assert.Equal("", a.LimitText(Inv));
            var hot = Make(200, CpuTemp(t => t >= 100 && t < 180 ? 97f : 60f));
            Assert.Equal("1 m 20 s (thermal)", RunAnalysis.Of(hot, null, new LimitSettings()).LimitText(Inv));
            var cool = Make(30, CpuTemp(t => 60f));
            Assert.Equal("none", RunAnalysis.Of(cool, null, new LimitSettings()).LimitText(Inv));
        }

        [Fact]
        public void TimeAtLimitCountsOnlyTheBenchmarkWindow()
        {
            var rec = Make(100, CpuTemp(t => t < 50 ? 96f : 60f));
            AddMarker(rec, 30, "start: Test (test)");
            AddMarker(rec, 80, "end: Test");
            var a = RunAnalysis.Of(rec, null, new LimitSettings());
            Assert.Equal(20, a.LimitSeconds, 6);
        }

        // ---------- energy and heat soak ----------

        [Fact]
        public void EnergyIsTheTrapezoidOfPowerOverTheWindow()
        {
            // CPU 100 W for 3600 s = 100 Wh; GPU ramps from 0 to 3600 W: 1800 Wh.
            var rec = Make(3601, CpuPower(t => 100f), GpuPower(t => t));
            var e = RunAnalysis.EnergyOf(rec, RunSummary.Of(rec));
            Assert.Equal(100, e.CpuWh, 6);
            Assert.Equal(1800, e.GpuWh, 3);
            Assert.Equal(1900, e.TotalWh, 3);
        }

        [Fact]
        public void EnergySkipsGapsAndNaN()
        {
            var rec = new Recording();
            var p = rec.AddSeries(new SeriesInfo { Id = "/intelcpu/0/power/0", Name = "CPU Package", Type = "Power", Unit = "W" });
            double[] ts = { 0, 1, 2, 100, 101, 102 };
            float[] vs = { 36, 36, float.NaN, 72, 72, 72 };
            for (int i = 0; i < ts.Length; i++) { rec.T.Add(ts[i]); p.Values.Add(vs[i]); }
            // 0-1: 36 J; 1-2 NaN; 2-100 gap; 100-102: 144 J. 180 J = 0.05 Wh.
            Assert.Equal(0.05, RunAnalysis.WattHours(rec, p, 0, 102), 9);
            Assert.True(double.IsNaN(RunAnalysis.WattHours(rec, p, 1, 2)));
        }

        [Fact]
        public void HeatSoakComparesFirstAndLastMinute()
        {
            // 10 minutes of benchmark: clock falls 4900 -> 4720, power 130 -> 118, temperature 90 -> 94.
            var rec = Make(720,
                CpuClock(t => t <= 120 ? 4900f : 4720f),
                CpuPower(t => t <= 120 ? 130f : 118f),
                CpuTemp(t => t <= 120 ? 90f : 94f));
            AddMarker(rec, 60, "start: Cinebench R23 (Cinebench)");
            AddMarker(rec, 660, "end: Cinebench R23");
            var a = RunAnalysis.Of(rec, null, new LimitSettings());
            Assert.Equal(60, a.Soak.Part);
            Assert.Equal(-180, a.Soak.Get("cpu.clock").Delta, 3);
            Assert.Equal(-12, a.Soak.Get("cpu.power").Delta, 3);
            Assert.Equal(4, a.Soak.Get("cpu.temp").Delta, 3);
            Assert.Equal("−180 MHz, −12 W, +4 °C", a.SoakText(null, Inv));
            // Energy over the window: 60 steps at 130 W, one across the change (124 W), 539 at 118 W.
            Assert.Equal((60 * 130 + 124 + 539 * 118) / 3600.0, a.Energy.CpuWh, 6);
            Assert.Equal(ResultFormat.Wh(a.Energy.CpuWh, Inv) + " (CPU)", a.EnergyText(Inv));
        }

        [Fact]
        public void ShortRunsUseAThirdAndTinyRunsNoSoak()
        {
            var rec = Make(90, CpuTemp(t => 50 + t));
            var a = RunAnalysis.Of(rec, null, new LimitSettings());
            Assert.Equal(89 / 3.0, a.Soak.Part, 6);
            Assert.False(RunAnalysis.Of(Make(10, CpuTemp(t => 50)), null, new LimitSettings()).Soak.Any);
        }

        // ---------- range table: percentiles and time above ----------

        [Fact]
        public void PercentilesMatchASortedCopy()
        {
            var rnd = new Random(3);
            var rec = Make(5000, CpuTemp(t => t % 97 == 0 ? float.NaN : (float)(40 + rnd.NextDouble() * 60)));
            var s = rec.Series[0];
            var calc = new RangeStatsCalculator();
            foreach (var w in new[] { Tuple.Create(0.0, 4999.0), Tuple.Create(100.0, 180.0), Tuple.Create(3000.5, 3001.5), Tuple.Create(10.0, 10.0) })
            {
                var r = calc.Of(rec, s, w.Item1, w.Item2);
                int i0 = rec.LowerBound(w.Item1), i1 = rec.LowerBound(w.Item2);
                if (i1 < rec.Count && rec.T[i1] <= w.Item2) i1++;
                var sorted = s.Values.Skip(i0).Take(i1 - i0).Where(v => !float.IsNaN(v)).OrderBy(v => v).ToList();
                if (sorted.Count == 0) { Assert.False(r.Ok); continue; }
                Assert.Equal(sorted[RangeStatsCalculator.Rank(0.01, sorted.Count)], r.P1);
                Assert.Equal(sorted[RangeStatsCalculator.Rank(0.99, sorted.Count)], r.P99);
                Assert.Equal(sorted.Min(), r.Basic.Min);
                Assert.Equal(sorted.Max(), r.Basic.Max);
                Assert.True(r.P1 <= r.P99);
                // The values were only reordered in the buffer, never in the recording.
                Assert.Equal(5000, s.Values.Count);
            }
        }

        [Fact]
        public void SelectHandlesDuplicatesAndSmallArrays()
        {
            var a = new float[] { 5, 5, 5, 1, 9, 5, 5 };
            var sorted = a.OrderBy(x => x).ToArray();
            for (int k = 0; k < a.Length; k++) Assert.Equal(sorted[k], RangeStatsCalculator.Select((float[])a.Clone(), 0, a.Length - 1, k));
            Assert.Equal(7f, RangeStatsCalculator.Select(new float[] { 7 }, 0, 0, 0));
            Assert.Equal(0, RangeStatsCalculator.Rank(0.01, 1));
            Assert.Equal(0, RangeStatsCalculator.Rank(0.01, 100));
            Assert.Equal(98, RangeStatsCalculator.Rank(0.99, 100));
        }

        [Fact]
        public void TimeAboveCountsSampleSpansClippedToTheWindow()
        {
            var rec = Make(100, CpuTemp(t => t >= 20 && t < 50 ? 96f : 80f));
            var calc = new RangeStatsCalculator();
            Assert.Equal(30, calc.Of(rec, rec.Series[0], 0, 99, 95).Above, 6);
            // Samples inside the window count, each up to the window's end.
            Assert.Equal(10, calc.Of(rec, rec.Series[0], 39.5, 60, 95).Above, 6);
            Assert.Equal(4.5, calc.Of(rec, rec.Series[0], 0, 24.5, 95).Above, 6);
            Assert.Equal(0, calc.Of(rec, rec.Series[0], 0, 99, 96).Above, 6);
            Assert.True(double.IsNaN(calc.Of(rec, rec.Series[0], 0, 99).Above));
        }

        // ---------- formatting ----------

        [Fact]
        public void FormatsDurationsEnergyAndSigns()
        {
            Assert.Equal("0 s", ResultFormat.Duration(0.2));
            Assert.Equal("45 s", ResultFormat.Duration(45));
            Assert.Equal("1 m 20 s", ResultFormat.Duration(80));
            Assert.Equal("1 h 05 m", ResultFormat.Duration(3900));
            Assert.Equal("12.4 Wh", ResultFormat.Wh(12.44, Inv));
            Assert.Equal("0.25 Wh", ResultFormat.Wh(0.25, Inv));
            Assert.Equal("+4 °C", ResultFormat.Signed(4.2, 0, "°C", Inv));
            Assert.Equal("−180 MHz", ResultFormat.Signed(-180, 0, "MHz", Inv));
            Assert.Equal("±0 W", ResultFormat.Signed(-0.3, 0, "W", Inv));
            Assert.Equal("45.3", ResultFormat.Value(45.26, "Temperature", Inv));
            Assert.Equal("4900", ResultFormat.Value(4900.4, "Clock", Inv));
        }

        static ResultTable Sample()
        {
            var t = new ResultTable("Sensor", "A · CO -20", "B");
            t.Add("CPU temp", "91.0", "88.5");
            t.Add("Note | pipe", "=cmd()", "-12.5");
            return t;
        }

        [Fact]
        public void TextTablePadsColumns()
        {
            string text = Sample().ToText();
            var lines = text.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(3, lines.Length);
            Assert.Equal("Sensor       A · CO -20      B", lines[0]);
            Assert.Equal("CPU temp           91.0   88.5", lines[1]);
            Assert.Equal("Note | pipe      =cmd()  -12.5", lines[2]);
        }

        [Fact]
        public void MarkdownTableEscapesPipes()
        {
            var t = Sample();
            t.Title = "Results";
            string md = t.ToMarkdown();
            var lines = md.Split(new[] { "\r\n" }, StringSplitOptions.None);
            Assert.Equal("**Results**", lines[0]);
            Assert.Equal("| Sensor | A · CO -20 | B |", lines[2]);
            Assert.Equal("| --- | ---: | ---: |", lines[3]);
            Assert.Equal("| Note \\| pipe | =cmd() | -12.5 |", lines[5]);
        }

        [Fact]
        public void CsvQuotesAndGuardsFormulasButKeepsNumbers()
        {
            string csv = Sample().ToCsv();
            var lines = csv.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal("Sensor,A · CO -20,B", lines[0]);
            Assert.Equal("Note | pipe,'=cmd(),-12.5", lines[2]);
            Assert.Equal("\"1,5\"", ResultTable.CsvCell("1,5"));
            Assert.Equal("\"say \"\"hi\"\"\"", ResultTable.CsvCell("say \"hi\""));
            Assert.Equal("'+4 °C", ResultTable.CsvCell("+4 °C"));
            Assert.Equal("'@x", ResultTable.CsvCell("@x"));
            Assert.Equal("a b", ResultTable.CsvCell("a\nb"));
            Assert.True(ResultTable.CsvCell(new string('x', 1000)).Length <= ResultTable.MaxCell);
        }

        [Fact]
        public void ResultsTableHasOneColumnPerRun()
        {
            var rec = Make(720, CpuClock(t => 4800), CpuPower(t => 120), CpuTemp(t => t >= 300 ? 96f : 80f));
            AddMarker(rec, 60, "start: Cinebench R23 (Cinebench)");
            AddMarker(rec, 660, "end: Cinebench R23");
            var a = RunAnalysis.Of(rec, null, new LimitSettings());
            var t = ResultTable.Results(new List<RunColumn>
            {
                new RunColumn { Letter = "A", Label = "CO -20", Name = "Cinebench R23", Start = rec.Start, Analysis = a },
                new RunColumn { Letter = "B", Name = "Cinebench R23", Analysis = a, Score = "1234 pts" }
            }, Inv);
            Assert.Equal(new[] { "", "A · CO -20", "B" }, t.Columns.ToArray());
            var limit = t.Rows.First(r => r[0] == "Time at limit");
            Assert.Equal("6 m 0 s (thermal)", limit[1]);
            Assert.StartsWith("20.0 Wh", t.Rows.First(r => r[0] == "Energy")[1]);
            Assert.Equal("±0 MHz, ±0 W, +16 °C", t.Rows.First(r => r[0] == "Heat soak")[1]);
            Assert.Equal("2026-12-01 10:00", t.Rows.First(r => r[0] == "Recorded")[1]);
            Assert.Equal("1234 pts", t.Rows.Last()[2]);
            Assert.Contains(t.Rows, r => r[0] == "CPU temp peak (°C)" && r[1] == "96.0");
        }

        [Fact]
        public void LimitSettingsSaveWithoutTheirKeyAndCleanBadNumbers()
        {
            string dir = Path.Combine(Path.GetTempPath(), "metriclens-limits-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string p = Path.Combine(dir, "l.json");
                Json.Write(p, new LimitSettings { CpuTemp = 90, UseFlags = false });
                Assert.DoesNotContain("Key", File.ReadAllText(p));
                var back = Json.Read<LimitSettings>(p).Clean();
                Assert.Equal(90, back.CpuTemp);
                Assert.False(back.UseFlags);
                Assert.Equal(83, back.GpuTemp);
                var bad = new LimitSettings { CpuTemp = double.NaN, GpuTemp = 500, GpuHotSpot = -4 }.Clean();
                Assert.Equal(new LimitSettings().Key, bad.Key);
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        // ---------- run labels ----------

        [Fact]
        public void RunLabelPrefersTheNoteLabelThenTheKeptName()
        {
            string kept = Path.Combine("data", "kept", "Repaste test.csv");
            string cap = Path.Combine("data", "captures", "2026-12-01 10-00-00 Cinebench.csv");
            Assert.Equal("CO -20", RunLabel.Of(new RunMeta { Label = "CO -20" }, kept));
            Assert.Equal("Repaste test", RunLabel.Of(new RunMeta(), kept));
            Assert.Equal("", RunLabel.Of(null, cap));
            Assert.Equal("A · CO -20", RunLabel.WithLetter("A", "CO -20"));
            Assert.Equal("A", RunLabel.WithLetter("A", ""));
            Assert.Equal("abcd…", RunLabel.Short("abcdefgh", 5));
        }
    }
}
