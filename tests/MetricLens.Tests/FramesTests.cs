using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using MetricLens.Collector;
using MetricLens.Data;
using MetricLens.Rtss;
using MetricLens.Tools;
using Xunit;

namespace MetricLens.Tests
{
    public class FrameStatsTests
    {
        [Fact]
        public void AverageFpsIsFramesOverTime()
        {
            // 99 frames of 10 ms and one of 100 ms: 100 frames in 1.09 s.
            var ft = Enumerable.Repeat(10f, 99).Concat(new[] { 100f }).ToList();
            var s = FrameStats.Of(ft);
            Assert.Equal(100, s.Count);
            Assert.Equal(1090, s.TotalMs, 6);
            Assert.Equal(100 * 1000.0 / 1090, s.AvgFps, 6);
            // 1% of 100 frames is the one slowest frame: 100 ms = 10 FPS; 0.1% rounds up to one frame too.
            Assert.Equal(10, s.Low1, 6);
            Assert.Equal(10, s.Low01, 6);
            Assert.Equal(100, s.MaxMs, 6);
            Assert.Equal(10, s.MinMs, 6);
        }

        [Fact]
        public void LowsAverageTheSlowestShare()
        {
            // 1000 frames: 980 of 10 ms, 15 of 20 ms, 5 of 40 ms. Slowest 1% = 10 frames: 5 x 40 + 5 x 20 = 300 ms -> 33.3 FPS.
            // Slowest 0.1% = 1 frame: 40 ms -> 25 FPS.
            var ft = Enumerable.Repeat(10f, 980).Concat(Enumerable.Repeat(20f, 15)).Concat(Enumerable.Repeat(40f, 5)).ToList();
            var s = FrameStats.Of(ft);
            Assert.Equal(1000.0 * 10 / 300, s.Low1, 6);
            Assert.Equal(25, s.Low01, 6);
            Assert.Equal(1000.0 * 1000 / (9800 + 300 + 200), s.AvgFps, 6);
        }

        [Fact]
        public void PercentilesInterpolate()
        {
            var s = FrameStats.Of(new List<float> { 40, 10, 30, 20 });
            Assert.Equal(10, s.Percentile(0), 6);
            Assert.Equal(40, s.Percentile(100), 6);
            Assert.Equal(25, s.Percentile(50), 6);
            Assert.Equal(20, s.Percentile(100.0 / 3), 4);
            Assert.Equal(1000.0 / 40, s.PercentileFps(100), 6);
            Assert.Equal(new[] { 10.0, 25, 40 }, s.Curve(3));
        }

        [Fact]
        public void HistogramPutsSlowFramesInTheLastBin()
        {
            var s = FrameStats.Of(new List<float> { 1, 4, 5, 6, 9, 30 });
            Assert.Equal(new[] { 2, 3, 1 }, s.Histogram(5, 3));
            Assert.Equal(new[] { 2, 3, 0, 0, 0, 0, 1 }, s.Histogram(5, 100));
        }

        [Fact]
        public void BadFrameTimesAreLeftOut()
        {
            var s = FrameStats.Of(new List<float> { float.NaN, -1, 0, float.PositiveInfinity, 20 });
            Assert.Equal(1, s.Count);
            Assert.Equal(50, s.AvgFps, 6);
            var none = FrameStats.Of(new List<float>());
            Assert.False(none.Ok);
            Assert.True(double.IsNaN(none.AvgFps));
            Assert.True(double.IsNaN(none.Percentile(50)));
        }
    }

    public class PresentMonCsvTests
    {
        static List<PresentMonFrame> Parse(PresentMonCsv csv, string text, int maxLine = PresentMonCsv.MaxLine)
        {
            var frames = new List<PresentMonFrame>();
            var split = new LineSplitter(maxLine);
            split.Feed(Encoding.ASCII.GetBytes(text), line =>
            {
                PresentMonFrame f;
                if (csv.Line(line, out f)) frames.Add(f);
            });
            return frames;
        }

        const string V2Header = "Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,FrameType,CPUStartTime,MsBetweenSimulationStart,MsBetweenPresents,MsBetweenDisplayChange,MsInPresentAPI,MsRenderPresentLatency,MsUntilDisplayed,MsPCLatency,FrameTime,CPUBusy,CPUWait,GPULatency,GPUTime,GPUBusy,GPUWait,DisplayLatency,DisplayedTime,AnimationError,AnimationTime,MsFlipDelay,AllInputToPhotonLatency,ClickToPhotonLatency";

        [Fact]
        public void ReadsPresentMon2()
        {
            var csv = new PresentMonCsv();
            string row1 = "game.exe,1234,0x1,DXGI,0,0,1,Hardware: Independent Flip,Application,1.500,NA,16.6,16.7,0.1,1.2,20.0,NA,16.667,10,6,1,9,8,1,25.5,16.7,NA,NA,NA,41.25,38.5";
            string row2 = "game.exe,1234,0x1,DXGI,0,0,1,Hardware: Independent Flip,Application,1.517,NA,16.6,NA,0.1,1.2,NA,NA,16.9,10,6,1,9,8,1,NA,NA,NA,NA,NA,NA,NA";
            var f = Parse(csv, V2Header + "\r\n" + row1 + "\r\n" + row2 + "\r\n");
            Assert.True(csv.HasHeader);
            Assert.True(csv.IsV2);
            Assert.True(csv.HasLatency);
            Assert.Equal(2, f.Count);
            // CPUStartTime's unit is known from the second frame on.
            Assert.True(double.IsNaN(f[0].Time));
            Assert.Equal(1.517, f[1].Time, 6);
            Assert.Equal(16.667, f[0].FrameTimeMs, 6);
            Assert.Equal(25.5, f[0].LatencyMs, 6);
            Assert.Equal(16.9, f[1].FrameTimeMs, 6);
            // Not displayed: no latency.
            Assert.True(double.IsNaN(f[1].LatencyMs));
            // Input latency: AllInputToPhotonLatency is preferred over ClickToPhotonLatency; NA (no input) is NaN.
            Assert.True(csv.HasInputLatency);
            Assert.Equal(41.25, f[0].InputLatencyMs, 6);
            Assert.True(double.IsNaN(f[1].InputLatencyMs));
        }

        [Fact]
        public void ReadsInputLatencyColumnsByName()
        {
            // Only ClickToPhotonLatency, in another place; negative and far too large values are NaN.
            var csv = new PresentMonCsv();
            var f = Parse(csv, "Application,ProcessID,CPUStartTime,ClickToPhotonLatency,FrameTime,DisplayLatency\n"
                + "g.exe,1,0.5,22.5,16.6,30\n"
                + "g.exe,1,0.6,-1,16.6,30\n"
                + "g.exe,1,0.7,99999,16.6,30\n");
            Assert.True(csv.HasInputLatency);
            Assert.Equal(3, f.Count);
            Assert.Equal(22.5, f[0].InputLatencyMs, 6);
            Assert.True(double.IsNaN(f[1].InputLatencyMs));
            Assert.True(double.IsNaN(f[2].InputLatencyMs));
            Assert.Equal(30, f[2].LatencyMs, 6);
        }

        [Fact]
        public void ReadsPresentMon1()
        {
            var csv = new PresentMonCsv();
            string header = "Application,ProcessID,SwapChainAddress,Runtime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,WasBatched,DwmNotified,Dropped,TimeInSeconds,MsInPresentAPI,MsBetweenPresents,MsUntilRenderComplete,MsUntilDisplayed,MsBetweenDisplayChange";
            string rows = "game.exe,99,0x0,DXGI,1,0,0,Composed: Flip,0,0,0,0.25,0.2,8.333,5,12.5,8.4\n"
                + "game.exe,99,0x0,DXGI,1,0,0,Composed: Flip,0,0,1,0.26,0.2,8.4,5,,\n";
            var f = Parse(csv, header + "\n" + rows);
            Assert.False(csv.IsV2);
            Assert.True(csv.HasLatency);
            Assert.Equal(2, f.Count);
            Assert.Equal(0.25, f[0].Time, 6);
            Assert.Equal(8.333, f[0].FrameTimeMs, 6);
            Assert.Equal(12.5, f[0].LatencyMs, 6);
            Assert.True(double.IsNaN(f[1].LatencyMs));
            // 1.x has no input latency.
            Assert.False(csv.HasInputLatency);
            Assert.True(double.IsNaN(f[0].InputLatencyMs));
        }

        [Fact]
        public void ReadsLowerCaseNamesAndTimeInMs()
        {
            // PresentMon's older column spelling, and a time column in milliseconds.
            var csv = new PresentMonCsv();
            var f = Parse(csv, "Application,ProcessID,SwapChainAddress,Runtime,SyncInterval,PresentFlags,Dropped,TimeInMs,msInPresentAPI,msBetweenPresents,msUntilDisplayed\n"
                + "g.exe,1,0x0,DXGI,1,0,0,1500,0.1,7.5,9\n");
            Assert.Single(f);
            Assert.Equal(1.5, f[0].Time, 6);
            Assert.Equal(7.5, f[0].FrameTimeMs, 6);
            Assert.Equal(9, f[0].LatencyMs, 6);
        }

        [Fact]
        public void SkipsBadAndLongLines()
        {
            var csv = new PresentMonCsv();
            string header = "Application,TimeInSeconds,MsBetweenPresents";
            var text = new StringBuilder();
            text.Append("Started PresentMon\n");                 // noise before the header
            text.Append(header).Append('\n');
            text.Append("a.exe,1.0,10\n");
            text.Append("a.exe,1.1,abc\n");                      // not a number
            text.Append("a.exe,1.2,-5\n");                       // not positive
            text.Append("a.exe,1.3\n");                          // too short
            text.Append("a.exe,1.4,").Append('9', 10000).Append('\n'); // far too long: skipped whole
            text.Append("a.exe,1.5,20\n");
            text.Append("a.exe,1.6,30");                         // no line break yet: not read
            var f = Parse(csv, text.ToString(), 512);
            Assert.Equal(new[] { 10.0, 20.0 }, f.Select(x => x.FrameTimeMs));
            Assert.Equal(3, csv.BadLines);
            Assert.False(csv.HasLatency);
        }

        [Fact]
        public void RefusesAHeaderWithoutFrameTimes()
        {
            var csv = new PresentMonCsv();
            Assert.Empty(Parse(csv, "Application,ProcessID\na.exe,1\n"));
            Assert.False(csv.HasHeader);
            var wide = "Application," + string.Join(",", Enumerable.Range(0, 300).Select(i => "C" + i)) + ",MsBetweenPresents\n";
            Assert.Empty(Parse(csv, wide + "x\n"));
            Assert.False(csv.HasHeader);
        }

        [Fact]
        public void LineSplitterKeepsAPartLineUntilItsEnd()
        {
            var lines = new List<string>();
            var s = new LineSplitter(64);
            LineSplitter.LineHandler h = l => lines.Add(Encoding.ASCII.GetString(l));
            s.Feed(Encoding.ASCII.GetBytes("ab"), h);
            Assert.True(s.HasPart);
            s.Feed(Encoding.ASCII.GetBytes("c\r\nde\n\n"), h);
            Assert.Equal(new[] { "abc", "de", "" }, lines);
            Assert.False(s.HasPart);
        }

        [Fact]
        public void AccumulatorGivesOneRowPerPoll()
        {
            var a = new FrameAccumulator();
            a.Add(10, 20, 50);
            a.Add(20, double.NaN);
            a.Add(30, 40, double.NaN);
            var row = new float[2 + FrameSeries.Count];
            a.Take(row, 2);
            Assert.Equal(1000f * 3 / 60, row[2], 3);
            Assert.Equal(20f, row[3], 3);
            Assert.Equal(30f, row[4], 3);
            Assert.Equal(30f, row[5], 3);
            Assert.Equal(50f, row[6], 3);
            Assert.Equal(FrameSeries.Count, FrameSeries.All().Count);
            a.Take(row, 2);
            Assert.True(float.IsNaN(row[2]) && float.IsNaN(row[3]) && float.IsNaN(row[4]) && float.IsNaN(row[5]) && float.IsNaN(row[6]));
        }
    }

    public class ToolArgumentTests
    {
        [Fact]
        public void PresentMonArguments()
        {
            string sn = FrameCapture.NewSessionName();
            Assert.StartsWith(FrameCapture.SessionPrefix, sn);
            Assert.NotEqual(sn, FrameCapture.NewSessionName());
            Assert.Equal(new[] { "--process_name", "Cyberpunk2077.exe", "--output_stdout", "--no_console_stats", "--stop_existing_session", "--session_name", sn },
                FrameCapture.Arguments("Cyberpunk2077", 0, sn));
            Assert.Equal(new[] { "--process_id", "4242", "--output_stdout", "--no_console_stats", "--stop_existing_session", "--session_name", sn },
                FrameCapture.Arguments("", 4242, sn));
            Assert.Equal(new[] { "--terminate_existing_session", "--session_name", sn }, FrameCapture.TerminateArguments(sn));
            // Only our own sessions are ever ended.
            Assert.Throws<ArgumentException>(() => FrameCapture.TerminateArguments("EventLog-System"));
            Assert.Throws<ArgumentException>(() => FrameCapture.Arguments("game", 0, "MetricLens_Frames_1 --x"));
            Assert.Throws<ArgumentException>(() => FrameCapture.Arguments("a\" --output_file C:\\x", 0, sn));
        }

        [Fact]
        public void LeftSessionsAreFoundInLogmanOutput()
        {
            string text = "Data Collector Set                      Type                          Status\r\n"
                + "-------------------------------------------------------------------------------\r\n"
                + "Circular Kernel Context Logger          Trace                         Running\r\n"
                + "MetricLens_Frames_1234_2                Trace                         Running\r\n"
                + "MetricLens_Frames_x                     Trace                         Running\r\n"
                + "MetricLens_Frames_99_1\tTrace Running\r\n"
                + "PresentMon                              Trace                         Running\r\n";
            Assert.Equal(new[] { "MetricLens_Frames_1234_2", "MetricLens_Frames_99_1" }, FrameCapture.OurSessions(text));
            Assert.Empty(FrameCapture.OurSessions(null));
        }

        [Fact]
        public void ProcessNamesMustBePlain()
        {
            Assert.Equal("3DMarkTimeSpy.exe", FrameCapture.SafeProcessName("3DMarkTimeSpy"));
            Assert.Equal("Game (DX12).exe", FrameCapture.SafeProcessName(" Game (DX12).exe "));
            foreach (var bad in new[] { "", "  ", "*", "game*", "..\\x", "C:\\Games\\x.exe", "a\"b", "-x", "--process_id", "a;b", "a&b", new string('a', 120) })
                Assert.Null(FrameCapture.SafeProcessName(bad));
        }

        [Fact]
        public void StressArguments()
        {
            Assert.Equal(new[] { "pause:-2", "skip-warnings", "stress", "-TL:600" }, StressTest.YCruncherArguments(10));
            Assert.Equal(new[] { "g_CinebenchCpuXTest=true", "g_CinebenchMinimumTestDuration=1800" }, StressTest.CinebenchArguments(30));
            Assert.Throws<ArgumentOutOfRangeException>(() => StressTest.YCruncherArguments(7));
            Assert.Throws<ArgumentOutOfRangeException>(() => StressTest.CinebenchArguments(0));
            Assert.Equal("Stress y-cruncher 5 min", StressTest.CaptureName(StressTest.YCruncher, 5));
        }

        [Fact]
        public void CinebenchPathChecks()
        {
            Assert.NotNull(StressTest.CinebenchPathProblem(""));
            Assert.NotNull(StressTest.CinebenchPathProblem("Cinebench.exe"));
            string dir = Path.Combine(Path.GetTempPath(), "ml-cb-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string other = Path.Combine(dir, "evil.exe"), cb = Path.Combine(dir, "Cinebench.exe");
                File.WriteAllText(other, "x");
                File.WriteAllText(cb, "x");
                Assert.NotNull(StressTest.CinebenchPathProblem(other));
                Assert.NotNull(StressTest.CinebenchPathProblem(Path.Combine(dir, "Cinebench.txt")));
                Assert.Null(StressTest.CinebenchPathProblem(cb));
            }
            finally { Directory.Delete(dir, true); }
        }
    }

    public class PinTests
    {
        static string Sha(byte[] b) { return Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant(); }

        [Fact]
        public void PinnedBytesPass()
        {
            var data = Encoding.ASCII.GetBytes("PresentMon pretend binary");
            Assert.Null(PinnedTool.Problem(new MemoryStream(data), data.Length, Sha(data)));
            Assert.Null(PinnedTool.Problem(new MemoryStream(data), data.Length, Sha(data).ToUpperInvariant()));
        }

        [Fact]
        public void WrongHashOrSizeIsRefused()
        {
            var data = Encoding.ASCII.GetBytes("PresentMon pretend binary");
            var other = Encoding.ASCII.GetBytes("PresentMon pretend binarY");
            Assert.Contains("SHA-256", PinnedTool.Problem(new MemoryStream(other), data.Length, Sha(data)));
            Assert.Contains("size", PinnedTool.Problem(new MemoryStream(data, 0, data.Length - 1), data.Length, Sha(data)));
            var longer = data.Concat(new byte[] { 0 }).ToArray();
            Assert.Contains("larger", PinnedTool.Problem(new MemoryStream(longer), data.Length, Sha(data)));
            Assert.Equal("no pin", PinnedTool.Problem(new MemoryStream(data), data.Length, ""));
            Assert.Equal("no pin", PinnedTool.Problem(new MemoryStream(data), 0, Sha(data)));
        }

        [Fact]
        public void PinsAreWellFormed()
        {
            foreach (var pin in new[] { PinnedTool.PresentMon, PinnedTool.YCruncher })
            {
                Assert.StartsWith("https://github.com/", pin.Url);
                Assert.Equal(64, pin.Sha256.Length);
                Assert.True(pin.Size > 0);
                Assert.Null(ToolInstaller.SafeName(pin.Exe));
                foreach (var f in pin.Checked)
                {
                    Assert.Equal(64, f.Sha256.Length);
                    Assert.True(f.Size > 0);
                    Assert.Null(ToolInstaller.SafeName(f.Path.Replace('\\', '/')));
                }
            }
            Assert.Equal(PinnedTool.PresentMon.Size, PinnedTool.PresentMon.ExePin.Size);
            Assert.Equal(19, PinnedTool.YCruncher.Checked.Count());
        }

        [Fact]
        public void ZipNamesThatLeaveTheFolderAreRefused()
        {
            Assert.Null(ToolInstaller.SafeName("Binaries/13-HSW ~ Airi.exe"));
            foreach (var bad in new[] { "../x.exe", "a/../../x", "/etc/x", "C:/x", "a\\b", "a/./b", "x.exe:stream", "CON", "a/nul.txt", "a /b", "a./b", "" })
                Assert.NotNull(ToolInstaller.SafeName(bad));
        }
    }

    // Uses METRICLENS_DATA (tools\ is in the data folder).
    [Collection("data folder")]
    public class ToolInstallTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "metriclens-data-" + Guid.NewGuid().ToString("N"));

        public ToolInstallTests() { Environment.SetEnvironmentVariable("METRICLENS_DATA", _dir); }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("METRICLENS_DATA", null);
            try { Directory.Delete(_dir, true); } catch { }
        }

        static string Sha(byte[] b) { return Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant(); }

        PinnedTool Pin(byte[] exe)
        {
            return new PinnedTool { Name = "Fake", Version = "1", Url = "https://github.com/x/y/releases/download/v1/fake.exe", Size = exe.Length, Sha256 = Sha(exe), Folder = "Fake-1", Exe = "fake.exe" };
        }

        string Download(byte[] b)
        {
            ToolInstaller.Prepare();
            string p = Path.Combine(ToolPaths.Staging, "dl-" + Guid.NewGuid().ToString("N") + ".part");
            File.WriteAllBytes(p, b);
            return p;
        }

        [Fact]
        public void AMatchingDownloadIsInstalledAndVerified()
        {
            var exe = Encoding.ASCII.GetBytes("MZ fake tool");
            var pin = Pin(exe);
            Assert.NotNull(pin.Verify());
            string dl = Download(exe);
            Assert.Null(ToolInstaller.InstallFrom(dl, pin));
            Assert.False(File.Exists(dl));
            Assert.True(File.Exists(pin.ExePath));
            Assert.Null(pin.Verify());
            // Changed afterwards: refused before the next start.
            File.WriteAllBytes(pin.ExePath, Encoding.ASCII.GetBytes("MZ fake toot"));
            Assert.Contains("not the pinned", pin.Verify());
        }

        [Fact]
        public void AWrongDownloadIsNeverMovedIntoPlace()
        {
            var exe = Encoding.ASCII.GetBytes("MZ fake tool");
            var pin = Pin(exe);
            string dl = Download(Encoding.ASCII.GetBytes("MZ evil tool"));
            Assert.Contains("not the pinned", ToolInstaller.InstallFrom(dl, pin));
            Assert.False(Directory.Exists(pin.Dir));
            Assert.False(File.Exists(dl));
            dl = Download(Encoding.ASCII.GetBytes("MZ fake tool and more"));
            Assert.Contains("not the pinned", ToolInstaller.InstallFrom(dl, pin));
            Assert.False(Directory.Exists(pin.Dir));
        }

        static byte[] Zip(params KeyValuePair<string, byte[]>[] entries)
        {
            var ms = new MemoryStream();
            using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
                foreach (var e in entries)
                    using (var s = z.CreateEntry(e.Key).Open()) s.Write(e.Value, 0, e.Value.Length);
            return ms.ToArray();
        }

        [Fact]
        public void AZipIsUnpackedFromItsTopFolderAndChecked()
        {
            var exe = Encoding.ASCII.GetBytes("MZ launcher");
            var bin = Encoding.ASCII.GetBytes("MZ worker");
            var zip = Zip(new KeyValuePair<string, byte[]>("tool v1/tool.exe", exe), new KeyValuePair<string, byte[]>("tool v1/Binaries/w.exe", bin),
                new KeyValuePair<string, byte[]>("tool v1/Read Me.txt", Encoding.ASCII.GetBytes("hi")));
            var pin = new PinnedTool
            {
                Name = "Zip", Version = "1", Url = "https://github.com/x/y/releases/download/v1/tool.zip", Size = zip.Length, Sha256 = Sha(zip), Folder = "Zip-1", Exe = "tool.exe",
                Files = new List<PinnedFile>
                {
                    new PinnedFile { Path = "tool.exe", Size = exe.Length, Sha256 = Sha(exe) },
                    new PinnedFile { Path = @"Binaries\w.exe", Size = bin.Length, Sha256 = Sha(bin) },
                }
            };
            Assert.Null(ToolInstaller.InstallFrom(Download(zip), pin));
            Assert.True(File.Exists(Path.Combine(pin.Dir, "Read Me.txt")));
            Assert.Null(pin.Verify());

            // A zip whose pinned file differs (the zip's own hash pinned, so only the file check can catch it).
            var bad = Zip(new KeyValuePair<string, byte[]>("tool v1/tool.exe", exe), new KeyValuePair<string, byte[]>("tool v1/Binaries/w.exe", Encoding.ASCII.GetBytes("MZ other")));
            var pin2 = new PinnedTool { Name = "Zip2", Version = "1", Url = pin.Url, Size = bad.Length, Sha256 = Sha(bad), Folder = "Zip2-1", Exe = "tool.exe", Files = pin.Files };
            Assert.Contains("not the pinned file", ToolInstaller.InstallFrom(Download(bad), pin2));
            Assert.False(Directory.Exists(pin2.Dir));
        }

        [Fact]
        public void AZipThatLeavesItsFolderIsRefused()
        {
            var zip = Zip(new KeyValuePair<string, byte[]>("tool v1/../../evil.exe", new byte[] { 1 }));
            var pin = new PinnedTool { Name = "Zip", Version = "1", Url = "https://github.com/x/y/releases/download/v1/tool.zip", Size = zip.Length, Sha256 = Sha(zip), Folder = "Zip-3", Exe = "tool.exe" };
            Assert.Contains("cannot be unpacked safely", ToolInstaller.InstallFrom(Download(zip), pin));
            Assert.False(Directory.Exists(pin.Dir));
            Assert.False(File.Exists(Path.Combine(_dir, "evil.exe")));
            Assert.False(File.Exists(Path.Combine(_dir, "tools", "evil.exe")));
        }
    }

    public class RtssTests
    {
        static string Ascii(byte[] b, long at, int max)
        {
            int n = 0;
            while (n < max && b[at + n] != 0) n++;
            return Encoding.ASCII.GetString(b, (int)at, n);
        }

        [Fact]
        public void ClaimsAFreeSlotWritesAndReleases()
        {
            var m = RtssBuffer.Fake();
            uint entry = m.ReadUInt32(20), arr = m.ReadUInt32(24);
            // Slot 1 belongs to another program.
            m.Write(arr + entry + 256, Encoding.ASCII.GetBytes("OtherApp"), 8);
            Assert.Null(RtssOsd.Update(m, "CPU 70°C\nGPU 60°C"));
            long slot2 = arr + 2 * entry;
            Assert.Equal(RtssOsd.Owner, Ascii(m.Bytes, slot2 + 256, 256));
            Assert.Equal("CPU 70\u00B0C\nGPU 60\u00B0C", Encoding.Latin1.GetString(m.Bytes, (int)(slot2 + 512), 17));
            Assert.Equal(1u, m.ReadUInt32(32));
            // The same slot next time, and the lock is free again.
            Assert.Null(RtssOsd.Update(m, "x"));
            Assert.Equal("x", Ascii(m.Bytes, slot2 + 512, 4096));
            Assert.Equal(2u, m.ReadUInt32(32));
            Assert.Equal(0u, m.ReadUInt32(36) & 1);
            Assert.Null(RtssOsd.Release(m));
            Assert.Equal("", Ascii(m.Bytes, slot2 + 256, 256));
            Assert.Equal("OtherApp", Ascii(m.Bytes, arr + entry + 256, 256));
            Assert.Equal(3u, m.ReadUInt32(32));
        }

        [Fact]
        public void OlderLayoutWritesTheShortText()
        {
            var m = RtssBuffer.Fake(version: 0x00020005, entrySize: 512);
            Assert.Null(RtssOsd.Update(m, new string('a', 400)));
            long slot1 = 64 + 512;
            Assert.Equal(255, Ascii(m.Bytes, slot1, 256).Length);
        }

        [Fact]
        public void RefusesABadHeader()
        {
            var m = RtssBuffer.Fake();
            m.WriteUInt32(0, 0x12345678);
            Assert.Contains("signature", RtssOsd.Update(m, "x"));

            m = RtssBuffer.Fake();
            m.WriteUInt32(4, 0x00010000);
            Assert.Contains("version", RtssOsd.Update(m, "x"));

            // Slots that would reach past the end of the memory.
            m = RtssBuffer.Fake();
            m.WriteUInt32(28, 9);
            Assert.Contains("past the end", RtssOsd.Update(m, "x"));
            m = RtssBuffer.Fake();
            m.WriteUInt32(24, uint.MaxValue - 10);
            Assert.Contains("past the end", RtssOsd.Update(m, "x"));

            // Entries too small for the text the version says it has.
            m = RtssBuffer.Fake();
            m.WriteUInt32(20, 600);
            Assert.Contains("entry size", RtssOsd.Update(m, "x"));

            // Slots on top of the header.
            m = RtssBuffer.Fake();
            m.WriteUInt32(24, 8);
            Assert.Contains("header", RtssOsd.Update(m, "x"));

            Assert.Contains("too small", RtssOsd.Check(new RtssOsd.Header(), 10));
        }

        [Fact]
        public void FullSlotsAndABusyLockAreReported()
        {
            var m = RtssBuffer.Fake(slots: 3);
            uint entry = m.ReadUInt32(20);
            for (uint i = 1; i < 3; i++) m.Write(64 + i * entry + 256, Encoding.ASCII.GetBytes("X"), 1);
            Assert.Contains("taken", RtssOsd.Update(m, "x"));
            m = RtssBuffer.Fake();
            m.WriteUInt32(36, 1);
            Assert.Contains("busy", RtssOsd.Update(m, "x"));
        }

        [Fact]
        public void TextIsPlainAndShort()
        {
            Assert.Equal(new byte[] { (byte)'a', (byte)' ', (byte)'b', (byte)' ', (byte)'?', 0xB0 }, RtssOsd.Encode("a<b>€°", 100));
            Assert.Equal(3, RtssOsd.Encode("abcdef", 3).Length);
            var v = new Dictionary<string, double> { { RtssText.CpuTemp, 71.6 }, { RtssText.CpuPower, 88.2 }, { RtssText.GpuTemp, double.NaN }, { RtssText.Fps, 143.7 } };
            Assert.Equal("MetricLens  CPU 72°C 88 W  144 FPS", RtssText.Format(v, RtssText.Default));
            Assert.Equal("MetricLens  CPU 72°C", RtssText.Format(v, new[] { RtssText.CpuTemp }));
            Assert.Equal("", RtssText.Format(v, new string[0]));
        }
    }

    [Collection("data folder")]
    public class FrameLogTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "metriclens-data-" + Guid.NewGuid().ToString("N"));

        public FrameLogTests() { Environment.SetEnvironmentVariable("METRICLENS_DATA", _dir); Directory.CreateDirectory(_dir); }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("METRICLENS_DATA", null);
            try { Directory.Delete(_dir, true); } catch { }
        }

        [Fact]
        public void OldSideFileWithoutInputLatencyLoads()
        {
            // A side file from before the input latency column: three columns, still read in full.
            var text = "# MetricLens frames,1\r\nt_s,frametime_ms,latency_ms\r\n0.5,16.67,20.25\r\n0.517,16.9,\r\n";
            var d = FrameLog.Read(new MemoryStream(Encoding.ASCII.GetBytes(text)));
            Assert.True(d.Valid);
            Assert.Equal(2, d.Count);
            Assert.Equal(0, d.Bad);
            Assert.Equal(20.25f, d.Latency[0], 3);
            Assert.True(float.IsNaN(d.Latency[1]));
            Assert.True(d.InputLatency.All(float.IsNaN));
            // Lines without input latency are written the old way.
            Assert.Equal("0.5,16.67,20.25", FrameLog.Line(0.5, 16.67, 20.25));
            Assert.Equal("0.5,16.67,,12", FrameLog.Line(0.5, 16.67, double.NaN, 12));
        }

        [Fact]
        public void SideFileRoundTripAndCutLastLine()
        {
            string rec = Path.Combine(_dir, "run.csv");
            using (var w = new FrameLogWriter(FrameLog.PathFor(rec), 0))
            {
                w.Add(0.5, 16.67, 20.25, 33.5);
                w.Add(0.517, 16.9, double.NaN);
                w.Commit();
            }
            File.AppendAllText(FrameLog.PathFor(rec), "0.53,17");   // cut by a crash: no line break
            var d = FrameLog.Read(rec);
            Assert.True(d.Valid);
            Assert.Equal(2, d.Count);
            Assert.Equal(16.67f, d.FrameTimes[0], 3);
            Assert.Equal(20.25f, d.Latency[0], 3);
            Assert.True(float.IsNaN(d.Latency[1]));
            Assert.Equal(33.5f, d.InputLatency[0], 3);
            Assert.True(float.IsNaN(d.InputLatency[1]));
            Assert.True(Library.IsSideFile(Path.GetFileName(FrameLog.PathFor(rec))));
            Assert.False(Library.IsSideFile("run.csv"));
            Assert.Equal(Library.FramesSuffix, FrameLog.Suffix);

            // Library's helpers move and delete it with its recording (in a recordings folder only).
            string cap = Path.Combine(Paths.CapturesIn(_dir), "run.csv");
            Directory.CreateDirectory(Paths.CapturesIn(_dir));
            File.Move(FrameLog.PathFor(rec), FrameLog.PathFor(cap));
            string moved = Path.Combine(Paths.KeptIn(_dir), "kept.csv");
            Directory.CreateDirectory(Paths.KeptIn(_dir));
            Assert.Equal(1, Library.MoveSideFiles(cap, moved));
            Assert.True(FrameLog.Exists(moved));
            Assert.False(FrameLog.Exists(cap));
            Assert.Equal(1, Library.DeleteSideFiles(moved));
            Assert.False(FrameLog.Exists(moved));
        }

        [Fact]
        public void AnotherFileIsNotRead()
        {
            string rec = Path.Combine(_dir, "x.csv");
            File.WriteAllText(FrameLog.PathFor(rec), "t_s,frametime_ms\n1,2\n");
            Assert.Equal(0, FrameLog.Read(rec).Count);
        }

        [Fact]
        public void NoFramesAfterTheCaptureClosed()
        {
            string rec = Path.Combine(_dir, "sealed.csv");
            var fc = new FrameCapture(FrameLog.PathFor(rec), 0, 0) { };
            Func<int, string> csv = n => "Application,ProcessID,CPUStartTime,MsBetweenPresents,FrameTime,DisplayLatency\n"
                + string.Concat(Enumerable.Range(0, n).Select(k => "game.exe,1," + (k * 0.01).ToString(System.Globalization.CultureInfo.InvariantCulture) + ",10,10,15\n"));
            fc.Pump(new MemoryStream(Encoding.ASCII.GetBytes(csv(100))));
            // The capture closes: its summary is made; PresentMon is stopped afterwards and still prints frames meanwhile.
            fc.Seal();
            var st = fc.Stats();
            fc.Pump(new MemoryStream(Encoding.ASCII.GetBytes(csv(50))));
            fc.Stop();
            Assert.Equal(100, st.Count);
            Assert.Equal(100, fc.Stats().Count);
            Assert.Equal(100, FrameLog.Read(rec).Count);
        }

        [Fact]
        public void CaptureGetsFrameSeriesSideFileAndSummary()
        {
            var s = new CollectorSettings { PreRollSeconds = 2, PostRollSeconds = 1, MinBenchmarkSeconds = 0, FlushToDiskSeconds = 0 };
            s.Save();
            var procs = new List<string> { "explorer" };
            var clock = new DateTime(2026, 12, 14, 12, 0, 0);
            FrameCapture fc = null;
            string askedFor = null;
            var e = new CollectorEngine(_ => new FakeSensors(), () => procs) { Now = () => clock, ScanSeconds = 1, Version = "test" };
            e.StartFrames = (proc, path, offset) => { askedFor = proc; fc = new FrameCapture(path, offset, 0); return fc; };
            e.Start();
            string capture = null;
            for (int i = 0; i < 12; i++)
            {
                if (i == 3) procs.Add("3DMarkTimeSpy");
                if (i == 8) procs.Remove("3DMarkTimeSpy");
                e.Tick();
                if (fc != null && capture == null)
                {
                    capture = e.CapturePath;
                    var csv = "Application,ProcessID,CPUStartTime,MsBetweenPresents,FrameTime,DisplayLatency,AllInputToPhotonLatency\n"
                        + string.Concat(Enumerable.Range(0, 99).Select(k => "3DMarkTimeSpy.exe,1," + (k * 0.01).ToString(System.Globalization.CultureInfo.InvariantCulture) + ",10,10,15," + (k % 2 == 0 ? "25" : "NA") + "\n"))
                        + "3DMarkTimeSpy.exe,1,1.0,100,100,NA,NA\n";
                    fc.Pump(new MemoryStream(Encoding.ASCII.GetBytes(csv)));
                }
                clock = clock.AddSeconds(1);
            }
            e.Stop("clean");
            Assert.Equal("3DMarkTimeSpy", askedFor);
            Assert.NotNull(capture);
            var rec = RecordingReader.Load(capture);
            Assert.NotNull(rec.Get(FrameSeries.Fps));
            Assert.Equal(Units.Frames, Units.Category(rec.Get(FrameSeries.Fps).Info));
            Assert.Equal("FPS", rec.Get(FrameSeries.Fps).Info.Unit);
            Assert.Contains(rec.Get(FrameSeries.Fps).Values, v => !float.IsNaN(v));
            Assert.Contains(rec.Get(FrameSeries.Latency).Values, v => Math.Abs(v - 15) < 0.01);
            Assert.Contains(rec.Get(FrameSeries.InputLatency).Values, v => Math.Abs(v - 25) < 0.01);
            Assert.Equal("25", rec.Meta["frames.input_latency_avg_ms"]);
            Assert.Equal("100", rec.Meta["frames.count"]);
            Assert.Equal("91.74", rec.Meta["frames.avg_fps"]);
            Assert.Equal("10", rec.Meta["frames.low1"]);
            Assert.Equal("10", rec.Meta["frames.low01"]);
            Assert.True(rec.HasEnd);
            var d = FrameLog.Read(capture);
            Assert.Equal(100, d.Count);
            Assert.True(d.T[0] >= 0);
            Assert.Equal(25f, d.InputLatency[0], 3);
            Assert.True(float.IsNaN(d.InputLatency[1]));
            // The side file is not a recording of its own.
            Assert.DoesNotContain(Library.List(s, "").Select(x => x.Path), p => Library.IsSideFile(Path.GetFileName(p)));
        }
    }
}
