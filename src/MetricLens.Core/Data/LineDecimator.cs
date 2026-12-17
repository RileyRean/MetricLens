using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace MetricLens.Data
{
    // A point of a chart line: x in pixels, the value (the chart turns it into y), and whether a new figure starts here
    // (the first point, and after a gap).
    public struct LinePoint
    {
        public double X;
        public double V;
        public bool Begin;
    }

    // The points of chart lines, from RogControl's Statistics chart: gaps (a NaN, or more than `gap` seconds between two
    // samples) break the line, and with more than two samples per pixel column each column keeps only its lowest and
    // highest value, in time order, so short peaks stay visible and a line has at most about two points per pixel.
    //
    // Prepare works out each sample's x and the time gaps once per run and window; Build then goes through one series'
    // values only. A graph with many sensors of the same run shares one Prepare (the viewer redraws all lines on every
    // zoom, move and live second).
    public sealed class LineDecimator
    {
        double[] _x = new double[0];
        bool[] _gap = new bool[0];
        int _i0, _count;
        bool _dense;
        // The recording's times (seconds), for comparing the times of a column's lowest and highest sample.
        List<double> _t = new List<double>();

        // Whether the window has more than two samples per pixel column (min/max per column), as worked out by Prepare.
        public bool Dense { get { return _dense; } }

        // rec: the run's recording; i0..i1: the sample indexes to draw (inclusive); x = left + ((t - anchor + offset) - xMin)
        // / (xMax - xMin) * plotWidth, the same sum as the chart's X(run.ToView(t)), so points land on the same pixels.
        public void Prepare(Recording rec, int i0, int i1, double gap, double anchor, double offset, double xMin, double xMax, double left, double plotWidth)
        {
            _i0 = i0;
            _count = Math.Max(0, Math.Min(i1, rec.Count - 1) - i0 + 1);
            double span = xMax - xMin;
            // An empty or broken window (no width, no time span, or not a number): no points, never an x of ±infinity.
            if (!(span > 0) || double.IsInfinity(span) || !double.IsFinite(left) || !(plotWidth >= 0) || double.IsInfinity(plotWidth) || i0 < 0)
                _count = 0;
            _dense = i1 - i0 > plotWidth * 2;
            _t = rec.T;
            if (_x.Length < _count) { _x = new double[Math.Max(_count, _x.Length * 2)]; _gap = new bool[_x.Length]; }
            var T = CollectionsMarshal.AsSpan(rec.T);
            for (int k = 0; k < _count; k++)
            {
                int i = i0 + k;
                double t = T[i];
                double x = left + (t - anchor + offset - xMin) / span * plotWidth;
                // A sample whose x does not fit (a tiny span, a huge offset) is left out like a gap: NaN, never cast to int.
                _x[k] = double.IsFinite(x) ? x : double.NaN;
                _gap[k] = k > 0 && t - T[i - 1] > gap;
            }
        }

        // The points of one series (its values, one per sample of the recording) into `points` (cleared first).
        public void Build(List<float> values, List<LinePoint> points)
        {
            points.Clear();
            var V = CollectionsMarshal.AsSpan(values);
            int n = Math.Min(_count, V.Length - _i0);
            if (n <= 0) return;
            V = V.Slice(_i0, n);
            var x = new ReadOnlySpan<double>(_x, 0, n);
            var gapBefore = new ReadOnlySpan<bool>(_gap, 0, n);
            bool open = false, prevOk = false;
            if (!_dense)
            {
                for (int k = 0; k < n; k++)
                {
                    float v = V[k];
                    if (float.IsNaN(v) || double.IsNaN(x[k])) { open = false; prevOk = false; continue; }
                    if (prevOk && gapBefore[k]) open = false;
                    prevOk = true;
                    points.Add(new LinePoint { X = x[k], V = v, Begin = !open });
                    open = true;
                }
                return;
            }

            var T = CollectionsMarshal.AsSpan(_t);
            int lastCol = int.MinValue;
            double cMin = 0, cMax = 0;
            int kMin = 0, kMax = 0;
            for (int k = 0; k < n; k++)
            {
                double v = V[k];
                bool nan = double.IsNaN(v) || double.IsNaN(x[k]);
                if (nan || (prevOk && gapBefore[k]))
                {
                    Flush(points, x, T, lastCol, cMin, cMax, kMin, kMax, ref open);
                    lastCol = int.MinValue;
                    open = false;
                    if (nan) { prevOk = false; continue; }
                }
                prevOk = true;
                int col = (int)x[k];
                if (col != lastCol)
                {
                    Flush(points, x, T, lastCol, cMin, cMax, kMin, kMax, ref open);
                    lastCol = col;
                    cMin = cMax = v;
                    kMin = kMax = k;
                }
                else
                {
                    if (v < cMin) { cMin = v; kMin = k; }
                    if (v > cMax) { cMax = v; kMax = k; }
                }
            }
            Flush(points, x, T, lastCol, cMin, cMax, kMin, kMax, ref open);
        }

        // A pixel column's lowest and highest value, the earlier one first.
        void Flush(List<LinePoint> points, ReadOnlySpan<double> x, ReadOnlySpan<double> T, int lastCol, double cMin, double cMax, int kMin, int kMax, ref bool open)
        {
            if (lastCol == int.MinValue) return;
            bool minFirst = T[_i0 + kMin] <= T[_i0 + kMax];
            points.Add(minFirst ? new LinePoint { X = x[kMin], V = cMin, Begin = !open } : new LinePoint { X = x[kMax], V = cMax, Begin = !open });
            open = true;
            if (cMin != cMax) points.Add(minFirst ? new LinePoint { X = x[kMax], V = cMax } : new LinePoint { X = x[kMin], V = cMin });
        }
    }
}
