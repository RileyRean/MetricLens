using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MetricLens.Collector
{
    // Deletes old sessions (older than KeepSessionsDays, then the oldest while all sessions take more than MaxSessionsMB)
    // and, when KeepCapturesDays is set, old captures. Files being written are never deleted.
    public static class Retention
    {
        public static void Run(CollectorSettings s, IEnumerable<string> keep, DateTime now)
        {
            var skip = new HashSet<string>(keep.Where(p => !string.IsNullOrEmpty(p)).Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
            try
            {
                var sessions = Files(Paths.Sessions).Where(f => !skip.Contains(f.FullName)).OrderBy(f => f.LastWriteTime).ToList();
                foreach (var f in sessions.Where(f => (now - f.LastWriteTime).TotalDays > s.KeepSessionsDays).ToList())
                    if (Delete(f, "older than " + s.KeepSessionsDays + " days")) sessions.Remove(f);
                long total = Files(Paths.Sessions).Sum(f => f.Length);
                long max = (long)s.MaxSessionsMB * 1024 * 1024;
                foreach (var f in sessions)
                {
                    if (total <= max) break;
                    long len = f.Length;
                    if (Delete(f, "sessions take more than " + s.MaxSessionsMB + " MB")) total -= len;
                }
                if (s.KeepCapturesDays > 0)
                    foreach (var f in Files(Paths.Captures).Where(f => !skip.Contains(f.FullName) && (now - f.LastWriteTime).TotalDays > s.KeepCapturesDays))
                        Delete(f, "older than " + s.KeepCapturesDays + " days");
            }
            catch (Exception ex) { Log.Warn("Clean-up failed: " + ex.Message); }
        }

        static List<FileInfo> Files(string dir)
        {
            return Directory.Exists(dir) ? new DirectoryInfo(dir).GetFiles("*.csv").ToList() : new List<FileInfo>();
        }

        static bool Delete(FileInfo f, string why)
        {
            try { f.Delete(); Log.Info("Deleted " + f.Name + " (" + why + ")"); return true; }
            catch (Exception ex) { Log.Warn("Could not delete " + f.Name + ": " + ex.Message); return false; }
        }
    }
}
