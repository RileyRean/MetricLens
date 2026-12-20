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
        // What the capture records of frame times ("frame times of game.exe: 1234 frames", or why none), or "".
        public string Frames { get; set; } = "";
        // The folder the collector writes sessions\ and captures\ into now (the chosen RecordingsFolder, or the data folder
        // when none is chosen or the chosen one cannot be used; Message then says why).
        public string RecordingsBase { get; set; } = "";
        public List<string> Benchmarks { get; set; } = new List<string>();
        public string Message { get; set; } = "";
        // The latest alerts and hardware errors (newest last, at most CollectorNotice.Keep), for the viewer's notifications.
        public List<CollectorNotice> Alerts { get; set; } = new List<CollectorNotice>();
        // The event log record of the last WHEA event written, so the next start goes on after it (0: none yet), and its
        // time in UTC (MinValue in older files), which tells what is new after the System log was cleared (WheaMark).
        public long WheaRecordId { get; set; }
        public DateTime WheaTimeUtc { get; set; }
        // The game being captured now ("" when none).
        public string Game { get; set; } = "";

        public static CollectorState Load() { return Json.Read<CollectorState>(Paths.State); }

        // Updated in UTC (MinValue in files of older collectors, which have only the local Updated).
        public DateTime UpdatedUtc { get; set; }

        // Running and updated recently (a crash leaves Running = true behind).
        public bool IsAlive() { return IsAlive(DateTime.UtcNow); }

        // In UTC, so the hour daylight saving ends (or starts) does not make a running collector look stopped or a stopped
        // one look running. Files without UpdatedUtc are compared in local time as before.
        public bool IsAlive(DateTime utcNow)
        {
            if (!Running) return false;
            double age = UpdatedUtc != DateTime.MinValue
                ? (utcNow - UpdatedUtc).TotalSeconds
                : (utcNow.ToLocalTime() - Updated).TotalSeconds;
            return age < Math.Max(15, IntervalMs / 1000.0 * 4);
        }
    }

    // An alert or hardware error the collector wrote ("alert: ..." / "whea: ..." event), listed in state.json.
    public sealed class CollectorNotice
    {
        public const int Keep = 20;
        public DateTime Time { get; set; }
        // "alert" or "whea".
        public string Kind { get; set; } = "";
        public string Text { get; set; } = "";

        // The notices written after `after`, oldest first (the viewer's notifications: each one once).
        public static List<CollectorNotice> Newer(IEnumerable<CollectorNotice> list, DateTime after)
        {
            return (list ?? Enumerable.Empty<CollectorNotice>()).Where(n => n != null && n.Time > after).OrderBy(n => n.Time).ToList();
        }

        // The balloon for new notices: a title and one short text ("CPU temperature above 95 °C for 10 s (97 °C)", or the
        // count and the newest one).
        public static void Balloon(IList<CollectorNotice> fresh, out string title, out string text, out bool error)
        {
            title = text = "";
            error = false;
            if (fresh == null || fresh.Count == 0) return;
            int whea = fresh.Count(n => n.Kind == "whea"), alerts = fresh.Count - whea;
            error = whea > 0;
            var last = fresh[fresh.Count - 1];
            string body = Strip(last.Text);
            if (fresh.Count == 1) title = whea > 0 ? "Hardware error" : "MetricLens alert";
            else title = (whea > 0 ? whea + (whea == 1 ? " hardware error" : " hardware errors") : "") + (whea > 0 && alerts > 0 ? ", " : "") + (alerts > 0 ? alerts + (alerts == 1 ? " alert" : " alerts") : "");
            text = (fresh.Count > 1 ? "Latest: " : "") + body;
            if (text.Length > 250) text = text.Substring(0, 247) + "...";
        }

        static string Strip(string t)
        {
            t = t ?? "";
            int c = t.IndexOf(':');
            return c > 0 && c <= 6 ? t.Substring(c + 1).Trim() : t;
        }
    }

    // Requests from the viewer: files in %ProgramData%\MetricLens\commands (admin-only, like the rest of the data folder;
    // the viewer runs as administrator), picked up at the next poll and deleted.
    public sealed class CollectorCommand
    {
        public const string Marker = "marker";
        public const string CaptureStart = "capture-start";
        public const string CaptureStop = "capture-stop";
        // Write sensors.json at the next poll (the viewer asks when its Settings window opens; otherwise every 10 minutes).
        public const string RefreshCatalog = "refresh-catalog";

        public string Command { get; set; } = "";
        public string Text { get; set; } = "";
        // capture-start only: the process whose frame times PresentMon records (a file name like "game.exe"; checked by
        // FrameCapture.SafeProcessName). Empty: none.
        public string Process { get; set; } = "";

        public static void Send(string command, string text) { Send(command, text, ""); }

        public static void Send(string command, string text, string process)
        {
            Directory.CreateDirectory(Paths.Commands);
            string path = Path.Combine(Paths.Commands, DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".json");
            Json.Write(path, new CollectorCommand { Command = command, Text = text ?? "", Process = process ?? "" });
        }

        // At most max requests, oldest first; each file is deleted after reading (also when it cannot be read). The folder
        // is admin-only (only the elevated viewer writes there), but the reading stays bounded anyway: a few KB per file,
        // and at most 100 names looked at per call.
        public static List<CollectorCommand> Take(int max)
        {
            var list = new List<CollectorCommand>();
            try
            {
                string dir = Paths.Commands;
                if (!Directory.Exists(dir)) return list;
                var names = Directory.EnumerateFiles(dir, "*.json").Take(100).ToList();
                if (names.Count == 0) return list;
                names.Sort(StringComparer.Ordinal);
                foreach (var f in names.Take(max))
                {
                    try
                    {
                        var c = ReadSmall(f);
                        if (c != null) list.Add(c);
                    }
                    catch { }
                    finally
                    {
                        try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); }
                        catch (Exception ex) { Log.Warn("Request " + f + " could not be deleted: " + ex.Message); }
                    }
                }
            }
            catch (Exception ex) { Log.Warn("Commands could not be read: " + ex.Message); }
            return list;
        }

        const int MaxBytes = 4096;

        static CollectorCommand ReadSmall(string path)
        {
            var buf = new byte[MaxBytes + 1];
            int n = 0;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                while (n < buf.Length) { int r = fs.Read(buf, n, buf.Length - n); if (r <= 0) break; n += r; }
            if (n > MaxBytes) return null;
            return System.Text.Json.JsonSerializer.Deserialize<CollectorCommand>(new ReadOnlySpan<byte>(buf, 0, n), Json.Options);
        }
    }
}
