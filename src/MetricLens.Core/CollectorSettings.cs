using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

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
        // 2: games are found by their own load and drawing (Normalize brings older files up to date).
        public int Version { get; set; } = 2;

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
        // Frame times of the game or benchmark during a capture whose process is known, through PresentMon (only once the
        // viewer downloaded the pinned build into tools\; see FrameCapture). Without PresentMon this does nothing.
        public bool RecordFrames { get; set; } = true;
        public List<BenchmarkRule> Benchmarks { get; set; } = DefaultBenchmarks();

        // ---------- game captures (GameWatcher) ----------
        // Games get captures like benchmarks: a process matching Games at once; a program from one of GameFolders as soon as it
        // draws, however light it is; and, with GameByLoad, any other program that uses at least GameGpuLoad % of the GPU or
        // GameCpuLoad % of the processor over GameSeconds, which is remembered (FoundGames). GameIgnore: programs that never count.
        public bool CaptureGames { get; set; } = true;
        public bool GameByLoad { get; set; } = true;
        // The program's own load, not the PC's. The limits are RogControl's: videos, browsers and the desktop stay below 40 %
        // of the GPU, and one busy background program below a quarter of the processor.
        public int GameGpuLoad { get; set; } = 40;
        public int GameCpuLoad { get; set; } = 25;
        public int GameSeconds { get; set; } = 60;
        // A game that is not in Games ends when it draws nothing for this long.
        public int GameIdleSeconds { get; set; } = 60;
        public List<string> GameFolders { get; set; } = DefaultGameFolders();
        public List<BenchmarkRule> Games { get; set; } = new List<BenchmarkRule>();
        public List<string> GameIgnore { get; set; } = DefaultGameIgnore();
        // Write RogControl's settings (%ProgramData%\RogControl\state.json, see RogControlState) into each capture.
        public bool ReadRogControl { get; set; } = true;

        // ---------- hardware errors and alerts ----------
        // Watch the System event log for WHEA-Logger events (hardware errors) and mark them in the recordings.
        public bool WatchWhea { get; set; } = true;
        public List<AlertRule> Alerts { get; set; } = DefaultAlerts();

        // ---------- storage ----------
        // Where sessions, captures and kept recordings go; "" = the data folder (%ProgramData%\MetricLens, Paths.Root).
        // settings.json is writable by administrators only, so this cannot be used to make the SYSTEM service write
        // somewhere an ordinary user chose. It is still checked (CheckRecordingsFolder), and the service checks and protects
        // the folder before it writes there (CollectorEngine.PrepareFolder): users may be able to write near it.
        public string RecordingsFolder { get; set; } = "";
        // Recordings folders used before (newest last, at most 10): the viewer adds the old one when the folder changes and
        // its recordings stay there. Listed and cleaned up like the folder in use, never written to (Paths.OldRecordingsBases).
        public List<string> OldRecordingsFolders { get; set; } = new List<string>();
        public int KeepSessionsDays { get; set; } = 30;
        public int MaxSessionsMB { get; set; } = 4096;
        // Captures older than this are deleted; 0 = keep them until you delete them. Kept recordings are never deleted.
        public int KeepCapturesDays { get; set; } = 90;
        // Then the oldest captures are deleted while all captures take more than this (a benchmark left running, or many
        // capture requests, cannot fill the drive). Kept recordings do not count. 0: no limit. Not used when
        // KeepCapturesDays is 0 (captures kept until the user deletes them).
        public int MaxCapturesMB { get; set; } = 2048;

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

        // Folders games are installed in, as path fragments (anywhere in a program's path) or full folders ("D:\Games\").
        public static List<string> DefaultGameFolders()
        {
            return new List<string>
            {
                // Not \WindowsApps\: every Store app (Photos, Teams, Store helpers) lives there. Xbox app games go to
                // \XboxGames\ by default.
                @"\steamapps\common\", @"\Epic Games\", @"\GOG Galaxy\Games\", @"\GOG Games\", @"\XboxGames\",
                @"\Riot Games\", @"\Ubisoft Game Launcher\games\",
                @"\EA Games\", @"\Electronic Arts\", @"\Battle.net\", @"\Rockstar Games\",
                @"\Origin Games\", @"\Ubisoft Games\", @"\Battlestate Games\"
            };
        }

        // Processes in game folders that are not the game (patterns as in BenchmarkRule).
        public static List<string> DefaultGameIgnore()
        {
            return new List<string>
            {
                "*launcher*", "*crash*", "*report*", "*setup*", "*install*", "*redist*", "vc_redist*", "dxsetup", "*updater*",
                "EasyAntiCheat*", "BEService*", "*anticheat*", "steamwebhelper", "EpicWebHelper", "*helper", "UnityCrashHandler*",
                "CefSharp*", "QtWebEngineProcess", "*overlay*", "GalaxyClient*", "Battle.net*", "Agent", "RiotClient*", "EADesktop*",
                "Origin*", "upc", "UbisoftConnect*", "GameBar*", "XboxPcApp*", "gamingservices*",
                // Background services of launchers that run all day from their folders.
                "EABackground*", "EAConnect*", "Link2EA*", "EACefSubProcess*", "EALocalHost*", "EAAntiCheat*", "EOSOverlay*",
                "EpicOnlineServices*", "*Service", "*Svc", "SocialClub*", "Rockstar*Launcher*", "RockstarErrorHandler*",
                "Uplay*", "UbisoftExtension*", "GalaxyCommunication*", "GalaxyPeer*", "vgc", "vgtray", "*WebHelper*", "steam",
                "BlizzardBrowser*", "BsgLauncher*", "LeagueClient*", "Riot Client*",
                // Tools from Steam that draw all day.
                "wallpaper32", "wallpaper64", "webwallpaper*", "wallpaperservice*", "ui32", "vrserver", "vrmonitor", "vrcompositor",
                "vrdashboard", "vrwebhelper", "steamtours", "LosslessScaling", "Soundpad", "Rainmeter"
            };
        }

        // Programs that draw or work hard and are never a game, in a game folder or not (Steam sells some of them). Not a setting,
        // so it grows with updates; a game that has one of these names can still be listed by name.
        public static readonly string[] NeverGames =
        {
            // Browsers, players, streaming and calls,
            "chrome", "msedge", "msedgewebview2", "firefox", "brave", "opera", "vivaldi", "arc", "librewolf", "waterfox", "thorium",
            "zen", "discord*", "spotify", "vlc", "mpv*", "mpc-hc*", "mpc-be*", "PotPlayer*", "plex*", "obs64", "obs32", "Streamlabs*",
            "MedalEncoder", "Medal", "parsecd", "sunshine", "moonlight", "TeamViewer*", "AnyDesk", "NVIDIA*", "nvcontainer",
            "RadeonSoftware", "ShareX", "Zoom", "ms-teams", "Teams", "slack", "Telegram", "WhatsApp*", "Signal", "Webex*", "CiscoCollab*", "Skype",
            // video, pictures, 3D and CAD,
            "HandBrake*", "ffmpeg", "StaxRip", "Resolve", "fuscript", "Adobe*", "AfterFX", "Photoshop", "Illustrator", "Lightroom*",
            "Media Encoder", "Topaz*", "blender*", "3dsmax", "maya", "Cinema 4D", "Houdini*", "KeyShot*", "acad", "Revit", "SLDWORKS",
            "Fusion360", "FreeCAD", "PrusaSlicer", "prusa-slicer", "OrcaSlicer", "orca-slicer", "bambu-studio", "Cura", "UltiMaker-Cura",
            // tools of developers, archives, virtual machines and AI,
            "devenv", "Code", "Cursor", "rider64", "idea64", "pycharm64", "studio64", "UnrealEditor*", "UE4Editor*", "Unity", "Unity Hub",
            "godot*", "msbuild", "cl", "clang*", "rustc", "gcc", "link", "7z*", "WinRAR", "vmware*", "VirtualBox*", "ollama*",
            "LM Studio", "claude",
            // and tests, scanners and RogControl and MetricLens themselves.
            "MsMpEng", "Wireshark", "HWiNFO*", "GPU-Z*", "cpuz*", "MSIAfterburner", "RTSS*", "MetricLens*", "RogControl*"
        };

        // What games and other programs alike are run with: these count in a game folder or by name, not by their load.
        public static readonly string[] Runtimes = { "java", "python*", "node", "dotnet" };

        // Alert rules a new installation starts with (all can be changed or removed in Settings, Alerts).
        public static List<AlertRule> DefaultAlerts()
        {
            return new List<AlertRule>
            {
                new AlertRule(AlertTargets.CpuTemp, false, 95, 10),
                new AlertRule(AlertTargets.GpuHotSpot, false, 105, 10),
                new AlertRule(AlertTargets.GpuTemp, false, 87, 30, false),
                new AlertRule(AlertTargets.Whea, false, 0, 0) { CooldownSeconds = 60 }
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

        // The recommended sensors are the ones a new installation records: the default types, every core included, and
        // MetricLens's own averages. Which hardware is read is chosen with its own switches (the page sets them to their defaults too).
        public bool HasRecommendedSensors()
        {
            return Derived && Include.Count == 0 && Exclude.Count == 0
                && new HashSet<string>(AutoTypes, StringComparer.OrdinalIgnoreCase).SetEquals(DefaultTypes());
        }

        public void UseRecommendedSensors()
        {
            AutoTypes = DefaultTypes();
            Include = new List<string>();
            Exclude = new List<string>();
            Derived = true;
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
            RecordingsFolder = (RecordingsFolder ?? "").Trim();
            OldRecordingsFolders = NormalizeOld(OldRecordingsFolders, Paths.RecordingsBase(this));
            Benchmarks.RemoveAll(b => b == null);
            foreach (var b in Benchmarks)
            {
                if (b.Name == null) b.Name = "";
                if (b.Processes == null) b.Processes = new List<string>();
                b.Processes.RemoveAll(string.IsNullOrWhiteSpace);
            }
            if (GameFolders == null) GameFolders = DefaultGameFolders();
            if (GameIgnore == null) GameIgnore = DefaultGameIgnore();
            if (Games == null) Games = new List<BenchmarkRule>();
            if (Alerts == null) Alerts = DefaultAlerts();
            if (Version < 2)
            {
                // Before, these two were for game folders and the load of the whole GPU; now they are for programs nobody knows, so
                // low values set for light games would let everything in. The lists are saved whole, so what the defaults
                // gained since is added to them once.
                GameGpuLoad = GameGpuLoad == 60 ? 40 : Math.Max(40, GameGpuLoad);
                GameSeconds = Math.Max(60, GameSeconds);
                GameFolders = GameFolders.Union(DefaultGameFolders(), StringComparer.OrdinalIgnoreCase).ToList();
                GameIgnore = GameIgnore.Union(DefaultGameIgnore(), StringComparer.OrdinalIgnoreCase).ToList();
                Version = 2;
            }
            GameFolders = GameFolders.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Take(100).ToList();
            GameIgnore = GameIgnore.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Take(500).ToList();
            Games.RemoveAll(b => b == null);
            foreach (var b in Games)
            {
                if (b.Name == null) b.Name = "";
                if (b.Processes == null) b.Processes = new List<string>();
                b.Processes.RemoveAll(string.IsNullOrWhiteSpace);
            }
            Alerts.RemoveAll(a => a == null);
            if (Alerts.Count > 50) Alerts.RemoveRange(50, Alerts.Count - 50);
            foreach (var a in Alerts) a.Normalize();
            GameGpuLoad = Clamp(GameGpuLoad, 1, 100);
            GameCpuLoad = Clamp(GameCpuLoad, 1, 100);
            GameSeconds = Clamp(GameSeconds, 0, 3600);
            GameIdleSeconds = Clamp(GameIdleSeconds, 5, 3600);
            IntervalMs = Clamp(IntervalMs, 250, 60000);
            FlushToDiskSeconds = Clamp(FlushToDiskSeconds, 0, 300);
            PreRollSeconds = Clamp(PreRollSeconds, 0, 1800);
            PostRollSeconds = Clamp(PostRollSeconds, 0, 1800);
            MinBenchmarkSeconds = Clamp(MinBenchmarkSeconds, 0, 3600);
            KeepSessionsDays = Clamp(KeepSessionsDays, 1, 3650);
            MaxSessionsMB = Clamp(MaxSessionsMB, 50, 1024 * 1024);
            KeepCapturesDays = Clamp(KeepCapturesDays, 0, 3650);
            // 0: no size limit.
            MaxCapturesMB = MaxCapturesMB <= 0 ? 0 : Clamp(MaxCapturesMB, 50, 1024 * 1024);
            return this;
        }

        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }

        // No blanks or duplicates, never the folder in use or the data folder (both are listed anyway), the newest 10.
        static List<string> NormalizeOld(List<string> folders, string inUse)
        {
            var list = new List<string>();
            if (folders == null) return list;
            foreach (var f in folders)
            {
                string t = (f ?? "").Trim();
                if (t.Length == 0 || Paths.SameFolder(t, Paths.Root) || Paths.SameFolder(t, inUse) || list.Any(x => Paths.SameFolder(x, t))) continue;
                list.Add(t);
            }
            if (list.Count > 10) list.RemoveRange(0, list.Count - 10);
            return list;
        }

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

        // Rough size of one day of recording, for choosing the interval: the time and separators take about 24 bytes per sample,
        // a value about 6 (most readings are short numbers like "45.1" or "3800").
        public static long EstimateBytesPerDay(int columns, int intervalMs)
        {
            if (intervalMs < 1) intervalMs = 1;
            if (columns < 0) columns = 0;
            long samples = 24L * 3600 * 1000 / intervalMs;
            return samples * (24 + 6L * columns);
        }

        // Bytes of a frames side file per hour of a capture with frame times (RecordFrames): one line of about 20 bytes
        // ("12.345,16.67,24.1") per frame. These count toward MaxCapturesMB like the captures themselves.
        public static long EstimateFrameBytesPerHour(double fps)
        {
            if (double.IsNaN(fps) || fps < 0) fps = 0;
            return (long)(fps * 3600 * 20);
        }

        // ---------- recordings folder ----------

        // Whether a folder may hold the recordings. "" (the data folder) is always fine. Anything else must be a full local
        // path to a folder that is not a drive root, not in Windows or Program Files and not a user profile itself.
        // why: a short sentence for the Settings window. Never throws.
        public static bool CheckRecordingsFolder(string path, out string why)
        {
            why = "";
            try
            {
                string p = (path ?? "").Trim();
                if (p.Length == 0) return true;
                bool slash0 = p[0] == '\\' || p[0] == '/', slash1 = p.Length > 1 && (p[1] == '\\' || p[1] == '/');
                if (slash0 && slash1 && p.Length > 2 && (p[2] == '?' || p[2] == '.'))
                {
                    why = "Device paths are not allowed. Choose a folder on a local drive.";
                    return false;
                }
                if (slash0 && slash1)
                {
                    why = "Network folders are not allowed. Choose a folder on a local drive.";
                    return false;
                }
                string error;
                string full = FolderKey(p, out error);
                if (full == null) { why = error; return false; }
                // C:\PROGRA~1\x is Program Files too: compare the long names.
                if (OperatingSystem.IsWindows()) full = LongPath(full);
                if (IsRoot(full))
                {
                    why = "Choose a folder, not the root of a drive. For example D:\\MetricLens.";
                    return false;
                }
                // Drive paths: only a folder directly on the drive (D:\MetricLens). The collector creates it locked, and
                // users cannot rename or replace a folder they do not own there; deeper folders inherit rights that let
                // users rename the folders above (see RecordingsFolder). Unix paths and the tests' own temporary folder
                // (RecordingsFolder.TestRoot, never set in the programs) are not limited.
                if (full.Length >= 3 && full[1] == ':' && !IsRoot(Parent(full)) && !MetricLens.RecordingsFolder.UnderTestRoot(full))
                {
                    why = "Choose a folder directly on a drive, such as D:\\MetricLens.";
                    return false;
                }
                foreach (var sys in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
                {
                    string dir = Special(sys);
                    if (dir != null && IsSameOrInside(full, dir))
                    {
                        why = sys == Environment.SpecialFolder.Windows ? "The Windows folder cannot hold recordings." : "Program Files cannot hold recordings.";
                        return false;
                    }
                }
                foreach (var profiles in ProfileFolders())
                    if (string.Equals(full, profiles, StringComparison.OrdinalIgnoreCase) || string.Equals(Parent(full), profiles, StringComparison.OrdinalIgnoreCase))
                    {
                        why = "Choose a folder inside a user profile (such as Documents), not the profile itself.";
                        return false;
                    }
                string home = Special(Environment.SpecialFolder.UserProfile);
                if (home != null && string.Equals(full, home, StringComparison.OrdinalIgnoreCase))
                {
                    why = "Choose a folder inside a user profile (such as Documents), not the profile itself.";
                    return false;
                }
                // The data folder itself is the default; a folder inside it would mix recordings with settings and commands.
                string data = FolderKey(Paths.Root, out error);
                if (data != null && !string.Equals(full, data, StringComparison.OrdinalIgnoreCase) && IsSameOrInside(full, data))
                {
                    why = "Choose a folder outside the MetricLens data folder.";
                    return false;
                }
                if (File.Exists(p))
                {
                    why = "This is a file, not a folder.";
                    return false;
                }
                if (Paths.HasLink(p))
                {
                    why = "This folder is a link to another place. Choose the real folder.";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                why = "This folder cannot be used: " + ex.Message;
                return false;
            }
        }

        // A full path written one way: "D:/Logs/./x/" -> "D:\Logs\x", "/tmp//a" -> "/tmp/a". Null (with the reason) when the
        // path is relative or has characters or parts Windows does not allow. Done by hand rather than with Path.GetFullPath
        // so a Windows path is read the same way on Linux (tests) and nothing depends on the current directory.
        internal static string FolderKey(string path, out string error)
        {
            error = "";
            string p = (path ?? "").Trim();
            bool drive = p.Length >= 3 && IsAsciiLetter(p[0]) && p[1] == ':' && (p[2] == '\\' || p[2] == '/');
            // "/x" is a full path on Linux (tests); on Windows it means "on the current drive", so it is refused there.
            bool unix = !OperatingSystem.IsWindows() && p.Length >= 1 && p[0] == '/' && (p.Length == 1 || (p[1] != '/' && p[1] != '\\'));
            if (!drive && !unix)
            {
                error = "Use a full path, such as D:\\MetricLens.";
                return null;
            }
            string rest = drive ? p.Substring(3) : p.Substring(1);
            foreach (char ch in rest)
                if (ch < 32 || "<>:\"|?*".IndexOf(ch) >= 0)
                {
                    error = "The path has characters that are not allowed in folder names.";
                    return null;
                }
            var parts = new List<string>();
            foreach (var raw in rest.Split('\\', '/'))
            {
                if (raw.Length == 0 || raw == ".") continue;
                if (raw == "..")
                {
                    error = "The path must not contain \"..\".";
                    return null;
                }
                // Windows drops trailing dots and spaces, so "Logs." would name another folder than it shows.
                if (raw[raw.Length - 1] == '.' || raw[raw.Length - 1] == ' ')
                {
                    error = "Folder names must not end with a dot or a space.";
                    return null;
                }
                parts.Add(raw);
            }
            return drive
                ? char.ToUpperInvariant(p[0]) + ":\\" + string.Join("\\", parts)
                : "/" + string.Join("/", parts);
        }

        // The path with the 8.3 short names of its existing part expanded (Windows only); unchanged when that fails.
        static string LongPath(string key)
        {
            try
            {
                string existing = key;
                while (existing != null && !Directory.Exists(existing)) existing = Parent(existing);
                if (existing == null) return key;
                var buf = new char[32768];
                uint n = GetLongPathNameW(existing, buf, (uint)buf.Length);
                if (n == 0 || n >= buf.Length) return key;
                string longer = new string(buf, 0, (int)n);
                string rest = key.Substring(existing.Length).Trim('\\');
                string error;
                return FolderKey(rest.Length > 0 ? longer.TrimEnd('\\') + "\\" + rest : longer, out error) ?? key;
            }
            catch { return key; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetLongPathNameW(string shortPath, [Out] char[] longPath, uint length);

        static bool IsAsciiLetter(char c) { return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'); }

        static bool IsRoot(string key) { return key == "/" || (key.Length == 3 && key[1] == ':'); }

        static char Sep(string key) { return key.Length > 0 && key[0] == '/' ? '/' : '\\'; }

        static string Parent(string key)
        {
            if (IsRoot(key)) return null;
            int at = key.LastIndexOf(Sep(key));
            if (at < 0) return null;
            return at == 0 ? "/" : at == 2 && key[1] == ':' ? key.Substring(0, 3) : key.Substring(0, at);
        }

        internal static bool IsSameOrInside(string key, string dir)
        {
            if (string.Equals(key, dir, StringComparison.OrdinalIgnoreCase)) return true;
            string prefix = IsRoot(dir) ? dir : dir + Sep(dir);
            return key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        // A special folder as a key, or null when it is unknown (Linux) or a drive root (never block a whole drive).
        static string Special(Environment.SpecialFolder f)
        {
            string dir;
            try { dir = Environment.GetFolderPath(f); } catch { return null; }
            if (string.IsNullOrWhiteSpace(dir)) return null;
            string error;
            string key = FolderKey(dir, out error);
            return key == null || IsRoot(key) ? null : key;
        }

        // Folders that hold user profiles (C:\Users): the parent of this user's profile and of the public profile.
        // The service runs as SYSTEM, whose profile is in the Windows folder, so the public one is what it finds.
        static List<string> ProfileFolders()
        {
            var list = new List<string>();
            string home = Special(Environment.SpecialFolder.UserProfile);
            string pub = Special(Environment.SpecialFolder.CommonDocuments);
            foreach (var p in new[] { home != null ? Parent(home) : null, pub != null ? Parent(Parent(pub) ?? "/") : null })
                if (p != null && !IsRoot(p) && !list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p);
            return list;
        }

        public static CollectorSettings Load()
        {
            var s = Json.Read<CollectorSettings>(Paths.Settings) ?? new CollectorSettings();
            return s.Normalize();
        }

        // The settings for a collector that already runs: false (and null) when settings.json is there but cannot be read (a
        // typing mistake in it, a program that holds it), so the settings in use stay. A missing file means the defaults.
        public static bool TryLoad(out CollectorSettings s)
        {
            s = Json.Read<CollectorSettings>(Paths.Settings);
            if (s == null && System.IO.File.Exists(Paths.Settings)) return false;
            s = (s ?? new CollectorSettings()).Normalize();
            return true;
        }

        public void Save() { Json.Write(Paths.Settings, Normalize()); }
    }
}
