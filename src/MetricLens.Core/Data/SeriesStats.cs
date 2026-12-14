using System;

namespace MetricLens.Data
{
    // Minimum, average and maximum of one series between two times (seconds of the recording).
    public struct SeriesStats
    {
        public int Count;
        public double Min, Max, Avg;

        public bool Ok { get { return Count > 0; } }

        public static SeriesStats Of(Recording rec, SeriesData s, double from, double to)
        {
            var r = new SeriesStats { Min = double.NaN, Max = double.NaN, Avg = double.NaN };
            if (rec == null || s == null || rec.Count == 0) return r;
            int i0 = rec.LowerBound(from);
            int i1 = rec.LowerBound(to);
            if (i1 < rec.Count && rec.T[i1] <= to) i1++;
            double sum = 0, lo = double.MaxValue, hi = double.MinValue;
            int n = 0;
            int end = Math.Min(i1, s.Values.Count);
            for (int i = i0; i < end; i++)
            {
                float v = s.Values[i];
                if (float.IsNaN(v)) continue;
                sum += v;
                if (v < lo) lo = v;
                if (v > hi) hi = v;
                n++;
            }
            if (n == 0) return r;
            r.Count = n;
            r.Min = lo;
            r.Max = hi;
            r.Avg = sum / n;
            return r;
        }
    }
}
