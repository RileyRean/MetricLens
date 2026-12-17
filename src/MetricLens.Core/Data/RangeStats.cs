using System;

namespace MetricLens.Data
{
    // Statistics of one series over a time range for the Visible range table: Min, Avg, Max (SeriesStats), the 1st and
    // 99th percentile, and the time spent above a value.
    public struct RangeStats
    {
        public SeriesStats Basic;
        public double P1, P99;
        // Seconds above the threshold; NaN when no threshold was given.
        public double Above;

        public bool Ok { get { return Basic.Ok; } }
    }

    // Works out RangeStats with one value buffer that is kept between calls, so moving the window does not allocate.
    // Percentiles by selection (quickselect) on that buffer, not by sorting: the table asks for every shown sensor and
    // run whenever the window changes. Not thread-safe: one per user (the viewer's table).
    public sealed class RangeStatsCalculator
    {
        float[] _buf = new float[1024];

        public RangeStats Of(Recording rec, SeriesData s, double from, double to, double above = double.NaN)
        {
            var r = new RangeStats { Basic = new SeriesStats { Min = double.NaN, Max = double.NaN, Avg = double.NaN }, P1 = double.NaN, P99 = double.NaN, Above = double.NaN };
            if (rec == null || s == null || rec.Count == 0) return r;
            int i0 = rec.LowerBound(from);
            int i1 = rec.LowerBound(to);
            if (i1 < rec.Count && rec.T[i1] <= to) i1++;
            int end = Math.Min(i1, s.Values.Count);
            if (_buf.Length < end - i0) _buf = new float[Math.Max(end - i0, _buf.Length * 2)];
            int n = 0;
            double over = 0, step = rec.TypicalStep(), gap = Limits.GapLimit(rec);
            bool count = !double.IsNaN(above);
            double sum = 0, lo = double.MaxValue, hi = double.MinValue;
            for (int i = i0; i < end; i++)
            {
                float v = s.Values[i];
                if (float.IsNaN(v)) continue;
                _buf[n++] = v;
                sum += v;
                if (v < lo) lo = v;
                if (v > hi) hi = v;
                if (count && v > above)
                {
                    double a = rec.T[i], b = a + Limits.Span(rec, i, step, gap);
                    over += Math.Max(0, Math.Min(b, to) - Math.Max(a, from));
                }
            }
            if (count) r.Above = over;
            if (n == 0) return r;
            // The same numbers as SeriesStats.Of, from the same pass.
            r.Basic = new SeriesStats { Count = n, Min = lo, Max = hi, Avg = sum / n };
            int k99 = Rank(0.99, n), k1 = Rank(0.01, n);
            r.P99 = Select(_buf, 0, n - 1, k99);
            // Everything left of k99 is at most the 99th percentile now: the 1st is found among those.
            r.P1 = Select(_buf, 0, k99, k1);
            return r;
        }

        // Nearest-rank percentile: the smallest value with at least p of the values at or below it (0-based index).
        public static int Rank(double p, int n)
        {
            int k = (int)Math.Ceiling(p * n) - 1;
            return Math.Max(0, Math.Min(n - 1, k));
        }

        // The k-th smallest value of a[lo..hi] (k is an index into a), reordering that part (Hoare's quickselect with a
        // median of three pivot).
        public static float Select(float[] a, int lo, int hi, int k)
        {
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (a[mid] < a[lo]) Swap(a, mid, lo);
                if (a[hi] < a[lo]) Swap(a, hi, lo);
                if (a[hi] < a[mid]) Swap(a, hi, mid);
                float pivot = a[mid];
                int i = lo, j = hi;
                while (i <= j)
                {
                    while (a[i] < pivot) i++;
                    while (a[j] > pivot) j--;
                    if (i <= j) { Swap(a, i, j); i++; j--; }
                }
                if (k <= j) hi = j;
                else if (k >= i) lo = i;
                else return a[k];
            }
            return a[k];
        }

        static void Swap(float[] a, int i, int j) { float t = a[i]; a[i] = a[j]; a[j] = t; }
    }
}
