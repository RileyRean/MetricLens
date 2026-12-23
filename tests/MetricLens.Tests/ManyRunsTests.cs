using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MetricLens.Data;
using Xunit;

namespace MetricLens.Tests
{
    // Compare, Many runs: a table of any number of runs against a baseline.
    public class ManyRunsTests
    {
        static readonly DateTime Day = new DateTime(2026, 12, 1, 20, 0, 0);

        static ManyRun Run(string path, int day, double? score, double gpuTemp, double gpuPower, string bench = "Time Spy", string unit = "points", double fps = double.NaN)
        {
            var s = new RunSummary { AvgFps = fps };
            if (!double.IsNaN(gpuTemp)) s.Items.Add(new Headline { Key = "gpu.temp", Unit = "°C", Type = "Temperature", Stats = new SeriesStats { Count = 9, Avg = gpuTemp, Min = gpuTemp, Max = gpuTemp } });
            if (!double.IsNaN(gpuPower)) s.Items.Add(new Headline { Key = "gpu.power", Unit = "W", Type = "Power", Stats = new SeriesStats { Count = 9, Avg = gpuPower, Min = gpuPower, Max = gpuPower } });
            return new ManyRun { Item = new LibraryItem { Path = path, Benchmark = bench, Started = Day.AddDays(day) }, Meta = new RunMeta { Label = path, Score = score, ScoreUnit = unit }, Summary = s };
        }

        static ManyColumn Col(ManyRuns m, string key) { return m.Columns.Single(c => c.Key == key); }

        [Fact]
        public void TheOldestRunIsTheBaselineAndTheUserCanPickAnother()
        {
            var m = new ManyRuns(new[] { Run("b", 2, 10300, 66, 180), Run("a", 1, 10000, 70, 200) });
            Assert.Equal("a", m.Baseline.Name);
            var b = m.Runs[1];
            Assert.Equal(3, m.Difference(b, Col(m, "score")), 6);
            // Temperatures in degrees, power in percent.
            Assert.Equal(-4, m.Difference(b, Col(m, "gpu.temp")), 6);
            Assert.Equal(-10, m.Difference(b, Col(m, "gpu.power")), 6);
            Assert.Equal("+3.0 %", m.DifferenceText(b, Col(m, "score"), CultureInfo.InvariantCulture));
            Assert.Equal("−4.0 °C", m.DifferenceText(b, Col(m, "gpu.temp"), CultureInfo.InvariantCulture));
            Assert.Equal("", m.DifferenceText(m.Baseline, Col(m, "score")));
            m.Baseline = b;
            Assert.Equal(4, m.Difference(m.Runs[0], Col(m, "gpu.temp")), 6);
        }

        [Fact]
        public void SortsAnyNumberOfRunsAndPutsMissingNumbersLast()
        {
            var runs = Enumerable.Range(0, 200).Select(i => Run("r" + i, i, i == 50 ? (double?)null : 1000 + i * 37 % 200, 60 + i % 7, 200)).ToList();
            var m = new ManyRuns(runs);
            foreach (bool down in new[] { true, false })
            {
                var s = m.Sorted("score", down);
                Assert.Equal(200, s.Count);
                Assert.Equal("r50", s[199].Name);
                var v = s.Take(199).Select(r => r.Meta.Score.Value).ToList();
                Assert.Equal(down ? v.OrderByDescending(x => x) : v.OrderBy(x => x), v);
            }
            Assert.Equal("r199", m.Sorted(ManyRuns.When, true)[0].Name);
            Assert.Equal("r0", m.Sorted(ManyRuns.Name, false)[0].Name);
        }

        [Fact]
        public void OnlyColumnsSomeRunHas()
        {
            var m = new ManyRuns(new[] { Run("a", 1, null, 70, double.NaN), Run("b", 2, null, 70, double.NaN) });
            Assert.Equal(new[] { "gpu.temp" }, m.Columns.Select(c => c.Key));
            Assert.Empty(new ManyRuns(null).Columns);
            Assert.Null(new ManyRuns(new ManyRun[0]).Baseline);
        }

        [Fact]
        public void ResultsOfAnotherBenchmarkOrUnitAreNotCompared()
        {
            var m = new ManyRuns(new[] { Run("a", 1, 10000, 70, 200, fps: 60), Run("cb", 2, 28000, 80, 100, "Cinebench", "pts", 90), Run("t", 3, 64, 70, 200, unit: "FPS", fps: 66) });
            Assert.True(m.Mixed);
            ManyRun cb = m.Runs[1], other = m.Runs[2];
            foreach (var k in new[] { "score", "score.watt", "fps" }) Assert.True(double.IsNaN(m.Difference(cb, Col(m, k))));
            Assert.Equal(10, m.Difference(cb, Col(m, "gpu.temp")), 6);
            Assert.True(double.IsNaN(m.Difference(other, Col(m, "score"))));
            Assert.Equal(10, m.Difference(other, Col(m, "fps")), 6);
            // No common unit for the heading: each score says its own.
            Assert.Equal("", Col(m, "score").Unit);
            Assert.Equal("pts", m.OwnUnit(cb, Col(m, "score")));
            Assert.Contains(",28000 pts,", m.Table(m.Runs, CultureInfo.InvariantCulture).ToCsv());
        }

        [Fact]
        public void TheTableForFilesHasPlainNumbers()
        {
            var m = new ManyRuns(new[] { Run("a", 1, 10000, 70, 200), Run("b", 2, null, 66, 180) });
            var t = m.Table(m.Sorted("gpu.temp", false), CultureInfo.InvariantCulture);
            Assert.Equal("Run,Benchmark,Recorded,Score (points),Score difference (%),Per watt (points/W),Per watt difference (%),GPU temp (°C),GPU temp difference (°C),GPU power (W),GPU power difference (%)", t.ToCsv().Split("\r\n")[0]);
            Assert.Equal("b,Time Spy,2026-12-03 20:00,,,,,66.0,-4.0,180.0,-10.0", t.ToCsv().Split("\r\n")[1]);
            Assert.StartsWith("a (baseline),Time Spy,2026-12-02 20:00,10000,,50,,70.0,,200.0,", t.ToCsv().Split("\r\n")[2]);
        }

        [Fact]
        public void TheSummaryHasTheFrameRatesOfTheCapture()
        {
            var rec = new Recording();
            rec.Meta["frames.avg_fps"] = "64.25";
            rec.Meta["frames.low1"] = "41.5";
            var s = RunSummary.Of(rec);
            Assert.Equal(64.25, s.AvgFps);
            Assert.Equal(41.5, s.Low1Fps);
            Assert.True(double.IsNaN(RunSummary.Of(new Recording()).AvgFps));
        }
    }
}
