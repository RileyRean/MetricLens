using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MetricLens.Collector;
using MetricLens.Data;
using Xunit;

namespace MetricLens.Tests
{
    // Recordings folder, kept recordings, clean-up and the library list. Uses METRICLENS_DATA (the data folder) and a
    // second temporary folder as the chosen recordings folder.
    [Collection("data folder")]
    public class StorageTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "metriclens-data-" + Guid.NewGuid().ToString("N"));
        readonly string _rec = Path.Combine(Path.GetTempPath(), "metriclens-rec-" + Guid.NewGuid().ToString("N"));
        int _bump;

        public StorageTests()
        {
            Environment.SetEnvironmentVariable("METRICLENS_DATA", _dir);
            Directory.CreateDirectory(_dir);
            // The chosen folders of these tests lie in the temporary folder, not directly on a drive: let the collector
            // treat them like folders on other systems (Windows' drive and permission rules are tested in SecurityTests).
            RecordingsFolder.TestRoot = Path.GetTempPath();
        }

        public void Dispose()
        {
            RecordingsFolder.TestRoot = null;
            Environment.SetEnvironmentVariable("METRICLENS_DATA", null);
            try { Directory.Delete(_dir, true); } catch { }
            try { Directory.Delete(_rec, true); } catch { }
        }

        // Saves the settings with a clearly newer time, so the collector sees the change at its next poll.
        void Save(CollectorSettings s)
        {
            s.Save();
            File.SetLastWriteTimeUtc(Paths.Settings, DateTime.UtcNow.AddSeconds(++_bump));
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

        static void Age(string path, DateTime now, double days) { File.SetLastWriteTime(path, now.AddDays(-days)); }

        // ---------- the folder check ----------

        [Fact]
        public void RecordingsFolderCheck()
        {
            string why;
            Assert.True(CollectorSettings.CheckRecordingsFolder("", out why));
            Assert.True(CollectorSettings.CheckRecordingsFolder(null, out why));
            Assert.True(CollectorSettings.CheckRecordingsFolder(@"D:\Logs", out why), why);
            Assert.True(CollectorSettings.CheckRecordingsFolder(@"D:/MetricLens/", out why), why);
            // Only directly on a drive: deeper folders inherit rights that let users rename the folders above.
            Assert.False(CollectorSettings.CheckRecordingsFolder(@"D:\Logs\MetricLens", out why));
            Assert.Contains("directly on a drive", why);
            Assert.True(CollectorSettings.CheckRecordingsFolder(_rec, out why), why);
            // The data folder itself is the default and fine; a folder inside it is not.
            Assert.True(CollectorSettings.CheckRecordingsFolder(_dir, out why), why);

            foreach (var bad in new[]
            {
                "Logs", @"Logs\MetricLens", @"D:Logs", "D:", @"D:\", "D:/", @"\Logs",
                @"\\server\share\MetricLens", "//server/share", @"\\?\D:\Logs", @"\\.\PhysicalDrive0",
                @"D:\Logs\..\Windows", @"D:\Lo<gs", @"D:\Logs\a:b", @"D:\Logs.", "/",
                Path.Combine(_dir, "sessions")
            })
            {
                Assert.False(CollectorSettings.CheckRecordingsFolder(bad, out why), bad);
                Assert.False(string.IsNullOrWhiteSpace(why), bad);
            }
            Assert.False(CollectorSettings.CheckRecordingsFolder(@"\\server\share", out why));
            Assert.Contains("Network", why);
            Assert.False(CollectorSettings.CheckRecordingsFolder(@"E:\", out why));
            Assert.Contains("root", why);

            // System folders, where Windows has them (empty on Linux, then the check is skipped).
            foreach (var f in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles })
            {
                string dir = Environment.GetFolderPath(f);
                if (dir.Length == 0) continue;
                Assert.False(CollectorSettings.CheckRecordingsFolder(dir, out why), dir);
                Assert.False(CollectorSettings.CheckRecordingsFolder(Path.Combine(dir, "MetricLens"), out why), dir);
            }
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (home.Length > 1)
            {
                Assert.False(CollectorSettings.CheckRecordingsFolder(home, out why), home);
                // A folder inside the profile: fine where paths have no drive; on Windows only a folder directly on a
                // drive is (users may rename folders in their profile).
                bool inProfile = CollectorSettings.CheckRecordingsFolder(Path.Combine(home, "Documents", "MetricLens"), out why);
                if (OperatingSystem.IsWindows()) { Assert.False(inProfile); Assert.Contains("directly on a drive", why); }
                else Assert.True(inProfile, why);
            }

            // A file is not a folder.
            Directory.CreateDirectory(_rec);
            string file = Path.Combine(_rec, "file.txt");
            File.WriteAllText(file, "x");
            Assert.False(CollectorSettings.CheckRecordingsFolder(file, out why));
        }

        [Fact]
        public void RecordingsBaseAndSubfolders()
        {
            Assert.True(Paths.SameFolder(Paths.Root, Paths.RecordingsBase(new CollectorSettings())));
            Assert.True(Paths.SameFolder(Paths.Root, Paths.RecordingsBase(new CollectorSettings { RecordingsFolder = "relative" })));
            Assert.True(Paths.SameFolder(_rec, Paths.RecordingsBase(new CollectorSettings { RecordingsFolder = _rec })));
            Assert.Equal(Path.Combine(_rec, "sessions"), Paths.SessionsIn(_rec));
            Assert.Equal(Path.Combine(_rec, "captures"), Paths.CapturesIn(_rec));
            Assert.Equal(Path.Combine(_rec, "kept"), Paths.KeptIn(_rec));
            Assert.Equal(Paths.SessionsIn(Paths.Root), Paths.Sessions);
            Assert.Equal(Paths.CapturesIn(Paths.Root), Paths.Captures);
            Assert.Equal(90, new CollectorSettings().KeepCapturesDays);
        }

        [Fact]
        public void EstimateBytesPerDay()
        {
            Assert.Equal(86400L * (24 + 6 * 10), CollectorSettings.EstimateBytesPerDay(10, 1000));
            Assert.Equal(2 * CollectorSettings.EstimateBytesPerDay(10, 1000), CollectorSettings.EstimateBytesPerDay(10, 500));
            Assert.True(CollectorSettings.EstimateBytesPerDay(0, 0) > 0);
        }

        // ---------- the collector ----------

        [Fact]
        public void CollectorWritesIntoTheChosenFolder()
        {
            Save(new CollectorSettings { RecordingsFolder = _rec });
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            var e = new CollectorEngine(_ => new FakeSensors(), () => new string[0]) { Now = () => clock };
            e.Start();
            e.Tick(); clock = clock.AddSeconds(1);
            CollectorCommand.Send(CollectorCommand.CaptureStart, "Fan test");
            e.Tick(); clock = clock.AddSeconds(1);
            CollectorCommand.Send(CollectorCommand.CaptureStop, "");
            e.Tick(); clock = clock.AddSeconds(1);
            string session = e.SessionPath;
            Assert.True(Paths.SameFolder(_rec, Path.GetDirectoryName(Path.GetDirectoryName(session))));
            var state = CollectorState.Load();
            Assert.True(Paths.SameFolder(_rec, state.RecordingsBase));
            Assert.Equal("", state.Message);
            e.Stop("clean");

            Assert.True(RecordingReader.Load(session).HasEnd);
            Assert.Single(Directory.GetFiles(Paths.CapturesIn(_rec), "*.csv"));
            Assert.Empty(Directory.Exists(Paths.Sessions) ? Directory.GetFiles(Paths.Sessions) : new string[0]);
            Assert.Empty(Directory.Exists(Paths.Captures) ? Directory.GetFiles(Paths.Captures) : new string[0]);
        }

        [Fact]
        public void FolderChangeStartsANewSessionInTheNewFolder()
        {
            Save(new CollectorSettings());
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            var e = new CollectorEngine(_ => new FakeSensors(), () => new string[0]) { Now = () => clock };
            e.Start();
            for (int i = 0; i < 3; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            string first = e.SessionPath;
            Assert.True(Paths.SameFolder(Paths.Sessions, Path.GetDirectoryName(first)));

            Save(new CollectorSettings { RecordingsFolder = _rec });
            for (int i = 0; i < 3; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            string second = e.SessionPath;
            Assert.NotEqual(first, second);
            Assert.True(Paths.SameFolder(Paths.SessionsIn(_rec), Path.GetDirectoryName(second)));
            Assert.Equal("folder changed", RecordingReader.Load(first).EndNote);
            Assert.Equal(3, RecordingReader.Load(first).Count);

            // Other settings that leave the folder and the columns alone keep the file.
            var s = CollectorSettings.Load();
            s.PreRollSeconds = 30;
            Save(s);
            e.Tick(); clock = clock.AddSeconds(1);
            Assert.Equal(second, e.SessionPath);
            e.Stop("clean");
            Assert.Equal(4, RecordingReader.Load(second).Count);
        }

        [Fact]
        public void UnusableFolderFallsBackToTheDataFolderWithAMessage()
        {
            Save(new CollectorSettings { RecordingsFolder = "relative\\folder" });
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            var e = new CollectorEngine(_ => new FakeSensors(), () => new string[0]) { Now = () => clock };
            e.Start();
            e.Tick();
            Assert.True(Paths.SameFolder(Paths.Sessions, Path.GetDirectoryName(e.SessionPath)));
            var state = CollectorState.Load();
            Assert.True(Paths.SameFolder(Paths.Root, state.RecordingsBase));
            Assert.Contains("cannot be used", state.Message);

            // A folder that passes the check but cannot be created (a file is in the way).
            Directory.CreateDirectory(_rec);
            string blocker = Path.Combine(_rec, "blocker");
            File.WriteAllText(blocker, "x");
            Save(new CollectorSettings { RecordingsFolder = Path.Combine(blocker, "sub") });
            clock = clock.AddSeconds(1);
            e.Tick();
            clock = clock.AddSeconds(10);
            e.Tick();
            Assert.True(Paths.SameFolder(Paths.Sessions, Path.GetDirectoryName(e.SessionPath)));
            Assert.Contains("could not be", CollectorState.Load().Message);

            // Back to the default: the message goes.
            Save(new CollectorSettings());
            clock = clock.AddSeconds(10);
            e.Tick();
            e.Stop("clean");
            Assert.Equal("", CollectorState.Load().Message);
        }

        [Fact]
        public void CatalogIsWrittenRarelyAndOnRequest()
        {
            Save(new CollectorSettings());
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            var t0 = clock;
            var e = new CollectorEngine(_ => new FakeSensors(), () => new string[0]) { Now = () => clock };
            e.Start();
            Assert.Equal(t0, SensorCatalog.Load().Updated);
            for (int i = 0; i < 120; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            // Not every minute any more.
            Assert.Equal(t0, SensorCatalog.Load().Updated);

            CollectorCommand.Send(CollectorCommand.RefreshCatalog, "");
            var asked = clock;
            e.Tick(); clock = clock.AddSeconds(1);
            Assert.Equal(asked, SensorCatalog.Load().Updated);
            Assert.Empty(Directory.GetFiles(Paths.Commands));

            // And on its own after 10 minutes.
            while (clock < asked.AddSeconds(e.CatalogSeconds + 2)) { e.Tick(); clock = clock.AddSeconds(1); }
            Assert.True(SensorCatalog.Load().Updated > asked);
            e.Stop("clean");
        }

        [Fact]
        public void SampleLinesAreTheSameAsBefore()
        {
            Directory.CreateDirectory(_rec);
            string p = Path.Combine(_rec, "line.csv");
            var cols = Enumerable.Range(0, 7).Select(i => new SeriesInfo { Id = "/x/" + i, Name = "x" + i, Type = "Load", Unit = "%" }).ToList();
            var t = new DateTime(2026, 1, 2, 3, 4, 5, 67);
            var values = new[] { 45.1f, float.NaN, -3.25f, 1234567.8f, 0.00001f, float.PositiveInfinity, 3800f };
            using (var w = new RecordingWriter(p, "session", cols, null, 0)) w.Write(t, values);
            var expected = new StringBuilder(t.ToString(RecordingWriter.TimeFormat, CultureInfo.InvariantCulture)).Append(',');
            foreach (var v in values)
            {
                expected.Append(',');
                if (!float.IsNaN(v) && !float.IsInfinity(v)) expected.Append(Csv.Num(v));
            }
            var lines = File.ReadAllLines(p);
            Assert.Contains(expected.ToString(), lines);
        }

        // ---------- kept recordings ----------

        [Fact]
        public void KeepRenameAndUnkeep()
        {
            string cap = Write(Paths.CapturesIn(_rec), "2026-12-14 12-00-00 3DMark", "capture", "3DMark");
            string cap2 = Write(Paths.CapturesIn(_rec), "2026-12-15 12-00-00 3DMark", "capture", "3DMark");
            string ses = Write(Paths.SessionsIn(_rec), "2026-12-14 08-00-00", "session", null);
            string newPath, error;

            // The file the collector writes is refused and stays where it is.
            Assert.False(Library.Keep(ses, "Boot", _rec, ses, "", out newPath, out error));
            Assert.False(string.IsNullOrEmpty(error));
            Assert.False(Library.Keep(cap, "x", _rec, "", cap, out newPath, out error));
            Assert.True(File.Exists(ses) && File.Exists(cap));

            Assert.True(Library.Keep(cap, "Time Spy: before paste", _rec, "", "", out newPath, out error), error);
            Assert.False(File.Exists(cap));
            Assert.Equal(Path.Combine(Paths.KeptIn(_rec), "Time Spy- before paste.csv"), newPath);
            string kept1 = newPath;

            // The same name again gets " (2)".
            Assert.True(Library.Keep(cap2, "Time Spy: before paste", _rec, "", "", out newPath, out error), error);
            Assert.Equal(Path.Combine(Paths.KeptIn(_rec), "Time Spy- before paste (2).csv"), newPath);
            string kept2 = newPath;

            Assert.True(Library.Keep(ses, "Idle night", _rec, "", "", out newPath, out error), error);
            string keptSession = newPath;

            // Rename within kept\, to a free name, to a taken one, and to the same name.
            Assert.True(Library.Rename(kept2, "After paste", out newPath, out error), error);
            Assert.Equal(Path.Combine(Paths.KeptIn(_rec), "After paste.csv"), newPath);
            kept2 = newPath;
            Assert.True(Library.Rename(kept2, "Time Spy- before paste", out newPath, out error), error);
            Assert.Equal(Path.Combine(Paths.KeptIn(_rec), "Time Spy- before paste (2).csv"), newPath);
            kept2 = newPath;
            Assert.True(Library.Rename(kept2, "Time Spy- before paste (2)", out newPath, out error), error);
            Assert.Equal(kept2, newPath);
            Assert.True(File.Exists(kept1) && File.Exists(kept2));
            // Only kept recordings are renamed.
            string other = Write(Paths.CapturesIn(_rec), "2026-12-16 12-00-00 Cinebench", "capture", "Cinebench");
            Assert.False(Library.Rename(other, "x", out newPath, out error));
            Assert.True(File.Exists(other));

            // Unkeep goes back by kind, with the file name.
            Assert.True(Library.Unkeep(kept1, _rec, out newPath, out error), error);
            Assert.Equal(Path.Combine(Paths.CapturesIn(_rec), "Time Spy- before paste.csv"), newPath);
            Assert.True(Library.Unkeep(keptSession, _rec, out newPath, out error), error);
            Assert.Equal(Path.Combine(Paths.SessionsIn(_rec), "Idle night.csv"), newPath);
            // The recording itself is unchanged.
            var r = RecordingReader.Load(newPath);
            Assert.Equal("session", r.Kind);
            Assert.True(r.HasEnd);
            Assert.Equal(1, r.Count);
        }

        [Fact]
        public void CleanUpNeverDeletesKeptRecordings()
        {
            var now = new DateTime(2026, 12, 14, 12, 0, 0);
            var s = new CollectorSettings { RecordingsFolder = _rec };
            string oldCap = Write(Paths.CapturesIn(_rec), "2026-08-01 12-00-00 3DMark", "capture", "3DMark");
            string newCap = Write(Paths.CapturesIn(_rec), "2026-12-01 12-00-00 3DMark", "capture", "3DMark");
            string oldKept = Write(Paths.KeptIn(_rec), "Reference run", "capture", "3DMark");
            string oldSession = Write(Paths.SessionsIn(_rec), "2026-10-01 12-00-00", "session", null);
            // In the data folder, from before the folder was changed.
            string rootSession = Write(Paths.Sessions, "2026-09-01 12-00-00", "session", null);
            string rootCap = Write(Paths.Captures, "2026-07-01 12-00-00 Cinebench", "capture", "Cinebench");
            string rootKept = Write(Paths.KeptIn(Paths.Root), "Old reference", "session", null);
            Age(oldCap, now, 120);
            Age(newCap, now, 13);
            Age(oldKept, now, 1000);
            Age(oldSession, now, 74);
            Age(rootSession, now, 104);
            Age(rootCap, now, 166);
            Age(rootKept, now, 2000);

            // 0 = captures are never deleted.
            s.KeepCapturesDays = 0;
            Retention.Run(s, new string[0], now);
            Assert.True(File.Exists(oldCap) && File.Exists(rootCap));
            Assert.False(File.Exists(oldSession));
            Assert.False(File.Exists(rootSession));

            s.KeepCapturesDays = 90;
            Retention.Run(s, new[] { newCap }, now);
            Assert.False(File.Exists(oldCap));
            Assert.False(File.Exists(rootCap));
            Assert.True(File.Exists(newCap));
            Assert.True(File.Exists(oldKept));
            Assert.True(File.Exists(rootKept));

            // Files being written are never deleted, however old.
            string active = Write(Paths.CapturesIn(_rec), "2026-01-01 12-00-00 OCCT", "capture", "OCCT");
            Age(active, now, 300);
            Retention.Run(s, new[] { active }, now);
            Assert.True(File.Exists(active));
        }

        [Fact]
        public void SideFilesCountTowardTheSizeLimit()
        {
            var now = new DateTime(2026, 12, 14, 12, 0, 0);
            var s = new CollectorSettings { KeepCapturesDays = 3650, MaxCapturesMB = 1 };
            // Three small captures; the oldest two have 400 KB of frame times each: 800 KB + 3 small files is under 1 MB.
            string a = Write(Paths.Captures, "a", "capture", "x"), b = Write(Paths.Captures, "b", "capture", "x"), c = Write(Paths.Captures, "c", "capture", "x");
            File.WriteAllText(FrameLog.PathFor(a), FrameLog.Magic + "\r\n" + new string('1', 400 * 1024));
            File.WriteAllText(FrameLog.PathFor(b), FrameLog.Magic + "\r\n" + new string('1', 400 * 1024));
            Age(a, now, 30); Age(b, now, 20); Age(c, now, 10);
            Retention.Run(s, new string[0], now, Paths.Root);
            Assert.True(File.Exists(a));
            // A third one pushes the total over: the oldest goes with its side file, and its side file's size is subtracted
            // (the next one stays).
            File.WriteAllText(FrameLog.PathFor(c), FrameLog.Magic + "\r\n" + new string('1', 400 * 1024));
            Retention.Run(s, new string[0], now, Paths.Root);
            Assert.False(File.Exists(a));
            Assert.False(File.Exists(FrameLog.PathFor(a)));
            Assert.True(File.Exists(b));
            Assert.True(File.Exists(FrameLog.PathFor(b)));
            Assert.True(File.Exists(c));
            Assert.True(CollectorSettings.EstimateFrameBytesPerHour(144) > 5 * 1024 * 1024);
        }

        [Fact]
        public void CapturesAreCappedBySizeOldestFirst()
        {
            var now = new DateTime(2026, 12, 14, 12, 0, 0);
            var s = new CollectorSettings { KeepCapturesDays = 3650, MaxCapturesMB = 1 };
            Func<string, string, int, string> big = (dir, name, days) =>
            {
                string p = Write(dir, name, "capture", "x");
                File.AppendAllText(p, "# pad," + new string('x', 400 * 1024) + "\r\n");
                Age(p, now, days);
                return p;
            };
            string oldest = big(Paths.Captures, "a", 30), older = big(Paths.Captures, "b", 20), newer = big(Paths.Captures, "c", 10);
            string active = big(Paths.Captures, "d", 40);
            string kept = big(Paths.KeptIn(Paths.Root), "e", 50);
            Retention.Run(s, new[] { active }, now, Paths.Root);
            // 4 x 400 KB: the two oldest that are not being written go, until 1 MB is left.
            Assert.False(File.Exists(oldest));
            Assert.False(File.Exists(older));
            Assert.True(File.Exists(newer));
            Assert.True(File.Exists(active));
            Assert.True(File.Exists(kept));
            Assert.Equal(2048, new CollectorSettings().MaxCapturesMB);

            // Captures kept until the user deletes them (0 days) are not deleted for their size either.
            s.KeepCapturesDays = 0;
            Retention.Run(s, new string[0], now, Paths.Root);
            Assert.True(File.Exists(newer));
            Assert.True(File.Exists(active));
        }

        [Fact]
        public void LinksInTheChosenFolderAreNotFollowed()
        {
            var now = new DateTime(2026, 12, 14, 12, 0, 0);
            string elsewhere = Path.Combine(_rec, "elsewhere");
            string victim = Write(elsewhere, "2026-01-01 12-00-00 Old", "capture", "Old");
            Age(victim, now, 500);
            string chosen = Path.Combine(_rec, "chosen");
            Directory.CreateDirectory(chosen);
            Directory.CreateSymbolicLink(Paths.CapturesIn(chosen), elsewhere);
            var s = new CollectorSettings { RecordingsFolder = chosen, KeepCapturesDays = 90 };

            Retention.Run(s, new string[0], now);
            Assert.True(File.Exists(victim));

            string link = Path.Combine(_rec, "link");
            Directory.CreateSymbolicLink(link, elsewhere);
            string why;
            Assert.False(CollectorSettings.CheckRecordingsFolder(link, out why));
            Assert.Contains("link", why);

            Save(s);
            var clock = now;
            var e = new CollectorEngine(_ => new FakeSensors(), () => new string[0]) { Now = () => clock };
            e.Start();
            e.Tick();
            Assert.True(Paths.SameFolder(Paths.Sessions, Path.GetDirectoryName(e.SessionPath)));
            Assert.Contains("link", CollectorState.Load().Message);
            e.Stop("clean");
        }

        // ---------- the library list ----------

        [Fact]
        public void LibraryListsBothFoldersWithTitles()
        {
            var s = new CollectorSettings { RecordingsFolder = _rec };
            string cap = Write(Paths.CapturesIn(_rec), "2026-12-14 12-00-00 3DMark", "capture", "3DMark");
            string manual = Write(Paths.CapturesIn(_rec), "2026-12-14 13-00-00 Fan test", "capture", null);
            string kept = Write(Paths.KeptIn(_rec), "My reference", "capture", "3DMark");
            string ses = Write(Paths.SessionsIn(_rec), "2026-12-14 08-00-00", "session", null);
            string old = Write(Paths.Sessions, "2000-11-01 08-00-00", "session", null);

            var all = Library.List(s, ses);
            Assert.Equal(5, all.Count);
            // Newest first (the kept one starts now: its name has no time, so its "# started," line counts).
            for (int i = 1; i < all.Count; i++) Assert.True(all[i - 1].Started >= all[i].Started);
            Assert.Equal(old, all.Last().Path);

            var c = all.Single(x => x.Path == cap);
            Assert.Equal("3DMark", c.Benchmark);
            Assert.Equal("3DMark", c.Title);
            Assert.False(c.Kept);
            Assert.True(Paths.SameFolder(_rec, c.Folder));
            Assert.Equal("Fan test", all.Single(x => x.Path == manual).Title);
            var k = all.Single(x => x.Path == kept);
            Assert.True(k.Kept);
            Assert.Equal("capture", k.Kind);
            Assert.Equal("My reference", k.Title);
            Assert.Equal("3DMark", k.Benchmark);
            var se = all.Single(x => x.Path == ses);
            Assert.Equal("Session", se.Title);
            Assert.True(se.Active);
            Assert.False(string.IsNullOrEmpty(se.Describe()));
            var o = all.Single(x => x.Path == old);
            Assert.True(Paths.SameFolder(Paths.Root, o.Folder));

            // The old overload: the data folder only.
            Assert.Equal(new[] { old }, Library.List(null).Select(x => x.Path).ToArray());
            // Without a chosen folder the data folder is listed once.
            Assert.Single(Library.List(new CollectorSettings(), null));
        }

        [Fact]
        public void PreviousRunsOfTheSameBenchmark()
        {
            var s = new CollectorSettings { RecordingsFolder = _rec };
            string a = Write(Paths.CapturesIn(_rec), "2026-12-01 12-00-00 3DMark", "capture", "3DMark");
            string b = Write(Paths.CapturesIn(_rec), "2026-12-10 12-00-00 3DMark", "capture", "3DMark");
            string c = Write(Paths.CapturesIn(_rec), "2026-12-14 12-00-00 3DMark", "capture", "3DMark");
            Write(Paths.CapturesIn(_rec), "2026-12-12 12-00-00 Cinebench", "capture", "Cinebench");
            Write(Paths.SessionsIn(_rec), "2026-12-13 12-00-00", "session", null);
            string kept = Write(Paths.KeptIn(_rec), "2026-11-01 12-00-00 Reference", "capture", "3dmark");
            var all = Library.List(s, null);

            var item = all.Single(x => x.Path == c);
            Assert.Equal(new[] { b, a, kept }, Library.Previous(item, all).Select(x => x.Path).ToArray());
            Assert.DoesNotContain(Library.Previous(all.Single(x => x.Path == a), all), x => x.Path == a);
            Assert.Empty(Library.Previous(all.Single(x => x.Kind == "session"), all));

            // All at once: the same run Previous finds first, for every recording that has one.
            var each = Library.PreviousOfEach(all);
            foreach (var x in all)
            {
                var first = Library.Previous(x, all).FirstOrDefault();
                if (first == null) Assert.False(each.ContainsKey(x.Path));
                else Assert.Same(first, each[x.Path]);
            }
            Assert.Equal(b, each[c].Path);
            Assert.Equal(kept, each[a].Path);
            Assert.Empty(Library.PreviousOfEach(null));
        }

        [Fact]
        public void MoveAllMovesClosedRecordingsToTheNewFolder()
        {
            string s1 = Write(Paths.Sessions, "2026-12-01 08-00-00", "session", null);
            string s2 = Write(Paths.Sessions, "2026-12-02 08-00-00", "session", null);
            string c1 = Write(Paths.Captures, "2026-12-01 12-00-00 3DMark", "capture", "3DMark");
            string k1 = Write(Paths.KeptIn(Paths.Root), "Reference", "capture", "3DMark");
            // Already in the new folder under the same name.
            Write(Paths.KeptIn(_rec), "Reference", "capture", "Cinebench");

            string error;
            int moved = Library.MoveAll(Paths.Root, _rec, new HashSet<string> { s2 }, out error);
            Assert.Equal(3, moved);
            Assert.Equal("", error);
            Assert.True(File.Exists(s2));
            Assert.False(File.Exists(s1) || File.Exists(c1) || File.Exists(k1));
            Assert.True(File.Exists(Path.Combine(Paths.SessionsIn(_rec), Path.GetFileName(s1))));
            Assert.True(File.Exists(Path.Combine(Paths.CapturesIn(_rec), Path.GetFileName(c1))));
            Assert.True(File.Exists(Path.Combine(Paths.KeptIn(_rec), "Reference (2).csv")));
            Assert.Equal("3DMark", RecordingReader.Load(Path.Combine(Paths.KeptIn(_rec), "Reference (2).csv")).Benchmark);

            Assert.Equal(0, Library.MoveAll(_rec, _rec, null, out error));
        }

        [Fact]
        public void PreviousIsOnlyEarlierRunsOthersAreAll()
        {
            var s = new CollectorSettings { RecordingsFolder = _rec };
            string a = Write(Paths.CapturesIn(_rec), "2026-12-01 12-00-00 3DMark", "capture", "3DMark");
            string b = Write(Paths.CapturesIn(_rec), "2026-12-10 12-00-00 3DMark", "capture", "3DMark");
            string c = Write(Paths.CapturesIn(_rec), "2026-12-14 12-00-00 3DMark", "capture", "3DMark");
            var all = Library.List(s, null);
            var middle = all.Single(x => x.Path == b);

            // "Compare with the previous run" never opens a newer one.
            Assert.Equal(new[] { a }, Library.Previous(middle, all).Select(x => x.Path).ToArray());
            Assert.Empty(Library.Previous(all.Single(x => x.Path == a), all));
            // Others: every other run, newest first (the viewer's fallback when there is no earlier one).
            Assert.Equal(new[] { c, a }, Library.Others(middle, all).Select(x => x.Path).ToArray());
            Assert.Equal(new[] { c, b }, Library.Others(all.Single(x => x.Path == a), all).Select(x => x.Path).ToArray());
        }

        [Fact]
        public void MoveAllLeavesFilesThatAreBeingWritten()
        {
            string closed = Write(Paths.Sessions, "2026-12-01 08-00-00", "session", null);
            var cols = new List<SeriesInfo> { new SeriesInfo { Id = "/cpu/0/load/0", Name = "Total", Type = "Load", Unit = "%" } };
            string open = Path.Combine(Paths.Sessions, "2026-12-02 08-00-00.csv");
            // Open as the collector has it, but not in the skip set (state.json a few seconds old).
            using (var w = new RecordingWriter(open, "session", cols, null, 0))
            {
                w.Write(DateTime.Now, new[] { 1f });
                string error;
                int moved = Library.MoveAll(Paths.Root, _rec, new HashSet<string>(), out error);
                Assert.Equal(1, moved);
                Assert.Contains("being written", error);
                Assert.True(File.Exists(open));
                Assert.False(File.Exists(closed));
                w.Write(DateTime.Now, new[] { 2f });
            }
            var r = RecordingReader.Load(open);
            Assert.Equal(2, r.Count);
            Assert.True(r.HasEnd);
        }

        // ---------- links and other files in a chosen folder (a user may write there) ----------

        [Fact]
        public void LinkAboveTheChosenFolderIsRefused()
        {
            string elsewhere = Path.Combine(_rec, "elsewhere");
            Directory.CreateDirectory(elsewhere);
            string link = Path.Combine(_rec, "link");
            Directory.CreateSymbolicLink(link, elsewhere);
            string chosen = Path.Combine(link, "MetricLens");
            Assert.NotNull(CollectorEngine.PrepareDefault(chosen));
            Assert.False(Directory.Exists(Path.Combine(elsewhere, "MetricLens")));
            Assert.Null(CollectorEngine.PrepareDefault(Path.Combine(_rec, "real")));
            Assert.True(Directory.Exists(Paths.KeptIn(Path.Combine(_rec, "real"))));

            Save(new CollectorSettings { RecordingsFolder = chosen });
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            var e = new CollectorEngine(_ => new FakeSensors(), () => new string[0]) { Now = () => clock };
            e.Start();
            e.Tick();
            Assert.True(Paths.SameFolder(Paths.Root, e.RecordingsBase));
            Assert.Contains("link", CollectorState.Load().Message);
            e.Stop("clean");
        }

        [Fact]
        public void PrepareFolderRefusalFallsBackWithItsReason()
        {
            Save(new CollectorSettings { RecordingsFolder = _rec });
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            var asked = new List<string>();
            var e = new CollectorEngine(_ => new FakeSensors(), () => new string[0])
            {
                Now = () => clock,
                PrepareFolder = b => { asked.Add(b); return "Users may rename it."; }
            };
            e.Start();
            e.Tick();
            Assert.Contains(asked, b => Paths.SameFolder(b, _rec));
            Assert.True(Paths.SameFolder(Paths.Sessions, Path.GetDirectoryName(e.SessionPath)));
            Assert.Contains("Users may rename it.", CollectorState.Load().Message);
            e.Stop("clean");
            Assert.False(Directory.Exists(Paths.SessionsIn(_rec)));
        }

        [Fact]
        public void FolderBackRotatesOnlyWhenTheFolderPassesAgain()
        {
            string chosen = Path.Combine(_rec, "chosen");
            string elsewhere = Path.Combine(_rec, "elsewhere");
            Directory.CreateDirectory(chosen);
            Directory.CreateDirectory(elsewhere);
            string link = Paths.CapturesIn(chosen);
            Directory.CreateSymbolicLink(link, elsewhere);
            Save(new CollectorSettings { RecordingsFolder = chosen });
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            // Polls an hour apart stand for an hour of polls: the steady clock must count the whole step.
            var e = new CollectorEngine(_ => new FakeSensors(), () => new string[0]) { Now = () => clock, MaxStepSeconds = 7200 };
            e.Start();
            string first = e.SessionPath;
            // The first poll and the hourly retries keep the session while the link is there.
            for (int hour = 0; hour < 3; hour++) { e.Tick(); clock = clock.AddMinutes(61); }
            Assert.Equal(first, e.SessionPath);
            Assert.Single(Directory.GetFiles(Paths.Sessions, "*.csv"));
            Assert.Empty(Directory.GetFiles(elsewhere));

            // Without the link the next retry moves the session there.
            Directory.Delete(link);
            e.Tick();
            Assert.True(Paths.SameFolder(Paths.SessionsIn(chosen), Path.GetDirectoryName(e.SessionPath)));
            // state.json follows at its next write.
            clock = clock.AddSeconds(6);
            e.Tick();
            Assert.Equal("", CollectorState.Load().Message);
            e.Stop("clean");
            Assert.Equal("folder changed", RecordingReader.Load(first).EndNote);
        }

        [Fact]
        public void LinkMadeAfterTheStartIsNotFollowed()
        {
            // Windows does not let anyone rename a folder while a file in it is open, and on Windows the recordings folder
            // is locked so only administrators could try (RecordingsFolder). The swap can only be acted out elsewhere.
            if (OperatingSystem.IsWindows()) return;
            Save(new CollectorSettings { RecordingsFolder = _rec, PreRollSeconds = 2, PostRollSeconds = 2, MinBenchmarkSeconds = 10 });
            var procs = new List<string>();
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            var e = new CollectorEngine(_ => new FakeSensors(), () => procs) { Now = () => clock, ScanSeconds = 1 };
            e.Start();
            for (int i = 0; i < 3; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            procs.Add("Cinebench");
            for (int i = 0; i < 2; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            string capture = e.CapturePath;
            Assert.True(Paths.SameFolder(Paths.CapturesIn(_rec), Path.GetDirectoryName(capture)));

            // A user swaps captures\ for a link to a folder holding a file of the same name.
            string elsewhere = Path.Combine(Path.GetTempPath(), "metriclens-victim-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(elsewhere);
                string victim = Path.Combine(elsewhere, Path.GetFileName(capture));
                File.Copy(capture, victim);
                Directory.Move(Paths.CapturesIn(_rec), Path.Combine(_rec, "moved"));
                Directory.CreateSymbolicLink(Paths.CapturesIn(_rec), elsewhere);

                // The benchmark was too short: its capture is deleted by path, which now leads elsewhere.
                procs.Clear();
                for (int i = 0; i < 5; i++) { e.Tick(); clock = clock.AddSeconds(1); }
                Assert.Equal("", e.CapturePath);
                Assert.True(File.Exists(victim));

                // No new capture is created through the link either.
                CollectorCommand.Send(CollectorCommand.CaptureStart, "Fan test");
                e.Tick(); clock = clock.AddSeconds(1);
                Assert.Equal("", e.CapturePath);
                Assert.Single(Directory.GetFiles(elsewhere));
                e.Stop("clean");
            }
            finally { try { Directory.Delete(elsewhere, true); } catch { } }
        }

        [Fact]
        public void MarkUnexpectedEndOnlyAppendsToRecordings()
        {
            Directory.CreateDirectory(_rec);
            const string note = "unexpected: test";
            string text = Path.Combine(_rec, "other.csv");
            File.WriteAllText(text, "a,b\r\n1,2\r\n");
            Assert.False(RecordingWriter.MarkUnexpectedEnd(text, note));
            Assert.Equal("a,b\r\n1,2\r\n", File.ReadAllText(text));
            // The magic line must follow sep=, at the top, not somewhere further down.
            string late = Path.Combine(_rec, "late.csv");
            File.WriteAllText(late, "sep=,\r\nx\r\ny\r\nz\r\n# MetricLens recording,1\r\n");
            Assert.False(RecordingWriter.MarkUnexpectedEnd(late, note));

            string legacy = Path.Combine(_rec, "legacy.csv");
            File.WriteAllText(legacy, "sep=,\r\n# BenchLens recording,1\r\n# kind,session\r\ntime,event\r\n");
            Assert.True(RecordingWriter.MarkUnexpectedEnd(legacy, note));
            Assert.True(RecordingWriter.HasEndLine(legacy));

            string rec = Path.Combine(_rec, "rec.csv");
            var cols = new List<SeriesInfo> { new SeriesInfo { Id = "/cpu/0/load/0", Name = "Total", Type = "Load", Unit = "%" } };
            var w = new RecordingWriter(rec, "session", cols, null, 0);
            w.Write(DateTime.Now, new[] { 1f });
            w.Abandon();
            // Not through a link to it.
            string link = Path.Combine(_rec, "link.csv");
            File.CreateSymbolicLink(link, rec);
            Assert.False(RecordingWriter.MarkUnexpectedEnd(link, note));
            Assert.False(RecordingWriter.HasEndLine(rec));
            Assert.True(RecordingWriter.MarkUnexpectedEnd(rec, note));
            Assert.Equal(note, RecordingReader.Load(rec).EndNote);
        }

        [Fact]
        public void MarkPreviousOnlyInFoldersThatPass()
        {
            var cols = new List<SeriesInfo> { new SeriesInfo { Id = "/cpu/0/load/0", Name = "Total", Type = "Load", Unit = "%" } };
            string inRoot = Path.Combine(Paths.Sessions, "2026-12-14 08-00-00.csv");
            string inChosen = Path.Combine(Paths.CapturesIn(_rec), "2026-12-14 09-00-00 Test.csv");
            foreach (var p in new[] { inRoot, inChosen })
            {
                var w = new RecordingWriter(p, "session", cols, null, 0);
                w.Write(DateTime.Now, new[] { 1f });
                w.Abandon();
            }
            Json.Write(Paths.State, new CollectorState { Running = true, SessionPath = inRoot, CapturePath = inChosen });
            Save(new CollectorSettings());
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            var e = new CollectorEngine(_ => new FakeSensors(), () => new string[0])
            {
                Now = () => clock,
                PrepareFolder = b => Paths.SameFolder(b, _rec) ? "Users may rename it." : null
            };
            e.Start();
            e.Stop("clean");
            Assert.True(RecordingWriter.HasEndLine(inRoot));
            Assert.False(RecordingWriter.HasEndLine(inChosen));

            // A folder that passes gets its file marked.
            Json.Write(Paths.State, new CollectorState { Running = true, CapturePath = inChosen });
            var e2 = new CollectorEngine(_ => new FakeSensors(), () => new string[0]) { Now = () => clock };
            e2.Start();
            e2.Stop("clean");
            Assert.True(RecordingWriter.HasEndLine(inChosen));
        }

        [Fact]
        public void CleanUpDeletesOnlyMetricLensRecordings()
        {
            var now = new DateTime(2026, 12, 14, 12, 0, 0);
            var s = new CollectorSettings { RecordingsFolder = _rec, KeepCapturesDays = 30 };
            // Another program's CSV files that happen to be in the chosen folder.
            Directory.CreateDirectory(Paths.SessionsIn(_rec));
            Directory.CreateDirectory(Paths.CapturesIn(_rec));
            string foreignSession = Path.Combine(Paths.SessionsIn(_rec), "export.csv");
            string foreignCapture = Path.Combine(Paths.CapturesIn(_rec), "prices.csv");
            File.WriteAllText(foreignSession, new string('x', 2 * 1024 * 1024));
            File.WriteAllText(foreignCapture, "a,b\r\n");
            // A link to an old recording somewhere else.
            string elsewhere = Path.Combine(_rec, "elsewhere");
            string target = Write(elsewhere, "2026-01-01 12-00-00 Old", "capture", "Old");
            string link = Path.Combine(Paths.CapturesIn(_rec), "2026-01-01 12-00-00 Old.csv");
            File.CreateSymbolicLink(link, target);
            string old = Write(Paths.CapturesIn(_rec), "2026-02-01 12-00-00 3DMark", "capture", "3DMark");
            foreach (var p in new[] { foreignSession, foreignCapture, target, old }) Age(p, now, 300);

            // Foreign files do not count towards the size limit either.
            s.MaxSessionsMB = 50;
            Retention.Run(s, new string[0], now);
            Assert.True(File.Exists(foreignSession) && File.Exists(foreignCapture));
            Assert.True(File.Exists(target));
            Assert.NotNull(new FileInfo(link).LinkTarget);
            Assert.False(File.Exists(old));
        }

        // ---------- earlier recordings folders ----------

        [Fact]
        public void OldRecordingsFoldersAreNormalized()
        {
            string old = Path.Combine(_rec, "old");
            var s = new CollectorSettings
            {
                RecordingsFolder = Path.Combine(_rec, "now"),
                OldRecordingsFolders = new List<string> { null, "", "  ", old, old + "/", " " + old, Paths.Root, Path.Combine(_rec, "now") }
            }.Normalize();
            Assert.Equal(new[] { old }, s.OldRecordingsFolders.ToArray());
            Assert.Empty(new CollectorSettings { OldRecordingsFolders = null }.Normalize().OldRecordingsFolders);

            var many = new CollectorSettings { OldRecordingsFolders = Enumerable.Range(0, 12).Select(i => Path.Combine(_rec, "f" + i)).ToList() }.Normalize();
            Assert.Equal(10, many.OldRecordingsFolders.Count);
            Assert.Equal(Path.Combine(_rec, "f2"), many.OldRecordingsFolders[0]);
            Assert.Equal(Path.Combine(_rec, "f11"), many.OldRecordingsFolders[9]);

            // Saved and loaded.
            Save(s);
            Assert.Equal(new[] { old }, CollectorSettings.Load().OldRecordingsFolders.ToArray());
        }

        [Fact]
        public void OldRecordingsFoldersAreListedAndCleanedUp()
        {
            var now = new DateTime(2026, 12, 14, 12, 0, 0);
            string current = Path.Combine(_rec, "current");
            string old = Path.Combine(_rec, "old");
            string linked = Path.Combine(_rec, "linked");
            string missing = Path.Combine(_rec, "missing");
            var s = new CollectorSettings { RecordingsFolder = current, OldRecordingsFolders = new List<string> { old, linked, missing } }.Normalize();

            string oldSession = Write(Paths.SessionsIn(old), "2026-01-01 08-00-00", "session", null);
            string oldCapture = Write(Paths.CapturesIn(old), "2026-12-01 12-00-00 3DMark", "capture", "3DMark");
            string oldKept = Write(Paths.KeptIn(old), "Reference", "capture", "3DMark");
            string foreign = Path.Combine(Paths.SessionsIn(old), "export.csv");
            File.WriteAllText(foreign, "a,b\r\n");
            string elsewhere = Path.Combine(_rec, "elsewhere");
            string behindLink = Write(elsewhere, "2026-01-01 09-00-00", "session", null);
            Directory.CreateDirectory(linked);
            Directory.CreateSymbolicLink(Paths.SessionsIn(linked), elsewhere);
            foreach (var p in new[] { oldSession, oldKept, foreign, behindLink }) Age(p, now, 300);

            Assert.Equal(new[] { old }, Paths.OldRecordingsBases(s).ToArray());
            var all = Library.List(s, null);
            Assert.Contains(all, x => x.Path == oldSession && Paths.SameFolder(x.Folder, old));
            Assert.Contains(all, x => x.Path == oldKept && x.Kept);
            Assert.DoesNotContain(all, x => x.Path.StartsWith(elsewhere, StringComparison.Ordinal));
            Assert.DoesNotContain(all, x => x.Path.StartsWith(linked, StringComparison.Ordinal));

            Retention.Run(s, new string[0], now, current);
            Assert.False(File.Exists(oldSession));
            Assert.True(File.Exists(oldCapture) && File.Exists(oldKept) && File.Exists(foreign));
            Assert.True(File.Exists(behindLink));
        }

        [Fact]
        public void RefreshCatalogAtMostOnceAMinute()
        {
            Save(new CollectorSettings());
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            var e = new CollectorEngine(_ => new FakeSensors(), () => new string[0]) { Now = () => clock };
            e.Start();
            for (int i = 0; i < 120; i++) { e.Tick(); clock = clock.AddSeconds(1); }

            CollectorCommand.Send(CollectorCommand.RefreshCatalog, "");
            var asked = clock;
            e.Tick(); clock = clock.AddSeconds(1);
            Assert.Equal(asked, SensorCatalog.Load().Updated);

            // Again within the minute (a user flooding the commands folder): ignored.
            for (int i = 0; i < 30; i++)
            {
                CollectorCommand.Send(CollectorCommand.RefreshCatalog, "");
                e.Tick(); clock = clock.AddSeconds(1);
            }
            Assert.Equal(asked, SensorCatalog.Load().Updated);
            Assert.Empty(Directory.GetFiles(Paths.Commands));

            // After the minute it works again.
            while (clock < asked.AddSeconds(61)) { e.Tick(); clock = clock.AddSeconds(1); }
            CollectorCommand.Send(CollectorCommand.RefreshCatalog, "");
            var again = clock;
            e.Tick(); clock = clock.AddSeconds(1);
            Assert.Equal(again, SensorCatalog.Load().Updated);
            e.Stop("clean");
        }

        // ---------- RecordingsFolder (the parts that run off Windows) ----------

        [Fact]
        public void PrepareCreatesTheFolderAndItsSubfoldersAndCheckAgrees()
        {
            Assert.Equal("It does not exist.", RecordingsFolder.Check(_rec));
            Assert.Null(RecordingsFolder.Prepare(_rec));
            foreach (var sub in new[] { Paths.SessionsIn(_rec), Paths.CapturesIn(_rec), Paths.KeptIn(_rec) }) Assert.True(Directory.Exists(sub));
            Assert.Null(RecordingsFolder.Check(_rec));
        }

        [Fact]
        public void PrepareAndCheckRefuseLinks()
        {
            string target = Path.Combine(_dir, "target");
            Directory.CreateDirectory(target);
            Directory.CreateDirectory(_rec);
            Directory.CreateSymbolicLink(Paths.SessionsIn(_rec), target);
            Assert.NotNull(RecordingsFolder.Prepare(_rec));
            Assert.NotNull(RecordingsFolder.Check(_rec));
        }

        [Fact]
        public void OldFolderThatFailsTheCheckIsListedButNotCleaned()
        {
            // An earlier folder whose captures\ became a link: its recordings are not deleted, however old.
            string old = _rec + "-old";
            Assert.Null(RecordingsFolder.Prepare(old));
            string target = Path.Combine(_dir, "target");
            Directory.CreateDirectory(target);
            string victim = Path.Combine(target, "2026-01-01 00-00-00 3DMark.csv");
            using (var w = new RecordingWriter(victim, "capture", new List<SeriesInfo>(), null, 0)) { }
            File.SetLastWriteTime(victim, new DateTime(2026, 1, 1));
            Directory.Delete(Paths.CapturesIn(old));
            Directory.CreateSymbolicLink(Paths.CapturesIn(old), target);
            var s = new CollectorSettings { KeepCapturesDays = 1 };
            s.OldRecordingsFolders.Add(old);
            try
            {
                Retention.Run(s, new string[0], new DateTime(2026, 12, 15), Paths.Root);
                Assert.True(File.Exists(victim));
            }
            finally { try { Directory.Delete(old, true); } catch { } }
        }
    }
}
