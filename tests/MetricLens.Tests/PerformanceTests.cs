using System;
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
