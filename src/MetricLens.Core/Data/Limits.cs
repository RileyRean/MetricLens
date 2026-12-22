using System;
using System.Collections.Generic;
using System.Linq;

namespace MetricLens.Data
{
    // Why a run was held back: too hot, at its power limit, at its current limit (TDC/EDC), or another limit (voltage
    // reliability, a flag whose name does not say).
    public enum LimitReason { Thermal, Power, Current, Other }

    // When a stretch counts as "at a limit". Temperatures are the fallback for hardware that exposes no limit flags:
    // at or above the threshold counts (most CPUs throttle at 95 to 105 °C, NVIDIA GPUs pull clocks back from about 83 °C,
    // hot spots from about 100 to 110 °C). Saved per user by the viewer (Settings, Analysis).
    public sealed class LimitSettings
    {
        public double CpuTemp { get; set; } = 95;
        public double GpuTemp { get; set; } = 83;
        public double GpuHotSpot { get; set; } = 100;
        // Sensors that are limit flags (HWiNFO's "Thermal Throttling [Yes/No]", "Power Limit Exceeded", NVIDIA's
        // "Performance Limit - Power", factors whose name says limit or throttle).
        public bool UseFlags { get; set; } = true;
        public bool UseTemperatures { get; set; } = true;

        public LimitSettings Clone() { return (LimitSettings)MemberwiseClone(); }

        // Something a person could have meant: a finite temperature from 30 to 150 °C.
        public static bool ValidTemp(double t) { return !double.IsNaN(t) && t >= 30 && t <= 150; }

        // Numbers out of range (a hand-edited settings file) go back to the defaults.
        public LimitSettings Clean()
        {
            var d = new LimitSettings();
            if (!ValidTemp(CpuTemp)) CpuTemp = d.CpuTemp;
            if (!ValidTemp(GpuTemp)) GpuTemp = d.GpuTemp;
            if (!ValidTemp(GpuHotSpot)) GpuHotSpot = d.GpuHotSpot;
            return this;
        }

        // A short key that changes whenever a setting that changes the bands changes (not saved).
        [System.Text.Json.Serialization.JsonIgnore]
        public string Key
        {
            get { return CpuTemp.ToString("R") + "|" + GpuTemp.ToString("R") + "|" + GpuHotSpot.ToString("R") + "|" + UseFlags + "|" + UseTemperatures; }
        }
    }

    // One stretch of a run at a limit, in seconds of the recording: from the first sample at the limit to the end of the
    // last one (a sample lasts until the next one, at most a few typical steps over a gap).
    public sealed class LimitBand
    {
        public double From, To;
        public LimitReason Reason;
        // What showed it: "CPU Package ≥ 95 °C", "Thermal Throttling".
        public string Source = "";
        public double Seconds { get { return Math.Max(0, To - From); } }
    }

    // The limit bands of one run, worked out once (the viewer keeps it per run, like the RunSummary).
    public sealed class LimitReport
    {
        public readonly List<LimitBand> Bands = new List<LimitBand>();
        // The sensors that were looked at ("CPU Package (temperature ≥ 95 °C)", "Thermal Throttling (flag)").
        public readonly List<string> Sources = new List<string>();

        public bool Any { get { return Bands.Count > 0; } }

        // Time at any limit between two times of the recording: overlapping bands of different reasons count once.
        public double Seconds(double from, double to)
        {
            var parts = Bands.Select(b => new KeyValuePair<double, double>(Math.Max(from, b.From), Math.Min(to, b.To)))
                .Where(p => p.Value > p.Key).OrderBy(p => p.Key).ToList();
            double total = 0, start = double.NaN, end = double.NaN;
            foreach (var p in parts)
            {
                if (double.IsNaN(start) || p.Key > end) { if (!double.IsNaN(start)) total += end - start; start = p.Key; end = p.Value; }
                else end = Math.Max(end, p.Value);
            }
            if (!double.IsNaN(start)) total += end - start;
            return total;
        }

        // Time per reason between two times, the longest first; reasons with no time are left out.
        public List<KeyValuePair<LimitReason, double>> ByReason(double from, double to)
        {
            var sum = new Dictionary<LimitReason, double>();
            foreach (var b in Bands)
            {
                double a = Math.Max(from, b.From), e = Math.Min(to, b.To);
                if (e <= a) continue;
                double s;
                sum.TryGetValue(b.Reason, out s);
                sum[b.Reason] = s + (e - a);
            }
            return sum.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).ToList();
        }

        // "thermal", "thermal, power"; "" when no limit was hit.
        public string Reasons(double from, double to)
        {
            return string.Join(", ", ByReason(from, to).Select(kv => Limits.Word(kv.Key)));
        }
    }

    // Finds where a run hit a thermal, power or current limit: from limit flag sensors where the recording has them, and
    // from CPU and GPU temperatures at or above a threshold (LimitSettings) otherwise as well.
    //
    // LibreHardwareMonitor 0.9.6 has no throttle or limit flag sensors of its own (its NVIDIA, Intel and AMD readers give
    // temperatures, powers and clocks only), so MetricLens recordings rely on the temperatures. HWiNFO logs have the
    // flags as Yes/No columns ("Thermal Throttling (HTC) [Yes/No]", "Package/Ring Power Limit Exceeded [Yes/No]",
    // "Performance Limit - Thermal [Yes/No]", "IA: PROCHOT [Yes/No]"), which the reader turns into 1 and 0; any other
    // sensor with Limit, Throttl or PROCHOT in its name and a flag-like type (Factor, a plain value, a "%" control) counts
    // too, so a future LibreHardwareMonitor sensor of that kind is picked up without a change here.
    public static class Limits
    {
        public static string Word(LimitReason r)
        {
            switch (r)
            {
                case LimitReason.Thermal: return "thermal";
                case LimitReason.Power: return "power";
                case LimitReason.Current: return "current";
                default: return "other";
            }
        }

        sealed class Source
        {
            public SeriesData Data;
            public LimitReason Reason;
            // Active when the value is at or above this.
            public double At;
            public string Label = "";
        }

        // Whether a sensor is a limit flag, and of which reason. Values (a "GPU Power Limit" in W, a "High Limit" in °C)
        // are not flags: only Factor, plain values and percentages are.
        public static bool IsFlag(SeriesInfo s, out LimitReason reason, out bool percent)
        {
            reason = LimitReason.Other;
            percent = false;
            if (s == null) return false;
            string n = (s.Name ?? "").ToLowerInvariant();
            bool named = n.Contains("limit") || n.Contains("throttl") || n.Contains("prochot") || n.Contains("thermal event") || n.Contains("perfcap");
            if (!named) return false;
            // NVIDIA's "Performance Limit - Utilization" means the GPU had nothing to do, not that it was held back.
            if (n.Contains("utilization") || n.Contains("util ") || n.EndsWith("util") || n.Contains("distance")) return false;
            string type = s.Type ?? "", unit = (s.Unit ?? "").ToLowerInvariant();
            if (type == "Factor" || type == "Value" || type.Length == 0 || unit == "yes/no") percent = false;
            else if ((type == "Control" || type == "Load" || type == "Level") && unit == "%") percent = true;
            else return false;
            reason = ReasonOf(n);
            return true;
        }

        // The reason a flag's name stands for.
        public static LimitReason ReasonOf(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (n.Contains("therm") || n.Contains("temp") || n.Contains("prochot") || n.Contains("htc") || n.Contains("hot")) return LimitReason.Thermal;
            if (n.Contains("current") || n.Contains("tdc") || n.Contains("edc") || n.Contains("iccmax") || n.Contains("amp")) return LimitReason.Current;
            if (n.Contains("power") || n.Contains("ppt") || n.Contains("pl1") || n.Contains("pl2") || n.Contains("pl4") || n.Contains("tdp") || n.Contains("pwr")) return LimitReason.Power;
            return LimitReason.Other;
        }

        // The temperature threshold of a series in its own unit (the settings are in °C; HWiNFO can log °F), or NaN when it
        // is not a CPU or GPU temperature the fallback watches.
        public static double TempThreshold(SeriesInfo s, LimitSettings set)
        {
            double c = Threshold(s, set);
            return IsFahrenheit(s) ? c * 9 / 5 + 32 : c;
        }

        static bool IsFahrenheit(SeriesInfo s)
        {
            string u = s != null ? (s.Unit ?? "").Trim() : "";
            return u.Equals("°F", StringComparison.OrdinalIgnoreCase) || u.Equals("F", StringComparison.OrdinalIgnoreCase);
        }

        static double Threshold(SeriesInfo s, LimitSettings set)
        {
            if (s == null || s.Type != "Temperature") return double.NaN;
            string n = (s.Name ?? "").ToLowerInvariant();
            // "Distance to TjMax" is a temperature reading that falls when it gets hot.
            if (n.Contains("distance") || n.Contains("tjmax") || n.Contains("limit")) return double.NaN;
            string cat = Units.Category(s);
            if (cat == Units.Cpu) return set.CpuTemp;
            if (cat == Units.Gpu) return n.Contains("hot spot") || n.Contains("hotspot") || n.Contains("junction") ? set.GpuHotSpot : set.GpuTemp;
            return double.NaN;
        }

        public static LimitReport Of(Recording rec, LimitSettings set)
        {
            var report = new LimitReport();
            if (rec == null || rec.Count == 0) return report;
            set = set ?? new LimitSettings();
            var sources = new List<Source>();
            foreach (var s in rec.Series)
            {
                LimitReason reason;
                bool percent;
                if (set.UseFlags && IsFlag(s.Info, out reason, out percent))
                {
                    sources.Add(new Source { Data = s, Reason = reason, At = percent ? 99 : 0.5, Label = s.Info.Name });
                    report.Sources.Add(s.Info.Name + (percent ? " (at 99 % or more)" : " (flag)"));
                    continue;
                }
                double t = set.UseTemperatures ? TempThreshold(s.Info, set) : double.NaN;
                if (double.IsNaN(t)) continue;
                string label = s.Info.Name + " ≥ " + t.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + (IsFahrenheit(s.Info) ? " °F" : " °C");
                sources.Add(new Source { Data = s, Reason = LimitReason.Thermal, At = t, Label = label });
                report.Sources.Add(label);
            }
            if (sources.Count == 0) return report;

            double step = rec.TypicalStep(), gap = GapLimit(rec);
            var reasons = (LimitReason[])Enum.GetValues(typeof(LimitReason));
            var open = new LimitBand[reasons.Length];
            var byReason = reasons.Select(x => sources.Where(src => src.Reason == x).ToArray()).ToArray();
            int n = rec.Count;
            for (int i = 0; i < n; i++)
            {
                double t0 = rec.T[i], t1 = t0 + Span(rec, i, step, gap);
                for (int r = 0; r < reasons.Length; r++)
                {
                    Source hit = null;
                    foreach (var src in byReason[r])
                    {
                        if (i >= src.Data.Values.Count) continue;
                        float v = src.Data.Values[i];
                        if (!float.IsNaN(v) && v >= src.At) { hit = src; break; }
                    }
                    if (hit == null) { open[r] = null; continue; }
                    var b = open[r];
                    if (b != null && t0 <= b.To + 1e-9) { b.To = Math.Max(b.To, t1); continue; }
                    b = open[r] = new LimitBand { From = t0, To = t1, Reason = reasons[r], Source = hit.Label };
                    report.Bands.Add(b);
                }
            }
            report.Bands.Sort((a, b) => a.From.CompareTo(b.From));
            return report;
        }

        // The longest step between two samples that still counts as one stretch (the charts break their lines there too).
        public static double GapLimit(Recording rec) { return Math.Max(5, rec.TypicalStep() * 3); }

        // How long sample i stands for: until the next sample, or one typical step at the end or before a gap.
        public static double Span(Recording rec, int i, double step, double gap)
        {
            if (i + 1 < rec.Count)
            {
                double d = rec.T[i + 1] - rec.T[i];
                if (d > 0 && d <= gap) return d;
            }
            return step;
        }
    }
}
