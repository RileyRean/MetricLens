using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MetricLens.Data;

namespace MetricLens.Collector
{
    // Deletes old sessions (older than KeepSessionsDays, then the oldest while all sessions take more than MaxSessionsMB)
    // and captures (older than KeepCapturesDays when it is set, then the oldest while they take more than MaxCapturesMB; neither when KeepCapturesDays is 0). Files being written are never deleted, and neither is anything in
    // kept\ (only the files directly in sessions\ and captures\ are looked at).
    // Works on the recordings folder in use, on the data folder when another folder is chosen, and on the earlier folders
    // (Paths.OldRecordingsBases), so recordings made there before a change do not pile up forever.
    // A chosen folder may be writable by users and the collector runs as SYSTEM: only plain files that start like a
    // MetricLens recording are deleted (never another program's CSV files, never a link), and never through a link.
    public static class Retention
    {
        public static void Run(CollectorSettings s, IEnumerable<string> keep, DateTime now)
        {
            Run(s, keep, now, Paths.RecordingsBase(s));
        }

        // inUse: the folder the collector writes to now (the data folder when the chosen one could not be used).
        public static void Run(CollectorSettings s, IEnumerable<string> keep, DateTime now, string inUse)
        {
            var skip = new HashSet<string>(keep.Where(p => !string.IsNullOrEmpty(p)).Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
            var bases = new List<string>();
            foreach (var b in new[] { inUse, Paths.Root }.Concat(Paths.OldRecordingsBases(s)))
                if (!string.IsNullOrEmpty(b) && !bases.Any(x => Paths.SameFolder(x, b))) bases.Add(b);
            foreach (var b in bases) Clean(b, s, skip, now);
        }

        static void Clean(string baseDir, CollectorSettings s, HashSet<string> skip, DateTime now)
        {
            try
            {
                bool chosen = !Paths.SameFolder(baseDir, Paths.Root);
                // Only folders MetricLens made and locked: in any other, a user could swap a folder for a link between the
                // check and the delete. Their recordings are still listed; they are just not deleted automatically.
                string unsafeWhy = chosen ? RecordingsFolder.Check(baseDir) : null;
                if (unsafeWhy != null)
                {
                    if (Directory.Exists(baseDir)) Log.Warn("Clean-up of " + baseDir + " skipped: " + unsafeWhy);
                    return;
                }
                Trim(Paths.SessionsIn(baseDir), baseDir, chosen, skip, now, s.KeepSessionsDays, s.MaxSessionsMB, "sessions");
                // Captures kept "until you delete them" (KeepCapturesDays 0) are never deleted for their size either.
                Trim(Paths.CapturesIn(baseDir), baseDir, chosen, skip, now, s.KeepCapturesDays, s.KeepCapturesDays > 0 ? s.MaxCapturesMB : 0, "captures");
            }
            catch (Exception ex) { Log.Warn("Clean-up of " + baseDir + " failed: " + ex.Message); }
        }

        // Deletes the recordings in dir older than keepDays (0: no age limit), then the oldest while they all take more than
        // maxMB. A recording's size includes its plain side files (notes, frame times: Library.SideFiles), which go with
        // it. Files in skip (being written) are never deleted, but their size counts.
        static void Trim(string dir, string baseDir, bool chosen, HashSet<string> skip, DateTime now, int keepDays, int maxMB, string what)
        {
            var all = Recordings(dir);
            var size = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in all) size[f.FullName] = f.Length + Library.SideBytes(f.FullName);
            long total = size.Values.Sum();
            var files = all.Where(f => !skip.Contains(f.FullName)).OrderBy(f => f.LastWriteTime).ToList();
            if (keepDays > 0)
                foreach (var f in files.Where(f => (now - f.LastWriteTime).TotalDays > keepDays).ToList())
                {
                    long len = size[f.FullName];
                    if (Delete(f, baseDir, chosen, "older than " + keepDays + " days")) { files.Remove(f); total -= len; }
                }
            if (maxMB <= 0) return; // no size limit
            long max = (long)maxMB * 1024 * 1024;
            foreach (var f in files)
            {
                if (total <= max) break;
                long len = size[f.FullName];
                if (Delete(f, baseDir, chosen, what + " take more than " + maxMB + " MB")) total -= len;
            }
        }

        // The recordings directly in dir (kept\ is a sibling of sessions\ and captures\, never below them, and is never
        // listed here): plain files with the MetricLens head. Other files are left alone and do not count.
        static List<FileInfo> Recordings(string dir)
        {
            if (!Directory.Exists(dir)) return new List<FileInfo>();
            return new DirectoryInfo(dir).GetFiles("*.csv", SearchOption.TopDirectoryOnly).Where(f => Library.IsRecording(f.FullName)).ToList();
        }

        static bool Delete(FileInfo f, string baseDir, bool chosen, string why)
        {
            try
            {
                // Checked again right before: the folders may have been swapped for links since the list was made.
                if (chosen && (Paths.HasLinkInChain(baseDir) || Paths.HasLink(f.DirectoryName)))
                {
                    Log.Warn("Not deleted: " + f.FullName + " (the folder is a link to another place now).");
                    return false;
                }
                if (!Paths.IsPlainFile(f.FullName)) return false;
                f.Delete();
                // Its notes and frame times go with it (plain files only, see Library.DeleteSideFiles).
                Library.DeleteSideFiles(f.FullName);
                Log.Info("Deleted " + f.FullName + " (" + why + ")");
                return true;
            }
            catch (Exception ex) { Log.Warn("Could not delete " + f.FullName + ": " + ex.Message); return false; }
        }
    }
}
