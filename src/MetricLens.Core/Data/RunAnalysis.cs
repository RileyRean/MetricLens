using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MetricLens.Data
{
    // Energy a run used over its benchmark window: CPU package power and GPU power integrated over time.
    public sealed class RunEnergy
    {
        public double CpuWh = double.NaN, GpuWh = double.NaN;
        public bool HasCpu { get { return !double.IsNaN(CpuWh); } }
        public bool HasGpu { get { return !double.IsNaN(GpuWh); } }
        public bool Any { get { return HasCpu || HasGpu; } }
        public double TotalWh { get { return (HasCpu ? CpuWh : 0) + (HasGpu ? GpuWh : 0); } }
    }

    // How a value moved from the start to the end of the benchmark: the average of its first minute against its last.
    public sealed class SoakItem
    {
        public string Key = "";     // cpu.clock, cpu.power, cpu.temp, gpu.clock, ...
        public string Type = "";    // Clock, Power, Temperature
        public string Unit = "";
        public double First, Last;
        public double Delta { get { return Last - First; } }
    }

    public sealed class HeatSoak
    {
        // The length of the first and the last part compared, in seconds (a minute; less for runs under three minutes).
        public double Part;
        public readonly List<SoakItem> Items = new List<SoakItem>();
        public bool Any { get { return Items.Count > 0; } }
        public SoakItem Get(string key) { return Items.FirstOrDefault(i => i.Key == key); }
    }

    // Everything the compare header shows about a run beyond the averages: time at a limit, energy and heat soak.
    // Worked out once per run (and again when a live run grew), like the RunSummary it builds on.
    public sealed class RunAnalysis
    {
        public RunSummary Summary;
        public LimitReport Limits;
        public RunEnergy Energy;
        public HeatSoak Soak;

        // Time at a limit within the benchmark window, and its reasons ("thermal, power").
        public double LimitSeconds { get { return Limits != null && Summary != null ? Limits.Seconds(Summary.From, Summary.To) : 0; } }
        public string LimitReasons { get { return Limits != null && Summary != null ? Limits.Reasons(Summary.From, Summary.To) : ""; } }

        public static RunAnalysis Of(Recording rec, RunSummary summary, LimitSettings limits)
        {
            summary = summary ?? RunSummary.Of(rec);
            return new RunAnalysis
            {
                Summary = summary,
                Limits = Data.Limits.Of(rec, limits),
                Energy = EnergyOf(rec, summary),
                Soak = SoakOf(rec, summary)
            };
        }

        public static RunEnergy EnergyOf(Recording rec, RunSummary s)
        {
            var e = new RunEnergy();
            if (rec == null || s == null) return e;
            var cpu = s.Get("cpu.power");
            var gpu = s.Get("gpu.power");
            if (cpu != null) e.CpuWh = WattHours(rec, rec.Get(cpu.SeriesId), s.From, s.To);
            if (gpu != null) e.GpuWh = WattHours(rec, rec.Get(gpu.SeriesId), s.From, s.To);
            return e;
        }

        // A power series (W) integrated from `from` to `to` (seconds of the recording) by the trapezoid rule, in Wh.
        // A step with a gap on either side, or longer than the gap limit of the charts, is left out. NaN when no step counts.
        public static double WattHours(Recording rec, SeriesData s, double from, double to)
        {
            if (rec == null || s == null || rec.Count < 2) return double.NaN;
            double gap = Data.Limits.GapLimit(rec);
            int i0 = rec.LowerBound(from);
            double joules = 0;
            bool any = false;
            int n = Math.Min(rec.Count, s.Values.Count);
            for (int i = i0; i + 1 < n && rec.T[i + 1] <= to; i++)
            {
                float a = s.Values[i], b = s.Values[i + 1];
                double dt = rec.T[i + 1] - rec.T[i];
                if (float.IsNaN(a) || float.IsNaN(b) || dt <= 0 || dt > gap) continue;
                joules += (a + b) / 2.0 * dt;
                any = true;
            }
            return any ? joules / 3600.0 : double.NaN;
        }

        static readonly string[] SoakKeys = { "cpu.clock", "cpu.power", "cpu.temp", "gpu.clock", "gpu.power", "gpu.temp" };

        // The first and the last minute of the benchmark window; a third of it each when it is shorter than three minutes,
        // nothing under 15 s.
        public static HeatSoak SoakOf(Recording rec, RunSummary s)
        {
            var h = new HeatSoak();
            if (rec == null || s == null) return h;
            double len = s.Seconds;
            if (len < 15) return h;
            h.Part = Math.Min(60, len / 3);
            foreach (var key in SoakKeys)
            {
                var head = s.Get(key);
                if (head == null) continue;
                var data = rec.Get(head.SeriesId);
                var first = SeriesStats.Of(rec, data, s.From, s.From + h.Part);
                var last = SeriesStats.Of(rec, data, s.To - h.Part, s.To);
                if (!first.Ok || !last.Ok) continue;
                h.Items.Add(new SoakItem { Key = key, Type = head.Type, Unit = head.Unit, First = first.Avg, Last = last.Avg });
            }
            return h;
        }

        // ---------- text ----------

        // "1 m 20 s (thermal)", "none" when no limit was hit, "" when nothing could tell (no flag and no temperature).
        public string LimitText(CultureInfo c = null)
        {
            if (Limits == null || Limits.Sources.Count == 0) return "";
            double sec = LimitSeconds;
            if (sec <= 0) return "none";
            return ResultFormat.Duration(sec, c) + " (" + LimitReasons + ")";
        }

        // "12.4 Wh (CPU 8.1, GPU 4.3)", "8.1 Wh (CPU)", "" without power sensors.
        public string EnergyText(CultureInfo c = null)
        {
            var e = Energy;
            if (e == null || !e.Any) return "";
            c = c ?? CultureInfo.CurrentCulture;
            if (e.HasCpu && e.HasGpu)
                return ResultFormat.Wh(e.TotalWh, c) + " (CPU " + e.CpuWh.ToString("0.0", c) + ", GPU " + e.GpuWh.ToString("0.0", c) + ")";
            return ResultFormat.Wh(e.TotalWh, c) + (e.HasCpu ? " (CPU)" : " (GPU)");
        }

        // "−180 MHz, −12 W, +4 °C" for the device that worked harder (by power, like the header's rows), "" when none.
        public string SoakText(string device = null, CultureInfo c = null)
        {
            if (Soak == null || !Soak.Any) return "";
            device = device ?? MainDevice();
            var parts = Soak.Items.Where(i => i.Key.StartsWith(device + ".", StringComparison.Ordinal))
                .Select(i => ResultFormat.Signed(i.Delta, 0, i.Unit, c)).ToList();
            return string.Join(", ", parts);
        }

        // "gpu" when the GPU drew more power than the CPU over the benchmark, else "cpu".
        public string MainDevice()
        {
            var cp = Summary != null ? Summary.Get("cpu.power") : null;
            var gp = Summary != null ? Summary.Get("gpu.power") : null;
            bool gpu = gp != null && (cp == null || gp.Stats.Avg > cp.Stats.Avg);
            if (gpu && Soak != null && Soak.Items.Any(i => i.Key.StartsWith("gpu.", StringComparison.Ordinal))) return "gpu";
            if (Soak != null && !Soak.Items.Any(i => i.Key.StartsWith("cpu.", StringComparison.Ordinal)) && Soak.Items.Count > 0) return "gpu";
            return "cpu";
        }
    }
}
