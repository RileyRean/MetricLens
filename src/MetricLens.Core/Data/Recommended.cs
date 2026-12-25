using System;
using System.Collections.Generic;
using System.Linq;

namespace MetricLens.Data
{
    // The recommended choice of what the graphs show (Compare, Shown sensors): the values most people compare, one line
    // per question instead of one per CPU core. What is recorded is chosen separately (CollectorSettings), and has every core.
    public static class Recommended
    {
        // A recording with this few sensors is shown whole.
        public const int ShowAll = 12;

        // The recommended sensors of one recording.
        public static List<SeriesInfo> Pick(IEnumerable<SeriesInfo> series)
        {
            var all = (series ?? Enumerable.Empty<SeriesInfo>()).Where(s => s != null).ToList();
            if (all.Count <= ShowAll) return all;
            var pick = all.Where(IsRecommended).ToList();
            // MetricLens's own average core clock says the same as the CPU's.
            if (pick.Any(s => string.Equals(s.Id, SensorHub.ClockAvgId, StringComparison.OrdinalIgnoreCase)))
                pick.RemoveAll(s => s.Type == "Clock" && string.Equals(s.Name, "Cores (Average)", StringComparison.OrdinalIgnoreCase));
            return pick.Count > 0 ? pick : all.Take(8).ToList();
        }

        // Package temperatures, GPU hot spot, total loads, package powers, fans, average clocks, frame rates and custom sensors.
        public static bool IsRecommended(SeriesInfo s)
        {
            if (s == null) return false;
            string id = s.Id ?? "", n = (s.Name ?? "").ToLowerInvariant();
            if (id.StartsWith(SensorInfo.DerivedPrefix, StringComparison.OrdinalIgnoreCase)) return true;
            if (id.StartsWith("rog:", StringComparison.OrdinalIgnoreCase)) return !id.StartsWith("rog:core", StringComparison.OrdinalIgnoreCase);
            if (s.Type == "Fan") return true;
            // One of many: "CPU Core #3", "Core #3 (Effective)", "CPU Core #3 Distance to TjMax".
            if (n.Contains("#") || n.Contains("distance to tjmax")) return false;
            switch (s.Type)
            {
                case "Temperature": return n.Contains("package") || n.Contains("tctl") || n.StartsWith("gpu core") || n.StartsWith("gpu temperature") || n.Contains("hot spot") || n == "cpu" || n.StartsWith("cpu ");
                // Windows' virtual memory has a load named "Memory" too.
                case "Load": return n == "cpu total" || n.Contains("total cpu") || n.StartsWith("gpu core") || n == "gpu" || (n == "memory" && !id.StartsWith("/vram/", StringComparison.OrdinalIgnoreCase));
                case "Power": return n.Contains("package") || n.StartsWith("gpu power") || n == "gpu" || n.Contains("board power");
                case "Clock": return n.StartsWith("gpu core") || n == "gpu clock" || n.Contains("(avg)") || n.Contains("average");
            }
            return false;
        }
    }
}
