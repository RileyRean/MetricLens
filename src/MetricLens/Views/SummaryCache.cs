using System;
using System.Collections.Generic;
using System.Linq;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // The headline numbers of recordings, shared by Home and the Recordings page so a file is read once per change, by
    // path; read again when its size or last write time changed. Files over MaxBytes are not read (a manual capture left
    // running for days): their numbers stay empty. Thread-safe; Load runs on worker threads.
    public static class SummaryCache
    {
        public const long MaxBytes = 256L * 1024 * 1024;

        sealed class Entry { public DateTime Modified; public long Bytes; public RunSummary Sum; }
        static readonly Dictionary<string, Entry> Map = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        public static bool TryGet(LibraryItem it, out RunSummary sum)
        {
            lock (Map)
            {
                Entry e;
                if (Map.TryGetValue(it.Path, out e) && e.Modified == it.Modified && e.Bytes == it.Bytes) { sum = e.Sum; return true; }
            }
            sum = null;
            return false;
        }

        // Cached, or read now (worker thread). An empty summary when the file is too large or cannot be read.
        public static RunSummary Load(LibraryItem it)
        {
            RunSummary sum;
            if (TryGet(it, out sum)) return sum;
            if (it.Bytes > MaxBytes) sum = new RunSummary();
            else
            {
                try { sum = RunSummary.Of(RecordingReader.Load(it.Path)); }
                catch (Exception ex) { Log.Warn("Summary of " + it.Path + ": " + ex.Message); sum = new RunSummary(); }
            }
            lock (Map) Map[it.Path] = new Entry { Modified = it.Modified, Bytes = it.Bytes, Sum = sum };
            return sum;
        }

        // Forgets files that are no longer listed.
        public static void Keep(IEnumerable<string> paths)
        {
            var keep = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            lock (Map) foreach (var p in Map.Keys.Where(p => !keep.Contains(p)).ToList()) Map.Remove(p);
        }
    }
}
