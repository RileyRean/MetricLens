using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // The notes, tags and scores of recordings (RunMeta side files), read once per change of the side file (by its last
    // write time and size) and shared by Recordings, Home, Compare and History. Load reads the file: call it on a worker
    // thread; Get only looks in the cache (UI thread). Save writes, updates the cache and tells every page (Changed).
    public static class RunMetaCache
    {
        sealed class Entry { public long Stamp; public RunMeta Meta; }
        static readonly Dictionary<string, Entry> Map = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        // Captures already looked at for an automatic score (path + recording time), so the 3DMark folder is not searched
        // again at every visit.
        static readonly HashSet<string> Tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // A recording's notes changed (path of the recording). Raised on the UI thread by Save.
        public static event Action<string> Changed;

        // The window is made again (App.Rebuild): its pages stop listening, so the old ones can go.
        internal static void DropListeners() { Changed = null; }

        static long StampOf(string recordingPath)
        {
            try
            {
                var fi = new FileInfo(RunMeta.PathFor(recordingPath));
                return fi.Exists ? fi.LastWriteTimeUtc.Ticks ^ (fi.Length << 1) : 0;
            }
            catch { return -1; }
        }

        // The cached notes, or null when not read yet.
        public static RunMeta Get(string recordingPath)
        {
            if (string.IsNullOrEmpty(recordingPath)) return null;
            lock (Map)
            {
                Entry e;
                return Map.TryGetValue(recordingPath, out e) ? e.Meta : null;
            }
        }

        // Worker thread: cached, or read now when the side file changed. Never null.
        public static RunMeta Load(string recordingPath)
        {
            if (string.IsNullOrEmpty(recordingPath)) return new RunMeta();
            long stamp = StampOf(recordingPath);
            lock (Map)
            {
                Entry e;
                if (Map.TryGetValue(recordingPath, out e) && e.Stamp == stamp) return e.Meta;
            }
            var m = stamp == 0 ? new RunMeta() : RunMeta.Load(recordingPath);
            lock (Map) Map[recordingPath] = new Entry { Stamp = stamp, Meta = m };
            return m;
        }

        // Writes the side file (or deletes it when empty) and tells the pages. Throws when it cannot be written.
        public static void Save(Workspace ws, string recordingPath, RunMeta meta)
        {
            // Only in recordings folders the elevated viewer may write in (Library.SideFilesProblem, rule 10).
            string why = Library.SideFilesProblem(CollectorSettings.Load(), recordingPath);
            if (why != null) throw new InvalidOperationException(why);
            RunMeta.Save(recordingPath, meta);
            Forget(recordingPath);
            Load(recordingPath);
            if (ws != null) ws.MetaChanged(recordingPath);
            var h = Changed;
            if (h != null) h(recordingPath);
        }

        public static void Forget(string recordingPath)
        {
            lock (Map) Map.Remove(recordingPath ?? "");
        }

        // Worker thread: a score from the benchmark's own files (3DMark's result, PresentMon's average FPS) for a closed
        // capture without one, saved into its notes. Returns the new notes, or null when nothing was added. Each capture is
        // looked at once per session of the viewer (and again when its file changes).
        public static RunMeta AutoImport(LibraryItem it)
        {
            if (it == null || it.Kind == "session" || it.Active || !it.Ended) return null;
            string key = it.Path + "|" + it.Modified.Ticks;
            lock (Tried) if (!Tried.Add(key)) return null;
            try
            {
                // Written only where the viewer may write side files; elsewhere the notes are shown as they are.
                if (!Writable(it.Folder)) return null;
                var m = Load(it.Path);
                if (m.Score.HasValue) return null;
                var s = ScoreImport.Auto(it, m, ScoreImport.ThreeDMarkFolders());
                if (s == null) return null;
                var copy = Copy(m);
                ScoreImport.Apply(copy, s);
                RunMeta.Save(it.Path, copy);
                Forget(it.Path);
                Log.Info("Score " + s.Score + " " + s.Unit + " (" + s.Source + (s.File.Length > 0 ? ", " + s.File : "") + ") added to " + it.Path);
                return Load(it.Path);
            }
            catch (Exception ex) { Log.Warn("Automatic score for " + it.Path + ": " + ex.Message); return null; }
        }

        // Library.WritableBase per recordings folder, looked up again after 30 s (AutoImport runs for every card, and the
        // check opens the folders on Windows). Worker thread.
        static readonly Dictionary<string, Tuple<bool, DateTime>> Bases = new Dictionary<string, Tuple<bool, DateTime>>(StringComparer.OrdinalIgnoreCase);

        static bool Writable(string baseDir)
        {
            if (string.IsNullOrEmpty(baseDir)) return false;
            lock (Bases)
            {
                Tuple<bool, DateTime> t;
                if (Bases.TryGetValue(baseDir, out t) && (DateTime.UtcNow - t.Item2).TotalSeconds < 30) return t.Item1;
            }
            bool ok = Library.WritableBase(baseDir);
            lock (Bases) Bases[baseDir] = Tuple.Create(ok, DateTime.UtcNow);
            return ok;
        }

        // Tells the pages about notes changed on a worker (AutoImport); call on the UI thread.
        public static void RaiseChanged(Workspace ws, string recordingPath)
        {
            if (ws != null) ws.MetaChanged(recordingPath);
            var h = Changed;
            if (h != null) h(recordingPath);
        }

        public static RunMeta Copy(RunMeta m)
        {
            if (m == null) return new RunMeta();
            return new RunMeta { Label = m.Label, Note = m.Note, Tags = (m.Tags ?? new List<string>()).ToList(), Score = m.Score, ScoreUnit = m.ScoreUnit, ScoreSource = m.ScoreSource };
        }
    }
}
