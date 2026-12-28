using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace MetricLens.Collector
{
    // A running process: its name (without .exe), the full path of its program ("" when Windows does not tell) and what it uses
    // (ProcessUsage; both NaN while that is not known, Gpu alone when Windows' GPU counters cannot be read).
    public sealed class ProcInfo
    {
        public string Name = "";
        public string Path = "";
        public float Cpu = float.NaN, Gpu = float.NaN;

        public ProcInfo() { }
        public ProcInfo(string name, string path = "", float gpu = float.NaN, float cpu = float.NaN)
        {
            Name = name ?? "";
            Path = path ?? "";
            Gpu = gpu;
            Cpu = cpu;
        }
    }

    // Finds a game that is being played, so it gets a capture like a benchmark. Three ways, in this order:
    //   - a game rule (CollectorSettings.Games, process patterns like a BenchmarkRule) matches a running process: at once; it
    //     ends when its process is gone;
    //   - a program from a game folder (CollectorSettings.GameFolders and KnownGames), or one found by its load before
    //     (FoundGames), draws on the GPU, however little: light games count, as in RogControl. Launchers' services that run all
    //     day in those folders draw nothing;
    //   - GameByLoad: any other program whose own load stays at GameGpuLoad % of the GPU, or GameCpuLoad % of the processor
    //     while it draws, for most of GameSeconds. It is added to FoundGames.
    // A game that was not named ends when its process is gone or it draws nothing for GameIdleSeconds (minimised, left open);
    // when it draws again it is found again. GameIgnore, NeverGames, benchmarks and switched-off rules never count.
    // While a benchmark runs only a named game counts.
    // The service runs as SYSTEM in session 0 and cannot see which window is in front. One game at a time: a hard working
    // one before a light one (Best), also while the light one is captured. Scanned on the benchmark scan's cadence (ScanSeconds), never per poll.
    public sealed class GameWatcher
    {
        // From this share of the GPU on a program draws. Where the GPU counters cannot be read, its processor use tells instead.
        const float DrawsGpu = 0.5f, DrawsCpu = 1f;
        // A longer time between two scans means that the PC slept.
        static readonly TimeSpan Gap = TimeSpan.FromMinutes(2);

        // Games whose own folder is known, for stores that have no folder for all their games (Battle.net installs each one
        // straight into Program Files). The folder names the game.
        static readonly string[] KnownGames =
        {
            "Escape from Tarkov", "Diablo II Resurrected", "Diablo III", "Diablo IV", "Overwatch", "World of Warcraft", "Hearthstone",
            "StarCraft", "StarCraft II", "Heroes of the Storm", "Warcraft III", "Call of Duty"
        };

        // Everything a program's processes use together.
        sealed class Use
        {
            public ProcInfo P;
            public string Key;
            public float Cpu, Gpu;
            public bool CpuKnown, GpuKnown;
            public bool Known { get { return CpuKnown || GpuKnown; } }
            public bool Draws { get { return GpuKnown ? Gpu >= DrawsGpu : CpuKnown && Cpu >= DrawsCpu; } }
        }

        struct Reading { public DateTime At; public double Seconds; public float Cpu, Gpu; }

        string _running, _process, _key;
        bool _named;
        DateTime? _idleSince, _lastScan;
        // The load of the programs that draw, over the last GameSeconds, by Key.
        readonly Dictionary<string, List<Reading>> _load = new Dictionary<string, List<Reading>>();

        // The games found by their load so far; the collector loads and saves it.
        public FoundGames Found = new FoundGames();

        // The game being captured now (null when none), and its process.
        public string Running { get { return _running; } }
        public string Process { get { return _process; } }

        // At most one change per scan. benchmark: a benchmark's capture is open (also in the time after its end).
        public BenchmarkChange Scan(CollectorSettings s, IList<ProcInfo> procs, DateTime now, bool benchmark = false)
        {
            procs = procs ?? new List<ProcInfo>();
            if (!s.CaptureGames)
            {
                _load.Clear();
                _lastScan = null;
                return _running != null ? End() : null;
            }
            var uses = Uses(procs);
            Measure(s, uses, now);

            Use u = null;
            if (_running != null)
            {
                if (!uses.TryGetValue(_key, out u)) return End();
                if (_named) return null;
                if (Excluded(s, u.P)) return End();
                if (u.Draws || !u.Known) _idleSince = null;
                else if (!_idleSince.HasValue) _idleSince = now;
                if (_idleSince.HasValue && (now - _idleSince.Value).TotalSeconds >= s.GameIdleSeconds) return End();
            }

            // Named games: at once, also instead of one that is not named.
            foreach (var p in procs)
            {
                var rule = s.Games.FirstOrDefault(r => r != null && r.Enabled && !string.IsNullOrWhiteSpace(r.Name) && BenchmarkWatcher.Matches(r, p.Name));
                if (rule != null) return u != null ? End() : Begin(rule.Name.Trim(), p, true);
            }

            bool runs = procs.Any(p => s.Benchmarks.Any(r => r != null && r.Enabled && BenchmarkWatcher.Matches(r, p.Name)));
            if (benchmark || (runs && s.AutoCapture)) return u != null ? End() : null;

            bool heavy;
            // Something light (a wallpaper, a launcher, a game left in the background) does not keep a real game from being captured.
            if (u != null) return !Heavy(s, u) && Best(s, uses, !runs, out heavy) is Use o && heavy && o != u ? End() : null;

            var best = Best(s, uses, !runs, out heavy);
            if (best == null) return null;
            string game = KnownGame(s, best.P);
            if (game != null) return Begin(game, best.P, false);
            string name = NameByPath(best.P);
            Found.Add(new FoundGame { Name = name, Process = best.P.Name, Path = best.P.Path });
            var ch = Begin(name, best.P, false);
            ch.NewlyFound = true;
            return ch;
        }

        // The program that is the game now: one that works hard before a light one, then the one that uses the GPU most. byLoad:
        // programs that are not known may count by their load.
        Use Best(CollectorSettings s, Dictionary<string, Use> uses, bool byLoad, out bool heavy)
        {
            foreach (var c in uses.Values.Where(x => x.Draws).Select(x => new { Use = x, Heavy = Heavy(s, x) })
                .OrderByDescending(x => x.Heavy).ThenByDescending(x => x.Use.Gpu).ThenByDescending(x => x.Use.Cpu))
            {
                var p = c.Use.P;
                if (Excluded(s, p)) continue;
                if (KnownGame(s, p) == null && !(byLoad && s.GameByLoad && c.Heavy && p.Path.Length > 0 && !WindowsOwn(p.Path) && !Ignored(p.Name, CollectorSettings.Runtimes))) continue;
                heavy = c.Heavy;
                return c.Use;
            }
            heavy = false;
            return null;
        }

        static Dictionary<string, Use> Uses(IList<ProcInfo> procs)
        {
            var uses = new Dictionary<string, Use>();
            foreach (var p in procs)
            {
                string k = Key(p);
                Use u;
                if (!uses.TryGetValue(k, out u)) uses[k] = u = new Use { P = p, Key = k };
                if (!float.IsNaN(p.Cpu)) { u.Cpu += p.Cpu; u.CpuKnown = true; }
                if (!float.IsNaN(p.Gpu)) { u.Gpu += p.Gpu; u.GpuKnown = true; }
            }
            return uses;
        }

        // Keeps _load in step. Only programs that draw are followed, so the hundreds of idle ones cost nothing.
        void Measure(CollectorSettings s, Dictionary<string, Use> uses, DateTime now)
        {
            var span = _lastScan.HasValue ? now - _lastScan.Value : TimeSpan.Zero;
            _lastScan = now;
            if (span < TimeSpan.Zero || span > Gap) { _load.Clear(); span = TimeSpan.Zero; }
            foreach (var k in _load.Keys.Where(k => !uses.ContainsKey(k)).ToList()) _load.Remove(k);
            foreach (var u in uses.Values)
            {
                List<Reading> list;
                if (!_load.TryGetValue(u.Key, out list))
                {
                    if (!u.Draws) continue;
                    _load[u.Key] = list = new List<Reading>();
                }
                // Without the GPU counters the processor use alone says too little about a program nobody knows.
                if (!u.GpuKnown) continue;
                list.Add(new Reading { At = now, Seconds = span.TotalSeconds, Cpu = u.Cpu, Gpu = u.Gpu });
                list.RemoveAll(r => (now - r.At).TotalSeconds >= Math.Max(1, s.GameSeconds));
                if (list.All(r => r.Gpu < DrawsGpu)) _load.Remove(u.Key);
            }
        }

        // Whether a program's load was at one of the two limits for three quarters of GameSeconds, so a short burst does not count. The processor counts only for a
        // program that draws: compilers, archivers and servers do not.
        bool Heavy(CollectorSettings s, Use u)
        {
            List<Reading> list;
            if (!u.Draws || !_load.TryGetValue(u.Key, out list)) return false;
            double seconds = list.Sum(r => r.Seconds);
            // The scans are not exact, so a little less than the whole time is enough.
            if (seconds <= 0 || seconds < s.GameSeconds * 0.9) return false;
            return list.Where(r => r.Gpu >= s.GameGpuLoad || r.Cpu >= s.GameCpuLoad).Sum(r => r.Seconds) >= seconds * 0.75;
        }

        BenchmarkChange Begin(string name, ProcInfo p, bool named)
        {
            _running = name;
            _process = p.Name;
            _key = Key(p);
            _named = named;
            _idleSince = null;
            return new BenchmarkChange { Name = name, Process = p.Name, Started = true };
        }

        BenchmarkChange End()
        {
            var end = new BenchmarkChange { Name = _running, Process = _process, Started = false };
            _running = _process = _key = null;
            _idleSince = null;
            return end;
        }

        static string Key(ProcInfo p) { return (p.Name ?? "").ToUpperInvariant() + "|" + (p.Path ?? "").ToUpperInvariant(); }

        // Not a game: on the list of those, a benchmark, or a rule the user switched off.
        static bool Excluded(CollectorSettings s, ProcInfo p)
        {
            return Ignored(p.Name, s.GameIgnore) || Ignored(p.Name, CollectorSettings.NeverGames)
                || s.Benchmarks.Any(r => r != null && BenchmarkWatcher.Matches(r, p.Name))
                || s.Games.Any(r => r != null && !r.Enabled && BenchmarkWatcher.Matches(r, p.Name));
        }

        // The game's name when the program is in a game folder or was found before; null for any other program.
        string KnownGame(CollectorSettings s, ProcInfo p)
        {
            string game;
            if (InGameFolder(p.Path, s.GameFolders, out game)) return game.Length > 0 ? game : p.Name;
            string folder = (p.Path ?? "").Replace('/', '\\').Split('\\').SkipLast(1).FirstOrDefault(x => KnownGames.Contains(x, StringComparer.OrdinalIgnoreCase));
            if (folder != null) return folder;
            var found = s.GameByLoad ? Found.ByPath(p.Path) : null;
            return found != null ? found.Name : null;
        }

        static bool WindowsOwn(string path) { return path.IndexOf(@":\Windows\", StringComparison.OrdinalIgnoreCase) == 1; }

        // Inside a game's folder, not its name: Unreal games are in Game\Binaries\Win64.
        static readonly string[] Technical = { "Binaries", "Win64", "Win32", "WinGDK", "x64", "x86", "x86_64", "amd64", "bin", "bin64", "bin32", "Release", "Retail", "Shipping", "Content", "System", "Client", "Game" };
        // Places for many things: a program right in one is named by itself.
        static readonly string[] Places = { "Program Files", "Program Files (x86)", "ProgramData", "Programs", "Games", "Hry", "Apps", "Tools", "Software", "Portable", "Emulators", "Desktop", "Downloads", "Documents", "Users", "Local", "Roaming", "LocalLow", "AppData", "Temp", "Packages", "WindowsApps" };

        // The name of a game found by its load: the folder it is installed in ("D:\Hry\Factorio\bin\x64\factorio.exe" is
        // Factorio), or its program's name when that folder says nothing.
        public static string NameByPath(ProcInfo p)
        {
            var parts = (p.Path ?? "").Replace('/', '\\').Split('\\');
            int i = parts.Length - 2;
            while (i > 1 && Technical.Contains(parts[i], StringComparer.OrdinalIgnoreCase)) i--;
            string name = i >= 1 ? parts[i].Trim() : "";
            bool profile = i == 2 && string.Equals(parts[1], "Users", StringComparison.OrdinalIgnoreCase);
            if (name.Length == 0 || profile || Places.Contains(name, StringComparer.OrdinalIgnoreCase) || Technical.Contains(name, StringComparer.OrdinalIgnoreCase)) name = p.Name;
            // A Store app's folder: "Publisher.Game_1.2.3.0_x64__8wekyb3d8bbwe".
            if (i > 1 && string.Equals(parts[i - 1], "WindowsApps", StringComparison.OrdinalIgnoreCase) && name.IndexOf('_') > 0) name = name.Substring(0, name.IndexOf('_'));
            return name.Length > 80 ? name.Substring(0, 80) : name;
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

        // Every process with its use (ProcessUsage) and its program's path (QueryFullProcessImageName with the least access, which SYSTEM gets for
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
                var ids = new List<int>(all.Length);
                foreach (var p in all) ids.Add(p.Id);
                var uses = OperatingSystem.IsWindows() ? ProcessUsage.Latest(ids) : null;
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
                        // Windows does not always tell the path of a program that is just starting.
                        else if (info.Path.Length == 0 && OperatingSystem.IsWindows()) info.Path = ImagePath(id);
                        ProcUse use;
                        if (uses == null || !uses.TryGetValue(id, out use)) use = new ProcUse { Cpu = float.NaN, Gpu = float.NaN };
                        info.Cpu = use.Cpu;
                        info.Gpu = use.Gpu;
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
