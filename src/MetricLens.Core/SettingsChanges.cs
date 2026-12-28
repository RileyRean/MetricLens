using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using MetricLens.Collector;

namespace MetricLens
{
    // One setting that differs from the saved one. Old and New are empty when the setting is a list that is too long to
    // show ("Benchmark programs" changed).
    public sealed class SettingChange
    {
        public string Name { get; set; } = "";
        public string Old { get; set; } = "";
        public string New { get; set; } = "";

        public override string ToString() { return Old.Length == 0 && New.Length == 0 ? Name : Name + ": " + Old + " → " + New; }
    }

    // What the viewer's changes bar lists: the collector settings that were changed and not saved yet, by the names the
    // Collector pages use.
    public static class SettingsChanges
    {
        static readonly List<KeyValuePair<string, Func<CollectorSettings, string>>> Values = new List<KeyValuePair<string, Func<CollectorSettings, string>>>();
        static readonly List<KeyValuePair<string, Func<CollectorSettings, string>>> Lists = new List<KeyValuePair<string, Func<CollectorSettings, string>>>();

        static void Value(string name, Func<CollectorSettings, string> get) { Values.Add(new KeyValuePair<string, Func<CollectorSettings, string>>(name, get)); }
        static void Switch(string name, Func<CollectorSettings, bool> get) { Value(name, s => get(s) ? "on" : "off"); }
        static void Changed(string name, Func<CollectorSettings, string> get) { Lists.Add(new KeyValuePair<string, Func<CollectorSettings, string>>(name, get)); }

        static SettingsChanges()
        {
            Value("Reading interval", s => (s.IntervalMs / 1000.0).ToString("0.###", CultureInfo.CurrentCulture) + " s");
            Value("Force to disk every", s => s.FlushToDiskSeconds + " s");
            Switch("Read CPU", s => s.Cpu);
            Switch("Read GPU", s => s.Gpu);
            Switch("Read memory", s => s.Memory);
            Switch("Read battery", s => s.Battery);
            Switch("Read motherboard", s => s.Motherboard);
            Switch("Read drives", s => s.Storage);
            Switch("Read network", s => s.Network);
            Switch("Read fan controllers", s => s.Controller);
            Switch("Read power supply", s => s.Psu);
            Switch("Average core clock", s => s.Derived);
            Switch("Benchmark captures", s => s.AutoCapture);
            Value("Time before the start", s => s.PreRollSeconds + " s");
            Value("Time after the end", s => s.PostRollSeconds + " s");
            Value("Shortest run", s => s.MinBenchmarkSeconds + " s");
            Switch("Frame times", s => s.RecordFrames);
            Switch("Game captures", s => s.CaptureGames);
            Switch("Notice other games by their load", s => s.GameByLoad);
            Value("Processor load of a game", s => s.GameCpuLoad + " %");
            Value("GPU load of a game", s => s.GameGpuLoad + " %");
            Value("Time until a game counts", s => s.GameSeconds + " s");
            Value("Idle time that ends a game", s => s.GameIdleSeconds + " s");
            Switch("RogControl's settings in captures", s => s.ReadRogControl);
            Switch("Hardware errors", s => s.WatchWhea);
            Value("Recordings folder", s => string.IsNullOrEmpty(s.RecordingsFolder) ? "standard" : s.RecordingsFolder);
            Value("Delete sessions after", s => s.KeepSessionsDays + " days");
            Value("Space for sessions", s => s.MaxSessionsMB + " MB");
            Value("Delete captures after", s => s.KeepCapturesDays == 0 ? "never" : s.KeepCapturesDays + " days");
            Value("Space for captures", s => s.MaxCapturesMB == 0 ? "no limit" : s.MaxCapturesMB + " MB");
            Changed("Recorded sensors", s => Set(s.AutoTypes) + "|" + Set(s.Include) + "|" + Set(s.Exclude));
            Changed("Benchmark programs", s => Rules(s.Benchmarks));
            Changed("Games by name", s => Rules(s.Games));
            Changed("Game folders", s => Text(s.GameFolders));
            Changed("Programs that are not games", s => Text(s.GameIgnore));
            Changed("Alert rules", s => JsonSerializer.Serialize(s.Alerts ?? new List<AlertRule>()));
        }

        static string Set(IEnumerable<string> l) { return string.Join("\n", (l ?? Enumerable.Empty<string>()).Select(x => x.ToUpperInvariant()).Distinct().OrderBy(x => x, StringComparer.Ordinal)); }
        static string Text(IEnumerable<string> l) { return string.Join("\n", (l ?? Enumerable.Empty<string>()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0)); }
        static string Rules(IEnumerable<BenchmarkRule> l)
        {
            return string.Join("\n", (l ?? Enumerable.Empty<BenchmarkRule>()).Select(r => (r.Enabled ? "+" : "-") + (r.Name ?? "").Trim() + "=" + string.Join(",", (r.Processes ?? new List<string>()).Select(p => p.Trim()))));
        }

        public static List<SettingChange> Diff(CollectorSettings saved, CollectorSettings now)
        {
            var list = new List<SettingChange>();
            foreach (var v in Values)
            {
                string a = v.Value(saved), b = v.Value(now);
                if (!string.Equals(a, b, StringComparison.Ordinal)) list.Add(new SettingChange { Name = v.Key, Old = a, New = b });
            }
            foreach (var v in Lists)
                if (!string.Equals(v.Value(saved), v.Value(now), StringComparison.Ordinal)) list.Add(new SettingChange { Name = v.Key });
            return list;
        }

        // A copy that shares nothing with the original.
        public static CollectorSettings Copy(CollectorSettings s)
        {
            return JsonSerializer.Deserialize<CollectorSettings>(JsonSerializer.SerializeToUtf8Bytes(s, Json.Options), Json.Options);
        }
    }
}
