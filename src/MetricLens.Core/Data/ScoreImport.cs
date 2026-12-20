using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace MetricLens.Data
{
    // A benchmark's own result, read from a file it left behind.
    public sealed class ImportedScore
    {
        public double Score;
        public string Unit = "";
        // "3dmark", "cinebench", "presentmon" (RunMeta.ScoreSource).
        public string Source = "";
        // The test as the file names it ("Time Spy"), "" when unknown.
        public string Test = "";
        // When the result was made: from the file name (3DMark's autosave) or the file's last write time.
        public DateTime Time;
        public string File = "";
    }

    // Scores from the files benchmarks leave on disk. Runs in the elevated viewer, and those files are in the user's
    // Documents (writable by every program the user runs): files are only read, never opened by another program, only
    // plain files (no links), size-capped, and XML is read without DTDs or entities, zips with entry, size and ratio limits.
    //
    // What is real (checked against UL's command line guide and result files published by users):
    // - 3DMark saves every run as Documents\3DMark\3dmark-autosave-<yyyyMMddHHmmss>.3dmark-result: a zip with Result.xml
    //   (also Arielle.xml, SI.xml, Monitoring.csv). Result.xml is what "--export=result.xml" writes too:
    //   <benchmark><results><result><passIndex>-1</passIndex><TimeSpyPerformance3DMarkScore>4079</...>...
    //   The result with passIndex -1 holds the overall scores; per-pass results have names ending in "ForPass".
    // - Cinebench (R23, 2024) keeps no score file of its own that is documented; its scores are only shown in the window.
    //   Its console output (Cinebench.exe g_CinebenchCpuXTest=true > log.txt) has a line "CB 1234.56 (0.00)", which can be
    //   imported by hand from such a log. No automatic import.
    // - PresentMon's frame times next to a capture ("<capture>.csv.frames.csv") with a "# frames.avg_fps,<value>" line, or
    //   the same line in the recording itself: the average FPS.
    public static class ScoreImport
    {
        public const long MaxZipBytes = 64L * 1024 * 1024;
        public const long MaxXmlBytes = 2L * 1024 * 1024;
        public const long MaxTextBytes = 4L * 1024 * 1024;
        public const int MaxZipEntries = 512;
        // Uncompressed : compressed. XML compresses well, but not a thousand times.
        public const double MaxRatio = 200;
        // Result files looked at in one folder (the newest first).
        public const int MaxFiles = 300;

        public const string Source3DMark = "3dmark", SourceCinebench = "cinebench", SourcePresentMon = "presentmon";

        // ---------- 3DMark ----------

        // A .3dmark-result (zip) or an exported result .xml; null when it holds no score or cannot be read safely.
        public static ImportedScore Read3DMark(string path)
        {
            try
            {
                if (!Paths.IsPlainFile(path)) return null;
                var fi = new FileInfo(path);
                ImportedScore r;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                    {
                        if (fi.Length > MaxXmlBytes) return null;
                        r = Parse3DMarkXml(fs);
                    }
                    else
                    {
                        if (fi.Length > MaxZipBytes) return null;
                        r = Parse3DMarkZip(fs);
                    }
                }
                if (r == null) return null;
                r.File = path;
                r.Time = TimeOf(path, fi.LastWriteTime);
                return r;
            }
            catch (Exception ex)
            {
                Log.Warn("3DMark result " + path + " not read: " + ex.Message);
                return null;
            }
        }

        // The Result.xml in a .3dmark-result zip. Limits: entry count, the entry's declared size, the bytes actually
        // inflated (a header can lie) and the compression ratio.
        public static ImportedScore Parse3DMarkZip(Stream zip)
        {
            using (var a = new ZipArchive(zip, ZipArchiveMode.Read, true))
            {
                if (a.Entries.Count > MaxZipEntries) return null;
                var e = a.Entries.FirstOrDefault(x => string.Equals(x.Name, "Result.xml", StringComparison.OrdinalIgnoreCase));
                if (e == null) return null;
                if (e.Length > MaxXmlBytes || e.Length < 0) return null;
                if (e.CompressedLength <= 0 || (double)e.Length / e.CompressedLength > MaxRatio) return null;
                var buf = new MemoryStream();
                using (var s = e.Open())
                {
                    var chunk = new byte[16384];
                    int n;
                    while ((n = s.Read(chunk, 0, chunk.Length)) > 0)
                    {
                        buf.Write(chunk, 0, n);
                        if (buf.Length > MaxXmlBytes) return null;
                    }
                }
                buf.Position = 0;
                return Parse3DMarkXml(buf);
            }
        }

        static XmlReaderSettings SafeXml()
        {
            return new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxXmlBytes,
                MaxCharactersFromEntities = 1024,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                CloseInput = false
            };
        }

        // Result.xml: the overall score of the result with passIndex -1 (or of the first result): an element ending in
        // "3DMarkScore", else one ending in "GraphicsScore", else the first ending in "Score" (CPU Profile, feature tests).
        // Names ending in "ForPass" are per pass and skipped. Throws XmlException on a DTD.
        public static ImportedScore Parse3DMarkXml(Stream xml)
        {
            var results = new List<List<KeyValuePair<string, string>>>();
            using (var r = XmlReader.Create(xml, SafeXml()))
            {
                List<KeyValuePair<string, string>> cur = null;
                int resultDepth = -1;
                while (r.Read())
                {
                    if (r.NodeType == XmlNodeType.Element && r.LocalName == "result" && cur == null)
                    {
                        if (r.IsEmptyElement) continue;
                        cur = new List<KeyValuePair<string, string>>();
                        resultDepth = r.Depth;
                        if (results.Count >= 64) break;
                        continue;
                    }
                    if (cur != null && r.NodeType == XmlNodeType.Element && r.Depth == resultDepth + 1)
                    {
                        string name = r.LocalName;
                        string text = r.IsEmptyElement ? "" : TextOf(r);
                        if (cur.Count < 512) cur.Add(new KeyValuePair<string, string>(name, text.Trim()));
                        continue;
                    }
                    if (cur != null && r.NodeType == XmlNodeType.EndElement && r.LocalName == "result" && r.Depth == resultDepth)
                    {
                        results.Add(cur);
                        cur = null;
                    }
                }
            }
            if (results.Count == 0) return null;
            var main = results.FirstOrDefault(x => x.Any(kv => kv.Key == "passIndex" && kv.Value == "-1")) ?? results[0];
            foreach (var suffix in new[] { "3DMarkScore", "GraphicsScore", "Score" })
            {
                foreach (var kv in main)
                {
                    if (!kv.Key.EndsWith(suffix, StringComparison.Ordinal) || kv.Key.EndsWith("ForPass", StringComparison.Ordinal)) continue;
                    double v;
                    if (!double.TryParse(kv.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v) || double.IsNaN(v) || double.IsInfinity(v) || v <= 0) continue;
                    return new ImportedScore { Score = v, Unit = "points", Source = Source3DMark, Test = TestName(kv.Key.Substring(0, kv.Key.Length - suffix.Length)) };
                }
            }
            return null;
        }

        // The text directly in the element the reader is on (nested elements are skipped); leaves the reader on its end tag.
        static string TextOf(XmlReader r)
        {
            int depth = r.Depth;
            var sb = new StringBuilder();
            while (r.Read())
            {
                if (r.NodeType == XmlNodeType.EndElement && r.Depth == depth) break;
                if ((r.NodeType == XmlNodeType.Text || r.NodeType == XmlNodeType.CDATA) && r.Depth == depth + 1 && sb.Length < 256) sb.Append(r.Value);
            }
            return sb.ToString();
        }

        // "TimeSpyPerformance" -> "Time Spy", "FireStrikeExtreme" -> "Fire Strike Extreme", "SpeedWay" -> "Speed Way".
        internal static string TestName(string prefix)
        {
            if (string.IsNullOrEmpty(prefix)) return "";
            if (prefix.EndsWith("Performance", StringComparison.Ordinal) && prefix.Length > 11) prefix = prefix.Substring(0, prefix.Length - 11);
            var sb = new StringBuilder();
            for (int i = 0; i < prefix.Length && i < 60; i++)
            {
                char c = prefix[i];
                if (i > 0 && char.IsUpper(c) && !char.IsUpper(prefix[i - 1])) sb.Append(' ');
                sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
            }
            return sb.ToString().Trim();
        }

        static readonly Regex AutoSave = new Regex(@"(\d{14})", RegexOptions.CultureInvariant);

        // 3DMark's autosave name has the time ("3dmark-autosave-20200514075132"); otherwise the file's last write time.
        internal static DateTime TimeOf(string path, DateTime fallback)
        {
            var m = AutoSave.Match(Path.GetFileNameWithoutExtension(path) ?? "");
            DateTime t;
            if (m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) return t;
            return fallback;
        }

        // Documents\3DMark of the user the viewer runs as, if it exists and is not a link.
        public static List<string> ThreeDMarkFolders()
        {
            var list = new List<string>();
            try
            {
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (string.IsNullOrEmpty(docs)) return list;
                string d = Path.Combine(docs, "3DMark");
                if (Directory.Exists(d) && !Paths.HasLink(d)) list.Add(d);
            }
            catch { }
            return list;
        }

        // The 3DMark result made during a capture: its time within [from - 1 min, to + 10 min] (3DMark saves after its
        // result screen), the one nearest to the end. Files written before the window are not opened at all.
        public static ImportedScore Find3DMark(DateTime from, DateTime to, IEnumerable<string> folders)
        {
            var found = new List<ImportedScore>();
            DateTime lo = from.AddMinutes(-1), hi = to.AddMinutes(10);
            foreach (var dir in folders ?? Enumerable.Empty<string>())
            {
                List<FileInfo> files;
                try
                {
                    files = new DirectoryInfo(dir).EnumerateFiles("*.3dmark-result", SearchOption.TopDirectoryOnly)
                        .Take(MaxFiles * 4).OrderByDescending(f => f.LastWriteTime).Take(MaxFiles).ToList();
                }
                catch (Exception ex) { Log.Warn("3DMark results in " + dir + " not listed: " + ex.Message); continue; }
                foreach (var f in files)
                {
                    // Written before the run started: cannot hold it. (A copy keeps its time in the name, not in the file.)
                    if (f.LastWriteTime < lo) continue;
                    if (TimeOf(f.FullName, f.LastWriteTime) < lo || TimeOf(f.FullName, f.LastWriteTime) > hi) continue;
                    var r = Read3DMark(f.FullName);
                    if (r != null) found.Add(r);
                }
            }
            return Nearest(found, from, to);
        }

        // Among results, the one whose time is in [from - 1 min, to + 10 min] and nearest to `to`, or null.
        public static ImportedScore Nearest(IEnumerable<ImportedScore> results, DateTime from, DateTime to)
        {
            DateTime lo = from.AddMinutes(-1), hi = to.AddMinutes(10);
            return (results ?? Enumerable.Empty<ImportedScore>()).Where(r => r != null && r.Time >= lo && r.Time <= hi)
                .OrderBy(r => Math.Abs((r.Time - to).TotalSeconds)).FirstOrDefault();
        }

        // ---------- Cinebench ----------

        static readonly Regex CbLine = new Regex(@"^\s*CB\s+([0-9]+(?:\.[0-9]+)?)\b", RegexOptions.CultureInvariant | RegexOptions.Multiline);

        // The last "CB <score>" line of Cinebench's console output, or null.
        public static ImportedScore ParseCinebenchText(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            if (text.Length > MaxTextBytes) text = text.Substring(text.Length - (int)MaxTextBytes);
            Match last = null;
            foreach (Match m in CbLine.Matches(text)) last = m;
            if (last == null) return null;
            double v;
            if (!double.TryParse(last.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v) || v <= 0 || double.IsInfinity(v)) return null;
            return new ImportedScore { Score = v, Unit = "pts", Source = SourceCinebench, Test = "Cinebench" };
        }

        public static ImportedScore ReadCinebenchLog(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                if (!Paths.IsPlainFile(path) || fi.Length > MaxTextBytes) return null;
                string text;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, Encoding.UTF8, true)) text = sr.ReadToEnd();
                var r = ParseCinebenchText(text);
                if (r != null) { r.File = path; r.Time = fi.LastWriteTime; }
                return r;
            }
            catch (Exception ex) { Log.Warn("Cinebench log " + path + " not read: " + ex.Message); return null; }
        }

        // Any result file the user picks: a .3dmark-result, an exported 3DMark XML, or a Cinebench console log.
        public static ImportedScore ReadAny(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (path.EndsWith(".3dmark-result", StringComparison.OrdinalIgnoreCase)) return Read3DMark(path);
            if (path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) return Read3DMark(path);
            return ReadCinebenchLog(path);
        }

        // ---------- PresentMon ----------

        // "# frames.avg_fps,<value>" from the end of the recording (written when the capture closes; the frames side file
        // holds only frame lines). NaN when there is none.
        public static double FramesAvgFps(string recordingPath)
        {
            double v = double.NaN;
            try
            {
                if (Paths.IsPlainFile(recordingPath)) v = AvgFps(TailMeta(recordingPath, 8192));
            }
            catch { }
            return v;
        }

        static double AvgFps(Dictionary<string, string> meta)
        {
            string s;
            double v;
            if (meta != null && meta.TryGetValue("frames.avg_fps", out s)
                && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0 && v < 100000) return v;
            return double.NaN;
        }

        // "# key,value" lines in the last bytes of a file.
        internal static Dictionary<string, string> TailMeta(string path, int bytes)
        {
            var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long start = Math.Max(0, fs.Length - bytes);
                fs.Position = start;
                var buf = new byte[fs.Length - start];
                int read = 0;
                while (read < buf.Length) { int n = fs.Read(buf, read, buf.Length - read); if (n <= 0) break; read += n; }
                foreach (var raw in Encoding.UTF8.GetString(buf, 0, read).Split('\n'))
                {
                    string line = raw.TrimEnd('\r');
                    if (!line.StartsWith("#", StringComparison.Ordinal)) continue;
                    var c = Csv.Split(line.Substring(1).TrimStart(), ',');
                    if (c.Count >= 2 && c[0].Trim().Length > 0) meta[c[0].Trim()] = c[1];
                }
            }
            return meta;
        }

        // ---------- automatic import ----------

        // The score to add to a capture's notes, or null: nothing when it already has a score (typed or imported). A
        // 3DMark capture gets the 3DMark result made during it; any capture with PresentMon frames gets its average FPS.
        public static ImportedScore Auto(LibraryItem it, RunMeta current, IEnumerable<string> threeDMarkFolders)
        {
            // Not for sessions, nor for saved aggregates (their score is the average the Combine window wrote).
            if (it == null || (current != null && current.Score.HasValue) || it.Kind == "session" || Library.IsAggregate(it)) return null;
            string name = (it.Benchmark ?? "") + " " + (it.Name ?? "");
            if (name.IndexOf("3dmark", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var r = Find3DMark(it.Started, it.Modified, threeDMarkFolders);
                if (r != null) return r;
            }
            double fps = FramesAvgFps(it.Path);
            if (!double.IsNaN(fps)) return new ImportedScore { Score = Math.Round(fps, 1), Unit = "FPS", Source = SourcePresentMon, Test = "Average FPS", Time = it.Modified };
            return null;
        }

        // The notes with an imported score put in (the label, note and tags stay).
        public static RunMeta Apply(RunMeta current, ImportedScore s)
        {
            var m = current ?? new RunMeta();
            if (s == null) return m;
            m.Score = s.Score;
            m.ScoreUnit = s.Unit;
            m.ScoreSource = s.Source;
            return m.Clean();
        }
    }

    // Score per watt: the benchmark's score over the average CPU plus GPU power during the benchmark window.
    public static class Scores
    {
        // NaN without a score or without power sensors (or when the power is below half a watt).
        public static double PerWatt(double? score, RunSummary sum)
        {
            double w = AveragePower(sum);
            if (!score.HasValue || double.IsNaN(score.Value) || double.IsNaN(w) || w < 0.5) return double.NaN;
            return score.Value / w;
        }

        // CPU power + GPU power, averages over the benchmark window; NaN when neither was recorded.
        public static double AveragePower(RunSummary sum)
        {
            if (sum == null) return double.NaN;
            double w = 0;
            bool any = false;
            foreach (var key in new[] { "cpu.power", "gpu.power" })
            {
                var h = sum.Get(key);
                if (h == null || !h.Stats.Ok || double.IsNaN(h.Stats.Avg)) continue;
                w += h.Stats.Avg;
                any = true;
            }
            return any ? w : double.NaN;
        }

        // "28,512" for points, "143.2" for FPS.
        public static string Format(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "–";
            double a = Math.Abs(v);
            return v.ToString(a >= 1000 ? "#,0" : a >= 100 ? "0.#" : a >= 10 ? "0.##" : "0.###", CultureInfo.CurrentCulture);
        }

        public enum ParseResult { Ok, Empty, NotNumber, Ambiguous }

        // A score typed by the user. Spaces (also no-break ones) are dropped. One '.' or ',' is the decimal mark in any
        // language, so "12.5" and "12,5" are both 12.5 (the current culture's parsing would read "12.5" as 125 in German).
        // Refused as ambiguous: more than one separator ("1.234,5", "27,980.5"), and one that is the culture's thousands
        // separator followed by exactly three digits ("27,980" in English, "27.980" in German), which could mean either.
        // Only digits, one separator and a leading sign; at most 1e12.
        public static ParseResult ParseScore(string text, CultureInfo culture, out double value)
        {
            value = double.NaN;
            var sb = new System.Text.StringBuilder();
            foreach (char c in text ?? "") if (!char.IsWhiteSpace(c) && c != '\u00A0' && c != '\u202F') sb.Append(c);
            string t = sb.ToString();
            if (t.Length == 0) return ParseResult.Empty;
            int start = t[0] == '-' || t[0] == '+' ? 1 : 0;
            int sep = -1, seps = 0, digits = 0;
            for (int i = start; i < t.Length; i++)
            {
                char c = t[i];
                if (c >= '0' && c <= '9') digits++;
                else if (c == '.' || c == ',') { seps++; sep = i; }
                else return ParseResult.NotNumber;
            }
            if (digits == 0) return ParseResult.NotNumber;
            if (seps > 1) return ParseResult.Ambiguous;
            if (seps == 1)
            {
                string group = (culture ?? CultureInfo.InvariantCulture).NumberFormat.NumberGroupSeparator;
                bool isGroup = group == t[sep].ToString();
                if (isGroup && t.Length - sep - 1 == 3 && sep > start) return ParseResult.Ambiguous;
            }
            double v;
            if (!double.TryParse(t.Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out v)
                || double.IsNaN(v) || double.IsInfinity(v) || Math.Abs(v) > 1e12) return ParseResult.NotNumber;
            value = v;
            return ParseResult.Ok;
        }

        // "pts/W", "FPS/W", "points/W".
        public static string PerWattUnit(string unit)
        {
            return (string.IsNullOrWhiteSpace(unit) ? "score" : unit.Trim()) + "/W";
        }
    }
}
