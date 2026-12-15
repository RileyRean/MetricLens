using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MetricLens.Collector;
using MetricLens.Data;
using Xunit;

namespace MetricLens.Tests
{
    sealed class FakeSensors : ISensorSource
    {
        public int Reads;
        public bool CpuTemp = true;
        public List<SensorInfo> All { get; } = new List<SensorInfo>
        {
            new SensorInfo { Id = "/cpu/0/temperature/0", Name = "Package", Hardware = "CPU", HardwareType = "Cpu", Type = "Temperature", Unit = "°C", Value = 50 },
            new SensorInfo { Id = "/cpu/0/load/0", Name = "CPU Total", Hardware = "CPU", HardwareType = "Cpu", Type = "Load", Unit = "%", Value = 5 },
            new SensorInfo { Id = "/cpu/0/voltage/0", Name = "Core", Hardware = "CPU", HardwareType = "Cpu", Type = "Voltage", Unit = "V", Value = 1.1 }
        };
        public void Select(IList<SensorInfo> columns) { }
        public void Read(IList<SensorInfo> columns, float[] into)
        {
            Reads++;
            for (int i = 0; i < columns.Count; i++) into[i] = Reads + i * 1000;
        }
        public List<SensorInfo> Snapshot() { return All; }
        public bool HasCpuTemperature() { return CpuTemp; }
        public bool Disposed;
        public void Dispose() { Disposed = true; }
    }

    // Uses METRICLENS_DATA, so the tests in this class run one after another (one collection).
    [Collection("data folder")]
    public class CollectorTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "metriclens-data-" + Guid.NewGuid().ToString("N"));

        public CollectorTests()
        {
            Environment.SetEnvironmentVariable("METRICLENS_DATA", _dir);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("METRICLENS_DATA", null);
            try { Directory.Delete(_dir, true); } catch { }
        }

        [Fact]
        public void WildcardsAndExclusions()
        {
            var r = new BenchmarkRule("3DMark", "3DMark*", "!3DMark");
            Assert.True(BenchmarkWatcher.Matches(r, "3DMarkTimeSpy"));
            Assert.True(BenchmarkWatcher.Matches(r, "3dmarksteelnomad.exe"));
            Assert.False(BenchmarkWatcher.Matches(r, "3DMark"));
            Assert.False(BenchmarkWatcher.Matches(r, "explorer"));
            Assert.True(BenchmarkWatcher.Wildcard("*bench*", "CoronaBenchmark"));
            Assert.False(BenchmarkWatcher.Wildcard("prime95", "prime95x"));
        }

        [Fact]
        public void RecordsSessionAndCapturesBenchmarkWithPreAndPostRoll()
        {
            Directory.CreateDirectory(_dir);
            var s = new CollectorSettings { PreRollSeconds = 10, PostRollSeconds = 5, MinBenchmarkSeconds = 3, FlushToDiskSeconds = 0 };
            s.Save();
            var procs = new List<string> { "explorer" };
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            var fake = new FakeSensors();
            var e = new CollectorEngine(_ => fake, () => procs) { Now = () => clock, ScanSeconds = 1, Version = "test" };
            e.Start();
            // Voltage is not an automatic type, so two columns.
            Assert.Equal(2, e.Columns.Count);
            for (int i = 0; i < 60; i++)
            {
                if (i == 20) procs.Add("3DMarkTimeSpy");
                if (i == 40) procs.Remove("3DMarkTimeSpy");
                e.Tick();
                clock = clock.AddSeconds(1);
            }
            string session = e.SessionPath;
            e.Stop("clean");

            var rec = RecordingReader.Load(session);
            Assert.Equal(60, rec.Count);
            Assert.True(rec.HasEnd);
            Assert.Contains(rec.Markers, m => m.Text == "start: 3DMark (3DMarkTimeSpy)");
            Assert.Contains(rec.Markers, m => m.Text == "end: 3DMark");

            var cap = Directory.GetFiles(Paths.Captures, "*.csv").Single();
            Assert.Contains("3DMark", Path.GetFileName(cap));
            var c = RecordingReader.Load(cap);
            Assert.Equal("capture", c.Kind);
            Assert.Equal("3DMark", c.Benchmark);
            Assert.True(c.HasEnd);
            var start = c.Markers.First(m => m.Kind == MarkerKind.Start);
            var end = c.Markers.First(m => m.Kind == MarkerKind.End);
            // 10 s before the start (pre-roll) and the capture ends 5 s after the end (post-roll).
            Assert.Equal(10, start.T, 0);
            Assert.Equal(20, end.T - start.T, 0);
            Assert.Equal(end.T + 5, c.Duration, 0);
        }

        [Fact]
        public void ShortBenchmarkCaptureIsDeleted()
        {
            Directory.CreateDirectory(_dir);
            new CollectorSettings { PreRollSeconds = 2, PostRollSeconds = 2, MinBenchmarkSeconds = 10 }.Save();
            var procs = new List<string>();
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            var e = new CollectorEngine(_ => new FakeSensors(), () => procs) { Now = () => clock, ScanSeconds = 1 };
            e.Start();
            for (int i = 0; i < 20; i++)
            {
                if (i == 5) procs.Add("Cinebench");
                if (i == 8) procs.Clear();
                e.Tick();
                clock = clock.AddSeconds(1);
            }
            e.Stop("clean");
            Assert.Empty(Directory.GetFiles(Paths.Captures));
        }

        [Fact]
        public void OpenSessionFromACrashIsMarkedAtNextStart()
        {
            Directory.CreateDirectory(_dir);
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            var e1 = new CollectorEngine(_ => new FakeSensors(), () => new string[0]) { Now = () => clock };
            e1.Start();
            e1.Tick();
            string first = e1.SessionPath;
            // e1 is never stopped: the PC "crashed".
            e1.SimulateCrash();
            clock = clock.AddMinutes(5);
            var e2 = new CollectorEngine(_ => new FakeSensors(), () => new string[0]) { Now = () => clock };
            e2.Start();
            Assert.NotEqual(first, e2.SessionPath);
            var r = RecordingReader.Load(first);
            Assert.True(r.HasEnd);
            Assert.StartsWith("unexpected", r.EndNote);
            e2.Stop("clean");
            var items = Library.List(null);
            Assert.Contains(items, i => i.Path == first && i.Crashed);
        }

        [Fact]
        public void ManualCaptureAndMarkersFromCommands()
        {
            Directory.CreateDirectory(_dir);
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            var e = new CollectorEngine(_ => new FakeSensors(), () => new string[0]) { Now = () => clock };
            e.Start();
            e.Tick(); clock = clock.AddSeconds(1);
            CollectorCommand.Send(CollectorCommand.CaptureStart, "Fan test");
            e.Tick(); clock = clock.AddSeconds(1);
            CollectorCommand.Send(CollectorCommand.Marker, "door opened");
            e.Tick(); clock = clock.AddSeconds(1);
            CollectorCommand.Send(CollectorCommand.CaptureStop, "");
            e.Tick(); clock = clock.AddSeconds(1);
            e.Stop("clean");
            var cap = RecordingReader.Load(Directory.GetFiles(Paths.Captures).Single());
            Assert.Equal(new[] { "start: Fan test", "door opened", "end: Fan test" }, cap.Markers.Select(m => m.Text).ToArray());
            Assert.Empty(Directory.GetFiles(Paths.Commands));
        }

        [Fact]
        public void PawnIoInstalledLaterReopensSensorsWithoutRestart()
        {
            Directory.CreateDirectory(_dir);
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            bool pawn = false;
            int opened = 0;
            var e = new CollectorEngine(_ => { opened++; return new FakeSensors { CpuTemp = pawn }; }, () => new string[0])
            {
                Now = () => clock, CatalogSeconds = 10, PawnIoSeconds = 10, PawnIoInstalled = () => pawn
            };
            e.Start();
            string first = e.SessionPath;
            Assert.Equal(1, opened);
            Assert.Contains("PawnIO driver not installed", CollectorState.Load().Message);
            for (int i = 0; i < 12; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            Assert.Equal(1, opened);
            pawn = true;
            for (int i = 0; i < 12; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            Assert.Equal(2, opened);
            Assert.NotEqual(first, e.SessionPath);
            Assert.Equal("PawnIO installed", RecordingReader.Load(first).EndNote);
            e.Stop("clean");
            Assert.Equal("", CollectorState.Load().Message);
        }

        static int _bump;

        // Saves the settings with a clearly newer time, so the collector sees the change at its next poll.
        static void Save(CollectorSettings s)
        {
            s.Save();
            File.SetLastWriteTimeUtc(Paths.Settings, DateTime.UtcNow.AddSeconds(++_bump));
        }

        [Fact]
        public void ClockGoingBackDoesNotStopTimedWork()
        {
            Directory.CreateDirectory(_dir);
            new CollectorSettings { PreRollSeconds = 10, PostRollSeconds = 2, MinBenchmarkSeconds = 0 }.Save();
            var procs = new List<string>();
            // The night daylight saving ends: at 03:00 the clock goes back to 02:00.
            var clock = new DateTime(2026, 10, 25, 2, 59, 50);
            var e = new CollectorEngine(_ => new FakeSensors(), () => procs) { Now = () => clock, ScanSeconds = 1, StateSeconds = 2 };
            e.Start();
            for (int i = 0; i < 10; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            clock = clock.AddHours(-1);
            for (int i = 0; i < 20; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            // The state is still written, with the clock's time.
            var state = CollectorState.Load();
            Assert.True(state.Updated < new DateTime(2026, 10, 25, 2, 59, 50));
            Assert.True(state.Updated > new DateTime(2026, 10, 25, 2, 0, 15));
            procs.Add("Cinebench");
            for (int i = 0; i < 5; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            Assert.NotEqual("", e.CapturePath);
            procs.Clear();
            for (int i = 0; i < 5; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            Assert.Equal("", e.CapturePath);
            string session = e.SessionPath;
            e.Stop("clean");

            var cap = RecordingReader.Load(Directory.GetFiles(Paths.Captures).Single());
            var start = cap.Markers.First(m => m.Kind == MarkerKind.Start);
            // The pre-roll is 10 s, not everything since the clock went back.
            Assert.InRange(start.T, 9, 11);
            Assert.True(cap.HasEnd);
            var rec = RecordingReader.Load(session);
            Assert.Equal(40, rec.Count);
            for (int i = 1; i < rec.Count; i++) Assert.True(rec.T[i] > rec.T[i - 1]);
        }

        [Fact]
        public void CaptureGoesOnInANewFileWhenTheSettingsChange()
        {
            Directory.CreateDirectory(_dir);
            var s = new CollectorSettings { PreRollSeconds = 5, PostRollSeconds = 2, MinBenchmarkSeconds = 15 };
            s.Save();
            var procs = new List<string>();
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            var e = new CollectorEngine(_ => new FakeSensors(), () => procs) { Now = () => clock, ScanSeconds = 1 };
            e.Start();
            for (int i = 0; i < 30; i++)
            {
                if (i == 5) procs.Add("3DMarkTimeSpy");
                if (i == 12)
                {
                    s.Exclude.Add("/cpu/0/load/0");
                    Save(s);
                }
                if (i == 20) procs.Clear();
                e.Tick();
                clock = clock.AddSeconds(1);
            }
            e.Stop("clean");
            var caps = Directory.GetFiles(Paths.Captures).OrderBy(f => f).Select(RecordingReader.Load).ToList();
            Assert.Equal(2, caps.Count);
            Assert.Equal("settings changed", caps[0].EndNote);
            Assert.Equal("3DMark", caps[1].Benchmark);
            Assert.Single(caps[1].Series);
            Assert.StartsWith("start: 3DMark (continued: settings changed)", caps[1].Markers[0].Text);
            Assert.Contains(caps[1].Markers, m => m.Text == "end: 3DMark");
            // The 15 s the benchmark ran count in both parts together, so the second part is kept.
            Assert.Equal("clean", caps[1].EndNote);
        }

        [Fact]
        public void SensorsThatCannotBeOpenedAgainKeepTheOldReader()
        {
            Directory.CreateDirectory(_dir);
            var s = new CollectorSettings();
            s.Save();
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            bool fail = false;
            var opened = new List<FakeSensors>();
            var e = new CollectorEngine(_ =>
            {
                if (fail) throw new InvalidOperationException("driver busy");
                var f = new FakeSensors();
                opened.Add(f);
                return f;
            }, () => new string[0]) { Now = () => clock };
            e.Start();
            string first = e.SessionPath;
            fail = true;
            s.Gpu = false;
            Save(s);
            for (int i = 0; i < 5; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            Assert.Single(opened);
            Assert.False(opened[0].Disposed);
            Assert.Equal(first, e.SessionPath);
            // Still read: the values go on.
            Assert.Equal(5, opened[0].Reads);
            fail = false;
            for (int i = 0; i < 70; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            Assert.Equal(2, opened.Count);
            Assert.True(opened[0].Disposed);
            Assert.NotEqual(first, e.SessionPath);
            e.Stop("clean");
            Assert.Equal("settings changed", RecordingReader.Load(first).EndNote);
        }

        [Fact]
        public void SessionFileIsRenewedDailyButNotDuringACapture()
        {
            Directory.CreateDirectory(_dir);
            new CollectorSettings { PreRollSeconds = 0 }.Save();
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            // 36 s instead of a day.
            var e = new CollectorEngine(_ => new FakeSensors(), () => new string[0]) { Now = () => clock, SessionHours = 0.01 };
            e.Start();
            string first = e.SessionPath;
            for (int i = 0; i < 60; i++)
            {
                if (i == 10) CollectorCommand.Send(CollectorCommand.CaptureStart, "Fan test");
                if (i == 50) CollectorCommand.Send(CollectorCommand.CaptureStop, "");
                e.Tick();
                if (i == 45) Assert.Equal(first, e.SessionPath);
                clock = clock.AddSeconds(1);
            }
            Assert.NotEqual(first, e.SessionPath);
            e.Stop("clean");
            var r = RecordingReader.Load(first);
            Assert.Equal("new day", r.EndNote);
            Assert.Equal("new day", RecordingReader.Load(Directory.GetFiles(Paths.Sessions).Single(f => f != first)).Meta["reason"]);
            Assert.Equal("clean", RecordingReader.Load(Directory.GetFiles(Paths.Captures).Single()).EndNote);
        }

        [Fact]
        public void CommandTextIsOneLineAndCaptureStartsAreLimited()
        {
            Directory.CreateDirectory(_dir);
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            var e = new CollectorEngine(_ => new FakeSensors(), () => new string[0]) { Now = () => clock };
            e.Start();
            CollectorCommand.Send(CollectorCommand.Marker, " door\r\n# end,clean\n=1+1 ");
            e.Tick(); clock = clock.AddSeconds(1);
            for (int i = 0; i < 3; i++)
            {
                CollectorCommand.Send(CollectorCommand.CaptureStart, "Run " + i);
                e.Tick(); clock = clock.AddSeconds(1);
                CollectorCommand.Send(CollectorCommand.CaptureStop, "");
                e.Tick(); clock = clock.AddSeconds(1);
            }
            clock = clock.AddSeconds(30);
            CollectorCommand.Send(CollectorCommand.CaptureStart, "Later");
            e.Tick(); clock = clock.AddSeconds(1);
            string session = e.SessionPath;
            e.Stop("clean");
            var names = Directory.GetFiles(Paths.Captures).Select(Path.GetFileName).OrderBy(x => x).ToArray();
            Assert.Equal(2, names.Length);
            Assert.Contains("Run 0", names[0]);
            Assert.Contains("Later", names[1]);
            var r = RecordingReader.Load(session);
            Assert.Equal("door  # end,clean =1+1", r.Markers[0].Text);
            Assert.Equal("clean", r.EndNote);
        }

        [Fact]
        public void SettingsChooseSensors()
        {
            var s = new CollectorSettings();
            var volt = new SensorInfo { Id = "/x/voltage/0", Type = "Voltage" };
            var temp = new SensorInfo { Id = "/x/temperature/0", Type = "Temperature" };
            Assert.False(s.IsRecorded(volt));
            Assert.True(s.IsRecorded(temp));
            s.SetRecorded(volt, true);
            s.SetRecorded(temp, false);
            Assert.True(s.IsRecorded(volt));
            Assert.False(s.IsRecorded(temp));
            s.SetRecorded(temp, true);
            Assert.Empty(s.Exclude);
            Assert.Single(s.Include);
        }
    }
}
