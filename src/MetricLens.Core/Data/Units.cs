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
            { "TimeSpan", "s" }, { "Energy", "mWh" }, { "Noise", "dBA" }, { "Humidity", "%" }, { "Conductivity", "µS/cm" },
            // Frame times from PresentMon (/derived/frames/...): frames per second, and frame time or latency in ms.
            { FrameRate, "FPS" }, { FrameTime, "ms" }
        };

        // The order of the charts.
        static readonly string[] Order =
        {
            FrameRate, FrameTime, "Temperature", "Clock", "Load", "Power", "Fan", "Control", "Voltage", "Current", "Level", "Frequency",
            "Throughput", "Data", "SmallData", "Energy", "Flow", "Noise", "Humidity", "Factor", "TimeSpan"
        };

        static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Temperature", "Temperatures" }, { "Clock", "Clocks" }, { "Load", "Load" }, { "Power", "Power" }, { "Fan", "Fan speed" },
            { "Control", "Fan control" }, { "Voltage", "Voltages" }, { "Current", "Current" }, { "Level", "Levels" },
            { "Frequency", "Frequency" }, { "Throughput", "Throughput" }, { "Data", "Data" }, { "SmallData", "Data" },
            { "Energy", "Energy" }, { "Flow", "Flow" }, { "Noise", "Noise" }, { "Humidity", "Humidity" }, { "Factor", "Factors" },
            { "TimeSpan", "Time" }, { FrameRate, "Frame rate" }, { FrameTime, "Frame time" }
        };

        // Sensor types of the frame series (PresentMon), not LibreHardwareMonitor types.
        public const string FrameRate = "FrameRate", FrameTime = "FrameTime";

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

        // ---------- hardware ----------

        // The kind of hardware a series belongs to, so graphs and lists can keep CPU, each GPU, memory, drives and
        // network apart instead of mixing every "%" sensor in one graph. From LibreHardwareMonitor's id
        // ("/amdcpu/0/load/1", "/gpu-nvidia/0/...", "/nvme/0/...", "/nic/{guid}/..."), else from the names (imports).
        public const string Cpu = "CPU", Gpu = "GPU", Memory = "Memory", Storage = "Drives", Network = "Network",
            Battery = "Battery", Board = "Motherboard", Other = "Other";
        // Frame rate, frame times and latency of a game or benchmark (PresentMon, /derived/frames/...).
        public const string Frames = "Frames";
        static readonly string[] CategoryOrder = { Frames, Cpu, Gpu, Memory, Storage, Network, Battery, Board, Other };

        public static string Category(SeriesInfo s)
        {
            string id = (s.Id ?? "").ToLowerInvariant();
            if (id.StartsWith("/"))
            {
                string seg = id.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)[0];
                if (seg == "derived") return id.StartsWith("/derived/frames/") ? Frames : id.Contains("/cpu/") ? Cpu : Other;
                if (seg.Contains("cpu")) return Cpu;
                if (seg.Contains("gpu")) return Gpu;
                if (seg == "ram" || seg.Contains("memory") || seg == "vram") return Memory;
                if (seg.Contains("nvme") || seg.Contains("hdd") || seg.Contains("ssd") || seg.Contains("ata") || seg.Contains("storage") || seg.Contains("scsi") || seg.Contains("usb") && s.Type == "Data") return Storage;
                if (seg.Contains("nic") || seg.Contains("network")) return Network;
                if (seg.Contains("battery")) return Battery;
                if (seg.Contains("lpc") || seg.Contains("motherboard") || seg.Contains("mainboard") || seg.Contains("superio") || seg == "ec" || seg.Contains("embedded")) return Board;
                return Other;
            }
            if (id.StartsWith("rog:"))
            {
                string c = id.Substring(4);
                if (c.StartsWith("cpu") || c.StartsWith("core")) return Cpu;
                if (c.StartsWith("gpu")) return Gpu;
                if (c.StartsWith("battery")) return Battery;
                return Other;
            }
            string n = ((s.Hardware ?? "") + " " + (s.Name ?? "")).ToLowerInvariant();
            if (n.Contains("gpu")) return Gpu;
            if (n.Contains("cpu") || n.Contains("core") || n.Contains("tctl") || n.Contains("ccd")) return Cpu;
            if (n.Contains("memory") || n.Contains("dimm") || n.Contains(" ram")) return Memory;
            if (n.Contains("drive") || n.Contains("ssd") || n.Contains("nvme") || n.Contains("disk")) return Storage;
            if (n.Contains("battery") || n.Contains("charge")) return Battery;
            return Other;
        }

        public static int CategoryRank(string category)
        {
            int i = Array.IndexOf(CategoryOrder, category);
            return i < 0 ? CategoryOrder.Length : i;
        }

        // Network "adapters" Windows lists that are only filter or virtual layers of a real adapter (packet capture,
        // firewall, QoS, Wi-Fi Direct): they repeat the real adapter's numbers or stay at zero.
        static readonly string[] FilterAdapters =
        {
            "npcap packet driver", "npcap loopback", "-wfp ", "wfp 802.3", "wfp native", "qos packet scheduler",
            "native wifi filter", "kernel debugger", "local area connection*", "virtualbox ndis", "lightweight filter"
        };

        public static bool IsFilterAdapter(string hardware)
        {
            string h = (hardware ?? "").ToLowerInvariant();
            foreach (var f in FilterAdapters) if (h.Contains(f)) return true;
            return false;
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
                case "fps": return FrameRate;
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
