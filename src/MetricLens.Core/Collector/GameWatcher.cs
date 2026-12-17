using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace MetricLens.Collector
{
    // A running process: its name (without .exe) and the full path of its program ("" when Windows does not tell).
    public sealed class ProcInfo
    {
        public string Name = "";
        public string Path = "";

        public ProcInfo() { }
        public ProcInfo(string name, string path = "") { Name = name ?? ""; Path = path ?? ""; }
    }

    // Finds a game that is being played, so it gets a capture like a benchmark. Two ways:
    //   - a game rule (CollectorSettings.Games, process patterns like a BenchmarkRule) matches a running process: at once;
    //   - a process from a game folder (CollectorSettings.GameFolders: steamapps\common, Epic Games, GOG, XboxGames, ...)
    //     runs while the GPU load is at or above GameGpuLoad % at every scan for GameSeconds: then that is a game.
    // The service runs as SYSTEM in session 0 and sees only process names and paths, not which window is in front, so a
    // game left running in the background still counts while it loads the GPU. One game at a time; it ends when its
    // process is gone. Scanned on the benchmark scan's cadence (ScanSeconds), never per poll.
    public sealed class GameWatcher
    {
        string _running, _process, _key;
        string _candidate;
        DateTime _since;

        // The game being captured now (null when none), and its process.
        public string Running { get { return _running; } }
        public string Process { get { return _process; } }

        public BenchmarkChange Scan(CollectorSettings s, IList<ProcInfo> procs, float gpuLoad, DateTime now)
        {
            procs = procs ?? new List<ProcInfo>();
            if (_running != null)
            {
                bool still = s.CaptureGames && procs.Any(p => Key(p) == _key);
                if (still) return null;
                var end = new BenchmarkChange { Name = _running, Process = _process, Started = false };
                _running = _process = _key = null;
                _candidate = null;
                return end;
            }
            if (!s.CaptureGames) { _candidate = null; return null; }

            // Named games: at once.
            foreach (var r in s.Games)
            {
                if (r == null || !r.Enabled || string.IsNullOrWhiteSpace(r.Name)) continue;
                var hit = procs.FirstOrDefault(p => BenchmarkWatcher.Matches(r, p.Name));
                if (hit != null) return Begin(r.Name.Trim(), hit);
            }

            // A process from a game folder while the GPU works hard.
            ProcInfo cand = null;
            string game = null;
            foreach (var p in procs)
            {
                string g;
                if (!InGameFolder(p.Path, s.GameFolders, out g) || Ignored(p.Name, s.GameIgnore) || IsBenchmark(s, p.Name)) continue;
                cand = p;
                game = g;
                break;
            }
            if (cand == null || float.IsNaN(gpuLoad) || gpuLoad < s.GameGpuLoad) { _candidate = null; return null; }
            string key = Key(cand);
            if (_candidate != key) { _candidate = key; _since = now; }
            if ((now - _since).TotalSeconds < s.GameSeconds) return null;
            return Begin(game.Length > 0 ? game : cand.Name, cand);
        }

        BenchmarkChange Begin(string name, ProcInfo p)
        {
            _running = name;
            _process = p.Name;
            _key = Key(p);
            _candidate = null;
            return new BenchmarkChange { Name = name, Process = p.Name, Started = true };
        }

        static string Key(ProcInfo p) { return (p.Name ?? "").ToUpperInvariant() + "|" + (p.Path ?? "").ToUpperInvariant(); }

        static bool IsBenchmark(CollectorSettings s, string name)
        {
            foreach (var r in s.Benchmarks) if (r != null && r.Enabled && BenchmarkWatcher.Matches(r, name)) return true;
            return false;
        }

        // Whether a program's path is inside one of the game folders ("\steamapps\common\" anywhere in the path, or a full
        // folder such as "D:\Games\"), and the game's name: the folder right after it ("Cyberpunk 2077"; for a Store
        // package "Microsoft.Forza_1.0.0.0_x64__8wekyb3d8bbwe" the part before the first '_').
        public static bool InGameFolder(string path, IList<string> folders, out string game)
        {
            game = "";
            string p = (path ?? "").Replace('/', '\\');
            if (p.Length == 0 || folders == null) return false;
            foreach (var raw in folders)
            {
                string f = (raw ?? "").Trim().Replace('/', '\\');
                if (f.Length == 0) continue;
                if (!f.EndsWith("\\")) f += "\\";
                int at = p.IndexOf(f, StringComparison.OrdinalIgnoreCase);
                if (at < 0) continue;
                // A fragment ("\steamapps\common\") may be anywhere; a full folder ("D:\Games\") only at the start.
                if (f[0] != '\\' && at != 0) continue;
                string rest = p.Substring(at + f.Length);
                int sep = rest.IndexOf('\\');
                // The program itself directly in the folder: no game folder to name it by.
                if (sep <= 0) { game = ""; return true; }
                game = rest.Substring(0, sep);
                if (f.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    int u = game.IndexOf('_');
                    if (u > 0) game = game.Substring(0, u);
                }
                game = game.Trim();
                if (game.Length > 80) game = game.Substring(0, 80);
                return true;
            }
            return false;
        }

        // Launchers, crash reporters, anti-cheat and installers that live in game folders too (patterns as in BenchmarkRule).
        public static bool Ignored(string name, IList<string> ignore)
        {
            if (ignore == null) return false;
            string n = (name ?? "");
            if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
            foreach (var raw in ignore)
            {
                string pat = (raw ?? "").Trim();
                if (pat.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) pat = pat.Substring(0, pat.Length - 4);
                if (pat.Length > 0 && BenchmarkWatcher.Wildcard(pat, n)) return true;
            }
            return false;
        }

        // ---------- the process list with paths ----------

        // Paths by process id, kept while the process (same id and name) runs: a scan asks Windows only about new ones.
        static readonly Dictionary<int, ProcInfo> Known = new Dictionary<int, ProcInfo>();
        static readonly object Lock = new object();

        // Every process with its program's path (QueryFullProcessImageName with the least access, which SYSTEM gets for
        // nearly every process; "" where it is refused). On other systems the path stays "".
        public static List<ProcInfo> Processes()
        {
            var list = new List<ProcInfo>();
            System.Diagnostics.Process[] all;
            try { all = System.Diagnostics.Process.GetProcesses(); }
            catch (Exception ex) { Log.Warn("Process list failed: " + ex.Message); return list; }
            lock (Lock)
            {
                var seen = new HashSet<int>();
                foreach (var p in all)
                {
                    try
                    {
                        int id = p.Id;
                        string name = p.ProcessName;
                        seen.Add(id);
                        ProcInfo info;
                        if (!Known.TryGetValue(id, out info) || info.Name != name)
                        {
                            info = new ProcInfo(name, OperatingSystem.IsWindows() ? ImagePath(id) : "");
                            Known[id] = info;
                        }
                        list.Add(info);
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
                foreach (var id in Known.Keys.Where(k => !seen.Contains(k)).ToList()) Known.Remove(id);
            }
            return list;
        }

        static string ImagePath(int pid)
        {
            const uint QueryLimited = 0x1000;
            IntPtr h = OpenProcess(QueryLimited, false, (uint)pid);
            if (h == IntPtr.Zero) return "";
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString(0, size) : "";
            }
            finally { CloseHandle(h); }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, StringBuilder name, ref int size);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);
    }
}
