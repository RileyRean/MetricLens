using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MetricLens.Data
{
    // What the user says about a run: a label, a note, tags and a score. Recordings are never rewritten (AI_README rule 2),
    // so this lives in a small side file next to the recording: "<recording>.csv.meta.json". Only the elevated viewer
    // writes it (atomically, through Json.Write); Library's Keep, Unkeep, Rename and MoveAll move it with its recording,
    // and Retention deletes it with its recording. A missing, unreadable or oversized side file means "nothing said".
    public sealed class RunMeta
    {
        public const string Suffix = ".meta.json";
        public const long MaxBytes = 64 * 1024;
        public const int MaxNote = 4000, MaxLabel = 80, MaxTag = 40, MaxTags = 20;

        // A short name shown instead of the run letter alone in legends, tooltips and saved images ("CO -20").
        public string Label { get; set; } = "";
        public string Note { get; set; } = "";
        public List<string> Tags { get; set; } = new List<string>();
        // The benchmark's own result (3DMark points, Cinebench pts, average FPS); NaN or null when none.
        public double? Score { get; set; }
        public string ScoreUnit { get; set; } = "";
        // "manual" when typed, or the importer that read it ("3dmark", "cinebench", "presentmon").
        public string ScoreSource { get; set; } = "";

        public bool IsEmpty
        {
            get { return Label.Length == 0 && Note.Length == 0 && Tags.Count == 0 && !Score.HasValue; }
        }

        public static string PathFor(string recordingPath) { return recordingPath + Suffix; }

        // Never throws. Returns an empty RunMeta when there is no side file or it cannot be used.
        public static RunMeta Load(string recordingPath)
        {
            try
            {
                if (string.IsNullOrEmpty(recordingPath)) return new RunMeta();
                string p = PathFor(recordingPath);
                var fi = new FileInfo(p);
                if (!fi.Exists || fi.Length > MaxBytes || !Paths.IsPlainFile(p)) return new RunMeta();
                var m = Json.Read<RunMeta>(p);
                return m != null ? m.Clean() : new RunMeta();
            }
            catch (Exception ex)
            {
                Log.Warn("Run notes not read for " + recordingPath + ": " + ex.Message);
                return new RunMeta();
            }
        }

        // Writes the side file, or deletes it when nothing is left to say. Throws on failure (the viewer shows it).
        public static void Save(string recordingPath, RunMeta meta)
        {
            string p = PathFor(recordingPath);
            meta = (meta ?? new RunMeta()).Clean();
            if (meta.IsEmpty) { if (File.Exists(p)) File.Delete(p); return; }
            Json.Write(p, meta);
        }

        // Moves the side file along when its recording moved (Keep, Unkeep, Rename, MoveAll). Never throws.
        public static void Follow(string oldRecordingPath, string newRecordingPath)
        {
            try
            {
                string from = PathFor(oldRecordingPath), to = PathFor(newRecordingPath);
                if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return;
                if (File.Exists(from) && Paths.IsPlainFile(from)) File.Move(from, to, true);
            }
            catch (Exception ex) { Log.Warn("Run notes not moved with " + oldRecordingPath + ": " + ex.Message); }
        }

        // Deletes the side file of a deleted recording. Never throws.
        public static void Delete(string recordingPath)
        {
            try
            {
                string p = PathFor(recordingPath);
                if (File.Exists(p) && Paths.IsPlainFile(p)) File.Delete(p);
            }
            catch (Exception ex) { Log.Warn("Run notes not deleted for " + recordingPath + ": " + ex.Message); }
        }

        // Trims and limits everything: the file may have been edited by hand.
        public RunMeta Clean()
        {
            Label = OneLine(Label, MaxLabel);
            Note = (Note ?? "").Trim();
            if (Note.Length > MaxNote) Note = Note.Substring(0, MaxNote);
            Tags = (Tags ?? new List<string>())
                .Select(t => OneLine(t, MaxTag))
                .Where(t => t.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(MaxTags)
                .ToList();
            if (Score.HasValue && (double.IsNaN(Score.Value) || double.IsInfinity(Score.Value))) Score = null;
            ScoreUnit = OneLine(ScoreUnit, 20);
            ScoreSource = OneLine(ScoreSource, 20);
            return this;
        }

        static string OneLine(string s, int max)
        {
            s = (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
            return s.Length > max ? s.Substring(0, max).TrimEnd() : s;
        }

        // Tags typed as "CO -20, repaste; fans turbo".
        public static List<string> ParseTags(string text)
        {
            return (text ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
        }
    }
}
