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
        }

        public void Dispose()
        {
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
            Assert.True(CollectorSettings.CheckRecordingsFolder(@"D:/Logs/MetricLens/", out why), why);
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
                Assert.True(CollectorSettings.CheckRecordingsFolder(Path.Combine(home, "Documents", "MetricLens"), out why), why);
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
            Assert.Contains("could not be created", CollectorState.Load().Message);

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
    }
}
