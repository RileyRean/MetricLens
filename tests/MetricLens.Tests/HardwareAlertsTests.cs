using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using MetricLens.Collector;
using MetricLens.Data;
using Xunit;

namespace MetricLens.Tests
{
    // A WHEA source the test feeds by hand (the real one reads the Windows System event log).
    sealed class FakeWhea : IWheaSource
    {
        public Action<WheaEvent> Found;
        public long After = -1;
        public bool Disposed;
        public DateTime AfterTimeUtc;
        public void Start(WheaMark after, Action<WheaEvent> found) { After = after.RecordId; AfterTimeUtc = after.TimeUtc; Found = found; }
        public void Dispose() { Disposed = true; }
    }

    // CPU and GPU sensors whose values the test sets.
    sealed class SetSensors : ISensorSource
    {
        public float CpuTemp = 50, GpuTemp = 60, HotSpot = 70, GpuLoad = 0;
        public List<SensorInfo> All { get; } = new List<SensorInfo>
        {
            new SensorInfo { Id = "/amdcpu/0/temperature/2", Name = "Core (Tctl/Tdie)", Hardware = "CPU", HardwareType = "Cpu", Type = "Temperature", Unit = "°C" },
            new SensorInfo { Id = "/amdcpu/0/temperature/3", Name = "CCD1 (Tdie)", Hardware = "CPU", HardwareType = "Cpu", Type = "Temperature", Unit = "°C" },
            new SensorInfo { Id = "/gpu-nvidia/0/temperature/0", Name = "GPU Core", Hardware = "RTX 4070", HardwareType = "GpuNvidia", Type = "Temperature", Unit = "°C" },
            new SensorInfo { Id = "/gpu-nvidia/0/temperature/2", Name = "GPU Hot Spot", Hardware = "RTX 4070", HardwareType = "GpuNvidia", Type = "Temperature", Unit = "°C" },
            new SensorInfo { Id = "/gpu-nvidia/0/load/0", Name = "GPU Core", Hardware = "RTX 4070", HardwareType = "GpuNvidia", Type = "Load", Unit = "%" },
        };
        public void Select(IList<SensorInfo> columns) { }
        public void Read(IList<SensorInfo> columns, float[] into)
        {
            for (int i = 0; i < columns.Count; i++)
            {
                string id = columns[i].Id;
                into[i] = id == "/amdcpu/0/temperature/2" ? CpuTemp : id == "/amdcpu/0/temperature/3" ? CpuTemp - 5
                    : id == "/gpu-nvidia/0/temperature/0" ? GpuTemp : id == "/gpu-nvidia/0/temperature/2" ? HotSpot
                    : id == "/gpu-nvidia/0/load/0" ? GpuLoad : float.NaN;
            }
        }
        public List<SensorInfo> Snapshot() { return All; }
        public bool HasCpuTemperature() { return true; }
        public void Dispose() { }
    }

    [Collection("data folder")]
    public class HardwareAlertsTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "metriclens-data-" + Guid.NewGuid().ToString("N"));
        readonly string _rog;

        public HardwareAlertsTests()
        {
            Environment.SetEnvironmentVariable("METRICLENS_DATA", _dir);
            Directory.CreateDirectory(_dir);
            _rog = Path.Combine(_dir, "rogcontrol", "state.json");
            // The temporary folder is open to the test user; the who-may-change check is Windows' own and not tested here.
            RogControlState.AclProblem = _ => null;
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("METRICLENS_DATA", null);
            RogControlState.AclProblem = null;
            try { Directory.Delete(_dir, true); } catch { }
        }

        static readonly DateTime T0 = new DateTime(2026, 12, 17, 20, 0, 0);

        // ---------- WHEA ----------

        [Fact]
        public void WheaEventsAreFormattedShortAndOnOneLine()
        {
            var e = new WheaEvent { Id = 19, Time = T0, Message = "A corrected hardware error has occurred.\r\n\r\nReported by component: Processor Core\r\nError Source: Corrected Machine Check\r\nError Type: Cache Hierarchy Error\r\n" };
            // "Reported by component:" holds "component:" too: the value after it counts.
            Assert.Equal("whea: 19 Corrected hardware error, Processor Core", Whea.Format(e, T0));
            Assert.Equal("whea: 47 Corrected hardware error, Memory", Whea.Format(new WheaEvent { Id = 47, Time = T0, Message = "Component: Memory\nx" }, T0));
            Assert.Equal("whea: 18 Fatal hardware error", Whea.Format(new WheaEvent { Id = 18, Time = T0 }, T0));
            Assert.Equal("whea: 1 Hardware error", Whea.Format(new WheaEvent { Id = 1, Time = T0 }, T0));
            // Found at the start: the time it was logged.
            Assert.Equal("whea: 18 Fatal hardware error (logged 19:41)", Whea.Format(new WheaEvent { Id = 18, Time = T0.AddMinutes(-19) }, T0));
            var huge = new WheaEvent { Id = 17, Time = T0, Message = "Component: " + new string('x', 5000) + "\u0007\n" };
            string t = Whea.Format(huge, T0);
            Assert.True(t.Length <= Whea.MaxText);
            Assert.DoesNotContain('\n', t);
            Assert.Equal(60, Whea.Component(huge.Message).Length);
            Assert.DoesNotContain('\u0007', Whea.Format(new WheaEvent { Id = 17, Time = T0, Message = "Component: PCI\u0007Express" }, T0));
            Assert.Equal(MarkerKind.Whea, Marker.KindOf(t));
        }

        [Fact]
        public void WheaInboxDropsAnEventSeenTwice()
        {
            // The watcher and the backlog read (on a worker) can both deliver an event logged at the start.
            var box = new WheaInbox();
            box.Add(new WheaEvent { Id = 19, RecordId = 500 });
            box.Add(new WheaEvent { Id = 19, RecordId = 498 });
            box.Add(new WheaEvent { Id = 19, RecordId = 500 });
            var ids = new List<long>();
            WheaEvent e;
            while (box.TryTake(out e)) ids.Add(e.RecordId);
            Assert.Equal(new long[] { 500, 498 }, ids);
            box.Add(new WheaEvent { Id = 19, RecordId = 498 });
            Assert.True(box.IsEmpty);
            Assert.Equal(0, box.TakeDropped());
            // Events without a record id are never taken for repeats.
            box.Add(new WheaEvent { Id = 19 });
            box.Add(new WheaEvent { Id = 19 });
            int n = 0;
            while (box.TryTake(out e)) n++;
            Assert.Equal(2, n);
        }

        [Fact]
        public void WheaInboxIsBoundedAndCountsWhatItDropped()
        {
            var box = new WheaInbox();
            Assert.True(box.IsEmpty);
            for (int i = 0; i < WheaInbox.Capacity + 25; i++) box.Add(new WheaEvent { Id = 19, RecordId = i });
            int n = 0;
            WheaEvent e;
            while (box.TryTake(out e)) n++;
            Assert.Equal(WheaInbox.Capacity, n);
            Assert.False(box.IsEmpty);
            Assert.Equal(25, box.TakeDropped());
            Assert.True(box.IsEmpty);
        }

        [Fact]
        public void WheaEventsGoIntoSessionCaptureAndStateAndFireTheirAlert()
        {
            var s = new CollectorSettings { PreRollSeconds = 2, PostRollSeconds = 2, MinBenchmarkSeconds = 0, FlushToDiskSeconds = 0, CaptureGames = false };
            s.Save();
            var clock = T0;
            var fake = new FakeWhea();
            var procs = new List<string>();
            var e = new CollectorEngine(_ => new SetSensors(), () => procs) { Now = () => clock, ScanSeconds = 1, OpenWhea = () => fake, RogStatePath = _rog };
            e.Start();
            Assert.Equal(0, fake.After);
            for (int i = 0; i < 12; i++)
            {
                if (i == 2) procs.Add("Cinebench");
                if (i == 5)
                {
                    // From the event log's thread.
                    var th = new System.Threading.Thread(() =>
                    {
                        fake.Found(new WheaEvent { Id = 19, RecordId = 41, Time = clock, Message = "Component: Processor Core" });
                        fake.Found(new WheaEvent { Id = 47, RecordId = 42, Time = clock, Message = "Component: Memory" });
                    });
                    th.Start();
                    th.Join();
                }
                if (i == 9) procs.Clear();
                e.Tick();
                clock = clock.AddSeconds(1);
            }
            var state = CollectorState.Load();
            Assert.Equal(42, state.WheaRecordId);
            Assert.Contains(state.Alerts, a => a.Kind == "whea" && a.Text == "whea: 19 Corrected hardware error, Processor Core");
            // The default "any hardware error" rule fires once (cooldown 60 s), not for the second event.
            Assert.Single(state.Alerts, a => a.Kind == "alert");
            string session = e.SessionPath;
            e.Stop("clean");
            Assert.True(fake.Disposed);

            var rec = RecordingReader.Load(session);
            Assert.Equal(2, rec.Markers.Count(m => m.Kind == MarkerKind.Whea));
            Assert.Single(rec.Markers, m => m.Kind == MarkerKind.Alert && m.Text.StartsWith("alert: Hardware error (WHEA): 19"));
            var cap = RecordingReader.Load(Directory.GetFiles(Paths.Captures).Single());
            Assert.Equal(2, RunSummary.Of(cap).HardwareErrors);
            Assert.Equal(1, RunSummary.Of(cap).Alerts);

            // The next start goes on after the last record written.
            var fake2 = new FakeWhea();
            var e2 = new CollectorEngine(_ => new SetSensors(), () => procs) { Now = () => clock, OpenWhea = () => fake2, RogStatePath = _rog };
            e2.Start();
            Assert.Equal(42, fake2.After);
            // Switched off in the settings: the source is closed.
            s.WatchWhea = false;
            s.Save();
            File.SetLastWriteTimeUtc(Paths.Settings, DateTime.UtcNow.AddSeconds(5));
            e2.Tick();
            Assert.True(fake2.Disposed);
            e2.Stop("clean");
        }

        [Fact]
        public void ManyWheaEventsAreSummedUp()
        {
            var rec = new Recording();
            rec.Markers.Add(new Marker { Text = "whea: 19 Corrected hardware error", Kind = MarkerKind.Whea });
            rec.Markers.Add(new Marker { Text = "whea: 12 more hardware errors not listed (too many at once)", Kind = MarkerKind.Whea });
            rec.Markers.Add(new Marker { Text = "alert: CPU temperature above 95 °C", Kind = MarkerKind.Alert });
            Assert.Equal(13, RunSummary.Count(rec, MarkerKind.Whea));
            Assert.Equal(1, RunSummary.Count(rec, MarkerKind.Alert));
            Assert.Equal("13 hardware errors", RunSummary.ErrorsText(13));
            Assert.Equal("1 hardware error", RunSummary.ErrorsText(1));
            Assert.Equal("", RunSummary.ErrorsText(0));
        }

        [Fact]
        public void NotificationsShowEachNoticeOnce()
        {
            var list = new List<CollectorNotice>
            {
                new CollectorNotice { Time = T0, Kind = "alert", Text = "alert: old" },
                new CollectorNotice { Time = T0.AddSeconds(20), Kind = "whea", Text = "whea: 19 Corrected hardware error" },
                new CollectorNotice { Time = T0.AddSeconds(10), Kind = "alert", Text = "alert: CPU temperature above 95 °C for 10 s (97 °C)" },
            };
            var fresh = CollectorNotice.Newer(list, T0);
            Assert.Equal(2, fresh.Count);
            Assert.Equal("alert", fresh[0].Kind);
            string title, text;
            bool error;
            CollectorNotice.Balloon(fresh, out title, out text, out error);
            Assert.Equal("1 hardware error, 1 alert", title);
            Assert.Equal("Latest: 19 Corrected hardware error", text);
            Assert.True(error);
            CollectorNotice.Balloon(fresh.Take(1).ToList(), out title, out text, out error);
            Assert.Equal("MetricLens alert", title);
            Assert.Equal("CPU temperature above 95 °C for 10 s (97 °C)", text);
            Assert.False(error);
            Assert.Empty(CollectorNotice.Newer(list, T0.AddSeconds(20)));
            Assert.Empty(CollectorNotice.Newer(null, T0));
        }

        // ---------- alerts ----------

        static List<SensorInfo> Cols() { return new SetSensors().All; }

        [Fact]
        public void ShortcutsFindOneSensorPerDevice()
        {
            var cols = Cols();
            Assert.Equal(new[] { 0 }, AlertTargets.Columns(AlertTargets.CpuTemp, cols));
            Assert.Equal(new[] { 2 }, AlertTargets.Columns(AlertTargets.GpuTemp, cols));
            Assert.Equal(new[] { 3 }, AlertTargets.Columns(AlertTargets.GpuHotSpot, cols));
            Assert.Equal(new[] { 1 }, AlertTargets.Columns("/AMDCPU/0/temperature/3", cols));
            Assert.Empty(AlertTargets.Columns(AlertTargets.CpuPower, cols));
            Assert.Empty(AlertTargets.Columns("/nothing", cols));
        }

        [Fact]
        public void AlertFiresAfterItsDurationThenWaitsForItsCooldown()
        {
            var ev = new AlertEvaluator();
            ev.Bind(new List<AlertRule> { new AlertRule(AlertTargets.CpuTemp, false, 95, 10) { CooldownSeconds = 60 } }, Cols());
            var row = new float[5];
            var fired = new List<int>();
            for (int t = 0; t <= 200; t++)
            {
                row[0] = t >= 20 && t < 150 ? 97 : 80;
                if (ev.Evaluate(row, T0.AddSeconds(t)) > 0) { fired.Add(t); Assert.StartsWith("alert: CPU temperature above 95 °C for 10 s (97 °C)", ev.Text(ev.Fired(0))); }
            }
            // Held from 20: fires at 30, then again after the 60 s cooldown while it still holds; stops when it ends.
            Assert.Equal(new[] { 30, 90 }, fired);
        }

        [Fact]
        public void AConditionThatBreaksOrHasNoValueStartsTheDurationAgain()
        {
            var ev = new AlertEvaluator();
            ev.Bind(new List<AlertRule> { new AlertRule(AlertTargets.CpuTemp, false, 95, 5) }, Cols());
            var row = new float[5];
            var fired = new List<int>();
            for (int t = 0; t < 40; t++)
            {
                // Above from 0, a gap (NaN) at 4, a dip at 12, then above for good.
                row[0] = t == 4 ? float.NaN : t == 12 ? 90 : 99;
                if (ev.Evaluate(row, T0.AddSeconds(t)) > 0) fired.Add(t);
            }
            // After the gap: 5..10 → fires at 10; the dip at 12 resets, but the cooldown (300 s) holds it back.
            Assert.Equal(new[] { 10 }, fired);
        }

        [Fact]
        public void BelowRulesUseTheLowestValueAndUnknownSensorsAreSkipped()
        {
            var ev = new AlertEvaluator();
            ev.Bind(new List<AlertRule>
            {
                new AlertRule("/gpu-nvidia/0/load/0", true, 10, 0),
                new AlertRule(AlertTargets.CpuPower, false, 100, 0),
                new AlertRule(AlertTargets.GpuTemp, false, 10, 0, false)
            }, Cols());
            Assert.Equal(1, ev.Count);
            Assert.Single(ev.Unbound);
            var row = new float[] { 50, 50, 50, 50, 5 };
            Assert.Equal(1, ev.Evaluate(row, T0));
            Assert.Equal("alert: RTX 4070 GPU Core below 10 % (5 %)", ev.Text(ev.Fired(0)));
        }

        [Fact]
        public void EvaluatingDoesNotAllocate()
        {
            var ev = new AlertEvaluator();
            ev.Bind(CollectorSettings.DefaultAlerts().Concat(new[] { new AlertRule(AlertTargets.GpuTemp, true, 30, 3) }).ToList(), Cols());
            var row = new float[] { 60, 55, 70, 80, 99 };
            ev.Evaluate(row, T0);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int t = 1; t < 1000; t++) ev.Evaluate(row, T0.AddSeconds(t));
            Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
        }

        [Fact]
        public void EngineWritesAlertEventsAndListsThem()
        {
            var s = new CollectorSettings { FlushToDiskSeconds = 0, CaptureGames = false };
            s.Alerts = new List<AlertRule> { new AlertRule(AlertTargets.CpuTemp, false, 95, 3) { CooldownSeconds = 600 } };
            s.Save();
            var clock = T0;
            var sensors = new SetSensors();
            var e = new CollectorEngine(_ => sensors, () => new List<string>()) { Now = () => clock, RogStatePath = _rog };
            e.Start();
            for (int i = 0; i < 20; i++)
            {
                sensors.CpuTemp = i >= 5 ? 98 : 60;
                e.Tick();
                clock = clock.AddSeconds(1);
            }
            var st = CollectorState.Load();
            var alert = st.Alerts.Single();
            Assert.Equal("alert", alert.Kind);
            Assert.Equal(T0.AddSeconds(8), alert.Time);
            string session = e.SessionPath;
            e.Stop("clean");
            var m = RecordingReader.Load(session).Markers.Single(x => x.Kind == MarkerKind.Alert);
            Assert.Equal("alert: CPU temperature above 95 °C for 3 s (98 °C)", m.Text);
        }

        // ---------- games ----------

        static CollectorSettings GameSettings()
        {
            return new CollectorSettings { CaptureGames = true, GameGpuLoad = 60, GameSeconds = 10 }.Normalize();
        }

        [Fact]
        public void GameFoldersNameTheGame()
        {
            var f = CollectorSettings.DefaultGameFolders();
            string g;
            Assert.True(GameWatcher.InGameFolder(@"D:\SteamLibrary\steamapps\common\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe", f, out g));
            Assert.Equal("Cyberpunk 2077", g);
            Assert.True(GameWatcher.InGameFolder(@"C:\Program Files\Epic Games\Fortnite\FortniteGame\Binaries\Win64\FortniteClient-Win64-Shipping.exe", f, out g));
            Assert.Equal("Fortnite", g);
            // \WindowsApps\ is not a default game folder (every Store app is there), but can be added.
            Assert.DoesNotContain(f, x => x.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.False(GameWatcher.InGameFolder(@"C:\Program Files\WindowsApps\Microsoft.Windows.Photos_1.0.0.0_x64__8wekyb3d8bbwe\Photos.exe", f, out g));
            Assert.True(GameWatcher.InGameFolder(@"C:\Program Files\WindowsApps\Microsoft.SunriseBaseGame_1.0.0.0_x64__8wekyb3d8bbwe\ForzaHorizon5.exe", new[] { @"\WindowsApps\" }, out g));
            Assert.Equal("Microsoft.SunriseBaseGame", g);
            Assert.True(GameWatcher.InGameFolder("C:/XboxGames/Starfield/Content/Starfield.exe", f, out g));
            Assert.Equal("Starfield", g);
            Assert.False(GameWatcher.InGameFolder(@"C:\Windows\System32\dwm.exe", f, out g));
            Assert.False(GameWatcher.InGameFolder("", f, out g));
            // A full folder only from the start of the path.
            Assert.True(GameWatcher.InGameFolder(@"E:\Games\Elden Ring\eldenring.exe", new[] { @"E:\Games" }, out g));
            Assert.Equal("Elden Ring", g);
            Assert.False(GameWatcher.InGameFolder(@"C:\Backup\E:\Games\x\y.exe", new[] { @"E:\Games" }, out g));

            var ignore = CollectorSettings.DefaultGameIgnore();
            Assert.True(GameWatcher.Ignored("UnityCrashHandler64.exe", ignore));
            Assert.True(GameWatcher.Ignored("EpicGamesLauncher", ignore));
            Assert.True(GameWatcher.Ignored("EasyAntiCheat_EOS", ignore));
            Assert.False(GameWatcher.Ignored("Cyberpunk2077", ignore));
            foreach (var bg in new[] { "EABackgroundService", "EAConnect_microsoft", "Link2EA", "EpicOnlineServicesUserHelper", "RockstarService", "UplayWebCore", "steam" })
                Assert.True(GameWatcher.Ignored(bg + ".exe", ignore), bg);
            Assert.False(GameWatcher.Ignored("Spaceflight Simulator", ignore));
        }

        [Fact]
        public void GameRulesMatchAtOnceAndEndWithTheProcess()
        {
            var s = GameSettings();
            s.Games.Add(new BenchmarkRule("Minecraft", "javaw", "Minecraft*"));
            var w = new GameWatcher();
            var procs = new List<ProcInfo> { new ProcInfo("explorer", @"C:\Windows\explorer.exe"), new ProcInfo("javaw", @"C:\Java\bin\javaw.exe") };
            var ch = w.Scan(s, procs, float.NaN, T0);
            Assert.True(ch.Started);
            Assert.Equal("Minecraft", ch.Name);
            Assert.Equal("javaw", ch.Process);
            Assert.Null(w.Scan(s, procs, 0, T0.AddSeconds(2)));
            procs.RemoveAt(1);
            ch = w.Scan(s, procs, 0, T0.AddSeconds(4));
            Assert.False(ch.Started);
            Assert.Equal("Minecraft", ch.Name);
            Assert.Null(w.Running);
        }

        [Fact]
        public void ABackgroundProcessInAGameFolderIsNotAGameWhenSomethingElseLoadsTheGpu()
        {
            var s = GameSettings();
            var w = new GameWatcher();
            // A launcher's helper that is not on the ignore list runs all day from a game folder.
            var bg = new ProcInfo("EAProxyHost", @"C:\Program Files\Electronic Arts\EA Desktop\EAProxyHost.exe");
            Assert.False(GameWatcher.Ignored(bg.Name, s.GameIgnore));
            var procs = new List<ProcInfo> { bg, new ProcInfo("explorer", @"C:\Windows\explorer.exe") };
            Assert.Null(w.Scan(s, procs, 0, T0));
            // Hours later something unrelated (a video render, a benchmark not listed) loads the GPU for a long time.
            for (int t = 0; t < 1800; t += 2) Assert.Null(w.Scan(s, procs, 95, T0.AddHours(3).AddSeconds(t)));
            Assert.Null(w.Running);
            // Then a game starts from a game folder: it is the game, not the helper listed before it.
            var game = new ProcInfo("eldenring", @"D:\SteamLibrary\steamapps\common\ELDEN RING\Game\eldenring.exe");
            procs.Add(game);
            var at = T0.AddHours(4);
            BenchmarkChange start = null;
            for (int t = 0; t <= 30 && start == null; t += 2) start = w.Scan(s, procs, 95, at.AddSeconds(t));
            Assert.NotNull(start);
            Assert.Equal("eldenring", start.Process);
        }

        [Fact]
        public void AGameFoundByItsFolderEndsWhenTheGpuIdles()
        {
            var s = GameSettings();
            s.GameIdleSeconds = 60;
            var w = new GameWatcher();
            var game = new ProcInfo("eldenring", @"D:\SteamLibrary\steamapps\common\ELDEN RING\Game\eldenring.exe");
            Assert.Null(w.Scan(s, new List<ProcInfo>(), 0, T0));
            var procs = new List<ProcInfo> { game };
            BenchmarkChange start = null;
            int t = 2;
            for (; t <= 40 && start == null; t += 2) start = w.Scan(s, procs, 90, T0.AddSeconds(t));
            Assert.NotNull(start);
            // A short dip (a loading screen) does not end it; idling for GameIdleSeconds does, though the game still runs.
            Assert.Null(w.Scan(s, procs, 10, T0.AddSeconds(100)));
            Assert.Null(w.Scan(s, procs, 90, T0.AddSeconds(130)));
            Assert.Null(w.Scan(s, procs, 10, T0.AddSeconds(140)));
            Assert.Null(w.Scan(s, procs, float.NaN, T0.AddSeconds(170)));
            var end = w.Scan(s, procs, 10, T0.AddSeconds(200));
            Assert.NotNull(end);
            Assert.False(end.Started);
            Assert.Null(w.Running);
            // Played again later: found again, though its process started long before.
            BenchmarkChange again = null;
            for (t = 0; t <= 30 && again == null; t += 2) again = w.Scan(s, procs, 90, T0.AddHours(2).AddSeconds(t));
            Assert.NotNull(again);
            Assert.True(again.Started);
            // A game named in the settings keeps its capture while it runs, idle or not.
            s.Games.Add(new BenchmarkRule("Elden Ring", "eldenring"));
            var w2 = new GameWatcher();
            Assert.True(w2.Scan(s, procs, 90, T0).Started);
            for (int i = 1; i < 100; i++) Assert.Null(w2.Scan(s, procs, 0, T0.AddSeconds(i * 10)));
            Assert.Equal("Elden Ring", w2.Running);
        }

        [Fact]
        public void AProcessFromAGameFolderIsAGameOnlyWhileTheGpuWorksLongEnough()
        {
            var s = GameSettings();
            var w = new GameWatcher();
            var game = new ProcInfo("eldenring", @"D:\SteamLibrary\steamapps\common\ELDEN RING\Game\eldenring.exe");
            var launcher = new ProcInfo("start_protected_game", @"D:\SteamLibrary\steamapps\common\ELDEN RING\Game\start_protected_game.exe");
            var bench = new ProcInfo("3DMarkTimeSpy", @"D:\SteamLibrary\steamapps\common\3DMark\bin\x64\3DMarkTimeSpy.exe");
            s.GameIgnore.Add("start_protected_game");
            // Benchmarks are captured as benchmarks, never as games; the launcher is ignored.
            for (int t = 0; t < 30; t += 2) Assert.Null(w.Scan(s, new List<ProcInfo> { bench, launcher }, 99, T0.AddSeconds(t)));
            var procs = new List<ProcInfo> { launcher, game };
            BenchmarkChange start = null;
            int at = -1;
            for (int t = 0; t <= 40; t += 2)
            {
                // Low load at 6 s starts the time again; without GPU sensors (NaN) it never counts.
                float load = t == 6 ? 30 : t == 8 ? float.NaN : 90;
                var ch = w.Scan(s, procs, load, T0.AddSeconds(t));
                if (ch != null && start == null) { start = ch; at = t; }
            }
            Assert.NotNull(start);
            Assert.Equal(20, at);
            Assert.Equal("ELDEN RING", start.Name);
            Assert.Equal("eldenring", start.Process);
            // Off in the settings while it runs: it ends.
            s.CaptureGames = false;
            var end = w.Scan(s, procs, 90, T0.AddSeconds(50));
            Assert.False(end.Started);
            Assert.Null(w.Scan(s, procs, 90, T0.AddSeconds(52)));
        }

        [Fact]
        public void EngineCapturesAGameWithItsSourceAndRogControlSettings()
        {
            var s = new CollectorSettings { PreRollSeconds = 2, PostRollSeconds = 2, MinBenchmarkSeconds = 0, FlushToDiskSeconds = 0, GameSeconds = 4, GameGpuLoad = 50 };
            s.Save();
            var clock = T0;
            Directory.CreateDirectory(Path.GetDirectoryName(_rog));
            File.WriteAllText(_rog, "{ \"version\": 1, \"updated\": \"" + T0.ToUniversalTime().ToString("o") + "\", \"profile\": \"Performance\", \"powerMode\": \"Turbo\", \"curveOptimizer\": [-20, -20, -15, -15], \"secret\": \"x\" }");
            var sensors = new SetSensors();
            var procs = new List<ProcInfo> { new ProcInfo("explorer", @"C:\Windows\explorer.exe") };
            var e = new CollectorEngine(_ => sensors, () => new List<string>()) { Now = () => clock, ScanSeconds = 1, RogStatePath = _rog, ProcessList = () => procs };
            e.Start();
            for (int i = 0; i < 30; i++)
            {
                if (i == 3) procs.Add(new ProcInfo("Cyberpunk2077", @"D:\Steam\steamapps\common\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe"));
                if (i == 20) procs.RemoveAt(1);
                sensors.GpuLoad = i >= 3 ? 97 : 2;
                e.Tick();
                if (i == 12) Assert.Equal("Cyberpunk 2077", CollectorState.Load().Game);
                clock = clock.AddSeconds(1);
            }
            e.Stop("clean");
            var cap = RecordingReader.Load(Directory.GetFiles(Paths.Captures).Single());
            Assert.Equal("Cyberpunk 2077", cap.Benchmark);
            Assert.Equal("game", cap.Meta["source"]);
            Assert.Equal("Performance", cap.Meta["rog.profile"]);
            Assert.Equal("Turbo", cap.Meta["rog.powerMode"]);
            Assert.False(cap.Meta.ContainsKey("rog.secret"));
            Assert.Contains(cap.Markers, m => m.Text == "start: Cyberpunk 2077 (Cyberpunk2077)");
            Assert.Contains(cap.Markers, m => m.Text == "end: Cyberpunk 2077");
            var sum = RunSummary.Of(cap);
            Assert.Contains(new KeyValuePair<string, string>("CO", "-20 -20 -15 -15"), sum.RogControl);
            Assert.Equal("Profile Performance  ·  Power Turbo  ·  CO -20 -20 -15 -15", RogControlState.Line(cap.Meta));
        }

        // ---------- RogControl ----------

        static byte[] J(string s) { return Encoding.UTF8.GetBytes(s); }
        static readonly DateTime NowUtc = new DateTime(2026, 12, 17, 19, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void RogControlStateIsParsedWithLimits()
        {
            string why;
            var m = RogControlState.Parse(J("{\"updated\":\"2026-12-17T18:55:00Z\",\"Profile\":\"Silent\",\"fanMode\":\"Quiet, low\",\"curveOptimizer\":[-15,-15,-15],\"cpuBoost\":false,\"cpuPowerLimitW\":45.5,\"gpuMode\":{\"x\":1}}"), NowUtc, out why);
            Assert.Equal("", why);
            var d = m.ToDictionary(x => x.Key, x => x.Value);
            Assert.Equal("Silent", d["rog.profile"]);
            // Commas would split the cell: replaced.
            Assert.Equal("Quiet  low", d["rog.fanMode"]);
            Assert.Equal("-15", d["rog.curveOptimizer"]);
            Assert.Equal("off", d["rog.cpuBoost"]);
            Assert.Equal("45.5", d["rog.cpuPowerLimitW"]);
            Assert.False(d.ContainsKey("rog.gpuMode"));
            // In Fields order.
            Assert.Equal("rog.profile", m[0].Key);

            var lng = RogControlState.Parse(J("{\"updated\":\"2026-12-17T19:00:00+00:00\",\"profile\":\"" + new string('a', 500) + "\",\"curveOptimizer\":[" + string.Join(",", Enumerable.Range(0, 200)) + "]}"), NowUtc, out why);
            Assert.All(lng, kv => Assert.True(kv.Value.Length <= RogControlState.MaxValue));

            Assert.Empty(RogControlState.Parse(J("not json"), NowUtc, out why));
            Assert.StartsWith("it is not valid JSON", why);
            Assert.Empty(RogControlState.Parse(J("[1,2]"), NowUtc, out why));
            Assert.Empty(RogControlState.Parse(J("{\"profile\":\"Silent\"}"), NowUtc, out why));
            Assert.Contains("updated", why);
            Assert.Empty(RogControlState.Parse(J("{\"updated\":\"2026-12-17T18:40:00Z\",\"profile\":\"Silent\"}"), NowUtc, out why));
            Assert.StartsWith("it is stale", why);
            Assert.Empty(RogControlState.Parse(J("{\"updated\":\"2026-12-17T20:00:00Z\",\"profile\":\"Silent\"}"), NowUtc, out why));
            Assert.Contains("future", why);
            Assert.Empty(RogControlState.Parse(J("{\"updated\":\"2026-12-17T19:00:00Z\",\"a\":{\"b\":{\"c\":{\"d\":{\"e\":1}}}}}"), NowUtc, out why));
            Assert.Empty(RogControlState.Parse(J("{\"updated\":\"2026-12-17T19:00:00Z\",\"other\":1}"), NowUtc, out why));
            Assert.Equal("it names no known setting", why);
        }

        [Fact]
        public void RogControlFilesThatAreMissingOversizedOrLinksAreRefused()
        {
            string why;
            Assert.Empty(RogControlState.Read(_rog, NowUtc, out why));
            Assert.Equal("", why);
            Directory.CreateDirectory(Path.GetDirectoryName(_rog));
            string good = "{\"updated\":\"2026-12-17T19:00:00Z\",\"profile\":\"Silent\"}";
            File.WriteAllText(_rog, good);
            Assert.Single(RogControlState.Read(_rog, NowUtc, out why));

            File.WriteAllText(_rog, "{\"updated\":\"2026-12-17T19:00:00Z\",\"profile\":\"Silent\",\"pad\":\"" + new string(' ', 70 * 1024) + "\"}");
            Assert.Empty(RogControlState.Read(_rog, NowUtc, out why));
            Assert.Contains("larger", why);

            // A link to another file is not followed.
            string target = Path.Combine(_dir, "elsewhere.json");
            File.WriteAllText(target, good);
            File.Delete(_rog);
            try { File.CreateSymbolicLink(_rog, target); }
            catch (Exception) { return; }
            Assert.Empty(RogControlState.Read(_rog, NowUtc, out why));
            Assert.Contains("link", why);
            // A folder that is a link is refused too.
            File.Delete(_rog);
            string realDir = Path.Combine(_dir, "realrog");
            Directory.CreateDirectory(realDir);
            File.WriteAllText(Path.Combine(realDir, "state.json"), good);
            string linkDir = Path.Combine(_dir, "linkrog");
            Directory.CreateSymbolicLink(linkDir, realDir);
            Assert.Empty(RogControlState.Read(Path.Combine(linkDir, "state.json"), NowUtc, out why));
            Assert.Contains("link", why);
        }

        [Fact]
        public void RogControlValuesAreShownWithoutTheFormulaGuard()
        {
            var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "rog.curveOptimizer", "'-20" }, { "rog.gpuPowerLimitW", "80" }, { "rog.profile", "Turbo" } };
            Assert.Equal("Profile Turbo  ·  CO -20  ·  GPU limit 80 W", RogControlState.Line(meta));
            Assert.Equal("", RogControlState.Line(new Dictionary<string, string>()));
        }

        // ---------- settings ----------

        [Fact]
        public void NewSettingsRoundTrip()
        {
            var s = new CollectorSettings { WatchWhea = false, CaptureGames = false, GameGpuLoad = 75, GameSeconds = 90, ReadRogControl = false };
            s.Alerts = new List<AlertRule> { new AlertRule("/amdcpu/0/temperature/2", true, 20.5, 7, false) { CooldownSeconds = 33, Name = "Cold" } };
            s.Games = new List<BenchmarkRule> { new BenchmarkRule("Minecraft", "javaw") };
            s.GameFolders = new List<string> { @"E:\Games\" };
            s.GameIgnore = new List<string> { "launcher*" };
            s.Save();
            var l = CollectorSettings.Load();
            Assert.False(l.WatchWhea);
            Assert.False(l.CaptureGames);
            Assert.False(l.ReadRogControl);
            Assert.Equal(75, l.GameGpuLoad);
            Assert.Equal(90, l.GameSeconds);
            var a = l.Alerts.Single();
            Assert.Equal("/amdcpu/0/temperature/2", a.Sensor);
            Assert.True(a.Below);
            Assert.Equal(20.5, a.Threshold);
            Assert.Equal(7, a.Seconds);
            Assert.Equal(33, a.CooldownSeconds);
            Assert.False(a.Enabled);
            Assert.Equal("Cold", a.Describe());
            Assert.Equal("javaw", l.Games.Single().Processes.Single());
            Assert.Equal(@"E:\Games\", l.GameFolders.Single());
            Assert.Equal("launcher*", l.GameIgnore.Single());
        }

        [Fact]
        public void OldSettingsFilesLoadWithTheNewDefaults()
        {
            // settings.json as 0.0.x wrote it.
            File.WriteAllText(Paths.Settings, "{ \"Version\": 1, \"IntervalMs\": 500, \"AutoCapture\": true, \"Benchmarks\": [ { \"Name\": \"3DMark\", \"Processes\": [\"3DMark*\"], \"Enabled\": true } ], \"KeepSessionsDays\": 30 }");
            var l = CollectorSettings.Load();
            Assert.Equal(500, l.IntervalMs);
            Assert.True(l.WatchWhea);
            Assert.True(l.CaptureGames);
            Assert.True(l.ReadRogControl);
            Assert.Equal(CollectorSettings.DefaultAlerts().Count, l.Alerts.Count);
            Assert.Contains(l.Alerts, a => a.IsWhea && a.Enabled);
            Assert.Equal(CollectorSettings.DefaultGameFolders(), l.GameFolders);
            Assert.Empty(l.Games);

            // Nulls and nonsense from a hand-edited file are repaired.
            File.WriteAllText(Paths.Settings, "{ \"Alerts\": null, \"GameFolders\": null, \"Games\": null, \"GameIgnore\": null, \"GameGpuLoad\": 500, \"GameSeconds\": -4 }");
            l = CollectorSettings.Load();
            Assert.Equal(CollectorSettings.DefaultAlerts().Count, l.Alerts.Count);
            Assert.NotEmpty(l.GameFolders);
            Assert.NotNull(l.Games);
            Assert.NotEmpty(l.GameIgnore);
            Assert.Equal(100, l.GameGpuLoad);
            Assert.Equal(0, l.GameSeconds);
            File.WriteAllText(Paths.Settings, "{ \"Alerts\": [ null, { \"Sensor\": null, \"Seconds\": -1 } ] }");
            l = CollectorSettings.Load();
            Assert.Equal(AlertTargets.CpuTemp, l.Alerts.Single().Sensor);
            Assert.Equal(0, l.Alerts.Single().Seconds);

            // An old state.json (no alerts) loads too.
            File.WriteAllText(Paths.State, "{ \"Running\": true, \"Version\": \"0.0.3\" }");
            var st = CollectorState.Load();
            Assert.Empty(st.Alerts);
            Assert.Equal(0, st.WheaRecordId);
        }
    }
}
