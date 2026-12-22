using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MetricLens.Collector;
using MetricLens.Data;
using Xunit;

namespace MetricLens.Tests
{
    // One test per bug found in the full review of 22 Dec 2026 (CHANGES.md), without the data folder.
    public class RegressionTests
    {
        static Recording Make(params SeriesInfo[] cols)
        {
            var rec = new Recording { Start = new DateTime(2026, 12, 1, 10, 0, 0) };
            var data = cols.Select(c => rec.AddSeries(c)).ToList();
            for (int t = 0; t <= 100; t++)
            {
                rec.T.Add(t);
                foreach (var d in data) d.Values.Add(t < 50 ? 150 : 210);
            }
            return rec;
        }

        static void AddMarker(Recording rec, double t, string text) { rec.Markers.Add(new Marker { T = t, Text = text, Kind = Marker.KindOf(text) }); }

        [Theory]
        [InlineData("Core #1", true)]
        [InlineData("CPU Core #12", true)]
        [InlineData("P-Core #1", true)]
        [InlineData("E-Core #8", true)]
        [InlineData("Core #1 (Effective)", false)]
        [InlineData("Cores (Average)", false)]
        [InlineData("Cores (Average Effective)", false)]
        [InlineData("Bus Speed", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void CoreClocksOfEveryCpuMakerAreFound(string name, bool core)
        {
            Assert.Equal(core, SensorHub.IsCoreClock(name));
        }

        [Fact]
        public void TheFirstHardwareErrorIsFoundAfterTheCrashItCaused()
        {
            var alive = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
            var m = new WheaMark(0, alive);
            Assert.True(m.HasBacklog);
            Assert.True(m.InBacklog(new WheaEvent { RecordId = 900, Time = alive.AddMinutes(2) }, false));
            Assert.False(m.InBacklog(new WheaEvent { RecordId = 800, Time = alive.AddMinutes(-2) }, false));
            // The very first start: nothing from before counts.
            Assert.False(new WheaMark().HasBacklog);
            Assert.False(new WheaMark().InBacklog(new WheaEvent { RecordId = 900, Time = alive }, false));
        }

        [Fact]
        public void FahrenheitTemperaturesAreComparedInFahrenheit()
        {
            var rec = Make(new SeriesInfo { Id = "hwinfo/cpu", Name = "CPU Package", Type = "Temperature", Unit = "°F", Hardware = "Intel Core i9" });
            // 150 °F is 66 °C, 210 °F is 99 °C.
            var r = Limits.Of(rec, new LimitSettings { CpuTemp = 95 });
            var b = Assert.Single(r.Bands);
            Assert.Equal(50, b.From);
            Assert.Equal("CPU Package ≥ 203 °F", b.Source);
        }

        [Fact]
        public void OverlappingBenchmarksEndAtTheirOwnEndMarker()
        {
            var rec = Make(new SeriesInfo { Id = "/intelcpu/0/load/0", Name = "CPU Total", Type = "Load", Unit = "%" });
            AddMarker(rec, 10, "start: Cinebench R23 (Cinebench)");
            AddMarker(rec, 20, "start: 3DMark (3DMarkTimeSpy)");
            AddMarker(rec, 40, "end: 3DMark");
            AddMarker(rec, 80, "end: Cinebench R23");
            double from, to;
            bool bench;
            string name;
            RunSummary.Window(rec, out from, out to, out bench, out name);
            Assert.Equal(10, from);
            Assert.Equal(80, to);
            Assert.Equal("Cinebench R23", name);
            // The benchmark still ran when the file ended.
            rec.Markers.RemoveAt(3);
            RunSummary.Window(rec, out from, out to, out bench, out name);
            Assert.Equal(100, to);
            // Stopped with the collector, and an end with another name in a file from elsewhere.
            AddMarker(rec, 90, "end: Cinebench R23 (collector stopped)");
            Assert.Equal(90, RunSummary.EndOf(rec, rec.Markers[0]).T);
            rec.Markers.Clear();
            AddMarker(rec, 10, "start: run");
            AddMarker(rec, 60, "end: finished");
            Assert.Equal(60, RunSummary.EndOf(rec, rec.Markers[0]).T);
        }

        [Fact]
        public void ACustomSensorDoesNotReplaceTheRealOneInTheResults()
        {
            var own = new SeriesInfo { Id = "/intelcpu/0/power/0", Name = "CPU Package", Type = "Power", Unit = "W", Hardware = "Intel Core i9", };
            var custom = new SeriesInfo { Id = CustomSensorDef.IdPrefix + "cpu-package-x2", Name = "CPU Package x2", Type = "Power", Unit = "W", Hardware = "Intel Core i9" };
            var without = RunSummary.Of(Make(own));
            var rec = Make(custom, own);
            for (int i = 0; i < rec.Count; i++) rec.Series[0].Values[i] *= 2;
            var with = RunSummary.Of(rec);
            Assert.NotEmpty(without.Items);
            Assert.Equal(without.Items.Select(h => h.Key + h.SeriesId + h.Stats.Avg), with.Items.Select(h => h.Key + h.SeriesId + h.Stats.Avg));
        }

        static List<PresentMonFrame> Frames(string rows)
        {
            var csv = new PresentMonCsv();
            var frames = new List<PresentMonFrame>();
            new LineSplitter(PresentMonCsv.MaxLine).Feed(Encoding.ASCII.GetBytes("Application,ProcessID,CPUStartTime,FrameTime,DisplayLatency\n" + rows), line =>
            {
                PresentMonFrame f;
                if (csv.Line(line, out f)) frames.Add(f);
            });
            return frames;
        }

        [Fact]
        public void CpuStartTimeInMillisecondsOrSecondsIsTold()
        {
            var ms = Frames("g.exe,1,1500.0,16.6,30\ng.exe,1,1516.6,16.7,30\ng.exe,1,1533.3,16.6,30\n");
            // The unit is not known from one frame.
            Assert.True(double.IsNaN(ms[0].Time));
            Assert.Equal(1.5166, ms[1].Time, 6);
            Assert.Equal(1.5333, ms[2].Time, 6);
            var sec = Frames("g.exe,1,1.5000,16.6,30\ng.exe,1,1.5166,16.7,30\n");
            Assert.Equal(1.5166, sec[1].Time, 6);
            // Two processes of one name in turn: only frames of the same process are compared.
            var two = Frames("g.exe,1,1500.0,16.6,30\ng.exe,2,1500.1,16.6,30\ng.exe,1,1516.6,16.6,30\ng.exe,1,1533.2,16.6,30\n");
            Assert.True(double.IsNaN(two[2].Time));
            Assert.Equal(1.5332, two[3].Time, 6);
        }

        // A connection that sends a few bytes and then nothing.
        sealed class SilentStream : MemoryStream
        {
            public SilentStream(byte[] first) : base(first) { }
            public override async System.Threading.Tasks.ValueTask<int> ReadAsync(Memory<byte> buffer, System.Threading.CancellationToken stop = default)
            {
                int n = Read(buffer.Span);
                if (n == 0) await System.Threading.Tasks.Task.Delay(-1, stop);
                return n;
            }
        }

        [Fact]
        public async System.Threading.Tasks.Task ADownloadThatGoesSilentEndsWithAnError()
        {
            var got = new MemoryStream();
            await StallGuard.CopyAsync(new MemoryStream(new byte[200000]), got, StallGuard.Limit);
            Assert.Equal(200000, got.Length);
            got = new MemoryStream();
            await Assert.ThrowsAsync<IOException>(() => StallGuard.CopyAsync(new SilentStream(new byte[10]), got, TimeSpan.FromMilliseconds(50)));
            Assert.Equal(10, got.Length);
        }

        [Fact]
        public void SessionsOfThisProcessAreNotLeftovers()
        {
            Assert.True(FrameCapture.IsThisProcess(FrameCapture.NewSessionName()));
            Assert.False(FrameCapture.IsThisProcess(FrameCapture.SessionPrefix + Environment.ProcessId + "1_1"));
            Assert.False(FrameCapture.IsThisProcess(null));
        }
    }

    [Collection("data folder")]
    public class RegressionDataTests : IDisposable
    {
        static readonly DateTime T0 = new DateTime(2026, 12, 14, 12, 0, 0);
        readonly string _dir = Path.Combine(Path.GetTempPath(), "metriclens-data-" + Guid.NewGuid().ToString("N"));

        public RegressionDataTests()
        {
            Environment.SetEnvironmentVariable("METRICLENS_DATA", _dir);
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("METRICLENS_DATA", null);
            try { Directory.Delete(_dir, true); } catch { }
        }

        [Fact]
        public void SettingsThatCannotBeReadDoNotReplaceTheOnesInUse()
        {
            var s = new CollectorSettings { IntervalMs = 500, KeepSessionsDays = 77 };
            s.Save();
            var clock = T0;
            var e = new CollectorEngine(_ => new FakeSensors(), () => new string[0]) { Now = () => clock, StateSeconds = 1 };
            e.Start();
            string session = e.SessionPath;
            string good = File.ReadAllText(Paths.Settings);
            File.WriteAllText(Paths.Settings, "{ \"IntervalMs\": 500, oops");
            File.SetLastWriteTimeUtc(Paths.Settings, DateTime.UtcNow.AddSeconds(5));
            for (int i = 0; i < 3; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            var st = CollectorState.Load();
            Assert.Equal(500, st.IntervalMs);
            Assert.Contains("settings.json could not be read", st.Message);
            Assert.Equal(session, e.SessionPath);
            // Repaired: read within a minute, and the message goes.
            File.WriteAllText(Paths.Settings, good.Replace("500", "2000"));
            for (int i = 0; i < 65; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            st = CollectorState.Load();
            Assert.Equal(2000, st.IntervalMs);
            Assert.DoesNotContain("settings.json", st.Message);
            e.Stop("clean");
        }

        [Fact]
        public void TheMarkOfARunWithoutHardwareErrorsIsWhenItWasLastAlive()
        {
            var alive = new DateTime(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);
            Json.Write(Paths.State, new CollectorState { Running = true, UpdatedUtc = alive });
            var clock = T0;
            var fake = new FakeWhea();
            var e = new CollectorEngine(_ => new FakeSensors(), () => new string[0]) { Now = () => clock, OpenWhea = () => fake };
            e.Start();
            Assert.Equal(0, fake.After);
            Assert.Equal(alive, fake.AfterTimeUtc);
            e.Stop("clean");
        }

        [Fact]
        public void AGameCaptureEndsThoughAnUncapturedBenchmarkStillRuns()
        {
            new CollectorSettings { AutoCapture = false, PreRollSeconds = 2, PostRollSeconds = 2, MinBenchmarkSeconds = 0, FlushToDiskSeconds = 0, GameSeconds = 4, GameGpuLoad = 50 }.Save();
            var clock = T0;
            var sensors = new SetSensors();
            var benches = new List<string> { "Cinebench" };
            var procs = new List<ProcInfo> { new ProcInfo("explorer", @"C:\Windows\explorer.exe") };
            var e = new CollectorEngine(_ => sensors, () => benches) { Now = () => clock, ScanSeconds = 1, ProcessList = () => procs };
            e.Start();
            for (int i = 0; i < 40; i++)
            {
                if (i == 3) procs.Add(new ProcInfo("Cyberpunk2077", @"D:\Steam\steamapps\common\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe"));
                if (i == 20) procs.RemoveAt(1);
                sensors.GpuLoad = i >= 3 ? 97 : 2;
                e.Tick();
                clock = clock.AddSeconds(1);
                if (i == 15) Assert.NotEqual("", CollectorState.Load().CapturePath);
            }
            Assert.Equal("", CollectorState.Load().CapturePath);
            e.Stop("clean");
            var cap = RecordingReader.Load(Directory.GetFiles(Paths.Captures).Single());
            Assert.True(cap.Duration < 30);
        }

        [Fact]
        public void JsonIsReplacedWhole()
        {
            string p = Path.Combine(_dir, "x.json");
            Json.Write(p, new CollectorCommand { Command = "one", Text = new string('ř', 5000) });
            Json.Write(p, new CollectorCommand { Command = "two" });
            Assert.Equal("two", Json.Read<CollectorCommand>(p).Command);
            Assert.False(File.Exists(p + ".tmp"));
        }
    }
}
