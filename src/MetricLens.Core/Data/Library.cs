using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace MetricLens.Data
{
    public sealed class LibraryItem
    {
        public string Path = "";
        public string Name = "";
        // session or capture (for a kept recording: what it was before it was kept)
        public string Kind = "";
        public DateTime Started;
        public DateTime Modified;
        public long Bytes;
        public bool Ended;
        public string EndNote = "";
        public bool Active;
        // In kept\: never deleted by the clean-up, named by the user.
        public bool Kept;
        // The benchmark of a capture ("# benchmark," line), "" for sessions.
        public string Benchmark = "";
        // The recordings folder (base) the file is in: the chosen one, or the data folder for older recordings.
        public string Folder = "";

        public bool Crashed { get { return Ended && EndNote.StartsWith("unexpected", StringComparison.OrdinalIgnoreCase); } }

        // What the list shows as the name: a kept recording by its file name, a capture by its benchmark.
        public string Title
        {
            get
            {
                if (Kept) return Name;
                if (Kind == "session") return "Session";
                if (Benchmark.Length > 0) return Benchmark;
                return Library.WithoutTime(Name);
            }
        }

        public string Describe()
        {
            string state = Active ? "recording now" : !Ended ? "not closed" : Crashed ? "ended unexpectedly" : "";
            var d = Modified - Started;
            string dur = d.TotalSeconds < 0 ? "" : d.TotalHours >= 1 ? ((int)d.TotalHours) + " h " + d.Minutes + " min" : d.TotalMinutes >= 1 ? ((int)d.TotalMinutes) + " min" : ((int)d.TotalSeconds) + " s";
            string size = Bytes >= 1024 * 1024 ? (Bytes / 1024.0 / 1024.0).ToString("0.0") + " MB" : (Bytes / 1024 + 1) + " KB";
            return string.Join(" · ", new[] { dur, size, state }.Where(x => x.Length > 0));
        }
    }

    // The recordings the collector wrote: sessions (one per collector start), benchmark captures, and recordings the user
    // kept (moved to kept\ under a name of their choice, so the clean-up never deletes them).
    public static class Library
    {
        const string TimeName = "yyyy-MM-dd HH-mm-ss";

        // The recordings in the data folder only (as before a recordings folder could be chosen).
        public static List<LibraryItem> List(string activePath)
        {
            var list = new List<LibraryItem>();
            AddBase(list, Paths.Root, activePath);
            return list.OrderByDescending(x => x.Started).ToList();
        }

        // The recordings in the folder in use, the older ones in the data folder when another folder is chosen, and those
        // in earlier recordings folders (Paths.OldRecordingsBases). Newest first.
        public static List<LibraryItem> List(CollectorSettings s, string activePath)
        {
            var list = new List<LibraryItem>();
            string active = Paths.RecordingsBase(s);
            AddBase(list, active, activePath);
            if (!Paths.SameFolder(active, Paths.Root)) AddBase(list, Paths.Root, activePath);
            foreach (var old in Paths.OldRecordingsBases(s)) AddBase(list, old, activePath);
            return list.OrderByDescending(x => x.Started).ToList();
        }

        // Whether an item is a run of a benchmark: a capture or a kept recording with a benchmark, never a saved aggregate
        // (Aggregate.Kind: an average of runs is not one more run to compare with, chart or score).
        public static bool IsRun(LibraryItem x)
        {
            return x != null && !IsAggregate(x) && (x.Kept || x.Kind == "capture") && !string.IsNullOrWhiteSpace(x.Benchmark);
        }

        public static bool IsAggregate(LibraryItem x)
        {
            return x != null && string.Equals(x.Kind, Aggregate.Kind, StringComparison.OrdinalIgnoreCase);
        }

        // Earlier runs of the same benchmark (captures and kept recordings that started before the item), newest first,
        // for "compare with the previous run".
        public static List<LibraryItem> Previous(LibraryItem item, List<LibraryItem> all)
        {
            return Others(item, all).Where(x => x.Started < item.Started).ToList();
        }

        // Previous(item, all).FirstOrDefault() for every item at once, by path (items without an earlier run are left
        // out): the run each result card offers to compare with, for hundreds of recordings without a search per card.
        public static Dictionary<string, LibraryItem> PreviousOfEach(List<LibraryItem> all)
        {
            var map = new Dictionary<string, LibraryItem>(StringComparer.OrdinalIgnoreCase);
            if (all == null) return map;
            var runs = all.Where(IsRun)
                .GroupBy(x => x.Benchmark, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Started).ToList(), StringComparer.OrdinalIgnoreCase);
            foreach (var it in all)
            {
                List<LibraryItem> list;
                if (it == null || IsAggregate(it) || string.IsNullOrWhiteSpace(it.Benchmark) || map.ContainsKey(it.Path) || !runs.TryGetValue(it.Benchmark, out list)) continue;
                var p = list.FirstOrDefault(x => x != it && !string.Equals(x.Path, it.Path, StringComparison.OrdinalIgnoreCase) && x.Started < it.Started);
                if (p != null) map[it.Path] = p;
            }
            return map;
        }

        // All other runs of the same benchmark, newest first (when there is no earlier one to compare with).
        public static List<LibraryItem> Others(LibraryItem item, List<LibraryItem> all)
        {
            if (item == null || all == null || string.IsNullOrWhiteSpace(item.Benchmark)) return new List<LibraryItem>();
            return all.Where(x => x != item && IsRun(x)
                    && !string.Equals(x.Path, item.Path, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.Benchmark, item.Benchmark, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.Started)
                .ToList();
        }

        static void AddBase(List<LibraryItem> list, string baseDir, string activePath)
        {
            string active = "";
            try { if (!string.IsNullOrEmpty(activePath)) active = System.IO.Path.GetFullPath(activePath); } catch { }
            Add(list, baseDir, Paths.CapturesIn(baseDir), "capture", false, active);
            Add(list, baseDir, Paths.SessionsIn(baseDir), "session", false, active);
            Add(list, baseDir, Paths.KeptIn(baseDir), "capture", true, active);
        }

        static void Add(List<LibraryItem> list, string baseDir, string dir, string kind, bool kept, string active)
        {
            try
            {
                var di = new DirectoryInfo(dir);
                if (!di.Exists) return;
                // A sessions\, captures\ or kept\ that is a link leads somewhere else: not listed (nor written to).
                if (di.LinkTarget != null || (di.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    Log.Warn("Recordings in " + dir + " not listed: the folder is a link to another place.");
                    return;
                }
                foreach (var f in di.GetFiles("*.csv"))
                {
                    // "<recording>.csv.frames.csv" and other side files end in .csv too: they belong to a recording.
                    if (IsSideFile(f.Name)) continue;
                    var it = new LibraryItem
                    {
                        Path = f.FullName,
                        Name = System.IO.Path.GetFileNameWithoutExtension(f.Name),
                        Kind = kind,
                        Kept = kept,
                        Folder = baseDir,
                        Started = f.CreationTime,
                        Modified = f.LastWriteTime,
                        Bytes = f.Length
                    };
                    var head = ReadHead(f.FullName);
                    string v;
                    if (head.TryGetValue("benchmark", out v)) it.Benchmark = v;
                    // A kept recording keeps what it was; one moved here by hand without the line counts as a capture.
                    if (kept && head.TryGetValue("kind", out v) && v.Length > 0) it.Kind = v.ToLowerInvariant();
                    // The file name starts with the time the file was opened (creation time changes when a file is copied);
                    // a kept recording has the user's name, so its "# started," line is used.
                    DateTime t;
                    DateTimeOffset o;
                    if (it.Name.Length >= 19 && DateTime.TryParseExact(it.Name.Substring(0, 19), TimeName, CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
                        it.Started = t;
                    else if (head.TryGetValue("started", out v) && DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out o))
                        it.Started = o.LocalDateTime;
                    it.Active = active.Length > 0 && string.Equals(active, f.FullName, StringComparison.OrdinalIgnoreCase);
                    string note;
                    it.Ended = RecordingWriter.ReadEndNote(f.FullName, out note);
                    it.EndNote = note;
                    list.Add(it);
                }
            }
            catch (Exception ex) { Log.Warn("Recordings in " + dir + " could not be listed: " + ex.Message); }
        }

        // "2026-12-14 13-45-10 3DMark" -> "3DMark".
        internal static string WithoutTime(string name)
        {
            DateTime t;
            if (name != null && name.Length > 20 && name[19] == ' '
                && DateTime.TryParseExact(name.Substring(0, 19), TimeName, CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
                return name.Substring(20);
            return name ?? "";
        }

        // The "# key,value" lines at the top of a recording, from its first 8 KB only (a session can be hundreds of MB).
        // Keys are lower case; the first value of a key wins.
        internal static Dictionary<string, string> ReadHead(string path)
        {
            var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                List<string> lines;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    lines = HeadLines(fs, 8192);
                foreach (var line in lines)
                {
                    if (line.StartsWith("sep=", StringComparison.OrdinalIgnoreCase) || line.Length == 0) continue;
                    if (line[0] != '#') break;
                    var c = Csv.Split(line.Substring(1).TrimStart(), ',');
                    if (c.Count < 2) continue;
                    string key = c[0].Trim();
                    if (key.Length > 0 && !meta.ContainsKey(key)) meta[key] = c[1];
                }
            }
            catch { }
            return meta;
        }

        // The complete lines in the first max bytes of a stream (from where it is), without line ends.
        internal static List<string> HeadLines(Stream fs, int max)
        {
            byte[] buf = new byte[max];
            int read = 0;
            while (read < buf.Length) { int r = fs.Read(buf, read, buf.Length - read); if (r <= 0) break; read += r; }
            // A cut character at the end becomes U+FFFD; the cut line is dropped below anyway.
            string text = new UTF8Encoding(false, false).GetString(buf, 0, read);
            var lines = text.Split('\n');
            // The last piece of a full buffer may be half a line.
            int count = read == buf.Length ? lines.Length - 1 : lines.Length;
            var list = new List<string>(count);
            for (int i = 0; i < count; i++) list.Add(lines[i].TrimEnd('\r'));
            return list;
        }

        // Whether a stream starts like a MetricLens (or BenchLens) recording: "sep=," and then the magic line among the
        // first lines. The collector changes or deletes only such files in a recordings folder (a user may write there).
        public static bool IsRecording(Stream fs)
        {
            var lines = HeadLines(fs, 1024);
            if (lines.Count < 2 || !string.Equals(lines[0].TrimStart('\uFEFF'), "sep=,", StringComparison.Ordinal)) return false;
            for (int i = 1; i < lines.Count && i < 4; i++)
                if (lines[i].StartsWith("# " + RecordingWriter.Magic + ",", StringComparison.Ordinal)
                    || lines[i].StartsWith("# " + RecordingWriter.LegacyMagic + ",", StringComparison.Ordinal)) return true;
            return false;
        }

        // IsRecording for a plain file (not a link or other reparse point). Never throws.
        public static bool IsRecording(string path)
        {
            try
            {
                if (!Paths.IsPlainFile(path)) return false;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    return IsRecording(fs);
            }
            catch { return false; }
        }

        // ---------- keeping, renaming and moving ----------

        // Moves a recording to kept\ of baseDir under the given name, so the clean-up never deletes it. The files the
        // collector is writing are refused. newPath: where it is now.
        public static bool Keep(string path, string name, string baseDir, string activeSession, string activeCapture, out string newPath, out string error)
        {
            newPath = path ?? "";
            error = "";
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) { error = "The recording was not found."; return false; }
                string full = System.IO.Path.GetFullPath(path);
                if (IsSame(full, activeSession) || IsSame(full, activeCapture))
                {
                    error = "The collector is still writing this recording. Keep it after it has ended.";
                    return false;
                }
                if (string.IsNullOrWhiteSpace(baseDir)) { error = "No recordings folder given."; return false; }
                string dir = Paths.KeptIn(baseDir);
                Directory.CreateDirectory(dir);
                string target = Unique(dir, FileName(name, System.IO.Path.GetFileNameWithoutExtension(full)), full);
                if (!IsSame(full, target)) { File.Move(full, target); MoveSideFiles(full, target); }
                newPath = target;
                Log.Info("Kept " + full + " as " + target);
                return true;
            }
            catch (Exception ex)
            {
                error = "The recording could not be kept: " + ex.Message;
                return false;
            }
        }

        // A new file in kept\ of baseDir for a recording the viewer makes (an aggregate of runs): the name made safe as for
        // Keep, with " (2)" and so on when taken. Creates kept\; refuses a folder chain with a link in it. Null with error.
        public static string NewKeptPath(string baseDir, string name, out string error)
        {
            error = "";
            try
            {
                if (string.IsNullOrWhiteSpace(baseDir)) { error = "No recordings folder given."; return null; }
                // A chosen folder that is not there is made (locked) by the collector or the settings, never here.
                if (!Directory.Exists(baseDir)) { error = "The recordings folder " + baseDir + " does not exist yet."; return null; }
                string why = WritableProblem(baseDir);
                if (why != null) { error = why; return null; }
                string dir = Paths.KeptIn(baseDir);
                Directory.CreateDirectory(dir);
                return Unique(dir, FileName(name, "recording"), null);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        // Moves a kept recording back to sessions\ or captures\ of baseDir (by its "# kind," line; captures when unknown),
        // under the same file name. The clean-up may then delete it.
        public static bool Unkeep(string path, string baseDir, out string newPath, out string error)
        {
            newPath = path ?? "";
            error = "";
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) { error = "The recording was not found."; return false; }
                if (string.IsNullOrWhiteSpace(baseDir)) { error = "No recordings folder given."; return false; }
                string full = System.IO.Path.GetFullPath(path);
                string kind;
                ReadHead(full).TryGetValue("kind", out kind);
                string dir = string.Equals(kind, "session", StringComparison.OrdinalIgnoreCase) ? Paths.SessionsIn(baseDir) : Paths.CapturesIn(baseDir);
                Directory.CreateDirectory(dir);
                string target = Unique(dir, System.IO.Path.GetFileNameWithoutExtension(full), full);
                if (!IsSame(full, target)) { File.Move(full, target); MoveSideFiles(full, target); }
                newPath = target;
                Log.Info("No longer kept: " + full + " moved to " + target);
                return true;
            }
            catch (Exception ex)
            {
                error = "The recording could not be moved back: " + ex.Message;
                return false;
            }
        }

        // Renames a kept recording in its folder. Only files in kept\ are renamed: the collector finds the others by name.
        public static bool Rename(string path, string name, out string newPath, out string error)
        {
            newPath = path ?? "";
            error = "";
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) { error = "The recording was not found."; return false; }
                string full = System.IO.Path.GetFullPath(path);
                string dir = System.IO.Path.GetDirectoryName(full);
                if (!string.Equals(System.IO.Path.GetFileName(dir), "kept", StringComparison.OrdinalIgnoreCase))
                {
                    error = "Only kept recordings can be renamed.";
                    return false;
                }
                if (string.IsNullOrWhiteSpace(name)) { error = "Enter a name."; return false; }
                string target = Unique(dir, FileName(name, ""), full);
                if (string.Equals(full, target, StringComparison.Ordinal)) { newPath = full; return true; }
                File.Move(full, target);
                MoveSideFiles(full, target);
                newPath = target;
                return true;
            }
            catch (Exception ex)
            {
                error = "The recording could not be renamed: " + ex.Message;
                return false;
            }
        }

        // Moves the closed recordings (sessions\, captures\, kept\) of one recordings folder to another, after the folder
        // was changed. Files in skip (being written) stay, and so does every file that cannot be opened for this process
        // alone: skip comes from state.json, which can be a few seconds old, and moving a file the collector still writes
        // (it shares it for deleting) would lose the rest of it. Returns how many were moved; error says how many stayed.
        // movedFiles: when given, gets (old path, new path) of every file moved; read it after the call returns.
        public static int MoveAll(string fromBase, string toBase, ISet<string> skip, out string error, List<KeyValuePair<string, string>> movedFiles = null)
        {
            error = "";
            if (string.IsNullOrWhiteSpace(fromBase) || string.IsNullOrWhiteSpace(toBase) || Paths.SameFolder(fromBase, toBase)) return 0;
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (skip != null)
                foreach (var p in skip)
                    try { if (!string.IsNullOrEmpty(p)) keep.Add(System.IO.Path.GetFullPath(p)); } catch { }
            int moved = 0, failed = 0, busy = 0;
            string first = "";
            // Side files move only between folders the viewer may write side files in (checked once for the whole move).
            bool sides = WritableBase(fromBase) && WritableBase(toBase);
            foreach (var sub in new[] { "sessions", "captures", "kept" })
            {
                string from = System.IO.Path.Combine(fromBase, sub), to = System.IO.Path.Combine(toBase, sub);
                FileInfo[] files;
                try { files = Directory.Exists(from) ? new DirectoryInfo(from).GetFiles("*.csv") : new FileInfo[0]; }
                catch (Exception ex) { failed++; if (first.Length == 0) first = ex.Message; continue; }
                foreach (var f in files)
                {
                    // Side files move with their recording below, never on their own.
                    if (IsSideFile(f.Name)) continue;
                    if (keep.Contains(f.FullName)) continue;
                    if (InUse(f.FullName)) { busy++; continue; }
                    try
                    {
                        Directory.CreateDirectory(to);
                        string target = Unique(to, System.IO.Path.GetFileNameWithoutExtension(f.Name), f.FullName);
                        File.Move(f.FullName, target);
                        if (sides) MoveSides(f.FullName, target);
                        moved++;
                        if (movedFiles != null) movedFiles.Add(new KeyValuePair<string, string>(f.FullName, target));
                    }
                    catch (Exception ex) { failed++; if (first.Length == 0) first = f.Name + ": " + ex.Message; }
                }
            }
            var errors = new List<string>();
            if (failed > 0) errors.Add(failed + (failed == 1 ? " recording" : " recordings") + " could not be moved (" + first + ").");
            if (busy > 0) errors.Add(busy + (busy == 1 ? " file is being written and stayed." : " files are being written and stayed."));
            error = string.Join(" ", errors);
            Log.Info("Moved " + moved + " recordings from " + fromBase + " to " + toBase + (error.Length > 0 ? "; " + error : "."));
            return moved;
        }

        // ---------- side files ----------

        // A recording's companions, named "<recording>.csv" + suffix: the user's notes and score (RunMeta, written by the
        // viewer) and PresentMon's frame times ("<capture>.csv.frames.csv", FrameLog). They move with their recording
        // (Keep, Unkeep, Rename, MoveAll) and are deleted with it (Retention, the Recordings page); they are never listed as
        // recordings. These helpers are the only way side files are moved or deleted.
        public const string FramesSuffix = FrameLog.Suffix;
        public static readonly string[] SideSuffixes = { RunMeta.Suffix, FramesSuffix };

        // The side file paths a recording can have (whether they exist or not).
        public static List<string> SideFiles(string recordingPath)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(recordingPath)) return list;
            foreach (var s in SideSuffixes) list.Add(recordingPath + s);
            return list;
        }

        // The bytes of a recording's plain side files (links and other items do not count). Never throws.
        public static long SideBytes(string recordingPath)
        {
            long n = 0;
            foreach (var p in SideFiles(recordingPath))
                try { var fi = new FileInfo(p); if (fi.Exists && Paths.IsPlainFile(p)) n += fi.Length; } catch { }
            return n;
        }

        // Null when the elevated viewer may write, move and delete side files in sessions\, captures\ and kept\ of a
        // recordings folder (base); otherwise why not, for the user. Only the data folder (admin-only), or a folder that
        // passes RecordingsFolder.Check (made and locked by MetricLens), qualify, and neither the folder, its
        // subfolders nor a folder above it may be a link: in any other folder the user's own programs could plant a
        // link where the viewer writes.
        public static string WritableProblem(string baseDir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(baseDir)) return "No recordings folder given.";
                const string move = " Notes and scores are shown but not changed there: move the recordings to a folder MetricLens made (Collector, Storage).";
                if (!Paths.SameFolder(baseDir, Paths.Root))
                {
                    string why = RecordingsFolder.Check(baseDir);
                    if (why != null) return "The folder " + baseDir + " is not one MetricLens can protect (" + why.TrimEnd('.') + ")." + move;
                }
                if (Paths.HasLinkInChain(baseDir)) return "The folder " + baseDir + ", a folder in it or above it is a link to another place." + move;
                return null;
            }
            catch (Exception ex) { return "The folder " + baseDir + " could not be checked (" + ex.Message + ")."; }
        }

        public static bool WritableBase(string baseDir) { return WritableProblem(baseDir) == null; }

        // The recordings folder (base) of a file directly in its sessions\, captures\ or kept\, else null.
        public static string BaseOf(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return null;
                string dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
                string sub = System.IO.Path.GetFileName(dir);
                if (!(string.Equals(sub, "sessions", StringComparison.OrdinalIgnoreCase) || string.Equals(sub, "captures", StringComparison.OrdinalIgnoreCase) || string.Equals(sub, "kept", StringComparison.OrdinalIgnoreCase))) return null;
                return System.IO.Path.GetDirectoryName(dir);
            }
            catch { return null; }
        }

        // Whether a file lies directly in sessions\, captures\ or kept\ of a recordings folder MetricLens lists (the folder
        // in use, the data folder, the earlier folders), whether or not side files may be written there.
        public static bool InListedFolder(CollectorSettings s, string path)
        {
            string parent = BaseOf(path);
            if (parent == null) return false;
            var bases = new List<string> { Paths.Root };
            if (s != null) { bases.Add(Paths.RecordingsBase(s)); bases.AddRange(Paths.OldRecordingsBases(s)); }
            return bases.Any(b => Paths.SameFolder(b, parent));
        }

        // Null when the elevated viewer may write side files (notes, scores) next to this recording: it is in a listed
        // recordings folder and that folder passes WritableProblem. Otherwise why not, for the user.
        public static string SideFilesProblem(CollectorSettings s, string path)
        {
            if (!InListedFolder(s, path))
                return "Notes and scores can be added to MetricLens's own recordings only (in its recordings folders), not to logs opened from elsewhere.";
            return WritableProblem(BaseOf(path));
        }

        // Whether the viewer may write side files next to this recording (see SideFilesProblem).
        public static bool InRecordingsFolder(CollectorSettings s, string path)
        {
            try { return SideFilesProblem(s, path) == null; }
            catch { return false; }
        }

        // Whether a file name is a side file of a recording ("x.csv.meta.json", "x.csv.frames.csv").
        public static bool IsSideFile(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            foreach (var s in SideSuffixes)
                if (name.EndsWith(".csv" + s, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // Moves the side files of a recording that was moved (plain files with one name only, see SideFile; one already at
        // the target is replaced: it belonged to no recording). Only between recordings folders that pass WritableBase.
        // Never throws; returns how many moved.
        public static int MoveSideFiles(string oldRecordingPath, string newRecordingPath)
        {
            if (string.IsNullOrEmpty(oldRecordingPath) || string.IsNullOrEmpty(newRecordingPath)) return 0;
            string from = BaseOf(oldRecordingPath), to = BaseOf(newRecordingPath);
            if (from == null || to == null || !WritableBase(from) || (!Paths.SameFolder(from, to) && !WritableBase(to)))
            {
                if (SideFiles(oldRecordingPath).Any(File.Exists)) Log.Warn("Side files of " + oldRecordingPath + " not moved: not in a recordings folder MetricLens may write in.");
                return 0;
            }
            return MoveSides(oldRecordingPath, newRecordingPath);
        }

        static int MoveSides(string oldRecordingPath, string newRecordingPath)
        {
            int n = 0;
            foreach (var s in SideSuffixes)
            {
                string from = oldRecordingPath + s, to = newRecordingPath + s;
                try
                {
                    if (string.Equals(from, to, StringComparison.Ordinal)) continue;
                    if (SideFile.Move(from, to)) n++;
                }
                catch (Exception ex) { Log.Warn("Side file " + from + " not moved: " + ex.Message); }
            }
            return n;
        }

        // Deletes the side files of a deleted recording (plain files with one name only, see SideFile), in a recordings
        // folder that passes WritableBase. Never throws; returns how many were deleted.
        public static int DeleteSideFiles(string recordingPath)
        {
            string b = BaseOf(recordingPath);
            if (b == null || !WritableBase(b))
            {
                if (SideFiles(recordingPath).Any(File.Exists)) Log.Warn("Side files of " + recordingPath + " not deleted: not in a recordings folder MetricLens may write in.");
                return 0;
            }
            int n = 0;
            foreach (var p in SideFiles(recordingPath))
            {
                try { if (SideFile.Delete(p)) n++; }
                catch (Exception ex) { Log.Warn("Side file " + p + " not deleted: " + ex.Message); }
            }
            return n;
        }

        // Whether another program (the collector) has the file open: it cannot be opened with FileShare.None then.
        static bool InUse(string path)
        {
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                return false;
            }
            catch (FileNotFoundException) { return false; }
            catch (IOException) { return true; }
            catch { return false; }
        }

        static bool IsSame(string full, string other)
        {
            if (string.IsNullOrEmpty(other)) return false;
            try { return string.Equals(full, System.IO.Path.GetFullPath(other), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        // A file name (without .csv) from what the user typed: safe characters, no trailing dot or space (Windows drops them),
        // not a device name like CON or NUL.
        static string FileName(string name, string fallback)
        {
            string n = string.IsNullOrWhiteSpace(name) ? fallback : name;
            if (n.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
            n = Paths.Safe(n).TrimEnd('.', ' ');
            if (n.Length == 0) n = "recording";
            string stem = n.Split('.')[0].Trim().ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL"
                || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && char.IsDigit(stem[3])))
                n = "_" + n;
            return n;
        }

        // dir\name.csv, or dir\name (2).csv ... when taken by another file. The file itself (self) does not count as taken,
        // so renaming to the same name, or only changing upper and lower case, works.
        static string Unique(string dir, string name, string self)
        {
            string path = System.IO.Path.Combine(dir, name + ".csv");
            for (int n = 2; File.Exists(path) && !string.Equals(path, self, StringComparison.OrdinalIgnoreCase); n++)
                path = System.IO.Path.Combine(dir, name + " (" + n + ").csv");
            return path;
        }
    }
}
