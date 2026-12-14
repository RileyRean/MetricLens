using System;
using System.Collections.Generic;

namespace MetricLens.Data
{
    // Units of LibreHardwareMonitor's sensor types, and the type a unit from an imported log stands for.
    // Graphs group series by type and unit, so a chart never has two y axes.
    public static class Units
    {
        static readonly Dictionary<string, string> ByType = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Voltage", "V" }, { "Current", "A" }, { "Power", "W" }, { "Clock", "MHz" }, { "Temperature", "°C" },
            { "Load", "%" }, { "Frequency", "Hz" }, { "Fan", "RPM" }, { "Flow", "L/h" }, { "Control", "%" },
            { "Level", "%" }, { "Factor", "" }, { "Data", "GB" }, { "SmallData", "MB" }, { "Throughput", "B/s" },
            { "TimeSpan", "s" }, { "Energy", "mWh" }, { "Noise", "dBA" }, { "Humidity", "%" }, { "Conductivity", "µS/cm" }
        };

        // The order of the charts.
        static readonly string[] Order =
        {
            "Temperature", "Clock", "Load", "Power", "Fan", "Control", "Voltage", "Current", "Level", "Frequency",
            "Throughput", "Data", "SmallData", "Energy", "Flow", "Noise", "Humidity", "Factor", "TimeSpan"
        };

        static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Temperature", "Temperatures" }, { "Clock", "Clocks" }, { "Load", "Load" }, { "Power", "Power" }, { "Fan", "Fan speed" },
            { "Control", "Fan control" }, { "Voltage", "Voltages" }, { "Current", "Current" }, { "Level", "Levels" },
            { "Frequency", "Frequency" }, { "Throughput", "Throughput" }, { "Data", "Data" }, { "SmallData", "Data" },
            { "Energy", "Energy" }, { "Flow", "Flow" }, { "Noise", "Noise" }, { "Humidity", "Humidity" }, { "Factor", "Factors" },
            { "TimeSpan", "Time" }
        };

        public static string ForType(string type)
        {
            string u;
            return type != null && ByType.TryGetValue(type, out u) ? u : "";
        }

        public static int Rank(string type)
        {
            int i = Array.FindIndex(Order, x => string.Equals(x, type, StringComparison.OrdinalIgnoreCase));
            return i < 0 ? Order.Length : i;
        }

        public static string GroupTitle(string type, string unit)
        {
            string n;
            if (type == null || !Names.TryGetValue(type, out n)) n = string.IsNullOrEmpty(type) || type == "Value" ? "Other values" : type;
            return unit.Length > 0 ? n + " (" + unit + ")" : n;
        }

        // Guesses the sensor type from a unit and a column name (imported logs).
        public static string TypeFor(string unit, string name)
        {
            string u = (unit ?? "").Trim();
            string n = (name ?? "").ToLowerInvariant();
            switch (u.ToLowerInvariant())
            {
                case "°c": case "c": case "°f": case "f": case "℃": return "Temperature";
                case "mhz": case "ghz": return "Clock";
                case "w": return "Power";
                case "rpm": return "Fan";
                case "v": case "mv": return "Voltage";
                case "a": return "Current";
                case "hz": return "Frequency";
                case "gb": return "Data";
                case "mb": return "SmallData";
                case "mb/s": case "kb/s": case "b/s": case "gb/s": return "Throughput";
                case "%":
                    if (n.Contains("fan") || n.Contains("control") || n.Contains("pwm")) return "Control";
                    if (n.Contains("battery") || n.Contains("level") || n.Contains("charge")) return "Level";
                    return "Load";
            }
            return "Value";
        }

        // Splits "CPU (Tctl/Tdie) [°C]" into the name and the unit in the last brackets.
        public static void SplitHeader(string header, out string name, out string unit)
        {
            string h = (header ?? "").Trim();
            name = h;
            unit = "";
            if (h.EndsWith("]"))
            {
                int open = h.LastIndexOf('[');
                if (open > 0) { unit = h.Substring(open + 1, h.Length - open - 2).Trim(); name = h.Substring(0, open).Trim(); }
            }
            else if (h.EndsWith(")"))
            {
                int open = h.LastIndexOf('(');
                if (open > 0)
                {
                    string u = h.Substring(open + 1, h.Length - open - 2).Trim();
                    // Only short unit-like text: "(Tctl/Tdie)" is part of a name, "(°C)" is a unit.
                    if (u.Length > 0 && u.Length <= 5 && TypeFor(u, "") != "Value") { unit = u; name = h.Substring(0, open).Trim(); }
                }
            }
        }
    }
}
