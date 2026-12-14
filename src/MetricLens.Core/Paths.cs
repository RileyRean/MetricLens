using System;
using System.IO;

namespace MetricLens
{
    // Where MetricLens keeps its files. The collector runs as a Windows service (SYSTEM), so its settings and recordings
    // live in %ProgramData%\MetricLens, where the viewer (run as administrator) reads and writes them too.
    // The data folder is fixed on purpose: a configurable path would let the service write wherever a settings file says.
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
        public static string Sessions { get { return Path.Combine(Root, "sessions"); } }
        public static string Captures { get { return Path.Combine(Root, "captures"); } }
        public static string Commands { get { return Path.Combine(Root, "commands"); } }
        public static string CollectorLog { get { return Path.Combine(Root, "collector.log"); } }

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
