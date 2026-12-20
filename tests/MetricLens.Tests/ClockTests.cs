using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MetricLens.Collector;
using MetricLens.Data;
using Xunit;

namespace MetricLens.Tests
{
    public class FixedRateTests
    {
        [Fact]
        public void WaitStaysBetweenZeroAndOneInterval()
        {
            var r = new FixedRate(1000);
            // A poll that took 200 ms waits the rest of the interval.
            Assert.Equal(800, r.NextWait(1200, 1000));
            // A late poll does not wait and does not catch up.
            Assert.Equal(0, r.NextWait(5000, 1000));
            Assert.Equal(1000, r.NextWait(5000, 1000));
            // A clock that went back (not possible with TickCount64, but never more than one interval).
            Assert.Equal(1000, r.NextWait(100, 1000));
            Assert.Equal(1, r.NextWait(200, 0));
        }
    }

    public class WheaMarkTests
    {
        static WheaEvent Ev(long id, DateTime utc) { return new WheaEvent { RecordId = id, Time = utc }; }

        [Fact]
        public void ClearedLogLowersTheMark()
        {
            var t = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
            var m = new WheaMark(500, t);
            // An older event from the backlog, arriving late, does not lower it.
            Assert.False(m.Advance(Ev(400, t.AddMinutes(-5))));
            Assert.Equal(500, m.RecordId);
            // A newer event with a small id: the log was cleared.
            Assert.True(m.Advance(Ev(3, t.AddMinutes(5))));
            Assert.Equal(3, m.RecordId);
            Assert.Equal(t.AddMinutes(5), m.TimeUtc);
            Assert.True(m.Advance(Ev(4, t.AddMinutes(6))));
        }

        [Fact]
        public void BacklogAfterAClearedLogGoesByTime()
        {
            var t = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
            var m = new WheaMark(500, t);
            Assert.False(m.LogRestarted(600));
            Assert.True(m.LogRestarted(20));
            Assert.True(m.InBacklog(Ev(501, t), false));
            Assert.False(m.InBacklog(Ev(500, t), false));
            Assert.True(m.InBacklog(Ev(20, t.AddMinutes(1)), true));
            Assert.False(m.InBacklog(Ev(19, t.AddMinutes(-1)), true));
            // Older state files have no time: everything in the cleared log is new.
            Assert.True(new WheaMark(500, DateTime.MinValue).InBacklog(Ev(1, t), true));
        }
    }

    public class CollectorStateClockTests
    {
        [Fact]
        public void IsAliveComparesInUtcAndStillReadsOldFiles()
        {
            var utc = new DateTime(2026, 10, 25, 1, 0, 0, DateTimeKind.Utc);
            var s = new CollectorState { Running = true, IntervalMs = 1000, UpdatedUtc = utc.AddSeconds(-5), Updated = DateTime.MinValue };
            Assert.True(s.IsAlive(utc));
            Assert.False(s.IsAlive(utc.AddMinutes(1)));
            // An older collector's file: only the local time.
            var old = new CollectorState { Running = true, IntervalMs = 1000, Updated = utc.ToLocalTime().AddSeconds(-5) };
            Assert.True(old.IsAlive(utc));
            Assert.False(new CollectorState { Running = false, UpdatedUtc = utc }.IsAlive(utc));
        }
    }

    [Collection("data folder")]
    public class CollectorClockTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "metriclens-data-" + Guid.NewGuid().ToString("N"));

        public CollectorClockTests() { Environment.SetEnvironmentVariable("METRICLENS_DATA", _dir); }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("METRICLENS_DATA", null);
            try { Directory.Delete(_dir, true); } catch { }
        }

        [Fact]
        public void ClockJumpingAheadDoesNotCountAsBenchmarkTime()
        {
            Directory.CreateDirectory(_dir);
            new CollectorSettings { PreRollSeconds = 2, PostRollSeconds = 5, MinBenchmarkSeconds = 30 }.Save();
            var procs = new List<string>();
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            var e = new CollectorEngine(_ => new FakeSensors(), () => procs) { Now = () => clock, ScanSeconds = 1 };
            e.Start();
            for (int i = 0; i < 5; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            procs.Add("Cinebench");
            for (int i = 0; i < 5; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            Assert.NotEqual("", e.CapturePath);
            // The PC sleeps for an hour while the benchmark runs.
            clock = clock.AddHours(1);
            for (int i = 0; i < 5; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            procs.Clear();
            // The post-roll is still 5 s of polls after the end, not ended by the jump.
            for (int i = 0; i < 3; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            Assert.NotEqual("", e.CapturePath);
            for (int i = 0; i < 5; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            Assert.Equal("", e.CapturePath);
            e.Stop("clean");
            // The benchmark ran about 15 s of polls (not an hour): below 30 s, so the capture is deleted.
            Assert.Empty(Directory.GetFiles(Paths.Captures, "*.csv"));
        }

        [Fact]
        public void SensorsThatCannotBeOpenedAtTheStartAreTriedAgain()
        {
            Directory.CreateDirectory(_dir);
            new CollectorSettings().Save();
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            bool fail = true;
            var e = new CollectorEngine(_ => { if (fail) throw new InvalidOperationException("driver busy"); return new FakeSensors(); }, () => new string[0])
            { Now = () => clock, SensorRetrySeconds = 10 };
            e.Start();
            Assert.Empty(e.Columns);
            for (int i = 0; i < 5; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            Assert.Contains("driver busy", CollectorState.Load().Message);
            fail = false;
            for (int i = 0; i < 10; i++) { e.Tick(); clock = clock.AddSeconds(1); }
            Assert.NotEmpty(e.Columns);
            string session = e.SessionPath;
            e.Dispose();
            Assert.Equal("clean", RecordingReader.Load(session).EndNote);
            Assert.False(CollectorState.Load().Running);
        }
    }
}
