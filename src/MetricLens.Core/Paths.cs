using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MetricLens
{
    // Where MetricLens keeps its files. The collector runs as a Windows service (SYSTEM), so its settings and recordings
    // live in %ProgramData%\MetricLens, where the viewer (run as administrator) reads and writes them too.
    // The data folder (settings, state, commands, log) is fixed. Recordings go to the data folder too, unless
    // CollectorSettings.RecordingsFolder names another local folder (settings.json is admin-only, and the folder is checked
    // by CollectorSettings.CheckRecordingsFolder): see RecordingsBase.
    public static class Paths
    {
        // METRICLENS_DATA overrides the folder (tests and portable use). Only a machine-wide variable reaches the service.
        public static string Root
        {
            get
            {
                string env = Environment.GetEnvironmentVariable("METRICLENS_DATA");
                if (!string.IsNullOrWhiteSpace(env)) return env;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MetricLens");
            }
        }

        public static string Settings { get { return Path.Combine(Root, "settings.json"); } }
        public static string State { get { return Path.Combine(Root, "state.json"); } }
        public static string FoundGames { get { return Path.Combine(Root, "found-games.json"); } }
        public static string Catalog { get { return Path.Combine(Root, "sensors.json"); } }
        // Sessions and captures in the data folder (the default recordings folder).
        public static string Sessions { get { return SessionsIn(Root); } }
        public static string Captures { get { return CapturesIn(Root); } }
        public static string Commands { get { return Path.Combine(Root, "commands"); } }
        public static string CollectorLog { get { return Path.Combine(Root, "collector.log"); } }

        // The folder that holds sessions\, captures\ and kept\: the chosen RecordingsFolder when it passes the check,
        // otherwise the data folder.
        public static string RecordingsBase(CollectorSettings s)
        {
            string folder = s != null ? (s.RecordingsFolder ?? "").Trim() : "";
            string why, error;
            if (folder.Length == 0 || !CollectorSettings.CheckRecordingsFolder(folder, out why)) return Root;
            return CollectorSettings.FolderKey(folder, out error) ?? Root;
        }

        public static string SessionsIn(string baseDir) { return Path.Combine(baseDir, "sessions"); }
        public static string CapturesIn(string baseDir) { return Path.Combine(baseDir, "captures"); }
        // Recordings the user kept: never deleted by the clean-up, named by the user.
        public static string KeptIn(string baseDir) { return Path.Combine(baseDir, "kept"); }

        // Whether two folders are the same (case ignored, as on Windows; separators and a trailing slash do not matter).
        public static bool SameFolder(string a, string b)
        {
            return string.Equals(FolderKey(a), FolderKey(b), StringComparison.OrdinalIgnoreCase);
        }

        // Whether the folder, or on Windows a folder above it, is a symbolic link or a junction. The service must not follow
        // one: a user without administrator rights could make one in a folder they may write to (a chosen recordings folder
        // usually is one), and the service would then write, or clean up old files, somewhere else. Unknown = a link.
        public static bool HasLink(string dir)
        {
            try
            {
                var d = new DirectoryInfo(dir);
                while (d != null)
                {
                    if (d.Exists && d.LinkTarget != null) return true;
                    if (!OperatingSystem.IsWindows()) break;
                    d = d.Parent;
                }
                return false;
            }
            catch { return true; }
        }

        // HasLink for a recordings folder as a whole: the folder, its sessions\, captures\ and kept\, or any folder above it
        // (on Linux too, where HasLink looks at one folder only).
        public static bool HasLinkInChain(string baseDir)
        {
            try
            {
                foreach (var sub in new[] { SessionsIn(baseDir), CapturesIn(baseDir), KeptIn(baseDir) })
                    if (HasLink(sub)) return true;
                for (var d = new DirectoryInfo(baseDir); d != null; d = d.Parent)
                    if (HasLink(d.FullName)) return true;
                return false;
            }
            catch { return true; }
        }

        // Whether a file is a plain file: not a symbolic link, junction or other reparse point. Unknown = not plain.
        public static bool IsPlainFile(string path)
        {
            try
            {
                var f = new FileInfo(path);
                return f.Exists && (f.Attributes & FileAttributes.ReparsePoint) == 0 && f.LinkTarget == null;
            }
            catch { return false; }
        }

        // Earlier recordings folders (CollectorSettings.OldRecordingsFolders) that still exist and pass the same checks as a
        // chosen folder, without links: listed by the viewer and cleaned up by the collector, never written to.
        public static List<string> OldRecordingsBases(CollectorSettings s)
        {
            var list = new List<string>();
            if (s == null || s.OldRecordingsFolders == null) return list;
            string inUse = RecordingsBase(s);
            foreach (var f in s.OldRecordingsFolders)
            {
                string why, error;
                if (string.IsNullOrWhiteSpace(f) || !CollectorSettings.CheckRecordingsFolder(f, out why)) continue;
                string key = CollectorSettings.FolderKey(f, out error);
                if (key == null || SameFolder(key, Root) || SameFolder(key, inUse) || list.Any(x => SameFolder(x, key))) continue;
                if (!Directory.Exists(key) || HasLinkInChain(key)) continue;
                list.Add(key);
            }
            return list;
        }

        static string FolderKey(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return "";
            string error;
            string key = CollectorSettings.FolderKey(p, out error);
            if (key != null) return key;
            try { p = Path.GetFullPath(p); } catch { }
            return p.TrimEnd('\\', '/');
        }

        // The viewer's own choices (selected sensors, colours, layout) and its log are per user, in users\<SID> of the
        // admin-only data folder. The viewer always runs as administrator, and it must never create, rename or delete
        // files where the user's own (not elevated) programs can put links: %APPDATA% was such a place (0.1.0 and
        // earlier: see LegacyUserDir). The folder takes the data folder's permissions.
        public static string UserDir
        {
            get
            {
                if (!OperatingSystem.IsWindows()) return LegacyUserDir;
                using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                    return Path.Combine(Root, "users", id.User.Value);
            }
        }

        // Where 0.1.0 and earlier kept viewer.json and viewer.log. Only read once, to take viewer.json over.
        public static string LegacyUserDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MetricLens"); }
        }

        public static string ViewerSettings { get { return Path.Combine(UserDir, "viewer.json"); } }
        public static string ViewerLog { get { return Path.Combine(UserDir, "viewer.log"); } }

        // File-name safe text: "3DMark / Time Spy" -> "3DMark - Time Spy".
        public static string Safe(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "capture";
            var chars = name.Trim().ToCharArray();
            var bad = Path.GetInvalidFileNameChars();
            for (int i = 0; i < chars.Length; i++)
                if (Array.IndexOf(bad, chars[i]) >= 0 || chars[i] == '/' || chars[i] == '\\' || chars[i] == ':') chars[i] = '-';
            string s = new string(chars);
            return s.Length > 60 ? s.Substring(0, 60) : s;
        }
    }
}
