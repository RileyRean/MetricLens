using System;
using System.Collections.Generic;

namespace MetricLens.Data
{
    // Frame rate figures from frame times (ms per frame, as PresentMon reports them).
    //
    // Definitions (the ones CapFrameX uses for its "1% low" and "0.1% low"):
    //   - average FPS = frames / seconds = 1000 * N / (sum of all frame times in ms). Not the mean of 1000/ft per frame,
    //     which would weigh fast frames too much.
    //   - 1% low = 1000 / (average of the slowest 1% of the frame times): the frame times sorted from slow to fast, the
    //     first ceil(N * 1%) of them averaged (at least one frame), converted to FPS. 0.1% low the same with 0.1%.
    //   - percentiles are of the frame time (ms), with linear interpolation between the two nearest ranks ("P99 = 25 ms":
    //     99% of the frames took 25 ms or less). PercentileFps(99) = 1000 / P99, the "P1 FPS" of other tools.
    // Frame times that are not a positive finite number are left out.
    public sealed class FrameStats
    {
        public int Count;
        public double TotalMs;
        public double AvgFps = double.NaN, Low1 = double.NaN, Low01 = double.NaN;
        public double AvgMs = double.NaN, MaxMs = double.NaN, MinMs = double.NaN;
        // The frame times sorted from fast to slow (for percentiles, the histogram and the chart).
        public float[] Sorted = new float[0];

        public bool Ok { get { return Count > 0 && TotalMs > 0; } }

        public static FrameStats Of(IReadOnlyList<float> frameTimesMs)
        {
            var r = new FrameStats();
            if (frameTimesMs == null) return r;
            var list = new List<float>(frameTimesMs.Count);
            double total = 0;
            foreach (var f in frameTimesMs)
            {
                if (!(f > 0) || float.IsInfinity(f)) continue;
                list.Add(f);
                total += f;
            }
            if (list.Count == 0) return r;
            var sorted = list.ToArray();
            Array.Sort(sorted);
            r.Sorted = sorted;
            r.Count = sorted.Length;
            r.TotalMs = total;
            r.AvgMs = total / sorted.Length;
            r.AvgFps = 1000.0 * sorted.Length / total;
            r.MinMs = sorted[0];
            r.MaxMs = sorted[sorted.Length - 1];
            r.Low1 = LowFps(sorted, 0.01);
            r.Low01 = LowFps(sorted, 0.001);
            return r;
        }

        // 1000 / the average of the slowest share of the frames (sorted ascending, so the slowest are at the end).
        public static double LowFps(float[] sortedAscending, double share)
        {
            int n = sortedAscending.Length;
            if (n == 0) return double.NaN;
            int k = Math.Max(1, (int)Math.Ceiling(n * share - 1e-9));
            double sum = 0;
            for (int i = n - k; i < n; i++) sum += sortedAscending[i];
            return sum > 0 ? 1000.0 * k / sum : double.NaN;
        }

        // The frame time (ms) at a percentile from 0 to 100, linearly interpolated.
        public double Percentile(double p)
        {
            int n = Sorted.Length;
            if (n == 0 || double.IsNaN(p)) return double.NaN;
            p = Math.Max(0, Math.Min(100, p));
            double pos = p / 100.0 * (n - 1);
            int lo = (int)Math.Floor(pos);
            int hi = Math.Min(n - 1, lo + 1);
            double f = pos - lo;
            return Sorted[lo] + (Sorted[hi] - Sorted[lo]) * f;
        }

        // 1000 / Percentile(p) in FPS: PercentileFps(99) is the "P1" frame rate (99% of the frames were at least this fast).
        public double PercentileFps(double p)
        {
            double ms = Percentile(p);
            return ms > 0 ? 1000.0 / ms : double.NaN;
        }

        // Frame time counts in bins of binMs from 0 (the last bin also holds every slower frame), at most maxBins bins.
        public int[] Histogram(double binMs, int maxBins)
        {
            if (!(binMs > 0) || maxBins <= 0) return new int[0];
            int bins = Count == 0 ? 0 : Math.Min(maxBins, (int)Math.Floor(MaxMs / binMs) + 1);
            var h = new int[Math.Max(0, bins)];
            if (bins == 0) return h;
            foreach (var f in Sorted)
            {
                int b = (int)Math.Floor(f / binMs);
                if (b >= bins) b = bins - 1;
                h[b]++;
            }
            return h;
        }

        // The percentile curve for a chart: the frame time at `points` evenly spaced percentiles from 0 to 100.
        public double[] Curve(int points)
        {
            if (points < 2 || Count == 0) return new double[0];
            var c = new double[points];
            for (int i = 0; i < points; i++) c[i] = Percentile(100.0 * i / (points - 1));
            return c;
        }
    }
}
