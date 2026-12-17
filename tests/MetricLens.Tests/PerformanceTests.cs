using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using MetricLens.Data;
using Xunit;
using Xunit.Abstractions;

namespace MetricLens.Tests
{
    // Times for loading a large recording, so a slower reader shows up in the test log (and fails far beyond any normal
    // machine). The bounds are generous on purpose: CI runners are slow and shared.
    public class PerformanceTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "metriclens-perf-" + Guid.NewGuid().ToString("N"));
        readonly ITestOutputHelper _out;

        public PerformanceTests(ITestOutputHelper output) { _out = output; Directory.CreateDirectory(_dir); }
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        // A MetricLens session as the collector writes it: hours at one sample a second, `columns` sensors, a few gaps,
        // a benchmark start and end, the end line.
        internal static string MakeSession(string path, int seconds, int columns)
        {
            var inv = CultureInfo.InvariantCulture;
            var rnd = new Random(7);
            using (var w = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 16))
            {
                w.NewLine = "\r\n";
                w.WriteLine("sep=,");
                w.WriteLine("# " + RecordingWriter.Magic + ",1");
                w.WriteLine("# kind,session");
                w.WriteLine("# started,2026-12-14T08:00:00.000+01:00");
                var head = new StringBuilder("time,event");
                for (int c = 0; c < columns; c++)
                {
                    string type = c % 3 == 0 ? "Temperature" : c % 3 == 1 ? "Power" : "Clock";
                    string unit = c % 3 == 0 ? "°C" : c % 3 == 1 ? "W" : "MHz";
                    w.WriteLine("# series," + (c + 2) + ",/hw/" + (c / 10) + "/" + type.ToLowerInvariant() + "/" + c + ",HW " + (c / 10) + "," + type + "," + unit + ",Sensor " + c);
                    head.Append(",HW ").Append(c / 10).Append(" / Sensor ").Append(c).Append(" [").Append(unit).Append(']');
                }
                w.WriteLine(head.ToString());
                var t0 = new DateTime(2026, 12, 14, 8, 0, 0, 123);
                var line = new StringBuilder(columns * 8 + 32);
                for (int s = 0; s < seconds; s++)
                {
                    var t = t0.AddSeconds(s);
                    if (s == seconds / 3) w.WriteLine(t.ToString(RecordingWriter.TimeFormat, inv) + ",start: 3DMark (3DMarkTimeSpy)" + new string(',', columns));
                    if (s == seconds / 3 * 2) w.WriteLine(t.ToString(RecordingWriter.TimeFormat, inv) + ",end: 3DMark" + new string(',', columns));
                    line.Clear();
                    line.Append(t.ToString(RecordingWriter.TimeFormat, inv)).Append(',');
                    for (int c = 0; c < columns; c++)
                    {
                        line.Append(',');
                        if (c % 37 == 5 && s % 11 == 0) continue; // a sensor without a reading now and then
                        float v = c % 3 == 0 ? 40 + (float)rnd.NextDouble() * 50 : c % 3 == 1 ? (float)rnd.NextDouble() * 200 : 800 + rnd.Next(4500);
                        line.Append(v.ToString("0.###", inv));
                    }
                    w.WriteLine(line.ToString());
                }
                w.WriteLine("# end,clean");
            }
            return path;
        }

        // The reader's own number parsing must give exactly what float.TryParse gives, or refuse.
        [Fact]
        public void FastFloatMatchesTryParse()
        {
            var inv = CultureInfo.InvariantCulture;
            var rnd = new Random(3);
            var texts = new System.Collections.Generic.List<string>
            {
                "0", "-0", "1", "-1", "0.1", "0.2", "0.3", ".5", "5.", "-.5", "16777215", "16777216", "99999999", "0.001", "1234.567",
                "-273.15", "3.4028235", "0.333", "12345.678", "1e3", "1,5", "+1", "", "-", ".", "1.2.3", "NaN", "00012.500", "9.999999"
            };
            for (int k = 0; k < 200000; k++)
            {
                float v = (float)((rnd.NextDouble() - 0.3) * Math.Pow(10, rnd.Next(-3, 7)));
                texts.Add(v.ToString("0.###", inv));
                texts.Add(v.ToString(inv));
                texts.Add((rnd.Next(100000000) / Math.Pow(10, rnd.Next(0, 9))).ToString("0.########", inv));
            }
            foreach (var t in texts)
            {
                float fast;
                if (!RecordingReader.FastFloat(t.AsSpan(), out fast)) continue;
                float slow;
                Assert.True(float.TryParse(t, NumberStyles.Float, inv, out slow), t);
                Assert.True(BitConverter.SingleToInt32Bits(fast) == BitConverter.SingleToInt32Bits(slow), t + ": " + fast.ToString("R", inv) + " vs " + slow.ToString("R", inv));
            }
            float x;
            Assert.True(RecordingReader.FastFloat("45.125".AsSpan(), out x));
            Assert.False(RecordingReader.FastFloat("1e3".AsSpan(), out x));
        }

        [Fact]
        public void FastTimeMatchesTryParseExact()
        {
            var inv = CultureInfo.InvariantCulture;
            foreach (var t in new[] { "2026-12-14 13:45:10.123", "2024-02-29 00:00:00.000", "2026-12-31 23:59:59.999", "0001-01-01 00:00:00.000" })
            {
                DateTime fast, slow;
                Assert.True(RecordingReader.FastTime(t.AsSpan(), out fast), t);
                Assert.True(DateTime.TryParseExact(t, RecordingWriter.TimeFormat, inv, DateTimeStyles.None, out slow), t);
                Assert.Equal(slow, fast);
                Assert.Equal(slow.Kind, fast.Kind);
            }
            DateTime d;
            foreach (var t in new[] { "2026-02-29 00:00:00.000", "2026-13-01 00:00:00.000", "2026-12-14 24:00:00.000", "2026-12-14 13:45:10", "2026-12-14T13:45:10.123", "2026-12-14 13:-5:10.123", "0000-01-01 00:00:00.000" })
                Assert.False(RecordingReader.FastTime(t.AsSpan(), out d), t);
        }

        // The chart's line building before LineDecimator (Chart.BuildLine), point for point, as the reference.
        static List<LinePoint> OldLine(Recording rec, SeriesData data, int i0, int i1, double gap, double anchor, double offset, double xMin, double xMax, double left, double pw)
        {
            var pts = new List<LinePoint>();
            Func<double, double> X = t => left + (t - anchor + offset - xMin) / (xMax - xMin) * pw;
            bool dense = i1 - i0 > pw * 2;
            var T = rec.T;
            var V = data.Values;
            bool open = false;
            double prev = double.NaN;
            int lastCol = int.MinValue;
            double cMin = 0, cMax = 0, cMinT = 0, cMaxT = 0;
            Action<double, double, bool> add = (x, v, begin) => pts.Add(new LinePoint { X = x, V = v, Begin = begin });
            Action flush = () =>
            {
                if (lastCol == int.MinValue) return;
                if (cMinT <= cMaxT) add(X(cMinT), cMin, !open); else add(X(cMaxT), cMax, !open);
                open = true;
                if (cMin != cMax) { if (cMinT <= cMaxT) add(X(cMaxT), cMax, false); else add(X(cMinT), cMin, false); }
            };
            for (int i = i0; i <= i1 && i < V.Count; i++)
            {
                double v = V[i];
                double t = T[i];
                bool broken = double.IsNaN(v) || (!double.IsNaN(prev) && t - prev > gap);
                if (broken)
                {
                    if (dense) flush();
                    lastCol = int.MinValue;
                    open = false;
                    if (double.IsNaN(v)) { prev = double.NaN; continue; }
                }
                prev = t;
                if (!dense) { add(X(t), v, !open); open = true; continue; }
                int col = (int)X(t);
                if (col != lastCol)
                {
                    flush();
                    lastCol = col;
                    cMin = cMax = v;
                    cMinT = cMaxT = t;
                }
                else
                {
                    if (v < cMin) { cMin = v; cMinT = t; }
                    if (v > cMax) { cMax = v; cMaxT = t; }
                }
            }
            if (dense) flush();
            return pts;
        }

        static Recording Noisy(int samples, int series, int seed)
        {
            var rnd = new Random(seed);
            var rec = new Recording();
            for (int c = 0; c < series; c++) rec.AddSeries(new SeriesInfo { Id = "s" + c });
            double t = 0;
            for (int i = 0; i < samples; i++)
            {
                rec.T.Add(t);
                // Mostly one second; now and then the same time again, or a gap of a minute.
                int r = rnd.Next(100);
                t += r < 3 ? 0 : r < 5 ? 60 : 1;
                for (int c = 0; c < series; c++)
                    rec.Series[c].Values.Add(rnd.Next(40) == 0 ? float.NaN : (float)Math.Round(rnd.NextDouble() * 100, rnd.Next(3)));
            }
            return rec;
        }

        [Fact]
        public void LineDecimatorDrawsTheSamePointsAsBefore()
        {
            var dec = new LineDecimator();
            var pts = new List<LinePoint>();
            foreach (int samples in new[] { 0, 1, 2, 50, 1500, 20000 })
            {
                var rec = Noisy(samples, 4, samples);
                foreach (double pw in new[] { 300.0, 1234.5 })
                    foreach (var w in new[] { Tuple.Create(0.0, 0.0, -10.0, rec.Duration + 10), Tuple.Create(100.0, -3.5, 50.0, 900.0), Tuple.Create(7.0, 2.0, 1000.0, 1000.0 + rec.Duration / 3) })
                    {
                        double anchor = w.Item1, offset = w.Item2, xMin = w.Item3, xMax = Math.Max(w.Item4, xMin + 2);
                        int i0 = Math.Max(0, rec.LowerBound(xMin + anchor - offset) - 1);
                        int i1 = Math.Min(rec.Count - 1, rec.LowerBound(xMax + anchor - offset));
                        if (i1 < i0) continue;
                        dec.Prepare(rec, i0, i1, 5, anchor, offset, xMin, xMax, 56, pw);
                        foreach (var s in rec.Series)
                        {
                            var want = OldLine(rec, s, i0, i1, 5, anchor, offset, xMin, xMax, 56, pw);
                            dec.Build(s.Values, pts);
                            Assert.Equal(want.Count, pts.Count);
                            for (int k = 0; k < want.Count; k++)
                            {
                                Assert.Equal(want[k].X, pts[k].X);
                                Assert.Equal(want[k].V, pts[k].V);
                                Assert.Equal(want[k].Begin, pts[k].Begin);
                            }
                        }
                    }
            }
        }

        // A graph of 30 sensors over a whole day at one sample a second, 1200 pixels wide: what every zoom step, move and
        // live second costs per graph.
        [Fact]
        public void LineDecimatorIsQuickForADay()
        {
            const int samples = 24 * 3600, series = 30;
            var rec = Noisy(samples, series, 1);
            double xMax = rec.Duration;
            var dec = new LineDecimator();
            var pts = new List<LinePoint>();
            // Warm-up for both, so the times are not the JIT's.
            OldLine(rec, rec.Series[0], 0, 1000, 5, 0, 0, 0, 1000, 56, 1200);
            dec.Prepare(rec, 0, 1000, 5, 0, 0, 0, 1000, 56, 1200);
            dec.Build(rec.Series[0].Values, pts);

            var old = Stopwatch.StartNew();
            int oldPoints = 0;
            foreach (var s in rec.Series) oldPoints += OldLine(rec, s, 0, samples - 1, 5, 0, 0, 0, xMax, 56, 1200).Count;
            old.Stop();
            var now = Stopwatch.StartNew();
            int newPoints = 0;
            dec.Prepare(rec, 0, samples - 1, 5, 0, 0, 0, xMax, 56, 1200);
            foreach (var s in rec.Series) { dec.Build(s.Values, pts); newPoints += pts.Count; }
            now.Stop();
            _out.WriteLine(string.Format(CultureInfo.InvariantCulture, "PERF lines of {0} sensors x {1} samples into 1200 px: before {2:0.0} ms, now {3:0.0} ms ({4} points)",
                series, samples, old.Elapsed.TotalMilliseconds, now.Elapsed.TotalMilliseconds, newPoints));
            Assert.Equal(oldPoints, newPoints);
            Assert.True(now.ElapsedMilliseconds < 5000, "Lines took " + now.ElapsedMilliseconds + " ms");
        }

        // The Visible range table works out Min/Avg/Max of every sensor of every run at each zoom step.
        [Fact]
        public void RangeStatisticsAreQuickForADay()
        {
            const int samples = 24 * 3600, series = 150;
            var rec = Noisy(samples, series, 2);
            SeriesStats.Of(rec, rec.Series[0], 0, 100);
            double check = 0;
            var sw = Stopwatch.StartNew();
            foreach (var s in rec.Series) { var st = SeriesStats.Of(rec, s, 0, rec.Duration); check += st.Avg; }
            sw.Stop();
            _out.WriteLine(string.Format(CultureInfo.InvariantCulture, "PERF Min/Avg/Max of {0} sensors x {1} samples: {2:0.0} ms", series, samples, sw.Elapsed.TotalMilliseconds));
            Assert.False(double.IsNaN(check));
            // The same numbers as a plain loop.
            var one = rec.Series[3];
            var got = SeriesStats.Of(rec, one, 100, 5000);
            int i0 = rec.LowerBound(100), i1 = rec.LowerBound(5000);
            if (i1 < rec.Count && rec.T[i1] <= 5000) i1++;
            double sum = 0, lo = double.MaxValue, hi = double.MinValue;
            int n = 0;
            for (int i = i0; i < i1; i++) { float v = one.Values[i]; if (float.IsNaN(v)) continue; sum += v; lo = Math.Min(lo, v); hi = Math.Max(hi, v); n++; }
            Assert.Equal(n, got.Count);
            Assert.Equal(lo, got.Min);
            Assert.Equal(hi, got.Max);
            Assert.Equal(sum / n, got.Avg);
            Assert.True(sw.ElapsedMilliseconds < 5000);
        }

        [Fact]
        public void LoadsADayOfOneSecondSamplesQuickly()
        {
            const int seconds = 24 * 3600, columns = 150;
            var gen = Stopwatch.StartNew();
            string p = MakeSession(Path.Combine(_dir, "day.csv"), seconds, columns);
            gen.Stop();
            long bytes = new FileInfo(p).Length;

            // A warm-up on a small file first, so the time below is the reader's and not the JIT's.
            RecordingReader.Load(MakeSession(Path.Combine(_dir, "small.csv"), 600, columns));

            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            var sw = Stopwatch.StartNew();
            var rec = RecordingReader.Load(p);
            sw.Stop();
            long alloc = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

            _out.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "PERF load {0:0.0} MB ({1} rows x {2} sensors): {3} ms, {4:0} MB allocated (file written in {5} ms)",
                bytes / 1048576.0, seconds, columns, sw.ElapsedMilliseconds, alloc / 1048576.0, gen.ElapsedMilliseconds));

            Assert.Equal(seconds, rec.Count);
            Assert.Equal(columns, rec.Series.Count);
            Assert.Equal(2, rec.Markers.Count);
            Assert.True(rec.HasEnd);
            Assert.Equal(seconds - 1, rec.Duration, 3);
            Assert.True(float.IsNaN(rec.Series[5].Values[0]));
            Assert.False(float.IsNaN(rec.Series[5].Values[1]));
            // Far beyond any normal machine (a few seconds at most): a test that fails here found a real slowdown.
            Assert.True(sw.ElapsedMilliseconds < 30000, "Loading took " + sw.ElapsedMilliseconds + " ms");
        }
    }
}
