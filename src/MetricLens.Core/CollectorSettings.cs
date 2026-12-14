using System;
using System.Collections.Generic;
using System.Linq;

namespace MetricLens
{
    // A program that starts a capture when it runs. Processes are matched by name without ".exe", case is ignored,
    // '*' matches any text, and a name starting with '!' excludes matching processes (for example "!3DMark" to skip the launcher).
    public sealed class BenchmarkRule
    {
        public string Name { get; set; } = "";
        public List<string> Processes { get; set; } = new List<string>();
        public bool Enabled { get; set; } = true;

        public BenchmarkRule() { }
        public BenchmarkRule(string name, params string[] processes) { Name = name; Processes = processes.ToList(); }
    }

    // What the collector measures and keeps. Saved as %ProgramData%\MetricLens\settings.json; the collector reloads it
    // within a poll when the file changes.
    public sealed class CollectorSettings
    {
        public int Version { get; set; } = 1;

        // ---------- sampling ----------
        public int IntervalMs { get; set; } = 1000;
        // How often the recording is forced to the disk itself (not only the Windows cache). A PC crash loses at most this much.
        public int FlushToDiskSeconds { get; set; } = 2;

        // ---------- hardware LibreHardwareMonitor opens ----------
        public bool Cpu { get; set; } = true;
        public bool Gpu { get; set; } = true;
        public bool Memory { get; set; } = true;
        public bool Battery { get; set; } = true;
        // Motherboard sensors (Super I/O chips: voltages, board fans) are slower to read and absent on many laptops.
        public bool Motherboard { get; set; } = false;
        public bool Storage { get; set; } = false;
        public bool Network { get; set; } = false;
        public bool Controller { get; set; } = false;
        public bool Psu { get; set; } = false;

        // ---------- which sensors are recorded ----------
        // A sensor is recorded when its id is in Include, or its type is in AutoTypes and its id is not in Exclude.
        // New hardware therefore shows up on its own for the chosen types.
        public List<string> AutoTypes { get; set; } = DefaultTypes();
        public List<string> Include { get; set; } = new List<string>();
        public List<string> Exclude { get; set; } = new List<string>();
        // Average and fastest core clock, computed from the CPU's per-core clocks.
        public bool Derived { get; set; } = true;

        // ---------- benchmark captures ----------
        public bool AutoCapture { get; set; } = true;
        public int PreRollSeconds { get; set; } = 60;
        public int PostRollSeconds { get; set; } = 60;
        // A benchmark that ran for less than this (a launcher opened and closed) does not keep its capture.
        public int MinBenchmarkSeconds { get; set; } = 10;
        public List<BenchmarkRule> Benchmarks { get; set; } = DefaultBenchmarks();

        // ---------- storage ----------
        public int KeepSessionsDays { get; set; } = 30;
        public int MaxSessionsMB { get; set; } = 4096;
        // 0 = keep captures until you delete them.
        public int KeepCapturesDays { get; set; } = 0;

        public static List<string> DefaultTypes()
        {
            return new List<string> { "Temperature", "Load", "Clock", "Power", "Fan", "Control", "Level" };
        }

        public static List<BenchmarkRule> DefaultBenchmarks()
        {
            return new List<BenchmarkRule>
            {
                new BenchmarkRule("3DMark", "3DMark*"),
                new BenchmarkRule("PCMark", "PCMark*"),
                new BenchmarkRule("Cinebench", "Cinebench*"),
                new BenchmarkRule("Geekbench", "Geekbench*"),
                new BenchmarkRule("Unigine", "Superposition", "Heaven", "Valley"),
                new BenchmarkRule("FurMark", "FurMark*"),
                new BenchmarkRule("OCCT", "OCCT"),
                new BenchmarkRule("Prime95", "prime95"),
                new BenchmarkRule("y-cruncher", "y-cruncher"),
                new BenchmarkRule("Corona", "CoronaBenchmark"),
                new BenchmarkRule("AIDA64", "aida64") { Enabled = false }
            };
        }

        public bool IsRecorded(SensorInfo s)
        {
            if (s == null) return false;
            if (Exclude.Contains(s.Id, StringComparer.OrdinalIgnoreCase)) return false;
            if (Include.Contains(s.Id, StringComparer.OrdinalIgnoreCase)) return true;
            if (s.Id.StartsWith(SensorInfo.DerivedPrefix, StringComparison.OrdinalIgnoreCase)) return Derived;
            return AutoTypes.Contains(s.Type, StringComparer.OrdinalIgnoreCase);
        }

        // Turns one sensor on or off with the fewest list entries.
        public void SetRecorded(SensorInfo s, bool on)
        {
            Include.RemoveAll(x => string.Equals(x, s.Id, StringComparison.OrdinalIgnoreCase));
            Exclude.RemoveAll(x => string.Equals(x, s.Id, StringComparison.OrdinalIgnoreCase));
            bool byType = s.Id.StartsWith(SensorInfo.DerivedPrefix, StringComparison.OrdinalIgnoreCase)
                ? Derived
                : AutoTypes.Contains(s.Type, StringComparer.OrdinalIgnoreCase);
            if (on && !byType) Include.Add(s.Id);
            if (!on && byType) Exclude.Add(s.Id);
        }

        // Repairs missing lists and out-of-range numbers from a hand-edited or older file.
        public CollectorSettings Normalize()
        {
            if (AutoTypes == null) AutoTypes = DefaultTypes();
            if (Include == null) Include = new List<string>();
            if (Exclude == null) Exclude = new List<string>();
            if (Benchmarks == null) Benchmarks = DefaultBenchmarks();
            Benchmarks.RemoveAll(b => b == null);
            foreach (var b in Benchmarks)
            {
                if (b.Name == null) b.Name = "";
                if (b.Processes == null) b.Processes = new List<string>();
                b.Processes.RemoveAll(string.IsNullOrWhiteSpace);
            }
            IntervalMs = Clamp(IntervalMs, 250, 60000);
            FlushToDiskSeconds = Clamp(FlushToDiskSeconds, 0, 300);
            PreRollSeconds = Clamp(PreRollSeconds, 0, 1800);
            PostRollSeconds = Clamp(PostRollSeconds, 0, 1800);
            MinBenchmarkSeconds = Clamp(MinBenchmarkSeconds, 0, 3600);
            KeepSessionsDays = Clamp(KeepSessionsDays, 1, 3650);
            MaxSessionsMB = Clamp(MaxSessionsMB, 50, 1024 * 1024);
            KeepCapturesDays = Clamp(KeepCapturesDays, 0, 3650);
            return this;
        }

        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }

        // Settings that need a new recording file (the columns change) or a new sensor reader.
        public string HardwareKey()
        {
            return string.Join(",", Cpu, Gpu, Memory, Battery, Motherboard, Storage, Network, Controller, Psu);
        }

        public string ColumnsKey()
        {
            return HardwareKey() + "|" + Derived + "|" + string.Join(",", AutoTypes.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                + "|" + string.Join(",", Include.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                + "|" + string.Join(",", Exclude.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        }

        public static CollectorSettings Load()
        {
            var s = Json.Read<CollectorSettings>(Paths.Settings) ?? new CollectorSettings();
            return s.Normalize();
        }

        public void Save() { Json.Write(Paths.Settings, Normalize()); }
    }
}
