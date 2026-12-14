using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MetricLens.Collector
{
    // What the collector is doing, written to %ProgramData%\MetricLens\state.json every few seconds for the viewer.
    public sealed class CollectorState
    {
        public bool Running { get; set; }
        public int Pid { get; set; }
        public string Version { get; set; } = "";
        public bool AsService { get; set; }
        public DateTime Started { get; set; }
        public DateTime Updated { get; set; }
        public int IntervalMs { get; set; }
        public string SessionPath { get; set; } = "";
        public int SessionSamples { get; set; }
        public int Columns { get; set; }
        public string CapturePath { get; set; } = "";
        public string CaptureName { get; set; } = "";
        // The folder the collector writes sessions\ and captures\ into now (the chosen RecordingsFolder, or the data folder
        // when none is chosen or the chosen one cannot be used; Message then says why).
        public string RecordingsBase { get; set; } = "";
        public List<string> Benchmarks { get; set; } = new List<string>();
        public string Message { get; set; } = "";

        public static CollectorState Load() { return Json.Read<CollectorState>(Paths.State); }

        // Running and updated recently (a crash leaves Running = true behind).
        public bool IsAlive()
        {
            return Running && (DateTime.Now - Updated).TotalSeconds < Math.Max(15, IntervalMs / 1000.0 * 4);
        }
    }

    // Requests from the viewer: files in %ProgramData%\MetricLens\commands, picked up at the next poll and deleted.
    public sealed class CollectorCommand
    {
        public const string Marker = "marker";
        public const string CaptureStart = "capture-start";
        public const string CaptureStop = "capture-stop";
        // Write sensors.json at the next poll (the viewer asks when its Settings window opens; otherwise every 10 minutes).
        public const string RefreshCatalog = "refresh-catalog";

        public string Command { get; set; } = "";
        public string Text { get; set; } = "";

        public static void Send(string command, string text)
        {
            Directory.CreateDirectory(Paths.Commands);
            string path = Path.Combine(Paths.Commands, DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".json");
            Json.Write(path, new CollectorCommand { Command = command, Text = text ?? "" });
        }

        public static List<CollectorCommand> Take(int max)
        {
            var list = new List<CollectorCommand>();
            try
            {
                string dir = Paths.Commands;
                if (!Directory.Exists(dir)) return list;
                // Nearly always empty: look for one file before listing and sorting them all.
                using (var e = Directory.EnumerateFiles(dir, "*.json").GetEnumerator())
                    if (!e.MoveNext()) return list;
                foreach (var f in new DirectoryInfo(dir).GetFiles("*.json").OrderBy(f => f.Name).Take(max))
                {
                    try
                    {
                        if (f.Length < 4096)
                        {
                            var c = Json.Read<CollectorCommand>(f.FullName);
                            if (c != null) list.Add(c);
                        }
                    }
                    finally { try { f.Delete(); } catch { } }
                }
            }
            catch (Exception ex) { Log.Warn("Commands could not be read: " + ex.Message); }
            return list;
        }
    }
}
