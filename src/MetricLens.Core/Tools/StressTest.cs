using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace MetricLens.Tools
{
    // A stress test started from MetricLens: y-cruncher's component stress test (the pinned download), or Cinebench's
    // multi-core test repeated for a fixed time (a Cinebench the user installed, only from a folder only administrators can
    // change). The viewer starts it without a shell, records a manual capture named after the test, and ends the program's
    // whole process tree when the time is up or Stop is pressed.
    public static class StressTest
    {
        public const string YCruncher = "y-cruncher", Cinebench = "Cinebench";
        public static readonly int[] Minutes = { 5, 10, 30, 60 };

        public static bool ValidMinutes(int minutes) { return Array.IndexOf(Minutes, minutes) >= 0; }

        // y-cruncher: never pause (it would wait for Enter in its console at the end), no start warnings, the stress test
        // with all algorithms for the given total time (-TL, seconds).
        public static List<string> YCruncherArguments(int minutes)
        {
            if (!ValidMinutes(minutes)) throw new ArgumentOutOfRangeException(nameof(minutes));
            return new List<string> { "pause:-2", "skip-warnings", "stress", "-TL:" + (minutes * 60).ToString(CultureInfo.InvariantCulture) };
        }

        // Cinebench (R23 and 2024): the multi-core test, run again and again until at least the given time has passed.
        // MetricLens starts it again if it ends early, and ends it when the time is up.
        public static List<string> CinebenchArguments(int minutes)
        {
            if (!ValidMinutes(minutes)) throw new ArgumentOutOfRangeException(nameof(minutes));
            return new List<string> { "g_CinebenchCpuXTest=true", "g_CinebenchMinimumTestDuration=" + (minutes * 60).ToString(CultureInfo.InvariantCulture) };
        }

        // The capture's name: "Stress y-cruncher 10 min".
        public static string CaptureName(string tool, int minutes)
        {
            return "Stress " + tool + " " + minutes.ToString(CultureInfo.InvariantCulture) + " min";
        }

        // Null when the path may be a Cinebench program to start, else why not (before the folder check, which needs
        // Windows): a full path to an existing .exe whose name starts with "Cinebench".
        public static string CinebenchPathProblem(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "Choose Cinebench.exe first.";
            if (!Path.IsPathFullyQualified(path)) return "Not a full path: " + path;
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return "Not a program (.exe): " + path;
            if (!Path.GetFileName(path).StartsWith("Cinebench", StringComparison.OrdinalIgnoreCase)) return "Not Cinebench: " + Path.GetFileName(path);
            if (!File.Exists(path)) return path + " was not found.";
            if (!Paths.IsPlainFile(path)) return path + " is a link.";
            return null;
        }

        // The process name of a Cinebench path, for frame times and logs ("Cinebench.exe").
        public static string ProcessOf(string path) { return Path.GetFileName(path ?? ""); }
    }
}
