using System;
using System.Collections.Generic;
using System.Linq;
using MetricLens.Collector;
using MetricLens.Data;
using Xunit;

namespace MetricLens.Tests
{
    // Finding the tests inside a benchmark run (Segments) and comparing two runs test by test (SegmentComparison).
    public class SegmentTests
    {
        // One stretch of a made-up run: 'G' graphics test, 'C' CPU test, 'L' loading, 'B' both busy (a combined test).
        sealed class Leg
        {
            public char What;
            public int Seconds;
            public Leg(char what, int seconds) { What = what; Seconds = seconds; }
        }

        static Leg[] Plan(params object[] x) { return Enumerable.Range(0, x.Length / 2).Select(i => new Leg((char)x[i * 2], (int)x[i * 2 + 1])).ToArray(); }

        // 30 s idle, the legs between the markers, 30 s idle; one sample a second with noise.
        static Recording Run(string process, Leg[] legs, double fps = 100, double gpuClock = 2500, double gpuTemp = 70, bool load = true, double cpuInGraphics = 25, double gpuInCpu = 20)
        {
            var rec = new Recording { Kind = "capture", Benchmark = "3DMark" };
            if (process != null) rec.Meta["process"] = process;
            Func<string, string, string, string, SeriesData> add = (id, name, type, unit) => rec.AddSeries(new SeriesInfo { Id = id, Name = name, Type = type, Unit = unit, Hardware = id.StartsWith("/gpu") ? "GPU" : id.StartsWith("/derived") ? "Frames" : "CPU" });
            var f = add(FrameSeries.Fps, "Frame rate", Units.FrameRate, "FPS");
            var gl = load ? add("/gpu-nvidia/0/load/0", "GPU Core", "Load", "%") : null;
            var gp = add("/gpu-nvidia/0/power/0", "GPU Package", "Power", "W");
            var gc = add("/gpu-nvidia/0/clock/0", "GPU Core", "Clock", "MHz");
            var gt = add("/gpu-nvidia/0/temperature/0", "GPU Core", "Temperature", "°C");
            var cl = load ? add("/amdcpu/0/load/0", "CPU Total", "Load", "%") : null;
            var cp = add("/amdcpu/0/power/0", "Package", "Power", "W");
            var r = new Random(3);
            int t = 0;
            Action<char> sample = w =>
            {
                double n = r.NextDouble() - 0.5;
                bool g = w == 'G' || w == 'B', c = w == 'C' || w == 'B';
                rec.T.Add(t++);
                f.Values.Add(g || c ? (float)(fps + n) : float.NaN);
                if (gl != null) gl.Values.Add((float)(g ? 97 + n * 4 : w == 'C' ? gpuInCpu + n * 10 : w == 'L' ? 15 + n * 20 : 2));
                gp.Values.Add((float)(g ? 280 + n * 60 : w == 'C' ? 70 : w == 'L' ? 60 : 20));
                gc.Values.Add((float)(g ? gpuClock + n * 10 : 1200));
                gt.Values.Add((float)(g ? gpuTemp + n : 50));
                if (cl != null) cl.Values.Add((float)(c ? 98 : w == 'G' ? cpuInGraphics + n * 10 : w == 'L' ? 30 + n * 20 : 3));
                cp.Values.Add((float)(c ? 120 + n * 5 : w == 'G' ? 45 : w == 'L' ? 50 : 15));
            };
            for (int i = 0; i < 30; i++) sample('I');
            Mark(rec, t, "start: 3DMark" + (process != null ? " (" + process + ")" : ""));
            foreach (var l in legs) for (int i = 0; i < l.Seconds; i++) sample(l.What);
            Mark(rec, t, "end: 3DMark");
            for (int i = 0; i < 30; i++) sample('I');
            return rec;
        }

        static void Mark(Recording rec, double t, string text) { rec.Markers.Add(new Marker { T = t, Text = text, Kind = Marker.KindOf(text) }); }

        static readonly Leg[] TimeSpy = Plan('L', 12, 'G', 60, 'L', 10, 'G', 62, 'L', 9, 'C', 30, 'L', 4);
        static readonly Leg[] TimeSpySlowDisk = Plan('L', 25, 'G', 60, 'L', 18, 'G', 62, 'L', 14, 'C', 30, 'L', 4);
        static readonly Leg[] TimeSpyDemo = Plan('L', 12, 'G', 90, 'L', 8, 'G', 60, 'L', 10, 'G', 62, 'L', 9, 'C', 30, 'L', 4);

        static string Names(Recording r) { return string.Join(", ", Segments.Find(r).Select(s => s.Name)); }

        [Fact]
        public void TimeSpyHasTwoGraphicsTestsAndACpuTest()
        {
            var s = Segments.Find(Run("3DMarkTimeSpy", TimeSpy));
            Assert.Equal(new[] { "Graphics test 1", "Graphics test 2", "CPU test" }, s.Select(x => x.Name));
            Assert.Equal(42, s[0].From);
            Assert.Equal(102, s[0].To);
            Assert.Equal(112, s[1].From);
            Assert.Equal(183, s[2].From);
            Assert.Equal(213, s[2].To);
        }

        [Fact]
        public void NamesFollowTheOrderOfTheTests()
        {
            Assert.Equal("Demo, Graphics test 1, Graphics test 2, CPU test", Names(Run("3DMarkTimeSpy", TimeSpyDemo)));
            Assert.Equal("Graphics test 1, Graphics test 2, CPU test, Combined test", Names(Run("3DMarkICFWorkload", Plan('L', 9, 'G', 35, 'L', 9, 'G', 35, 'L', 9, 'C', 30, 'L', 9, 'B', 20))));
            Assert.Equal("Graphics test", Names(Run("3DMarkSteelNomad", Plan('L', 9, 'G', 62))));
            Assert.Equal("Demo, Graphics test", Names(Run("3DMarkPortRoyal", Plan('L', 9, 'G', 90, 'L', 9, 'G', 62))));
            // The stress test: one test over and over. Another program: numbered parts, no 3DMark names.
            Assert.Equal("Loop 1, Loop 2, Loop 3, Loop 4, Loop 5", Names(Run("3DMarkTimeSpy", Enumerable.Range(0, 5).SelectMany(i => Plan('L', 9, 'G', 60)).ToArray())));
            Assert.Equal("Graphics part 1, Graphics part 2, CPU part", Names(Run("Superposition", TimeSpy)));
        }

        [Fact]
        public void PowerAloneFindsTheTestsWithoutLoadSensors()
        {
            Assert.Equal("Graphics test 1, Graphics test 2, CPU test", Names(Run("3DMarkTimeSpy", TimeSpy, load: false)));
        }

        [Fact]
        public void AWeakGpuThatIsBusyInTheCpuTestStillLeavesACpuTest()
        {
            // The GPU at 97 % in every test, the CPU at 98 % only in the last.
            Assert.Equal("Graphics test 1, Graphics test 2, CPU test", Names(Run("3DMarkTimeSpy", Plan('L', 9, 'G', 60, 'L', 9, 'G', 60, 'L', 9, 'B', 30))));
            // Two graphics tests with a busy CPU are not turned into a CPU test.
            Assert.Equal("Graphics test 1, Graphics test 2", Names(Run("3DMarkTimeSpy", Plan('L', 9, 'G', 60, 'L', 9, 'G', 60), cpuInGraphics: 90)));
        }

        [Fact]
        public void ASceneCutDoesNotSplitATestAndAGapInTheDataDoesNotEither()
        {
            var rec = Run("3DMarkTimeSpy", Plan('L', 9, 'G', 30, 'L', 2, 'G', 30, 'L', 9, 'G', 60, 'L', 9, 'C', 30));
            for (int i = 60; i < 64; i++) foreach (var s in rec.Series) s.Values[i] = float.NaN;
            Assert.Equal("Graphics test 1, Graphics test 2, CPU test", Names(rec));
        }

        [Fact]
        public void ANewProcessForEachTestIsStillOneRun()
        {
            var rec = Run("3DMarkTimeSpy", TimeSpy);
            // The first graphics test's process ends (107) and the next one starts (109).
            rec.Markers.Insert(1, new Marker { T = 107, Text = "end: 3DMark", Kind = MarkerKind.End });
            rec.Markers.Insert(2, new Marker { T = 109, Text = "start: 3DMark (3DMarkTimeSpy)", Kind = MarkerKind.Start });
            Assert.Equal("Graphics test 1, Graphics test 2, CPU test", Names(rec));
        }

        [Fact]
        public void NothingIsFoundWithoutABenchmarkOrSensors()
        {
            Assert.Empty(Segments.Find(null));
            Assert.Empty(Segments.Find(new Recording()));
            var none = Run("3DMarkTimeSpy", TimeSpy);
            none.Markers.Clear();
            Assert.Empty(Segments.Find(none));
            var idle = Run("3DMarkTimeSpy", Plan('L', 100));
            Assert.Empty(Segments.Find(idle));
            var bare = new Recording();
            for (int i = 0; i < 100; i++) bare.T.Add(i);
            Mark(bare, 10, "start: 3DMark");
            Assert.Empty(Segments.Find(bare));
        }

        [Fact]
        public void ADemoOnlyOneRunHasIsLeftOutOfTheMatch()
        {
            var with = Segments.Find(Run("3DMarkTimeSpy", TimeSpyDemo));
            var without = Segments.Find(Run("3DMarkTimeSpy", TimeSpySlowDisk));
            Assert.Equal(new[] { -1, 0, 1, 2 }, Segments.Match(with, without));
            Assert.Equal(new[] { 1, 2, 3 }, Segments.Match(without, with));
            Assert.Equal(new[] { -1, -1, -1 }, Segments.Match(without, new List<Segment>()));
        }

        [Fact]
        public void TheSummaryComparesTheSameTests()
        {
            var old = Culture("en-US");
            try
            {
                var c = SegmentComparison.Of(new[]
                {
                    new SegmentInput { Letter = "A", Rec = Run("3DMarkTimeSpy", TimeSpy), Score = 18000, ScoreUnit = "points" },
                    new SegmentInput { Letter = "B", Rec = Run("3DMarkTimeSpy", TimeSpySlowDisk, fps: 104, gpuClock: 2590, gpuTemp: 65), Score = 18540, ScoreUnit = "points" },
                    new SegmentInput { Letter = "C", Rec = Run("3DMarkSteelNomad", Plan('L', 9, 'G', 62)) },
                });
                Assert.Equal(2, c.Runs.Count);
                Assert.Equal("C", c.Skipped.Single().Letter);
                Assert.Equal(3, c.Rows.Count);
                Assert.Equal("", c.Rows[0].Findings[0]);
                Assert.Equal("4.0 % faster (104.0 against 100.0 FPS), GPU clock 90 MHz higher, GPU 5 °C cooler", c.Rows[0].Findings[1]);
                Assert.EndsWith(" FPS), no clear difference in CPU clock, temperature or power", c.Rows[2].Findings[1]);
                Assert.StartsWith("B scored 3.0 % higher than A (" + Scores.Format(18540) + " against " + Scores.Format(18000) + " points). The largest difference between A and B is in ", c.Headlines.Single());
                // Lined up at graphics test 2: 30 + 12 + 60 + 10 = 112 s in A, 30 + 25 + 60 + 18 = 133 s in B.
                Assert.Equal(-21, c.OffsetAt(1, 1, 30, 0, 30));
                Assert.Contains("| Graphics test 1 | B | 1 m 0 s | 104.0 |", c.Table().ToMarkdown());
            }
            finally { System.Globalization.CultureInfo.CurrentCulture = old; }
        }

        [Fact]
        public void TheReportHasTheTestsAndEscapesThem()
        {
            var runs = new[] { new SegmentInput { Letter = "A", Rec = Run("3DMarkTimeSpy", TimeSpy) }, new SegmentInput { Letter = "<b>", Rec = Run("3DMarkTimeSpy", TimeSpy) } };
            var m = new ReportModel();
            Assert.DoesNotContain("Test by test", Report.Html(m));
            m.Tests = SegmentComparison.Of(runs);
            string html = Report.Html(m);
            Assert.Contains("<h2>Test by test</h2>", html);
            Assert.Contains("<td>Graphics test 2</td><td>A</td>", html);
            Assert.DoesNotContain("<b>", html);
        }

        static System.Globalization.CultureInfo Culture(string name)
        {
            var old = System.Globalization.CultureInfo.CurrentCulture;
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(name);
            return old;
        }

        [Fact]
        public void EqualRunsSaySoAndAMissingTestIsNamed()
        {
            var a = new SegmentInput { Letter = "A", Rec = Run("3DMarkTimeSpy", TimeSpyDemo) };
            var b = new SegmentInput { Letter = "B", Rec = Run("3DMarkTimeSpy", TimeSpy) };
            var c = SegmentComparison.Of(new[] { a, b });
            Assert.Equal("not found in this run", c.Rows[0].Findings[1]);
            Assert.True(double.IsNaN(c.OffsetAt(0, 1, 0, 0, 0)));
            Assert.StartsWith("the same speed (within 1 %), no clear difference", c.Rows[1].Findings[1]);
            Assert.Equal("B ran as fast as A in every test, within 1 %.", c.Headlines.Single());
        }

        [Fact]
        public void RunsAreTheSameTestByTheirProgram()
        {
            var ts = Run("3DMarkTimeSpy", TimeSpy);
            Assert.True(Segments.SameTest(ts, Run("3dmarktimespy", TimeSpy)));
            Assert.False(Segments.SameTest(ts, Run("3DMarkFireStrike", TimeSpy)));
            // An average of runs names no program: the benchmark's name decides.
            Assert.True(Segments.SameTest(ts, Run(null, TimeSpy)));
            Assert.False(Segments.SameTest(new Recording(), new Recording()));
            Assert.False(SegmentComparison.Of(new SegmentInput[0]).Any);
            Assert.False(SegmentComparison.Of(new[] { new SegmentInput { Rec = new Recording() } }).Any);
        }
    }
}
