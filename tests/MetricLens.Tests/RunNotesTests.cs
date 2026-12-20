using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using MetricLens.Collector;
using MetricLens.Data;
using Xunit;

namespace MetricLens.Tests
{
    // Run notes and tags, search, side files that move with their recording, score import (3DMark, Cinebench, PresentMon),
    // score per watt, the History page's points, the diagnostics report and the first-run checklist.
    [Collection("data folder")]
    public class RunNotesTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "metriclens-notes-" + Guid.NewGuid().ToString("N"));
        readonly string _rec = Path.Combine(Path.GetTempPath(), "metriclens-notes-rec-" + Guid.NewGuid().ToString("N"));

        public RunNotesTests()
        {
            Environment.SetEnvironmentVariable("METRICLENS_DATA", _dir);
            Directory.CreateDirectory(_dir);
            RecordingsFolder.TestRoot = Path.GetTempPath();
        }

        public void Dispose()
        {
            RecordingsFolder.TestRoot = null;
            Environment.SetEnvironmentVariable("METRICLENS_DATA", null);
            try { Directory.Delete(_dir, true); } catch { }
            try { Directory.Delete(_rec, true); } catch { }
        }

        static string Write(string dir, string fileName, string kind, string benchmark)
        {
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, fileName + ".csv");
            var meta = new List<KeyValuePair<string, string>>();
            if (benchmark != null) meta.Add(new KeyValuePair<string, string>("benchmark", benchmark));
            var cols = new List<SeriesInfo> { new SeriesInfo { Id = "/cpu/0/temperature/0", Name = "Package", Hardware = "CPU", Type = "Temperature", Unit = "°C" } };
            using (var w = new RecordingWriter(path, kind, cols, meta, 0))
                w.Write(new DateTime(2026, 12, 14, 12, 0, 0), new[] { 50f });
            return path;
        }

        static void Sides(string rec)
        {
            RunMeta.Save(rec, new RunMeta { Label = "CO -20", Tags = new List<string> { "repaste" } });
            File.WriteAllText(rec + Library.FramesSuffix, "# frames.avg_fps,143.5\nt,ms\n");
        }

        static void HasSides(string rec, bool yes)
        {
            Assert.Equal(yes, File.Exists(RunMeta.PathFor(rec)));
            Assert.Equal(yes, File.Exists(rec + Library.FramesSuffix));
        }

        // ---------- tags and search ----------

        [Fact]
        public void TagsAreParsedAndCleaned()
        {
            var tags = RunMeta.ParseTags(" CO -20, repaste;; fans turbo ,CO -20 ");
            Assert.Equal(new[] { "CO -20", "repaste", "fans turbo", "CO -20" }, tags);
            var m = new RunMeta { Tags = tags, Label = "a\nb", Score = double.NaN }.Clean();
            Assert.Equal(new[] { "CO -20", "repaste", "fans turbo" }, m.Tags);
            Assert.Equal("a b", m.Label);
            Assert.Null(m.Score);
            Assert.Equal("CO -20, repaste, fans turbo", RunSearch.TagsText(m.Tags));
        }

        [Fact]
        public void SearchMatchesEveryWordInNameBenchmarkLabelNoteAndTags()
        {
            var it = new LibraryItem { Path = "/x/2026-12-14 12-00-00 3DMark Time Spy.csv", Name = "2026-12-14 12-00-00 3DMark Time Spy", Kind = "capture", Benchmark = "3DMark Time Spy" };
            var m = new RunMeta { Label = "Undervolt", Note = "Side panel off, room 22 °C", Tags = new List<string> { "repaste", "CO -20" } };
            Func<string, bool> q = s => RunSearch.Matches(RunSearch.Words(s), it, m);
            Assert.True(q(""));
            Assert.True(q("time spy"));
            Assert.True(q("TIME undervolt"));
            Assert.True(q("panel"));
            Assert.True(q("#repaste"));
            Assert.True(q("\"co -20\""));
            Assert.True(q("repaste spy"));
            Assert.False(q("#panel"));          // # looks only at tags
            Assert.False(q("cinebench"));
            Assert.False(q("spy cinebench"));    // every word must be found
            Assert.True(RunSearch.Matches(RunSearch.Words("spy"), it, null));
            Assert.True(RunSearch.Matches("café", "Cafe run"));   // accents do not matter
            Assert.Equal(new[] { "a b", "c" }, RunSearch.Words("\"a b\"  c"));
            Assert.Equal("Undervolt  ·  #repaste  ·  #CO -20  ·  Side panel off, room 22 °C", RunSearch.Summary(m));
        }

        // ---------- side files ----------

        [Fact]
        public void SideFilesFollowKeepRenameUnkeepAndMoveAll()
        {
            string cap = Write(Paths.CapturesIn(Paths.Root), "2026-12-14 12-00-00 Time Spy", "capture", "Time Spy");
            Sides(cap);
            string newPath, error;
            Assert.True(Library.Keep(cap, "Before paste", Paths.Root, "", "", out newPath, out error), error);
            HasSides(cap, false);
            HasSides(newPath, true);
            Assert.Equal("CO -20", RunMeta.Load(newPath).Label);

            string kept = newPath;
            Assert.True(Library.Rename(kept, "After paste", out newPath, out error), error);
            HasSides(kept, false);
            HasSides(newPath, true);

            kept = newPath;
            Assert.True(Library.Unkeep(kept, Paths.Root, out newPath, out error), error);
            HasSides(kept, false);
            HasSides(newPath, true);

            Directory.CreateDirectory(_rec);
            var moved = new List<KeyValuePair<string, string>>();
            Assert.Equal(1, Library.MoveAll(Paths.Root, _rec, null, out error, moved));
            Assert.Single(moved);
            HasSides(newPath, false);
            HasSides(moved[0].Value, true);
            // The side files are not listed as recordings, and MoveAll did not count them.
            Assert.DoesNotContain(Library.List(null), x => Library.IsSideFile(Path.GetFileName(x.Path)));
        }

        [Fact]
        public void SideFilesAreNotListedAndAreDeletedWithTheirRecording()
        {
            string cap = Write(Paths.CapturesIn(Paths.Root), "2026-12-14 12-00-00 Time Spy", "capture", "Time Spy");
            Sides(cap);
            var list = Library.List(null);
            Assert.Single(list);
            Assert.True(Library.IsSideFile("x.csv.frames.csv"));
            Assert.True(Library.IsSideFile("x.csv.meta.json"));
            Assert.False(Library.IsSideFile("x.csv"));
            Assert.Equal(2, Library.DeleteSideFiles(cap));
            HasSides(cap, false);
            Assert.Equal(0, Library.DeleteSideFiles(cap));
        }

        [Fact]
        public void RetentionDeletesSideFilesWithTheRecording()
        {
            string cap = Write(Paths.CapturesIn(Paths.Root), "2026-01-01 12-00-00 Old", "capture", "Old");
            Sides(cap);
            var now = DateTime.Now;
            File.SetLastWriteTime(cap, now.AddDays(-200));
            var s = new CollectorSettings { KeepCapturesDays = 30 };
            Retention.Run(s, new string[0], now, Paths.Root);
            Assert.False(File.Exists(cap));
            HasSides(cap, false);
        }

        [Fact]
        public void NotesOnlyForRecordingsInRecordingsFolders()
        {
            var s = new CollectorSettings();
            string cap = Write(Paths.CapturesIn(Paths.Root), "2026-12-14 12-00-00 Time Spy", "capture", "Time Spy");
            Assert.True(Library.InRecordingsFolder(s, cap));
            Assert.True(Library.InRecordingsFolder(s, Path.Combine(Paths.KeptIn(Paths.Root), "x.csv")));
            Assert.False(Library.InRecordingsFolder(s, Path.Combine(_rec, "captures", "x.csv")));
            Assert.False(Library.InRecordingsFolder(s, Path.Combine(Paths.Root, "x.csv")));
            Assert.False(Library.InRecordingsFolder(s, ""));
        }

        [Fact]
        public void NewKeptPathIsUniqueAndSafe()
        {
            Directory.CreateDirectory(_rec);
            string p1 = Library.NewKeptPath(_rec, "Average of 3 runs: Cinebench?", out string e1);
            Assert.NotNull(p1);
            Assert.Equal(Paths.KeptIn(_rec), Path.GetDirectoryName(p1));
            File.WriteAllText(p1, "x");
            string p2 = Library.NewKeptPath(_rec, "Average of 3 runs: Cinebench?", out string e2);
            Assert.NotEqual(p1, p2);
            Assert.EndsWith(" (2).csv", p2);
        }

        // ---------- side files only where the viewer may write ----------

        [Fact]
        public void SideFilesOnlyInWritableRecordingsFolders()
        {
            var s = new CollectorSettings();
            Assert.True(Library.WritableBase(Paths.Root));
            Assert.Null(Library.SideFilesProblem(s, Path.Combine(Paths.CapturesIn(Paths.Root), "x.csv")));
            // A folder that does not exist, or whose captures\ is a link, is not one the viewer writes in.
            Assert.False(Library.WritableBase(Path.Combine(_rec, "missing")));
            Assert.Null(Library.NewKeptPath(Path.Combine(_rec, "missing"), "x", out string e0));
            Assert.NotEmpty(e0);
            if (OperatingSystem.IsWindows()) return; // links need rights on Windows
            string elsewhere = Path.Combine(_rec, "elsewhere");
            string chosen = Path.Combine(_rec, "chosen");
            Directory.CreateDirectory(elsewhere);
            Directory.CreateDirectory(chosen);
            Directory.CreateSymbolicLink(Paths.CapturesIn(chosen), elsewhere);
            Assert.False(Library.WritableBase(chosen));
            Assert.Null(Library.NewKeptPath(chosen, "x", out string e1));
            Assert.Contains("link", e1);
            string cap = Write(elsewhere, "2026-12-14 12-00-00 Time Spy", "capture", "Time Spy");
            string viaLink = Path.Combine(Paths.CapturesIn(chosen), Path.GetFileName(cap));
            File.WriteAllText(RunMeta.PathFor(cap), "{\"Label\":\"x\"}");
            Assert.Equal(0, Library.DeleteSideFiles(viaLink));
            Assert.True(File.Exists(RunMeta.PathFor(cap)));
            Assert.Equal(0, Library.MoveSideFiles(viaLink, Path.Combine(Paths.KeptIn(Paths.Root), "y.csv")));
            Assert.True(File.Exists(RunMeta.PathFor(cap)));
            // Listed folders: the chosen one with a link is not even listed (Library.Add skips a linked subfolder).
            s.RecordingsFolder = chosen;
            Assert.False(Library.InRecordingsFolder(s, viaLink));
            Assert.DoesNotContain(Library.List(s, ""), x => x.Path.StartsWith(chosen, StringComparison.Ordinal));
        }

        [Fact]
        public void RunMetaSaveRefusesLinksAndReplacesAStaleTempFile()
        {
            string cap = Write(Paths.CapturesIn(Paths.Root), "2026-12-14 12-00-00 Time Spy", "capture", "Time Spy");
            string p = RunMeta.PathFor(cap);
            // A plain temporary file left by a crash is replaced.
            File.WriteAllText(p + ".tmp", "stale");
            RunMeta.Save(cap, new RunMeta { Label = "A" });
            Assert.Equal("A", RunMeta.Load(cap).Label);
            Assert.False(File.Exists(p + ".tmp"));
            // Empty: the side file is deleted.
            RunMeta.Save(cap, new RunMeta());
            Assert.False(File.Exists(p));
            if (OperatingSystem.IsWindows()) return; // links need rights on Windows
            string victim = Path.Combine(_dir, "victim.txt");
            File.WriteAllText(victim, "keep me");
            File.CreateSymbolicLink(p, victim);
            Assert.ThrowsAny<IOException>(() => RunMeta.Save(cap, new RunMeta { Label = "B" }));
            Assert.ThrowsAny<IOException>(() => RunMeta.Save(cap, new RunMeta()));
            File.Delete(p);
            File.CreateSymbolicLink(p + ".tmp", victim);
            Assert.ThrowsAny<IOException>(() => RunMeta.Save(cap, new RunMeta { Label = "B" }));
            Assert.Equal("keep me", File.ReadAllText(victim));
            // A side file that is a link is neither deleted nor moved by Library's helpers.
            File.Delete(p + ".tmp");
            File.CreateSymbolicLink(p, victim);
            Assert.Equal(0, Library.DeleteSideFiles(cap));
            Assert.Equal(0, Library.MoveSideFiles(cap, Path.Combine(Paths.KeptIn(Paths.Root), "z.csv")));
            Assert.Equal("keep me", File.ReadAllText(victim));
            Assert.True(File.Exists(victim));
        }

        [Fact]
        public void SavedAggregatesAreNotRuns()
        {
            string a = Write(Paths.CapturesIn(Paths.Root), "2026-12-14 12-00-00 Time Spy", "capture", "Time Spy");
            string b = Write(Paths.CapturesIn(Paths.Root), "2026-12-14 13-00-00 Time Spy", "capture", "Time Spy");
            // As the Combine window saves one: a recording of kind "aggregate" in kept\, newer than both runs.
            Directory.CreateDirectory(Paths.KeptIn(Paths.Root));
            string agg = Path.Combine(Paths.KeptIn(Paths.Root), "Average of 2 runs.csv");
            var cols = new List<SeriesInfo> { new SeriesInfo { Id = "/cpu/0/temperature/0", Name = "Package", Hardware = "CPU", Type = "Temperature", Unit = "°C" } };
            var meta = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("benchmark", "Time Spy"), new KeyValuePair<string, string>("aggregate", "2"), new KeyValuePair<string, string>("started", "2026-12-14T14:00:00+00:00") };
            using (var w = new RecordingWriter(agg, Aggregate.Kind, cols, meta, 0))
            {
                w.Write(new DateTime(2026, 12, 14, 14, 0, 0), new[] { 50f });
                w.Meta("frames.avg_fps", "120");
                w.Close("clean");
            }
            var all = Library.List(null);
            var aggItem = all.Single(x => x.Path == agg);
            Assert.Equal(Aggregate.Kind, aggItem.Kind);
            Assert.True(aggItem.Kept);
            Assert.False(Library.IsRun(aggItem));
            Assert.False(History.IsRun(aggItem));
            Assert.Equal(new[] { "Time Spy" }, History.Benchmarks(all));
            Assert.Equal(2, History.Build(all, "Time Spy", null, null).Count);
            var bItem = all.Single(x => x.Path == b);
            Assert.DoesNotContain(Library.Others(bItem, all), x => x.Path == agg);
            Assert.Equal(new[] { a }, Library.Previous(bItem, all).Select(x => x.Path));
            var prev = Library.PreviousOfEach(all);
            Assert.False(prev.ContainsKey(agg));
            Assert.DoesNotContain(prev.Values, x => x.Path == agg);
            Assert.Equal(a, prev[b].Path);
            Assert.Null(ScoreImport.Auto(aggItem, null, new string[0]));
        }

        // ---------- 3DMark ----------

        const string ResultXml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""no""?>
<benchmark>
    <results>
        <result>
            <name/>
            <passIndex>-1</passIndex>
            <sourceId>C:\Users\x\Documents\3DMark\3dmark-autosave-20200514075132.3dmark-result</sourceId>
            <TimeSpyPerformanceGraphicsScore>5398</TimeSpyPerformanceGraphicsScore>
            <TimeSpyPerformanceCPUScore>1711</TimeSpyPerformanceCPUScore>
            <TimeSpyPerformance3DMarkScore>4079</TimeSpyPerformance3DMarkScore>
        </result>
        <result>
            <passIndex>0</passIndex>
            <TimeSpyPerformance3DMarkScoreForPass>9999</TimeSpyPerformance3DMarkScoreForPass>
        </result>
    </results>
</benchmark>";

        static MemoryStream Utf8(string s) { return new MemoryStream(Encoding.UTF8.GetBytes(s)); }

        static byte[] Zip(params KeyValuePair<string, byte[]>[] entries)
        {
            var ms = new MemoryStream();
            using (var a = new ZipArchive(ms, ZipArchiveMode.Create, true))
                foreach (var e in entries)
                    using (var s = a.CreateEntry(e.Key, CompressionLevel.Optimal).Open()) s.Write(e.Value, 0, e.Value.Length);
            return ms.ToArray();
        }

        static KeyValuePair<string, byte[]> E(string name, string text) { return new KeyValuePair<string, byte[]>(name, Encoding.UTF8.GetBytes(text)); }

        [Fact]
        public void ThreeDMarkXmlGivesTheOverallScore()
        {
            var r = ScoreImport.Parse3DMarkXml(Utf8(ResultXml));
            Assert.NotNull(r);
            Assert.Equal(4079, r.Score);
            Assert.Equal("Time Spy", r.Test);
            Assert.Equal("3dmark", r.Source);
            Assert.Equal("points", r.Unit);
            // Without an overall score: the graphics score; nested elements and comments do not confuse it.
            var g = ScoreImport.Parse3DMarkXml(Utf8("<benchmark><results><result><x><y>1</y></x><!-- c --><FireStrikeExtremeGraphicsScore>12000</FireStrikeExtremeGraphicsScore></result></results></benchmark>"));
            Assert.Equal(12000, g.Score);
            Assert.Equal("Fire Strike Extreme", g.Test);
            Assert.Null(ScoreImport.Parse3DMarkXml(Utf8("<benchmark><results><result><passIndex>-1</passIndex></result></results></benchmark>")));
            Assert.Null(ScoreImport.Parse3DMarkXml(Utf8("<benchmark><results><result><XScore>-5</XScore><YScore>NaN</YScore></result></results></benchmark>")));
        }

        [Fact]
        public void ThreeDMarkZipIsRead()
        {
            var bytes = Zip(E("Arielle.xml", "<a/>"), E("Result.xml", ResultXml), E("Monitoring.csv", "a,b\n1,2\n"));
            var r = ScoreImport.Parse3DMarkZip(new MemoryStream(bytes));
            Assert.Equal(4079, r.Score);
            // From a file: the time comes from the autosave name.
            Directory.CreateDirectory(_rec);
            string f = Path.Combine(_rec, "3dmark-autosave-20261214120500.3dmark-result");
            File.WriteAllBytes(f, bytes);
            var fr = ScoreImport.Read3DMark(f);
            Assert.Equal(new DateTime(2026, 12, 14, 12, 5, 0), fr.Time);
            Assert.Equal(f, fr.File);
        }

        [Fact]
        public void MaliciousThreeDMarkFilesAreRefused()
        {
            // A DTD (external entity / billion laughs) is refused outright.
            string xxe = "<?xml version=\"1.0\"?><!DOCTYPE b [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><benchmark><results><result><AScore>&x;</AScore></result></results></benchmark>";
            Assert.ThrowsAny<System.Xml.XmlException>(() => ScoreImport.Parse3DMarkXml(Utf8(xxe)));
            string laughs = "<?xml version=\"1.0\"?><!DOCTYPE l [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;\">]><benchmark><results><result><AScore>&b;</AScore></result></results></benchmark>";
            Assert.ThrowsAny<System.Xml.XmlException>(() => ScoreImport.Parse3DMarkXml(Utf8(laughs)));
            // Through the file reader a bad file is just "no score", never an exception.
            Directory.CreateDirectory(_rec);
            string f = Path.Combine(_rec, "bad.xml");
            File.WriteAllText(f, xxe);
            Assert.Null(ScoreImport.Read3DMark(f));
            // A zip bomb: Result.xml inflating far beyond the limit and ratio.
            var bomb = Zip(new KeyValuePair<string, byte[]>("Result.xml", new byte[(int)ScoreImport.MaxXmlBytes + 4096]));
            Assert.Null(ScoreImport.Parse3DMarkZip(new MemoryStream(bomb)));
            var ratio = Zip(new KeyValuePair<string, byte[]>("Result.xml", Encoding.UTF8.GetBytes("<benchmark><results><result><AScore>5</AScore></result></results></benchmark>" + new string(' ', 1000000))));
            Assert.Null(ScoreImport.Parse3DMarkZip(new MemoryStream(ratio)));
            // Too many entries.
            var many = Zip(Enumerable.Range(0, ScoreImport.MaxZipEntries + 1).Select(i => E("f" + i + ".txt", "x")).Concat(new[] { E("Result.xml", ResultXml) }).ToArray());
            Assert.Null(ScoreImport.Parse3DMarkZip(new MemoryStream(many)));
            // No Result.xml, not a zip at all.
            Assert.Null(ScoreImport.Parse3DMarkZip(new MemoryStream(Zip(E("Arielle.xml", "<a/>")))));
            string notZip = Path.Combine(_rec, "x.3dmark-result");
            File.WriteAllText(notZip, "not a zip");
            Assert.Null(ScoreImport.Read3DMark(notZip));
            // A link is never followed.
            string link = Path.Combine(_rec, "link.3dmark-result");
            try { File.CreateSymbolicLink(link, notZip); Assert.Null(ScoreImport.Read3DMark(link)); } catch (UnauthorizedAccessException) { } catch (IOException) { }
        }

        [Fact]
        public void ThreeDMarkResultIsMatchedToTheCaptureByTime()
        {
            var from = new DateTime(2026, 12, 14, 12, 0, 0);
            var to = from.AddMinutes(12);
            var list = new List<ImportedScore>
            {
                new ImportedScore { Score = 1, Time = from.AddHours(-3) },   // an earlier run
                new ImportedScore { Score = 2, Time = to.AddMinutes(1) },    // saved after the result screen
                new ImportedScore { Score = 3, Time = from.AddMinutes(5) },  // during the run, further from its end
                new ImportedScore { Score = 4, Time = to.AddMinutes(30) },   // the next run
            };
            Assert.Equal(2, ScoreImport.Nearest(list, from, to).Score);
            Assert.Null(ScoreImport.Nearest(list.Take(1), from, to));

            // Through the folder: only files of the capture's time are read.
            Directory.CreateDirectory(_rec);
            var bytes = Zip(E("Result.xml", ResultXml));
            string a = Path.Combine(_rec, "3dmark-autosave-" + to.AddMinutes(1).ToString("yyyyMMddHHmmss") + ".3dmark-result");
            string b = Path.Combine(_rec, "3dmark-autosave-" + from.AddDays(-1).ToString("yyyyMMddHHmmss") + ".3dmark-result");
            File.WriteAllBytes(a, bytes);
            File.WriteAllBytes(b, bytes);
            File.SetLastWriteTime(a, to.AddMinutes(1));
            File.SetLastWriteTime(b, from.AddDays(-1));
            var hit = ScoreImport.Find3DMark(from, to, new[] { _rec });
            Assert.Equal(a, hit.File);
            Assert.Null(ScoreImport.Find3DMark(from.AddDays(2), to.AddDays(2), new[] { _rec }));

            // Auto: a 3DMark capture gets it; one with a score already gets nothing.
            var it = new LibraryItem { Path = Path.Combine(_rec, "cap.csv"), Kind = "capture", Benchmark = "3DMark Time Spy", Started = from, Modified = to };
            Assert.Equal(4079, ScoreImport.Auto(it, new RunMeta(), new[] { _rec }).Score);
            Assert.Null(ScoreImport.Auto(it, new RunMeta { Score = 5 }, new[] { _rec }));
            var applied = ScoreImport.Apply(new RunMeta { Note = "n" }, ScoreImport.Auto(it, null, new[] { _rec }));
            Assert.Equal("n", applied.Note);
            Assert.Equal("3dmark", applied.ScoreSource);
        }

        [Fact]
        public void CinebenchLogAndPresentMonFps()
        {
            var r = ScoreImport.ParseCinebenchText("Rendering...\nCB 1712.34 (0.00)\nCB 28512.5 (0.00)\nDone");
            Assert.Equal(28512.5, r.Score);
            Assert.Equal("pts", r.Unit);
            Assert.Null(ScoreImport.ParseCinebenchText("no score here CB x"));
            Assert.Null(ScoreImport.ParseCinebenchText(""));

            Directory.CreateDirectory(Paths.CapturesIn(Paths.Root));
            string cap = Path.Combine(Paths.CapturesIn(Paths.Root), "2026-12-14 12-00-00 Game.csv");
            var cols = new List<SeriesInfo> { new SeriesInfo { Id = "/cpu/0/temperature/0", Name = "Package", Hardware = "CPU", Type = "Temperature", Unit = "°C" } };
            var w = new RecordingWriter(cap, "capture", cols, new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("benchmark", "Game") }, 0);
            w.Write(new DateTime(2026, 12, 14, 12, 0, 0), new[] { 50f });
            Assert.True(double.IsNaN(ScoreImport.FramesAvgFps(cap)));
            // A real frames side file (FrameLog's format) holds no summary: it does not count.
            using (var fw = new FrameLogWriter(FrameLog.PathFor(cap), 0)) { fw.Add(0, 7, double.NaN); fw.Commit(); }
            Assert.True(double.IsNaN(ScoreImport.FramesAvgFps(cap)));
            // The summary is written at the end of the recording when the capture closes (FrameCapture.SummaryMeta).
            var frames = Enumerable.Repeat(1000f / 143.5f, 200).ToArray();
            foreach (var kv in FrameCapture.SummaryMeta(FrameStats.Of(frames), double.NaN)) w.Meta(kv.Key, kv.Value);
            w.Close("");
            w.Dispose();
            Assert.Equal(143.5, ScoreImport.FramesAvgFps(cap), 1);
            var it = new LibraryItem { Path = cap, Kind = "capture", Benchmark = "Game" };
            var auto = ScoreImport.Auto(it, null, new string[0]);
            Assert.Equal("presentmon", auto.Source);
            Assert.Equal("FPS", auto.Unit);
            Assert.Equal(143.5, auto.Score, 1);
        }

        // ---------- score per watt and history ----------

        static RunSummary Sum(double cpuW, double gpuW, double cpuT, double clock)
        {
            var s = new RunSummary();
            Action<string, double> add = (k, v) => { if (!double.IsNaN(v)) s.Items.Add(new Headline { Key = k, Stats = new SeriesStats { Count = 10, Avg = v, Min = v, Max = v } }); };
            add("cpu.power", cpuW);
            add("gpu.power", gpuW);
            add("cpu.temp", cpuT);
            add("cpu.clock", clock);
            return s;
        }

        [Fact]
        public void ScorePerWatt()
        {
            Assert.Equal(100, Scores.PerWatt(20000, Sum(50, 150, 80, 4000)), 6);
            Assert.Equal(400, Scores.PerWatt(20000, Sum(50, double.NaN, 80, 4000)), 6);
            Assert.True(double.IsNaN(Scores.PerWatt(null, Sum(50, 150, 80, 4000))));
            Assert.True(double.IsNaN(Scores.PerWatt(100, Sum(double.NaN, double.NaN, 80, 4000))));
            Assert.True(double.IsNaN(Scores.PerWatt(100, Sum(0.1, double.NaN, 80, 4000))));
            Assert.True(double.IsNaN(Scores.PerWatt(100, null)));
            Assert.Equal("pts/W", Scores.PerWattUnit("pts"));
        }

        [Fact]
        public void HistoryPointsPerBenchmarkOldestFirst()
        {
            var t = new DateTime(2026, 12, 1);
            var items = new List<LibraryItem>
            {
                new LibraryItem { Path = "c", Kind = "capture", Benchmark = "Time Spy", Started = t.AddDays(2) },
                new LibraryItem { Path = "a", Kind = "capture", Benchmark = "Time Spy", Started = t },
                new LibraryItem { Path = "k", Kind = "session", Kept = true, Benchmark = "time spy ", Started = t.AddDays(1) },
                new LibraryItem { Path = "s", Kind = "session", Benchmark = "Time Spy", Started = t.AddDays(3) },   // not a run
                new LibraryItem { Path = "x", Kind = "capture", Benchmark = "Cinebench", Started = t },
            };
            Assert.Equal(new[] { "Time Spy", "Cinebench" }, History.Benchmarks(items));
            var sums = new Dictionary<string, RunSummary> { { "a", Sum(50, 150, 80, 4000) }, { "c", Sum(40, 120, 75, 4100) } };
            var metas = new Dictionary<string, RunMeta> { { "a", new RunMeta { Score = 20000, ScoreUnit = "points", Label = "stock" } }, { "k", new RunMeta { Tags = new List<string> { "repaste" } } } };
            var pts = History.Build(items, "Time Spy", i => sums.TryGetValue(i.Path, out var s) ? s : null, i => metas.TryGetValue(i.Path, out var m) ? m : null);
            Assert.Equal(new[] { "a", "k", "c" }, pts.Select(p => p.Path));
            Assert.Equal(20000, pts[0].Score);
            Assert.Equal(100, pts[0].PerWatt, 6);
            Assert.Equal(200, pts[0].Power, 6);
            Assert.Equal(80, pts[0].CpuTemp);
            Assert.Equal("stock", pts[0].Caption);
            Assert.Equal("#repaste", pts[1].Caption);
            Assert.True(double.IsNaN(pts[1].Power));
            Assert.True(double.IsNaN(pts[2].Score));
            Assert.Equal(4100, pts[2].CpuClock);
            Assert.True(History.HasScores(pts));
            Assert.Equal("points", History.ScoreUnit(pts));
            Assert.False(History.HasScores(pts.Skip(1)));
            Assert.Empty(History.Build(items, "", null, null));
        }

        [Fact]
        public void HistoryLeavesOutScoresInAnotherUnit()
        {
            var t = new DateTime(2026, 12, 1);
            var items = new List<LibraryItem>
            {
                new LibraryItem { Path = "a", Kind = "capture", Benchmark = "Cinebench", Started = t },
                new LibraryItem { Path = "b", Kind = "capture", Benchmark = "Cinebench", Started = t.AddDays(1) },
                new LibraryItem { Path = "c", Kind = "capture", Benchmark = "Cinebench", Started = t.AddDays(2) },
            };
            var metas = new Dictionary<string, RunMeta>
            {
                { "a", new RunMeta { Score = 26000, ScoreUnit = "pts" } },
                { "b", new RunMeta { Score = 28000, ScoreUnit = "PTS" } },
                { "c", new RunMeta { Score = 67.3, ScoreUnit = "FPS", ScoreSource = "presentmon" } },
            };
            var pts = History.Build(items, "Cinebench", null, i => metas[i.Path]);
            Assert.Equal(26000, pts[0].Score);
            Assert.Equal(28000, pts[1].Score);
            Assert.True(double.IsNaN(pts[2].Score));
            Assert.True(double.IsNaN(pts[2].PerWatt));
        }

        // ---------- diagnostics and checklist ----------

        [Fact]
        public void DiagnosticsReportFormat()
        {
            var i = new DiagnosticsInfo
            {
                Version = "0.2.0", Os = "Windows 11", Elevated = true, ServiceState = "running", CollectorAlive = true, CollectorVersion = "0.2.0",
                PawnIoInstalled = true, PawnIoVersion = "2.0.1", RecordedSensors = 120, CatalogSensors = 340, RecordingsFolder = @"D:\MetricLens",
                DataFolder = @"C:\ProgramData\MetricLens", DataFreeBytes = 50L * 1024 * 1024 * 1024, RecordingsFreeBytes = -1,
                CollectorLog = Enumerable.Range(1, 80).Select(n => "line " + n).ToList(),
                ViewerLog = new List<string> { "a\tb\u0007c", new string('x', 1000) },
                Made = new DateTime(2026, 12, 14, 12, 0, 0)
            };
            string r = Diagnostics.Format(i);
            Assert.StartsWith("MetricLens diagnostics, 2026-12-14 12:00:00\n", r);
            Assert.Contains("Version: 0.2.0\n", r);
            Assert.Contains("Viewer elevated: yes\n", r);
            Assert.Contains("PawnIO: installed 2.0.1\n", r);
            Assert.Contains("Sensors: 120 recorded, 340 found\n", r);
            Assert.Contains(@"Data folder: C:\ProgramData\MetricLens (50.0 GB free)", r);
            Assert.Contains("--- last 50 lines of collector.log ---\nline 31\n", r);
            Assert.DoesNotContain("line 30\n", r);
            Assert.Contains("a b c\n", r);
            Assert.DoesNotContain(new string('x', Diagnostics.MaxLineChars + 1), r);
            Assert.Contains("(empty or not found)", Diagnostics.Format(new DiagnosticsInfo()));
        }

        [Fact]
        public void DiagnosticsTailReadsTheEndOnly()
        {
            Directory.CreateDirectory(_rec);
            string f = Path.Combine(_rec, "log.txt");
            File.WriteAllText(f, string.Join("\r\n", Enumerable.Range(1, 5000).Select(n => "line " + n)) + "\r\n");
            var t = Diagnostics.Tail(f, 50, 4096);
            Assert.Equal(50, t.Count);
            Assert.Equal("line 5000", t[49]);
            Assert.Equal("line 4951", t[0]);
            var small = Diagnostics.Tail(f, 1000, 200);
            Assert.True(small.Count < 30);
            Assert.All(small, l => Assert.StartsWith("line ", l));
            Assert.Empty(Diagnostics.Tail(Path.Combine(_rec, "missing.txt")));
        }

        [Fact]
        public void ChecklistSaysWhatIsMissing()
        {
            var all = Checklist.Build(new ChecklistInput { ServiceState = "running", CollectorAlive = true, PawnIoInstalled = true, CpuTemperature = true, HasCapture = true, RecordingsFolderOk = true });
            Assert.True(Checklist.AllDone(all));
            var none = Checklist.Build(new ChecklistInput { ServiceState = "not installed" });
            Assert.False(Checklist.AllDone(none));
            Assert.All(none, x => Assert.False(x.Done));
            // One Run setup button: the running row waits for the service row's setup.
            Assert.Single(none, x => x.Action == Checklist.ActSetup && x.ActionText.Length > 0);
            Assert.Equal("", none.First(x => x.Key == "running").ActionText);
            Assert.All(none, x => Assert.NotEqual("", x.Todo));
            var stopped = Checklist.Build(new ChecklistInput { ServiceState = "stopped" });
            Assert.True(stopped.First(x => x.Key == "service").Done);
            Assert.Equal(Checklist.ActStartService, stopped.First(x => x.Key == "running").Action);
        }

        [Fact]
        public void TypedScoreReadsOneSeparatorAsDecimalInEveryLanguage()
        {
            var de = new System.Globalization.CultureInfo("de-DE");
            var en = new System.Globalization.CultureInfo("en-US");
            double v;
            foreach (var c in new[] { de, en, System.Globalization.CultureInfo.InvariantCulture })
            {
                Assert.Equal(Scores.ParseResult.Ok, Scores.ParseScore("12.5", c, out v));
                Assert.Equal(12.5, v);
                Assert.Equal(Scores.ParseResult.Ok, Scores.ParseScore("12,5", c, out v));
                Assert.Equal(12.5, v);
                Assert.Equal(Scores.ParseResult.Ok, Scores.ParseScore(" 27 980 ", c, out v));
                Assert.Equal(27980, v);
                Assert.Equal(Scores.ParseResult.Ok, Scores.ParseScore("-3", c, out v));
                Assert.Equal(-3, v);
                Assert.Equal(Scores.ParseResult.Empty, Scores.ParseScore("  ", c, out v));
                Assert.Equal(Scores.ParseResult.NotNumber, Scores.ParseScore("12a", c, out v));
                Assert.Equal(Scores.ParseResult.NotNumber, Scores.ParseScore("1e5", c, out v));
                Assert.Equal(Scores.ParseResult.NotNumber, Scores.ParseScore("1e13".Replace("e13", "0000000000000"), c, out v));
                Assert.Equal(Scores.ParseResult.Ambiguous, Scores.ParseScore("1.234,5", c, out v));
                Assert.Equal(Scores.ParseResult.Ambiguous, Scores.ParseScore("27,980.5", c, out v));
            }
            // A thousands separator of the language followed by three digits could mean either.
            Assert.Equal(Scores.ParseResult.Ambiguous, Scores.ParseScore("27.980", de, out v));
            Assert.Equal(Scores.ParseResult.Ambiguous, Scores.ParseScore("27,980", en, out v));
            Assert.Equal(Scores.ParseResult.Ok, Scores.ParseScore("27,980", de, out v));
            Assert.Equal(27.98, v);
            Assert.Equal(Scores.ParseResult.Ok, Scores.ParseScore("27.980", en, out v));
            Assert.Equal(27.98, v);
        }
    }
}
