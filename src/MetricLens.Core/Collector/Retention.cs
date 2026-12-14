using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MetricLens.Collector
{
    // Deletes old sessions (older than KeepSessionsDays, then the oldest while all sessions take more than MaxSessionsMB)
    // and, when KeepCapturesDays is set, old captures. Files being written are never deleted, and neither is anything in
    // kept\ (only the files directly in sessions\ and captures\ are looked at).
    // Works on the recordings folder in use and, when another folder is chosen, on the data folder too, so the recordings
    // made there before the change do not pile up forever.
    public static class Retention
    {
        public static void Run(CollectorSettings s, IEnumerable<string> keep, DateTime now)
        {
            var skip = new HashSet<string>(keep.Where(p => !string.IsNullOrEmpty(p)).Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
            string active = Paths.RecordingsBase(s);
            Clean(active, s, skip, now);
            if (!Paths.SameFolder(active, Paths.Root)) Clean(Paths.Root, s, skip, now);
        }

        static void Clean(string baseDir, CollectorSettings s, HashSet<string> skip, DateTime now)
        {
            try
            {
                string dir = Paths.SessionsIn(baseDir);
                // A chosen folder may be writable by users: never follow a link they could have put there.
                if (!Paths.SameFolder(baseDir, Paths.Root) && (Paths.HasLink(dir) || Paths.HasLink(Paths.CapturesIn(baseDir))))
                {
                    Log.Warn("Clean-up of " + baseDir + " skipped: it holds a link to another place.");
                    return;
                }
                var sessions = Files(dir).Where(f => !skip.Contains(f.FullName)).OrderBy(f => f.LastWriteTime).ToList();
                foreach (var f in sessions.Where(f => (now - f.LastWriteTime).TotalDays > s.KeepSessionsDays).ToList())
                    if (Delete(f, "older than " + s.KeepSessionsDays + " days")) sessions.Remove(f);
                long total = Files(dir).Sum(f => f.Length);
                long max = (long)s.MaxSessionsMB * 1024 * 1024;
                foreach (var f in sessions)
                {
                    if (total <= max) break;
                    long len = f.Length;
                    if (Delete(f, "sessions take more than " + s.MaxSessionsMB + " MB")) total -= len;
                }
                if (s.KeepCapturesDays > 0)
                    foreach (var f in Files(Paths.CapturesIn(baseDir)).Where(f => !skip.Contains(f.FullName) && (now - f.LastWriteTime).TotalDays > s.KeepCapturesDays))
                        Delete(f, "older than " + s.KeepCapturesDays + " days");
            }
            catch (Exception ex) { Log.Warn("Clean-up of " + baseDir + " failed: " + ex.Message); }
        }

        // Top level only: kept\ is a sibling of sessions\ and captures\, never below them, and is never listed here.
        static List<FileInfo> Files(string dir)
        {
            return Directory.Exists(dir) ? new DirectoryInfo(dir).GetFiles("*.csv", SearchOption.TopDirectoryOnly).ToList() : new List<FileInfo>();
        }

        static bool Delete(FileInfo f, string why)
        {
            try { f.Delete(); Log.Info("Deleted " + f.FullName + " (" + why + ")"); return true; }
            catch (Exception ex) { Log.Warn("Could not delete " + f.FullName + ": " + ex.Message); return false; }
        }
    }
}
