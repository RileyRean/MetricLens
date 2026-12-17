using System.Collections.Generic;
using MetricLens.Data;
using Xunit;

namespace MetricLens.Tests
{
    public class LineDecimatorGuardTests
    {
        static Recording Rec(int samples)
        {
            var rec = new Recording();
            var s = rec.AddSeries(new SeriesInfo { Id = "s" });
            for (int i = 0; i < samples; i++) { rec.T.Add(i); s.Values.Add(i % 7); }
            return rec;
        }

        [Theory]
        [InlineData(10.0, 10.0)]              // no time span
        [InlineData(20.0, 10.0)]              // backwards
        [InlineData(double.NaN, 10.0)]
        [InlineData(0.0, double.PositiveInfinity)]
        [InlineData(double.NegativeInfinity, 10.0)]
        public void BrokenWindowDrawsNothing(double xMin, double xMax)
        {
            var rec = Rec(5000);
            var dec = new LineDecimator();
            var pts = new List<LinePoint>();
            dec.Prepare(rec, 0, rec.Count - 1, 5, 0, 0, xMin, xMax, 56, 300);
            dec.Build(rec.Series[0].Values, pts);
            Assert.Empty(pts);
        }

        [Fact]
        public void TinySpanLeavesOutSamplesWhoseXDoesNotFit()
        {
            var rec = Rec(5000);
            var dec = new LineDecimator();
            var pts = new List<LinePoint>();
            // A span so small that every x but the one at xMin is ±infinity.
            dec.Prepare(rec, 0, rec.Count - 1, 5, 0, 0, 0, 1e-320, 56, 300);
            Assert.True(dec.Dense);
            dec.Build(rec.Series[0].Values, pts);
            foreach (var p in pts) Assert.True(double.IsFinite(p.X), p.X.ToString());
            Assert.Single(pts);
            Assert.True(pts[0].Begin);

            // The same in the sparse path (fewer samples than two per pixel).
            dec.Prepare(rec, 0, 10, 5, 0, 0, 0, 1e-320, 56, 300);
            Assert.False(dec.Dense);
            dec.Build(rec.Series[0].Values, pts);
            Assert.Single(pts);
            Assert.Equal(56, pts[0].X);
        }
    }
}
