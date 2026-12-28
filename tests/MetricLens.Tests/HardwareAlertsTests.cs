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
            return new CollectorSettings { CaptureGames = true, GameSeconds = 10 }.Normalize();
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
            var ch = w.Scan(s, procs, T0);
            Assert.True(ch.Started);
            Assert.Equal("Minecraft", ch.Name);
            Assert.Equal("javaw", ch.Process);
            Assert.Null(w.Scan(s, procs, T0.AddSeconds(2)));
            procs.RemoveAt(1);
            ch = w.Scan(s, procs, T0.AddSeconds(4));
            Assert.False(ch.Started);
            Assert.Equal("Minecraft", ch.Name);
            Assert.Null(w.Running);
        }

        static readonly ProcInfo Explorer = new ProcInfo("explorer", @"C:\Windows\explorer.exe", 3, 1);

        // Scans every 2 s from one time to another; the first change, or null.
        static BenchmarkChange Run(GameWatcher w, CollectorSettings s, IList<ProcInfo> procs, int from, int to)
        {
            for (int t = from; t <= to; t += 2)
            {
                var ch = w.Scan(s, procs, T0.AddSeconds(t));
                if (ch != null) return ch;
            }
            return null;
        }

        [Theory]
        [InlineData(@"D:\SteamLibrary\steamapps\common\Stardew Valley\Stardew Valley.exe", "Stardew Valley")]
        [InlineData(@"C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\games\Trackmania\Trackmania.exe", "Trackmania")]
        [InlineData(@"C:\Program Files (x86)\Origin Games\Peggle\Peggle.exe", "Peggle")]
        [InlineData(@"C:\Battlestate Games\EFT\EscapeFromTarkov.exe", "EFT")]
        [InlineData(@"E:\Escape from Tarkov\EscapeFromTarkov.exe", "Escape from Tarkov")]
        [InlineData(@"C:\Program Files (x86)\Hearthstone\Hearthstone.exe", "Hearthstone")]
        [InlineData(@"C:\Program Files (x86)\World of Warcraft\_retail_\Wow.exe", "World of Warcraft")]
        public void ALightGameFromAGameFolderCountsAsSoonAsItDraws(string path, string name)
        {
            var s = GameSettings();
            var w = new GameWatcher();
            var game = new ProcInfo("game", path);
            var procs = new List<ProcInfo> { Explorer, game };
            // Its use is not known yet, then it draws a little.
            Assert.Null(Run(w, s, procs, 0, 20));
            game.Gpu = 2;
            game.Cpu = 1;
            var ch = w.Scan(s, procs, T0.AddSeconds(22));
            Assert.True(ch.Started);
            Assert.Equal(name, ch.Name);
            Assert.False(ch.NewlyFound);
            Assert.Null(Run(w, s, procs, 24, 600));
            procs.Remove(game);
            Assert.False(w.Scan(s, procs, T0.AddSeconds(602)).Started);
        }

        [Fact]
        public void ALaunchersServiceThatDrawsNothingIsNotAGame()
        {
            var s = GameSettings();
            var w = new GameWatcher();
            var bg = new ProcInfo("EAProxyHost", @"C:\Program Files\Electronic Arts\EA Desktop\EAProxyHost.exe", 0, 2);
            Assert.False(GameWatcher.Ignored(bg.Name, s.GameIgnore));
            var procs = new List<ProcInfo> { bg, Explorer };
            Assert.Null(Run(w, s, procs, 0, 3600));
            procs.Add(new ProcInfo("eldenring", @"D:\SteamLibrary\steamapps\common\ELDEN RING\Game\eldenring.exe", 95, 10));
            Assert.Equal("ELDEN RING", w.Scan(s, procs, T0.AddSeconds(3602)).Name);
        }

        [Fact]
        public void WithoutGpuCountersTheProcessorTellsWhetherAGameWorks()
        {
            var s = GameSettings();
            var w = new GameWatcher();
            var game = new ProcInfo("game", @"D:\Steam\steamapps\common\Celeste\Celeste.exe", float.NaN, 0.1f);
            var procs = new List<ProcInfo> { game };
            Assert.Null(Run(w, s, procs, 0, 30));
            game.Cpu = 3;
            Assert.Equal("Celeste", w.Scan(s, procs, T0.AddSeconds(32)).Name);
        }

        [Fact]
        public void AGameThatDrawsNothingEndsAndIsFoundAgain()
        {
            var s = GameSettings();
            s.GameIdleSeconds = 60;
            var w = new GameWatcher();
            var game = new ProcInfo("eldenring", @"D:\SteamLibrary\steamapps\common\ELDEN RING\Game\eldenring.exe", 90, 10);
            var procs = new List<ProcInfo> { game };
            Assert.True(w.Scan(s, procs, T0).Started);
            // A light menu does not end it, nor does a short pause or a reading that is missing.
            game.Gpu = 1;
            Assert.Null(Run(w, s, procs, 2, 300));
            game.Gpu = 0;
            Assert.Null(Run(w, s, procs, 302, 340));
            game.Gpu = game.Cpu = float.NaN;
            Assert.Null(Run(w, s, procs, 342, 500));
            game.Gpu = game.Cpu = 0;
            var end = Run(w, s, procs, 502, 600);
            Assert.False(end.Started);
            Assert.Null(w.Running);
            game.Gpu = 5;
            Assert.True(Run(w, s, procs, 602, 610).Started);
            // Off in the settings while it runs: it ends.
            s.CaptureGames = false;
            Assert.False(w.Scan(s, procs, T0.AddSeconds(612)).Started);
            Assert.Null(w.Scan(s, procs, T0.AddSeconds(614)));
        }

        [Theory]
        [InlineData(45, 5, true)]
        [InlineData(5, 30, true)]
        [InlineData(30, 20, false)]
        // Hard work without drawing is not a game: compilers, archivers.
        [InlineData(0, 90, false)]
        public void AProgramAnywhereCountsByItsOwnLoadAndIsRemembered(float gpu, float cpu, bool counts)
        {
            var s = GameSettings();
            s.GameSeconds = 60;
            var w = new GameWatcher();
            var p = new ProcInfo("factorio", @"E:\Hry\Factorio\bin\x64\factorio.exe", gpu, cpu);
            var procs = new List<ProcInfo> { Explorer, p };
            Assert.Null(Run(w, s, procs, 0, 50));
            var ch = Run(w, s, procs, 52, 300);
            Assert.Equal(counts, ch != null);
            Assert.Equal(counts ? 1 : 0, w.Found.Games.Count);
            if (!counts) return;
            Assert.Equal("Factorio", ch.Name);
            Assert.True(ch.NewlyFound);
            w.Found.Save();
            // Next time at once, light or not, unless it is on the list of programs that are not games.
            p.Gpu = 2;
            p.Cpu = 1;
            ch = new GameWatcher { Found = FoundGames.Load() }.Scan(s, procs, T0);
            Assert.Equal("Factorio", ch.Name);
            Assert.False(ch.NewlyFound);
            s.GameIgnore.Add("factorio");
            Assert.Null(Run(new GameWatcher { Found = FoundGames.Load() }, s, procs, 0, 100));
        }

        [Fact]
        public void AShortLoadAndProgramsThatAreNotGamesDoNotCount()
        {
            var s = GameSettings();
            s.GameSeconds = 60;
            var p = new ProcInfo("viewer", @"E:\Tools\Viewer\viewer.exe", 90, 10);
            var w = new GameWatcher();
            Assert.Null(Run(w, s, new List<ProcInfo> { p }, 0, 30));
            p.Gpu = 1;
            Assert.Null(Run(w, s, new List<ProcInfo> { p }, 32, 300));

            s.Games.Add(new BenchmarkRule("Off", "offgame") { Enabled = false });
            foreach (var no in new[]
            {
                new ProcInfo("chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe", 80, 40),
                new ProcInfo("blender", @"C:\Program Files\Blender Foundation\Blender 4.2\blender.exe", 80, 40),
                new ProcInfo("dwm", @"C:\Windows\System32\dwm.exe", 80, 40),
                new ProcInfo("offgame", @"D:\Hry\Off\offgame.exe", 80, 40),
                new ProcInfo("aida64", @"C:\Program Files\AIDA64\aida64.exe", 80, 40),
                new ProcInfo("nopath", "", 80, 40),
            }) Assert.Null(Run(new GameWatcher(), s, new List<ProcInfo> { no }, 0, 200));
            // Beside a benchmark, and with the option off.
            p.Gpu = 90;
            Assert.Null(Run(new GameWatcher(), s, new List<ProcInfo> { p, new ProcInfo("3DMark", @"D:\3DMark\3DMark.exe") }, 0, 200));
            s.GameByLoad = false;
            Assert.Null(Run(new GameWatcher(), s, new List<ProcInfo> { p }, 0, 200));
        }

        [Fact]
        public void ARealGameTakesOverFromSomethingLight()
        {
            var s = GameSettings();
            var w = new GameWatcher();
            var tool = new ProcInfo("pet", @"D:\Steam\steamapps\common\Desktop Pet\pet.exe", 2, 1);
            var procs = new List<ProcInfo> { tool };
            Assert.Equal("Desktop Pet", w.Scan(s, procs, T0).Name);
            procs.Add(new ProcInfo("eldenring", @"D:\Steam\steamapps\common\ELDEN RING\Game\eldenring.exe", 90, 10));
            Assert.False(Run(w, s, procs, 2, 40).Started);
            Assert.Equal("ELDEN RING", Run(w, s, procs, 42, 44).Name);
            Assert.Null(Run(w, s, procs, 46, 300));
        }

        [Theory]
        // Heavy on the processor only, and outside every game folder: neither may wait for the light one, or take turns with it.
        [InlineData(@"D:\Steam\steamapps\common\Sim\sim.exe", 5, 35)]
        [InlineData(@"D:\Hry\Sim\sim.exe", 95, 10)]
        public void ALightProgramNeverHidesAGameThatWorksHard(string path, float gpu, float cpu)
        {
            var s = GameSettings();
            var w = new GameWatcher();
            var pet = new ProcInfo("pet", @"D:\Steam\steamapps\common\Pet\pet.exe", 8, 1);
            var procs = new List<ProcInfo> { pet, new ProcInfo("sim", path, gpu, cpu) };
            Assert.Equal("Pet", w.Scan(s, new List<ProcInfo> { pet }, T0).Name);
            Assert.False(Run(w, s, procs, 2, 30).Started);
            Assert.Equal("Sim", Run(w, s, procs, 32, 34).Name);
            Assert.Null(Run(w, s, procs, 36, 600));
            Assert.Equal("Sim", w.Running);
            // Left in the background, it gives way to the next one, and at once to a game listed by name.
            procs[1].Gpu = procs[1].Cpu = 1;
            procs.Add(new ProcInfo("next", @"D:\Steam\steamapps\common\Next\next.exe", 90, 10));
            Assert.False(Run(w, s, procs, 602, 640).Started);
            Assert.Equal("Next", Run(w, s, procs, 642, 646).Name);
            procs[2].Gpu = 2;
            Assert.Null(Run(w, s, procs, 648, 700));
            s.Games.Add(new BenchmarkRule("Named", "named"));
            procs.Add(new ProcInfo("named", ""));
            Assert.False(w.Scan(s, procs, T0.AddSeconds(702)).Started);
            Assert.Equal("Named", w.Scan(s, procs, T0.AddSeconds(704)).Name);
        }

        [Fact]
        public void WithoutGpuCountersNoUnknownProgramIsFoundByItsLoad()
        {
            var p = new ProcInfo("worker", @"D:\Build\worker.exe", float.NaN, 90);
            Assert.Null(Run(new GameWatcher(), GameSettings(), new List<ProcInfo> { p }, 0, 300));
        }

        [Fact]
        public void ARuntimeCountsInAGameFolderOnly()
        {
            var s = GameSettings();
            Assert.NotNull(Run(new GameWatcher(), s, new List<ProcInfo> { new ProcInfo("java", @"D:\Steam\steamapps\common\G\jre\bin\java.exe", 50, 5) }, 0, 100));
            Assert.Null(Run(new GameWatcher(), s, new List<ProcInfo> { new ProcInfo("java", @"D:\Java\bin\java.exe", 50, 5) }, 0, 100));
        }

        [Fact]
        public void AStoreGameIsKnownAfterItsUpdate()
        {
            var f = new FoundGames();
            f.Add(new FoundGame { Name = "Studio.Game", Process = "game", Path = @"D:\WindowsApps\Studio.Game_1.0.0.0_x64__abc\game.exe" });
            Assert.NotNull(f.ByPath(@"D:\WindowsApps\Studio.Game_1.2.0.0_x64__abc\game.exe"));
            Assert.Null(f.ByPath(@"D:\WindowsApps\Studio.Other_1.0.0.0_x64__abc\game.exe"));
        }

        [Fact]
        public void ABenchmarkBesideALightGameGetsItsOwnCapture()
        {
            new CollectorSettings { PreRollSeconds = 2, PostRollSeconds = 5, MinBenchmarkSeconds = 0, FlushToDiskSeconds = 0 }.Save();
            var clock = T0;
            var procs = new List<ProcInfo> { new ProcInfo("pet", @"D:\Steam\steamapps\common\Pet\pet.exe", 5, 1) };
            var e = new CollectorEngine(_ => new SetSensors(), () => new List<string>()) { Now = () => clock, ScanSeconds = 1, ProcessList = () => procs };
            e.Start();
            for (int i = 0; i < 50; i++)
            {
                if (i == 15) procs.Add(new ProcInfo("Cinebench", @"D:\Cinebench\Cinebench.exe", 5, 90));
                if (i == 25) procs.RemoveAt(1);
                e.Tick();
                clock = clock.AddSeconds(1);
            }
            e.Stop("clean");
            var caps = Directory.GetFiles(Paths.Captures).Select(f => RecordingReader.Load(f)).ToList();
            Assert.Equal(new[] { "Cinebench", "Pet", "Pet" }, caps.Select(c => c.Benchmark).OrderBy(x => x));
            // With the time after its end, and without the game that goes on.
            Assert.InRange(caps.Single(c => c.Benchmark == "Cinebench").Duration, 14, 22);
        }

        [Theory]
        [InlineData(@"D:\WindowsApps\Studio.Game_1.0.0.0_x64__abc\game.exe", "Studio.Game")]
        [InlineData(@"D:\Hry\Factorio\bin\x64\factorio.exe", "Factorio")]
        [InlineData(@"D:\Hry\game.exe", "game")]
        [InlineData(@"D:\game.exe", "game")]
        [InlineData(@"D:\Shooter\Binaries\Win64\Shooter-Win64-Shipping.exe", "Shooter")]
        [InlineData(@"C:\Users\Someone\game.exe", "game")]
        [InlineData(@"C:\Users\Someone\Desktop\bin\game.exe", "game")]
        public void AFoundGameIsNamedByItsFolder(string path, string name)
        {
            string file = path.Substring(path.LastIndexOf('\\') + 1);
            Assert.Equal(name, GameWatcher.NameByPath(new ProcInfo(file.Substring(0, file.Length - 4), path)));
        }

        [Theory]
        [InlineData("pid_1234_luid_0x00000000_0x0000C85A_phys_0_eng_0_engtype_3D", 1234)]
        [InlineData("pid_77_luid_0x0_0x1_phys_0_eng_4_engtype_Graphics_1", 77)]
        [InlineData("pid_1234_luid_0x0_0x1_phys_0_eng_5_engtype_Cuda", 0)]
        [InlineData("pid_1234_luid_0x0_0x1_phys_0_eng_5_engtype_VideoDecode", 0)]
        [InlineData("pid_x_engtype_3D", 0)]
        [InlineData("", 0)]
        [InlineData(null, 0)]
        public void OnlyDrawingEnginesCount(string engine, int pid) { Assert.Equal(pid, ProcessUsage.EnginePid(engine)); }

        [Fact]
        public void WindowsTellsWhatThisProcessUses()
        {
            if (!OperatingSystem.IsWindows()) return;
            var me = new[] { Environment.ProcessId };
            ProcessUsage.Read(me);
            var until = DateTime.UtcNow.AddSeconds(1);
            while (DateTime.UtcNow < until) { }
            ProcessUsage.Read(me);
            ProcUse use;
            Assert.True(ProcessUsage.Latest(me).TryGetValue(Environment.ProcessId, out use));
            Assert.InRange(use.Cpu, 0.1f, 100.5f);
        }

        [Fact]
        public void AnotherGameRightAfterOneGetsItsOwnCapture()
        {
            new CollectorSettings { PreRollSeconds = 2, PostRollSeconds = 30, MinBenchmarkSeconds = 0, FlushToDiskSeconds = 0 }.Save();
            var clock = T0;
            var procs = new List<ProcInfo> { new ProcInfo("a", @"D:\Steam\steamapps\common\First\a.exe", 5, 1) };
            var e = new CollectorEngine(_ => new SetSensors(), () => new List<string>()) { Now = () => clock, ScanSeconds = 1, ProcessList = () => procs };
            e.Start();
            for (int i = 0; i < 40; i++)
            {
                if (i == 15) procs[0] = new ProcInfo("b", @"D:\Steam\steamapps\common\Second\b.exe", 5, 1);
                e.Tick();
                clock = clock.AddSeconds(1);
            }
            e.Stop("clean");
            Assert.Equal(new[] { "First", "Second" }, Directory.GetFiles(Paths.Captures).Select(f => RecordingReader.Load(f).Benchmark).OrderBy(x => x));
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
                if (i == 3) procs.Add(new ProcInfo("Cyberpunk2077", @"D:\Steam\steamapps\common\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe", 3));
                if (i == 20) procs.RemoveAt(1);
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

            // Lists saved whole by an older version get what the defaults gained since, once; own entries stay.
            File.WriteAllText(Paths.Settings, "{ \"Version\": 1, \"GameGpuLoad\": 60, \"GameFolders\": [ \"E:\\\\Games\\\\\" ], \"GameIgnore\": [ \"mine\" ] }");
            l = CollectorSettings.Load();
            Assert.Equal(40, l.GameGpuLoad);
            Assert.Equal(@"E:\Games\", l.GameFolders[0]);
            Assert.Contains(@"\Battlestate Games\", l.GameFolders);
            Assert.Contains("mine", l.GameIgnore);
            Assert.Contains("wallpaper64", l.GameIgnore);
            l.GameIgnore.Remove("wallpaper64");
            l.Save();
            Assert.DoesNotContain("wallpaper64", CollectorSettings.Load().GameIgnore);

            // Low limits were for game folders only; now they would let every program in.
            File.WriteAllText(Paths.Settings, "{ \"Version\": 1, \"GameGpuLoad\": 15, \"GameSeconds\": 5 }");
            l = CollectorSettings.Load();
            Assert.Equal(40, l.GameGpuLoad);
            Assert.Equal(60, l.GameSeconds);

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
