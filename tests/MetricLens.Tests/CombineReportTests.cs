using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MetricLens.Data;
using Xunit;

namespace MetricLens.Tests
{
    // Aggregates of repeated runs, the report's HTML and custom sensor expressions.
    public class CombineReportTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "metriclens-analysis-" + Guid.NewGuid().ToString("N"));

        public CombineReportTests() { Directory.CreateDirectory(_dir); }
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        const string Temp = "/intelcpu/0/temperature/0", Clock = "/intelcpu/0/clock/1", Power = "/intelcpu/0/power/0", GpuPower = "/gpu-nvidia/0/power/0";

        // A run with `pre` seconds before its benchmark start, then `len` seconds of benchmark; value(t from start) per series.
        static Recording Run(double pre, double len, double step, Func<double, double> temp, Func<double, double> clock = null, string name = "run")
        {
            var r = new Recording { Name = name, Kind = "capture", Format = "MetricLens", Start = new DateTime(2026, 12, 1, 12, 0, 0) };
            var t = new SeriesData { Info = new SeriesInfo { Id = Temp, Name = "CPU Package", Hardware = "Intel CPU", Type = "Temperature", Unit = "°C" } };
            var c = new SeriesData { Info = new SeriesInfo { Id = Clock, Name = "Core (Average)", Hardware = "Intel CPU", Type = "Clock", Unit = "MHz" } };
            r.Series.Add(t); r.ById[Temp] = t;
            r.Series.Add(c); r.ById[Clock] = c;
            int n = (int)Math.Round((pre + len) / step) + 1;
            for (int i = 0; i < n; i++)
            {
                double time = i * step;
                r.T.Add(time);
                t.Values.Add((float)temp(time - pre));
                c.Values.Add((float)(clock != null ? clock(time - pre) : 4000));
            }
            r.Markers.Add(new Marker { T = pre, Text = "start: Cinebench R23 (Cinebench)", Kind = MarkerKind.Start });
            r.Markers.Add(new Marker { T = pre + len, Text = "end: Cinebench R23", Kind = MarkerKind.End });
            return r;
        }

        static AggregateInput In(Recording r, double? score = null) { return new AggregateInput { Rec = r, Score = score, Name = r.Name }; }

        [Fact]
        public void AggregateAlignsOnTheBenchmarkStartAndAverages()
        {
            // Same shape (value = seconds since the start), different pre-rolls: aligned they are equal at every time.
            var a = Run(10, 60, 1, x => 50 + x, name: "a");
            var b = Run(25, 60, 1, x => 50 + x, name: "b");
            var c = Run(5, 60, 1, x => 56 + x, name: "c");
            var res = Aggregate.Build(new[] { In(a), In(b), In(c) });
            var avg = res.Average;
            Assert.Equal("Average of 3 runs", avg.Name);
            Assert.Equal(Aggregate.Kind, avg.Kind);
            Assert.Equal("3", avg.Meta["aggregate"]);
            Assert.Equal(1, res.Step, 6);
            // Half of the runs (2 of 3) cover from -10 s: the grid starts there, so the start marker is at 10 s.
            var start = avg.Markers.Single(m => m.Kind == MarkerKind.Start);
            Assert.Equal(10, start.T, 6);
            Assert.Equal(70, avg.Markers.Single(m => m.Kind == MarkerKind.End).T, 6);
            int i = avg.LowerBound(start.T + 30);
            // (80 + 80 + 86) / 3 at 30 s into the benchmark
            Assert.Equal((80 + 80 + 86) / 3.0, avg.Get(Temp).Values[i], 3);
            Assert.Equal(80, res.Min.Get(Temp).Values[i], 3);
            Assert.Equal(86, res.Max.Get(Temp).Values[i], 3);
        }

        [Fact]
        public void AggregateResamplesOntoTheTypicalStepAndIgnoresGaps()
        {
            var a = Run(0, 20, 1, x => 10);
            var b = Run(0, 20, 0.5, x => 20);
            var c = Run(0, 20, 1, x => 30);
            c.Get(Temp).Values[5] = float.NaN;
            var res = Aggregate.Build(new[] { In(a), In(b), In(c) });
            Assert.Equal(1, res.Step, 6);
            var v = res.Average.Get(Temp).Values;
            Assert.Equal(20, v[3], 3);
            // At 5 s run c has no reading: the average of the others.
            Assert.Equal(15, v[5], 3);
        }

        [Fact]
        public void AggregateInterpolatesBetweenSamples()
        {
            // Samples every 2 s and one run every 1 s: the median step is 2 s with two runs at 2 s.
            var a = Run(0, 10, 2, x => x);
            var b = Run(0, 10, 2, x => x);
            var c = Run(1.5, 10, 1, x => x);
            var res = Aggregate.Build(new[] { In(a), In(b), In(c) });
            Assert.Equal(2, res.Step, 6);
            // Run c starts 1 s before its start marker: aligned, its samples fall at -1, 0, 1 ...; all agree with x.
            var avg = res.Average;
            int i = avg.LowerBound(avg.Markers[0].T + 4);
            Assert.Equal(4, avg.Get(Temp).Values[i], 3);
        }

        [Fact]
        public void LongRunsGetALargerStep()
        {
            var a = Run(0, 120000, 1, x => 1);
            var b = Run(0, 120000, 1, x => 3);
            var res = Aggregate.Build(new[] { In(a), In(b) });
            Assert.True(res.Average.Count <= Aggregate.MaxPoints + 1);
            Assert.Equal(120000.0 / Aggregate.MaxPoints, res.Step, 6);
            Assert.Equal(2, res.Average.Get(Temp).Values[1000], 3);
        }

        [Fact]
        public void OutliersByMetricAndScore()
        {
            var runs = new[]
            {
                In(Run(5, 60, 1, x => 80, x => 4000, "a"), 10000),
                In(Run(5, 60, 1, x => 81, x => 4010, "b"), 10100),
                In(Run(5, 60, 1, x => 80, x => 3990, "c"), 9950),
                In(Run(5, 60, 1, x => 80, x => 3400, "d"), 10050),
                In(Run(5, 60, 1, x => 80, x => 4000, "e"), 8000),
            };
            var res = Aggregate.Build(runs);
            Assert.False(res.Runs[0].Outlier);
            Assert.False(res.Runs[1].Outlier);
            Assert.False(res.Runs[2].Outlier);
            Assert.True(res.Runs[3].Outlier);
            Assert.Contains("CPU clock", res.Runs[3].Why);
            Assert.True(res.Runs[4].Outlier);
            Assert.Contains("score", res.Runs[4].Why);
            Assert.Equal((10000 + 10100 + 9950 + 10050 + 8000) / 5.0, res.Score.Value, 6);
        }

        [Fact]
        public void NoOutliersWithTwoRuns()
        {
            var res = Aggregate.Build(new[] { In(Run(5, 30, 1, x => 80, x => 4000)), In(Run(5, 30, 1, x => 80, x => 2000)) });
            Assert.All(res.Runs, r => Assert.False(r.Outlier));
        }

        [Fact]
        public void StabilityFromScoresElseClocks()
        {
            var scored = Aggregate.Build(new[] { In(Run(5, 30, 1, x => 80), 9800), In(Run(5, 30, 1, x => 80), 10000), In(Run(5, 30, 1, x => 80), 9900) });
            var s = scored.Stability[0];
            Assert.Equal("score", s.Key);
            Assert.Equal(98, s.Percent, 6);
            Assert.True(s.Passes);

            // One run without a score: no score figure, the CPU clock instead.
            var mixed = Aggregate.Build(new[] { In(Run(5, 30, 1, x => 80, x => 4000), 9800), In(Run(5, 30, 1, x => 80, x => 3800)) });
            Assert.DoesNotContain(mixed.Stability, f => f.Key == "score");
            var clock = mixed.Stability.Single(f => f.Key == "cpu.clock");
            Assert.Equal(95, clock.Percent, 3);
            Assert.False(clock.Passes);
        }

        [Fact]
        public void StabilityUsesFpsWhenEveryRunHasIt()
        {
            var runs = new List<AggregateInput>();
            foreach (var fps in new[] { 100.0, 99.0 })
            {
                var r = Run(5, 30, 1, x => 80);
                var f = new SeriesData { Info = new SeriesInfo { Id = Aggregate.FpsId, Name = "FPS", Type = "Value", Unit = "FPS" } };
                for (int i = 0; i < r.Count; i++) f.Values.Add((float)fps);
                r.Series.Add(f); r.ById[f.Info.Id] = f;
                runs.Add(In(r));
            }
            var res = Aggregate.Build(runs);
            Assert.Equal(99, res.Stability.Single(x => x.Key == "fps").Percent, 3);
        }

        [Fact]
        public void AggregateSavesAsRecordingWithMeta()
        {
            var a = Run(3, 20, 1, x => 50, name: "a");
            a.Path = Path.Combine(_dir, "a; first.csv");
            var b = Run(3, 20, 1, x => 60, name: "b");
            b.Path = Path.Combine(_dir, "b.csv");
            var res = Aggregate.Build(new[] { In(a), In(b) });
            string p = Path.Combine(_dir, "avg.csv");
            Aggregate.Save(res.Average, p);
            string text = File.ReadAllText(p);
            Assert.Contains("# kind,aggregate", text);
            Assert.Contains("# aggregate,2", text);
            Assert.Contains("# sources,\"a, first.csv; b.csv\"", text);
            Assert.Contains("# end,clean", text);
            var reader = new RecordingReader(p);
            reader.ReadMore(true);
            var rec = reader.Rec;
            Assert.Equal("aggregate", rec.Kind);
            Assert.Equal(res.Average.Count, rec.Count);
            Assert.Equal(55, rec.Get(Temp).Values[5], 3);
            Assert.Contains(rec.Markers, m => m.Kind == MarkerKind.Start);
            // Never over an existing file.
            Assert.ThrowsAny<IOException>(() => Aggregate.Save(res.Average, p));
        }

        // ---------- report ----------

        [Fact]
        public void ReportEscapesEveryText()
        {
            var r = Run(5, 30, 1, x => 80, name: "<script>alert('x')</script> & \"run\"");
            r.Get(Temp).Info.Name = "Pkg <b>bold</b>";
            var m = Report.Build(new[] { new ReportRunInput { Rec = r, Letter = "A", Label = "CO -20 <img src=x onerror=alert(1)>", Score = 1234.5, ScoreUnit = "pts\"><x" } },
                new[] { Temp }, double.NaN, double.NaN, id => "\"><script>");
            m.Title = "Report </title><script>bad()</script>";
            string html = Report.Html(m);
            Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<b>", html);
            Assert.Contains("&lt;script&gt;alert(&#39;x&#39;)&lt;/script&gt; &amp; &quot;run&quot;", html);
            Assert.Contains("CO -20 &lt;img src=x onerror=alert(1)&gt;", html);
            // A colour that is not #RRGGBB is replaced by the palette.
            Assert.Contains("stroke=\"" + Report.Palette[0] + "\"", html);
        }

        [Fact]
        public void ReportCsvHasOneColumnPerRunAndNoFormulas()
        {
            var a = Run(5, 60, 1, x => 70, name: "a");
            var b = Run(8, 60, 1, x => 72, name: "b");
            var m = Report.Build(new[]
            {
                new ReportRunInput { Rec = a, Letter = "A", Label = "=HYPERLINK(\"x\")", Score = 1234.5, ScoreUnit = "pts" },
                new ReportRunInput { Rec = b, Letter = "B" }
            }, new[] { Temp }, double.NaN, double.NaN, id => null);
            string csv = Report.Csv(m);
            var lines = csv.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            // The label starts after the letter, so it is no formula; a cell that would be one gets a '.
            Assert.StartsWith(",A · =HYPERLINK", lines[0].Replace("\"", ""));
            Assert.Contains(lines, l => l.StartsWith("Score,1234.5 pts,"));
            Assert.Contains(lines, l => l.Contains(" avg,70,72"));
            Assert.Contains(lines, l => l.Contains(" peak,70,72"));
            Assert.DoesNotContain(lines, l => l.StartsWith("="));
        }

        [Fact]
        public void ReportHtmlIsSelfContained()
        {
            var a = Run(5, 60, 1, x => 70 + x / 10, name: "a");
            var b = Run(8, 60, 1, x => 72 + x / 10, name: "b");
            b.Get(Temp).Values[20] = float.NaN;
            var m = Report.Build(new[]
            {
                new ReportRunInput { Rec = a, Letter = "A", Anchor = 5 },
                new ReportRunInput { Rec = b, Letter = "B", Anchor = 8 }
            }, new[] { Temp, Clock, "/missing/0" }, -5, 60, id => id == Temp ? "#E76624" : null);
            Assert.Equal(2, m.Runs.Count);
            Assert.Equal(2, m.Metrics.Count);
            Assert.Equal(2, m.Graphs.Count);
            // b has a gap: its line comes in two pieces.
            Assert.Single(m.Graphs[0].Lines[0]);
            Assert.Equal(2, m.Graphs[0].Lines[1].Count);
            Assert.Equal(72 + 3, m.Metrics[0].Avg[1], 0);
            string html = Report.Html(m);
            Assert.StartsWith("<!DOCTYPE html>", html);
            Assert.Contains("Content-Security-Policy", html);
            Assert.Equal(2, CountOf(html, "<div class=\"graph\">"));
            Assert.Contains("stroke=\"#E76624\"", html);
            Assert.Contains("stroke-dasharray", html);
            foreach (var bad in new[] { "<script", "http:", "https:", "src=", "href=", "url(", "@import", "<link", "<iframe", "<object" })
                Assert.DoesNotContain(bad, html, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("</html>\n", html);
        }

        static int CountOf(string s, string what)
        {
            int n = 0, i = 0;
            while ((i = s.IndexOf(what, i, StringComparison.Ordinal)) >= 0) { n++; i += what.Length; }
            return n;
        }

        [Fact]
        public void ReportLineKeepsPeaksWhenDecimated()
        {
            var r = Run(0, 10000, 1, x => x == 5000 ? 200 : 50);
            var m = Report.Build(new[] { new ReportRunInput { Rec = r, Letter = "A" } }, new[] { Temp }, double.NaN, double.NaN, null, 100);
            var pts = m.Graphs[0].Lines[0].SelectMany(p => p).ToList();
            Assert.True(pts.Count <= 2 * 102);
            Assert.Contains(pts, p => p.Y == 200);
        }

        [Fact]
        public void SafeColorOnlyAcceptsHex()
        {
            Assert.Equal("#338CED", Report.SafeColor("#338ced"));
            Assert.Equal("#338CED", Report.SafeColor("#FF338CED"));
            Assert.Null(Report.SafeColor("red"));
            Assert.Null(Report.SafeColor("#33\"><x"));
            Assert.Null(Report.SafeColor(null));
        }

        // ---------- custom sensors ----------

        static double Eval(string expr, params double[] inputs)
        {
            string err;
            var e = CustomExpression.Parse(expr, out err);
            Assert.True(e != null, err);
            return e.Eval(inputs);
        }

        [Fact]
        public void ExpressionsFollowPrecedenceAndParentheses()
        {
            Assert.Equal(7, Eval("{a} + {b} * {c}", 1, 2, 3));
            Assert.Equal(9, Eval("({a} + {b}) * {c}", 1, 2, 3));
            Assert.Equal(-1, Eval("{a} - {b}", 1, 2));
            Assert.Equal(2, Eval("{a} / {b}", 4, 2));
            Assert.Equal(1, Eval("{a} - {b} - {c}", 6, 3, 2));
            Assert.Equal(-3, Eval("-{a} - {b}", 1, 2));
            Assert.Equal(2.25, Eval("({a} + {b}) / 2 * 1.5e0 * {a}", 1, 2));
            Assert.Equal(4000, Eval("{/amdcpu/0/clock/1} / {/amdcpu/0/power/0} * 1e3", 4000, 1000));
            // The same id twice reads one input.
            string err;
            var e = CustomExpression.Parse("{x} * {x}", out err);
            Assert.Single(e.Refs);
            Assert.Equal(2, e.RefCount);
            Assert.Equal(9, e.Eval(new double[] { 3 }));
        }

        [Fact]
        public void ExpressionsGiveNaNForGapsAndDivisionByZero()
        {
            Assert.True(double.IsNaN(Eval("{a} + {b}", double.NaN, 2)));
            Assert.True(double.IsNaN(Eval("{a} / {b}", 1, 0)));
            Assert.True(double.IsNaN(Eval("{a} / ({b} - {b})", 1, 5)));
            Assert.True(double.IsNaN(Eval("{a} * {b}", 1e308, 1e308)));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("{a}")]
        [InlineData("{a} + 2")]
        [InlineData("{a} +")]
        [InlineData("{a} + {b")]
        [InlineData("{} + {b}")]
        [InlineData("({a} + {b}")]
        [InlineData("{a} + {b})")]
        [InlineData("{a} {b}")]
        [InlineData("{a} ^ {b}")]
        [InlineData("{a} + {b}; System.IO.File.Delete(\"x\")")]
        [InlineData("Math.Pow({a}, {b})")]
        [InlineData("{a} + {b} * 1..2")]
        [InlineData("{a} ** {b}")]
        [InlineData("{a} + {{b}}")]
        public void BadExpressionsAreRefused(string text)
        {
            string err;
            Assert.Null(CustomExpression.Parse(text, out err));
            Assert.False(string.IsNullOrEmpty(err));
        }

        [Fact]
        public void ExpressionLimits()
        {
            string err;
            Assert.Null(CustomExpression.Parse(new string('(', 40) + "{a}+{b}" + new string(')', 40), out err));
            Assert.Null(CustomExpression.Parse(string.Join("+", Enumerable.Range(0, 17).Select(i => "{s" + i + "}")), out err));
            Assert.Null(CustomExpression.Parse(new string('-', 50) + "{a}+{b}", out err));
            Assert.Null(CustomExpression.Parse("{a}+{b}" + new string(' ', 1000), out err));
            Assert.NotNull(CustomExpression.Parse(string.Join("+", Enumerable.Range(0, 16).Select(i => "{s" + i + "}")), out err));
        }

        [Fact]
        public void SlugsAndChecks()
        {
            Assert.Equal("cpu-gpu-power", CustomSensors.Slug("  CPU + GPU power "));
            Assert.Equal("clock-per-watt", CustomSensors.Slug("Clock per Watt"));
            Assert.Equal("sensor", CustomSensors.Slug("+++"));
            var a = new CustomSensorDef { Name = "CPU + GPU power", Unit = "W", Expression = "{" + Power + "} + {" + GpuPower + "}" };
            Assert.Equal("/derived/custom/cpu-gpu-power", a.Id);
            Assert.Null(CustomSensors.Check(a));
            var dup = new CustomSensorDef { Name = "cpu gpu power", Expression = a.Expression };
            Assert.NotNull(CustomSensors.Check(dup, new[] { a, dup }));
            Assert.NotNull(CustomSensors.Check(new CustomSensorDef { Name = "", Expression = a.Expression }));
            Assert.NotNull(CustomSensors.Check(new CustomSensorDef { Name = "x", Expression = "{/derived/custom/y} + {a}" }));
            Assert.NotNull(CustomSensors.Check(new CustomSensorDef { Name = "x\n", Expression = a.Expression }));
        }

        [Fact]
        public void CustomSensorsAreAddedComputedAndExtended()
        {
            var r = Run(0, 9, 1, x => 50, x => 4000);
            var p = new SeriesData { Info = new SeriesInfo { Id = Power, Name = "Package", Hardware = "Intel CPU", Type = "Power", Unit = "W" } };
            for (int i = 0; i < r.Count; i++) p.Values.Add(i == 3 ? float.NaN : i == 4 ? 0 : 100);
            r.Series.Add(p); r.ById[Power] = p;
            var defs = new List<CustomSensorDef>
            {
                new CustomSensorDef { Name = "Clock per watt", Unit = "MHz/W", Expression = "{" + Clock + "} / {" + Power + "}" },
                new CustomSensorDef { Name = "Missing input", Unit = "W", Expression = "{" + Power + "} + {" + GpuPower + "}" },
                new CustomSensorDef { Name = "Temp plus power", Unit = "W", Expression = "{" + Temp + "} + {" + Power + "}" },
                new CustomSensorDef { Name = "Broken", Expression = "{a} +" },
            };
            var set = CustomSensors.Apply(r, defs);
            Assert.Equal(2, set.Count);
            var cpw = r.Get("/derived/custom/clock-per-watt");
            Assert.NotNull(cpw);
            Assert.Equal("Custom", cpw.Info.Hardware);
            Assert.Equal(r.Count, cpw.Values.Count);
            Assert.Equal(40, cpw.Values[0], 3);
            Assert.True(float.IsNaN(cpw.Values[3]));
            Assert.True(float.IsNaN(cpw.Values[4]));
            Assert.Null(r.Get("/derived/custom/missing-input"));
            Assert.Equal("Power", r.Get("/derived/custom/temp-plus-power").Info.Type);

            // A live run gets more samples: Extend computes only those.
            r.T.Add(10);
            foreach (var s in new[] { r.Get(Temp), r.Get(Clock), p }) s.Values.Add(s == p ? 200 : s == r.Get(Clock) ? 3000 : 50);
            set.Extend();
            Assert.Equal(r.Count, cpw.Values.Count);
            Assert.Equal(15, cpw.Values[r.Count - 1], 3);

            // Applied again (the file already has the series): skipped, never renamed to "#2".
            var again = CustomSensors.Apply(r, defs);
            Assert.Equal(0, again.Count);
            Assert.DoesNotContain(r.Series, s => s.Info.Id.Contains("#"));

            set.Remove();
            Assert.Null(r.Get("/derived/custom/clock-per-watt"));
            Assert.DoesNotContain(r.Series, s => s.Info.Id.StartsWith(CustomSensorDef.IdPrefix));
        }
    }
}
