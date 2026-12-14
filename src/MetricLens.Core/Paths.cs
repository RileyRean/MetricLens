using System;
using System.IO;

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

        static string FolderKey(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return "";
            string error;
            string key = CollectorSettings.FolderKey(p, out error);
            if (key != null) return key;
            try { p = Path.GetFullPath(p); } catch { }
            return p.TrimEnd('\\', '/');
        }

        // The viewer's own choices (selected sensors, colours, layout) are per user.
        public static string UserDir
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
