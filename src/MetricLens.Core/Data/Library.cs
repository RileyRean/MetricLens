using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MetricLens.Data
{
    public sealed class LibraryItem
    {
        public string Path = "";
        public string Name = "";
        // session or capture
        public string Kind = "";
        public DateTime Started;
        public DateTime Modified;
        public long Bytes;
        public bool Ended;
        public string EndNote = "";
        public bool Active;

        public bool Crashed { get { return Ended && EndNote.StartsWith("unexpected", StringComparison.OrdinalIgnoreCase); } }

        public string Describe()
        {
            string state = Active ? "recording now" : !Ended ? "not closed" : Crashed ? "ended unexpectedly" : "";
            var d = Modified - Started;
            string dur = d.TotalSeconds < 0 ? "" : d.TotalHours >= 1 ? ((int)d.TotalHours) + " h " + d.Minutes + " min" : d.TotalMinutes >= 1 ? ((int)d.TotalMinutes) + " min" : ((int)d.TotalSeconds) + " s";
            string size = Bytes >= 1024 * 1024 ? (Bytes / 1024.0 / 1024.0).ToString("0.0") + " MB" : (Bytes / 1024 + 1) + " KB";
            return string.Join(" · ", new[] { dur, size, state }.Where(x => x.Length > 0));
        }
    }

    // The recordings the collector wrote: sessions (one per collector start) and benchmark captures.
    public static class Library
    {
        public static List<LibraryItem> List(string activePath)
        {
            var list = new List<LibraryItem>();
            Add(list, Paths.Captures, "capture", activePath);
            Add(list, Paths.Sessions, "session", activePath);
            return list.OrderByDescending(x => x.Started).ToList();
        }

        static void Add(List<LibraryItem> list, string dir, string kind, string activePath)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (var f in new DirectoryInfo(dir).GetFiles("*.csv"))
                {
                    var it = new LibraryItem
                    {
                        Path = f.FullName,
                        Name = System.IO.Path.GetFileNameWithoutExtension(f.Name),
                        Kind = kind,
                        Started = f.CreationTime,
                        Modified = f.LastWriteTime,
                        Bytes = f.Length
                    };
                    // The file name starts with the time the file was opened; creation time changes when a file is copied.
                    DateTime t;
                    if (it.Name.Length >= 19 && DateTime.TryParseExact(it.Name.Substring(0, 19), "yyyy-MM-dd HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out t))
                        it.Started = t;
                    it.Active = activePath != null && string.Equals(System.IO.Path.GetFullPath(activePath), f.FullName, StringComparison.OrdinalIgnoreCase);
                    string note;
                    it.Ended = RecordingWriter.ReadEndNote(f.FullName, out note);
                    it.EndNote = note;
                    list.Add(it);
                }
            }
            catch (Exception ex) { Log.Warn("Recordings in " + dir + " could not be listed: " + ex.Message); }
        }
    }
}
