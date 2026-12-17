using System;
using System.Diagnostics;
using System.Globalization;
using MetricLens.Data;
using Xunit;
using Xunit.Abstractions;

namespace MetricLens.Tests
{
    // PERF lines for the analysis added to the Compare page: limit bands of a day and the range table with percentiles.
    public class AnalysisPerformanceTests
    {
        readonly ITestOutputHelper _out;
        public AnalysisPerformanceTests(ITestOutputHelper output) { _out = output; }

        // A day at one sample a second: 150 sensors, every fifth a CPU temperature, every seventh a GPU one.
        static Recording Day(int samples, int series)
        {
            var rnd = new Random(11);
            var rec = new Recording();
            for (int c = 0; c < series; c++)
            {
                bool cpu = c % 5 == 0, gpu = !cpu && c % 7 == 0;
                rec.AddSeries(new SeriesInfo
                {
                    Id = cpu ? "/intelcpu/0/temperature/" + c : gpu ? "/gpu-nvidia/0/temperature/" + c : "/lpc/0/voltage/" + c,
                    Name = "Sensor " + c, Type = cpu || gpu ? "Temperature" : "Voltage", Unit = cpu || gpu ? "°C" : "V"
                });
            }
            for (int i = 0; i < samples; i++)
            {
                rec.T.Add(i);
                for (int c = 0; c < series; c++)
                    rec.Series[c].Values.Add(rnd.Next(40) == 0 ? float.NaN : 40 + (float)rnd.NextDouble() * 60);
            }
            return rec;
        }

        [Fact]
        public void LimitBandsAndRangeTableAreQuickForADay()
        {
            const int samples = 24 * 3600, series = 150;
            var rec = Day(samples, series);
            var sw = Stopwatch.StartNew();
            var limits = Limits.Of(rec, new LimitSettings());
            sw.Stop();
            _out.WriteLine(string.Format(CultureInfo.InvariantCulture, "PERF limit bands of {0} sensors x {1} samples: {2:0.0} ms ({3} bands)", series, samples, sw.Elapsed.TotalMilliseconds, limits.Bands.Count));
            Assert.True(limits.Any);

            var calc = new RangeStatsCalculator();
            calc.Of(rec, rec.Series[0], 0, 100, 95);
            double check = 0;
            sw.Restart();
            foreach (var s in rec.Series) { var st = calc.Of(rec, s, 0, rec.Duration, 95); check += st.P99 + st.Above; }
            sw.Stop();
            _out.WriteLine(string.Format(CultureInfo.InvariantCulture, "PERF Min/P1/Avg/P99/Max/above of {0} sensors x {1} samples: {2:0.0} ms", series, samples, sw.Elapsed.TotalMilliseconds));
            Assert.False(double.IsNaN(check));
            Assert.True(sw.ElapsedMilliseconds < 10000);
        }
    }
}
