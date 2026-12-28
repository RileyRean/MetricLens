using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace MetricLens.Collector
{
    public sealed class BenchmarkChange
    {
        public string Name = "";
        public string Process = "";
        public bool Started;
        // A game that was noticed by its load for the first time (GameWatcher).
        public bool NewlyFound;
    }

    // Finds running benchmarks by process name and reports when one starts or ends.
    public sealed class BenchmarkWatcher
    {
        readonly Dictionary<string, string> _running = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyDictionary<string, string> Running { get { return _running; } }

        public static List<string> ProcessNames()
        {
            var names = new List<string>();
            Process[] all;
            try { all = Process.GetProcesses(); }
            catch (Exception ex) { Log.Warn("Process list failed: " + ex.Message); return names; }
            foreach (var p in all)
            {
                try { names.Add(p.ProcessName); } catch { }
                finally { p.Dispose(); }
            }
            return names;
        }

        public List<BenchmarkChange> Scan(IEnumerable<BenchmarkRule> rules, IEnumerable<string> processes)
        {
            var now = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var procs = processes.ToList();
            foreach (var r in rules)
            {
                if (!r.Enabled || string.IsNullOrWhiteSpace(r.Name) || now.ContainsKey(r.Name)) continue;
                string hit = procs.FirstOrDefault(p => Matches(r, p));
                if (hit != null) now[r.Name] = hit;
            }
            var changes = new List<BenchmarkChange>();
            foreach (var kv in now)
                if (!_running.ContainsKey(kv.Key)) changes.Add(new BenchmarkChange { Name = kv.Key, Process = kv.Value, Started = true });
            foreach (var kv in _running)
                if (!now.ContainsKey(kv.Key)) changes.Add(new BenchmarkChange { Name = kv.Key, Process = kv.Value, Started = false });
            _running.Clear();
            foreach (var kv in now) _running[kv.Key] = kv.Value;
            return changes;
        }

        public static bool Matches(BenchmarkRule rule, string process)
        {
            string p = StripExe(process);
            bool hit = false;
            foreach (var raw in rule.Processes)
            {
                string pat = (raw ?? "").Trim();
                if (pat.Length == 0) continue;
                if (pat.StartsWith("!"))
                {
                    if (Wildcard(StripExe(pat.Substring(1).Trim()), p)) return false;
                }
                else if (Wildcard(StripExe(pat), p)) hit = true;
            }
            return hit;
        }

        static string StripExe(string s)
        {
            s = s ?? "";
            return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s.Substring(0, s.Length - 4) : s;
        }

        // '*' matches any text (also none); case is ignored.
        public static bool Wildcard(string pattern, string text)
        {
            int p = 0, t = 0, star = -1, mark = 0;
            while (t < text.Length)
            {
                if (p < pattern.Length && pattern[p] != '*' && char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t])) { p++; t++; }
                else if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = t; }
                else if (star >= 0) { p = star + 1; t = ++mark; }
                else return false;
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }
    }
}
