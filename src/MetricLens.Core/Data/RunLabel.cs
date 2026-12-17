using System;
using System.IO;

namespace MetricLens.Data
{
    // The short name of a run shown next to its letter (A to D) in legends, tooltips, the result column, the graph lanes
    // and saved pictures: the label of its run notes (RunMeta), else the name the user gave it by keeping it (a file in
    // kept\), else nothing (the letter alone).
    public static class RunLabel
    {
        public const int MaxShort = 24;

        public static string Of(RunMeta meta, string recordingPath)
        {
            if (meta != null && !string.IsNullOrWhiteSpace(meta.Label)) return meta.Label.Trim();
            return KeptName(recordingPath);
        }

        // The file name of a recording in a kept\ folder, without .csv; "" for others.
        public static string KeptName(string recordingPath)
        {
            try
            {
                if (string.IsNullOrEmpty(recordingPath)) return "";
                string dir = Path.GetFileName(Path.GetDirectoryName(recordingPath) ?? "");
                if (!string.Equals(dir, "kept", StringComparison.OrdinalIgnoreCase)) return "";
                return Path.GetFileNameWithoutExtension(recordingPath);
            }
            catch (ArgumentException) { return ""; }
        }

        // "A" or "A · CO -20".
        public static string WithLetter(string letter, string label)
        {
            return string.IsNullOrEmpty(label) ? letter : letter + " · " + label;
        }

        // A label cut for tight places (tooltip columns, legends): at most MaxShort characters with "…".
        public static string Short(string label, int max = MaxShort)
        {
            label = label ?? "";
            return label.Length > max ? label.Substring(0, Math.Max(1, max - 1)).TrimEnd() + "…" : label;
        }
    }
}
