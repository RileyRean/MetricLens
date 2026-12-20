using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace MetricLens
{
    // What the diagnostics report holds; the viewer fills it on a worker thread (sc.exe, the registry, the logs).
    public sealed class DiagnosticsInfo
    {
        public string Version = "";
        public string Os = "";
        public bool Elevated;
        public string ServiceState = "";
        public bool CollectorAlive;
        public string CollectorVersion = "";
        public string CollectorMessage = "";
        public int RecordedSensors = -1;
        public int CatalogSensors = -1;
        public bool PawnIoInstalled;
        public string PawnIoVersion = "";
        public string RecordingsFolder = "";
        public string DataFolder = "";
        // Free bytes on the data folder's drive, -1 when unknown.
        public long DataFreeBytes = -1;
        public long RecordingsFreeBytes = -1;
        public List<string> CollectorLog = new List<string>();
        public List<string> ViewerLog = new List<string>();
        public DateTime Made = DateTime.Now;
    }

    // The text the "Copy diagnostics" button puts on the clipboard, for a bug report. Plain text, no secrets: paths,
    // versions, states and the end of both logs. Every line is capped and control characters are dropped, so a strange
    // log line cannot make the report huge or garble it.
    public static class Diagnostics
    {
        public const int LogLines = 50;
        public const int MaxLineChars = 400;
        public const int TailBytes = 64 * 1024;

        public static string Format(DiagnosticsInfo i)
        {
            if (i == null) i = new DiagnosticsInfo();
            var sb = new StringBuilder();
            sb.Append("MetricLens diagnostics, ").Append(i.Made.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append('\n');
            Line(sb, "Version", i.Version);
            Line(sb, "OS", i.Os);
            Line(sb, "Viewer elevated", i.Elevated ? "yes" : "no");
            Line(sb, "Collector service", i.ServiceState);
            Line(sb, "Collector", i.CollectorAlive ? "running" + (i.CollectorVersion.Length > 0 ? " (" + i.CollectorVersion + ")" : "") : "not running");
            if (i.CollectorMessage.Length > 0) Line(sb, "Collector message", i.CollectorMessage);
            Line(sb, "PawnIO", i.PawnIoInstalled ? "installed" + (i.PawnIoVersion.Length > 0 ? " " + i.PawnIoVersion : "") : "not installed");
            Line(sb, "Sensors", (i.RecordedSensors >= 0 ? i.RecordedSensors.ToString(CultureInfo.InvariantCulture) : "?") + " recorded, "
                + (i.CatalogSensors >= 0 ? i.CatalogSensors.ToString(CultureInfo.InvariantCulture) : "?") + " found");
            Line(sb, "Recordings folder", i.RecordingsFolder + (i.RecordingsFreeBytes >= 0 ? " (" + Size(i.RecordingsFreeBytes) + " free)" : ""));
            Line(sb, "Data folder", i.DataFolder + (i.DataFreeBytes >= 0 ? " (" + Size(i.DataFreeBytes) + " free)" : ""));
            Block(sb, "collector.log", i.CollectorLog);
            Block(sb, "viewer.log", i.ViewerLog);
            return sb.ToString();
        }

        static void Line(StringBuilder sb, string key, string value)
        {
            sb.Append(key).Append(": ").Append(Clean(value)).Append('\n');
        }

        static void Block(StringBuilder sb, string name, List<string> lines)
        {
            var l = lines ?? new List<string>();
            sb.Append('\n').Append("--- last ").Append(Math.Min(l.Count, LogLines).ToString(CultureInfo.InvariantCulture)).Append(" lines of ").Append(name).Append(" ---\n");
            if (l.Count == 0) sb.Append("(empty or not found)\n");
            foreach (var x in l.Skip(Math.Max(0, l.Count - LogLines))) sb.Append(Clean(x)).Append('\n');
        }

        // One line: no control characters (tabs become spaces), at most MaxLineChars.
        public static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(Math.Min(s.Length, MaxLineChars + 1));
            foreach (char c in s)
            {
                if (sb.Length >= MaxLineChars) { sb.Append('…'); break; }
                sb.Append(c == '\t' ? ' ' : char.IsControl(c) ? ' ' : c);
            }
            return sb.ToString().TrimEnd();
        }

        public static string Size(long bytes)
        {
            if (bytes < 0) return "?";
            double gb = bytes / 1024.0 / 1024 / 1024;
            return gb >= 1 ? gb.ToString("0.0", CultureInfo.InvariantCulture) + " GB" : (bytes / 1024.0 / 1024).ToString("0", CultureInfo.InvariantCulture) + " MB";
        }

        // The last `lines` lines of a text file, reading at most its last maxBytes (the log is up to 2 MB). Shared for
        // reading, so the collector can keep writing. Empty when the file is missing, not a plain file or unreadable.
        public static List<string> Tail(string path, int lines = LogLines, int maxBytes = TailBytes)
        {
            var list = new List<string>();
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path) || !Paths.IsPlainFile(path)) return list;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long start = Math.Max(0, fs.Length - maxBytes);
                    fs.Position = start;
                    var buf = new byte[fs.Length - start];
                    int read = 0;
                    while (read < buf.Length) { int n = fs.Read(buf, read, buf.Length - read); if (n <= 0) break; read += n; }
                    var all = Encoding.UTF8.GetString(buf, 0, read).Split('\n').Select(x => x.TrimEnd('\r')).ToList();
                    // Started in the middle of the file: the first piece is half a line.
                    if (start > 0 && all.Count > 0) all.RemoveAt(0);
                    while (all.Count > 0 && all[all.Count - 1].Length == 0) all.RemoveAt(all.Count - 1);
                    list.AddRange(all.Skip(Math.Max(0, all.Count - lines)));
                }
            }
            catch (Exception ex) { list.Add("(could not be read: " + ex.Message + ")"); }
            return list;
        }
    }

    // The first-run checklist on Home: what is still missing, each with its next step.
    public sealed class ChecklistInput
    {
        // ServiceControl.State(): "running", "stopped", "not installed", "unknown", ...
        public string ServiceState = "unknown";
        public bool CollectorAlive;
        public bool PawnIoInstalled;
        // A CPU temperature with a value in the sensor list; null when there is no list yet.
        public bool? CpuTemperature;
        public bool HasCapture;
        // The recordings folder exists (the chosen one, or the data folder's).
        public bool RecordingsFolderOk;
        public string RecordingsFolder = "";
    }

    public sealed class ChecklistItem
    {
        public string Key = "";
        // Title says what is done ("Collector service installed"); Todo says the same as a step while it is not done
        // ("Install the collector service"), so a pending row does not read as if it were already done.
        public string Title = "";
        public string Todo = "";
        public bool Done;
        // What to do next (shown when not done), and the button: its text and the action the viewer runs.
        public string Next = "";
        public string ActionText = "";
        public string Action = "";
    }

    public static class Checklist
    {
        public const string ActSetup = "setup", ActStartService = "start-service", ActPawnIo = "pawnio", ActSensors = "sensors",
            ActBenchmarks = "benchmarks", ActStorage = "storage";

        public static List<ChecklistItem> Build(ChecklistInput i)
        {
            if (i == null) i = new ChecklistInput();
            var list = new List<ChecklistItem>();
            bool installed = i.ServiceState != "not installed" && i.ServiceState != "unknown" && i.ServiceState.Length > 0;
            list.Add(new ChecklistItem
            {
                Key = "service", Title = "Collector service installed", Todo = "Install the collector service", Done = installed,
                Next = "The collector records from every start of Windows as a service.", ActionText = "Run setup", Action = ActSetup
            });
            list.Add(new ChecklistItem
            {
                Key = "running", Title = "Collector running", Todo = "Start the collector", Done = i.CollectorAlive,
                // Without the service the setup (the row above) installs and starts it: one Run setup button, not two.
                Next = installed ? "The service is installed but not recording now." : "The setup above installs and starts it.",
                ActionText = installed ? "Start service" : "", Action = installed ? ActStartService : ""
            });
            list.Add(new ChecklistItem
            {
                Key = "pawnio", Title = "PawnIO driver installed", Todo = "Install the PawnIO driver", Done = i.PawnIoInstalled,
                Next = "Without it there are no CPU temperatures, core clocks or CPU power.", ActionText = "Install PawnIO", Action = ActPawnIo
            });
            list.Add(new ChecklistItem
            {
                Key = "cputemp", Title = "CPU temperature available", Todo = "Get a CPU temperature", Done = i.CpuTemperature == true,
                Next = i.CpuTemperature == null ? "Shows once the collector has listed the sensors." : "No CPU temperature was found: PawnIO may be missing, or the CPU is not supported yet.",
                ActionText = "Collector settings", Action = ActSensors
            });
            list.Add(new ChecklistItem
            {
                Key = "folder", Title = "Recordings folder ready", Todo = "Make the recordings folder", Done = i.RecordingsFolderOk,
                Next = "The folder " + (i.RecordingsFolder.Length > 0 ? i.RecordingsFolder + " " : "") + "does not exist yet; the collector makes it, or choose another one.",
                ActionText = "Storage settings", Action = ActStorage
            });
            list.Add(new ChecklistItem
            {
                Key = "capture", Title = "First benchmark captured", Todo = "Capture a first benchmark", Done = i.HasCapture,
                Next = "Start a benchmark from the Benchmarks list, or use Capture (F9) for any test.", ActionText = "Benchmarks list", Action = ActBenchmarks
            });
            return list;
        }

        public static bool AllDone(IEnumerable<ChecklistItem> items)
        {
            return items != null && items.All(x => x.Done);
        }
    }
}
