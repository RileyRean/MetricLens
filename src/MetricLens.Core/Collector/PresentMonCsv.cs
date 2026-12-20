using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Text;
using MetricLens.Data;

namespace MetricLens.Collector
{
    // One frame from PresentMon's CSV output.
    public struct PresentMonFrame
    {
        // Seconds since PresentMon started recording (its CPUStartTime / TimeInSeconds); NaN when the column is missing.
        public double Time;
        // Milliseconds from the previous frame to this one (FrameTime in 2.x, MsBetweenPresents in 1.x and as fallback).
        public double FrameTimeMs;
        // Display latency in ms (2.x DisplayLatency, 1.x MsUntilDisplayed); NaN when not displayed or not reported.
        public double LatencyMs;
        // Input latency in ms: from the earliest keyboard or mouse input that went into this frame until it was on the screen
        // (2.x AllInputToPhotonLatency, or ClickToPhotonLatency); NaN when there was no input or 1.x (which has no such column).
        public double InputLatencyMs;
    }

    // Parses PresentMon's CSV, line by line, from the header on. Both formats are understood:
    //   2.x: Application,ProcessID,...,CPUStartTime,...,MsBetweenPresents,...,FrameTime,...,DisplayLatency,...,AllInputToPhotonLatency,...
    //   1.x (and 2.x --v1_metrics): Application,ProcessID,...,TimeInSeconds,...,MsBetweenPresents,...,MsUntilDisplayed,...
    // Columns are found by name in the header, so their order and extra columns do not matter. Values that are not
    // numbers ("NA") are NaN; a frame needs a positive frame time. Lines come from LineSplitter (length capped), and a
    // header with too many columns is refused. Allocation-free per frame line.
    public sealed class PresentMonCsv
    {
        public const int MaxLine = 4096;
        public const int MaxColumns = 256;

        int _time = -1, _frameTime = -1, _between = -1, _latency = -1, _input = -1, _columns;
        double _timeScale = 1;
        public bool HasHeader { get; private set; }
        public bool IsV2 { get; private set; }
        public bool HasLatency { get { return _latency >= 0; } }
        public bool HasInputLatency { get { return _input >= 0; } }
        public long BadLines;

        // Time columns in the order they are preferred, and their unit (1: seconds, 0.001: milliseconds). Names are
        // compared without case: PresentMon writes "msBetweenPresents" in some versions and "MsBetweenPresents" in others.
        static readonly string[] TimeNames = { "CPUStartTime", "CPUStartTimeInSeconds", "TimeInSeconds", "CPUStartTimeInMs", "TimeInMs" };
        static readonly double[] TimeScales = { 1, 1, 1, 0.001, 0.001 };
        static readonly string[] LatencyNames = { "DisplayLatency", "MsUntilDisplayed" };
        // Input latency columns of PresentMon 2.x (the console README lists them with "Ms" in front, the CSV writes them
        // without): any input first, mouse clicks only as fallback. PresentMon tracks input unless --no_track_input is given.
        static readonly string[] InputLatencyNames = { "AllInputToPhotonLatency", "MsAllInputToPhotonLatency", "ClickToPhotonLatency", "MsClickToPhotonLatency" };

        static int Find(string[] names, string n)
        {
            for (int i = 0; i < names.Length; i++) if (string.Equals(names[i], n, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        // Returns true and fills frame when the line is a frame; the header line (the first line naming the frame time
        // column) sets the columns and returns false.
        public bool Line(ReadOnlySpan<byte> line, out PresentMonFrame frame)
        {
            frame = new PresentMonFrame { Time = double.NaN, FrameTimeMs = double.NaN, LatencyMs = double.NaN, InputLatencyMs = double.NaN };
            if (line.Length == 0) return false;
            if (!HasHeader || LooksLikeHeader(line))
            {
                if (TryHeader(line)) return false;
                if (!HasHeader) return false;
            }
            int col = 0, start = 0;
            double ft = double.NaN, between = double.NaN;
            for (int i = 0; i <= line.Length; i++)
            {
                if (i < line.Length && line[i] != ',') continue;
                var cell = line.Slice(start, i - start);
                if (col == _time) frame.Time = Num(cell) * _timeScale;
                else if (col == _frameTime) ft = Num(cell);
                else if (col == _between) between = Num(cell);
                if (col == _latency) frame.LatencyMs = Num(cell);
                if (col == _input) frame.InputLatencyMs = Num(cell);
                col++;
                start = i + 1;
                if (col > _columns + 1) break;
            }
            frame.FrameTimeMs = ft > 0 ? ft : between;
            if (!(frame.FrameTimeMs > 0) || double.IsInfinity(frame.FrameTimeMs) || frame.FrameTimeMs > 60000) { BadLines++; return false; }
            if (!(frame.LatencyMs >= 0) || frame.LatencyMs > 60000) frame.LatencyMs = double.NaN;
            if (!(frame.InputLatencyMs >= 0) || frame.InputLatencyMs > 60000) frame.InputLatencyMs = double.NaN;
            return true;
        }

        static bool LooksLikeHeader(ReadOnlySpan<byte> line)
        {
            return line.StartsWith("Application,"u8);
        }

        bool TryHeader(ReadOnlySpan<byte> line)
        {
            if (line.Length > MaxLine) return false;
            var names = Encoding.ASCII.GetString(line).Split(',');
            if (names.Length > MaxColumns) return false;
            int time = -1, frameTime = -1, between = -1, latency = -1, input = -1, timeRank = int.MaxValue, latRank = int.MaxValue, inRank = int.MaxValue;
            for (int i = 0; i < names.Length; i++)
            {
                string n = names[i].Trim();
                int t = Find(TimeNames, n);
                if (t >= 0 && t < timeRank) { timeRank = t; time = i; }
                int l = Find(LatencyNames, n);
                if (l >= 0 && l < latRank) { latRank = l; latency = i; }
                int k = Find(InputLatencyNames, n);
                if (k >= 0 && k < inRank) { inRank = k; input = i; }
                if (string.Equals(n, "FrameTime", StringComparison.OrdinalIgnoreCase)) frameTime = i;
                else if (string.Equals(n, "MsBetweenPresents", StringComparison.OrdinalIgnoreCase)) between = i;
            }
            if (frameTime < 0 && between < 0) return false;
            _time = time;
            _frameTime = frameTime;
            _between = between;
            _latency = latency;
            _input = input;
            _columns = names.Length;
            _timeScale = time >= 0 ? TimeScales[timeRank] : 1;
            IsV2 = frameTime >= 0 || Find(names, "CPUStartTime") >= 0;
            HasHeader = true;
            return true;
        }

        static double Num(ReadOnlySpan<byte> cell)
        {
            double v;
            int used;
            if (cell.Length == 0 || cell.Length > 40) return double.NaN;
            if (Utf8Parser.TryParse(cell, out v, out used) && used == cell.Length && !double.IsInfinity(v)) return v;
            return double.NaN;
        }
    }

    // The frames of one poll interval: frame count, sum and maximum of the frame times, and the latency averages. Filled by
    // the reader thread, taken by the collector's tick (no allocation either side).
    public sealed class FrameAccumulator
    {
        readonly object _lock = new object();
        int _count, _latCount, _inCount;
        double _sum, _max, _latSum, _inSum;

        public void Add(double frameTimeMs, double latencyMs, double inputLatencyMs = double.NaN)
        {
            lock (_lock)
            {
                _count++;
                _sum += frameTimeMs;
                if (frameTimeMs > _max) _max = frameTimeMs;
                if (!double.IsNaN(latencyMs)) { _latCount++; _latSum += latencyMs; }
                if (!double.IsNaN(inputLatencyMs)) { _inCount++; _inSum += inputLatencyMs; }
            }
        }

        // Writes fps, average frame time, slowest frame time, average display latency and average input latency of the frames since the last call into
        // values at offset (NaN when there were none) and starts over.
        public void Take(float[] values, int offset)
        {
            int count, latCount, inCount;
            double sum, max, latSum, inSum;
            lock (_lock)
            {
                count = _count; sum = _sum; max = _max; latCount = _latCount; latSum = _latSum; inCount = _inCount; inSum = _inSum;
                _count = _latCount = _inCount = 0;
                _sum = _max = _latSum = _inSum = 0;
            }
            values[offset] = count > 0 && sum > 0 ? (float)(1000.0 * count / sum) : float.NaN;
            values[offset + 1] = count > 0 ? (float)(sum / count) : float.NaN;
            values[offset + 2] = count > 0 ? (float)max : float.NaN;
            values[offset + 3] = latCount > 0 ? (float)(latSum / latCount) : float.NaN;
            values[offset + 4] = inCount > 0 ? (float)(inSum / inCount) : float.NaN;
        }
    }

    // The series a capture with frame times gets, after the sensor columns.
    public static class FrameSeries
    {
        public const string Fps = "/derived/frames/fps", AvgMs = "/derived/frames/frametime_avg", MaxMs = "/derived/frames/frametime_max",
            Latency = "/derived/frames/latency_avg", InputLatency = "/derived/frames/input_latency_avg";
        public const int Count = 5;

        public static List<SeriesInfo> All()
        {
            return new List<SeriesInfo>
            {
                new SeriesInfo { Id = Fps, Hardware = "Frames", Type = Units.FrameRate, Unit = "FPS", Name = "Frame rate" },
                new SeriesInfo { Id = AvgMs, Hardware = "Frames", Type = Units.FrameTime, Unit = "ms", Name = "Frame time (average)" },
                new SeriesInfo { Id = MaxMs, Hardware = "Frames", Type = Units.FrameTime, Unit = "ms", Name = "Frame time (slowest)" },
                new SeriesInfo { Id = Latency, Hardware = "Frames", Type = Units.FrameTime, Unit = "ms", Name = "Display latency (average)" },
                new SeriesInfo { Id = InputLatency, Hardware = "Frames", Type = Units.FrameTime, Unit = "ms", Name = "Input latency (average)" },
            };
        }
    }
}
