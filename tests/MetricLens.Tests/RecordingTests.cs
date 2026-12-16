using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MetricLens.Data;
using Xunit;

namespace MetricLens.Tests
{
    public class RecordingTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "metriclens-tests-" + Guid.NewGuid().ToString("N"));

        public RecordingTests() { Directory.CreateDirectory(_dir); }
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        static List<SeriesInfo> Cols()
        {
            return new List<SeriesInfo>
            {
                new SeriesInfo { Id = "/amdcpu/0/temperature/2", Name = "Core (Tctl/Tdie)", Hardware = "AMD Ryzen 9", Type = "Temperature", Unit = "°C" },
                new SeriesInfo { Id = "/gpu-nvidia/0/power/0", Name = "GPU Package, total", Hardware = "NVIDIA RTX", Type = "Power", Unit = "W" }
            };
        }

        [Fact]
        public void RoundTripKeepsValuesGapsEventsAndEnd()
        {
            string p = Path.Combine(_dir, "a.csv");
            var t0 = new DateTime(2026, 12, 14, 13, 0, 0, 500);
            using (var w = new RecordingWriter(p, "capture", Cols(), new[] { new KeyValuePair<string, string>("benchmark", "3DMark, Time Spy") }, 0))
            {
                w.Write(t0, new[] { 45.5f, 20f });
                w.Event(t0.AddSeconds(1), "start: 3DMark (3DMarkTimeSpy)");
                w.Write(t0.AddSeconds(1), new[] { float.NaN, 150.25f });
                w.Write(t0.AddSeconds(2), new[] { 80f, 160f });
                w.Event(t0.AddSeconds(2), "end: 3DMark");
            }
            var r = RecordingReader.Load(p);
            Assert.Equal("MetricLens", r.Format);
            Assert.Equal("capture", r.Kind);
            Assert.Equal("3DMark, Time Spy", r.Benchmark);
            Assert.Equal(3, r.Count);
            Assert.Equal(2.0, r.Duration, 3);
            var temp = r.Get("/amdcpu/0/temperature/2");
            Assert.Equal("°C", temp.Info.Unit);
            Assert.Equal("Temperature", temp.Info.Type);
            Assert.Equal(45.5f, temp.Values[0]);
            Assert.True(float.IsNaN(temp.Values[1]));
            Assert.Equal(150.25f, r.Get("/gpu-nvidia/0/power/0").Values[1]);
            Assert.Equal(2, r.Markers.Count);
            Assert.Equal(MarkerKind.Start, r.Markers[0].Kind);
            Assert.Equal(1.0, r.Markers[0].T, 3);
            Assert.Equal(MarkerKind.End, r.Markers[1].Kind);
            Assert.True(r.HasEnd);
            Assert.Equal("clean", r.EndNote);
        }

        [Fact]
        public void ReadsFilesFromTheBenchLensTestBuilds()
        {
            string p = Path.Combine(_dir, "old.csv");
            File.WriteAllText(p, "sep=,\r\n# BenchLens recording,1\r\n# kind,capture\r\n# series,2,x,CPU,Load,%,Total\r\ntime,event,CPU / Total [%]\r\n2026-01-01 00:00:00.000,,5\r\n# end,clean\r\n");
            var r = RecordingReader.Load(p);
            Assert.Equal("MetricLens", r.Format);
            Assert.Equal("Load", r.Get("x").Info.Type);
            Assert.True(r.HasEnd);
        }

        [Fact]
        public void CrashLeavesReadableFileAndIsMarkedLater()
        {
            string p = Path.Combine(_dir, "crash.csv");
            var w = new RecordingWriter(p, "session", Cols(), null, 0);
            for (int i = 0; i < 5; i++) w.Write(new DateTime(2026, 1, 1).AddSeconds(i), new[] { 50f + i, 10f });
            // Still open: another reader must already see all samples (FileShare.Read).
            var live = RecordingReader.Load(p);
            Assert.Equal(5, live.Count);
            Assert.False(live.HasEnd);
            // The process "crashes": the handle goes away without the end line.
            w.Abandon();
            Assert.False(RecordingWriter.HasEndLine(p));

            Assert.True(RecordingWriter.MarkUnexpectedEnd(p, "unexpected: test"));
            Assert.False(RecordingWriter.MarkUnexpectedEnd(p, "again"));
            string note;
            Assert.True(RecordingWriter.ReadEndNote(p, out note));
            Assert.Equal("unexpected: test", note);
        }

        [Fact]
        public void ReadMoreWaitsForCompleteLines()
        {
            string p = Path.Combine(_dir, "tail.csv");
            File.WriteAllText(p, "sep=,\r\n# MetricLens recording,1\r\n# series,2,x,,Load,%,X\r\ntime,event,X [%]\r\n2026-01-01 00:00:00.000,,1\r\n2026-01-01 00:00:01.000,,2", new UTF8Encoding(false));
            var rd = new RecordingReader(p);
            rd.ReadMore();
            Assert.Equal(1, rd.Rec.Count);
            File.AppendAllText(p, "5\r\n2026-01-01 00:00:02.000,,3\r\n");
            Assert.True(rd.ReadMore());
            Assert.Equal(3, rd.Rec.Count);
            Assert.Equal(25f, rd.Rec.Get("x").Values[1]);
            Assert.False(rd.ReadMore());
        }

        [Fact]
        public void ReadsRogControlRecordingWithGameMarkers()
        {
            string p = Path.Combine(_dir, "rog.csv");
            File.WriteAllText(p,
                "sep=,\r\n" +
                "time,mode,busy,cpu_temp_c,gpu_temp_c,fan_temp_c,cpu_load_pct,gpu_load_pct,cpu_clock_avg_mhz,cpu_clock_max_mhz,cpu_power_w,gpu_power_w,cpu_fan_rpm,gpu_fan_rpm,mid_fan_rpm,battery_pct,core1_mhz,core2_mhz,core1_temp_c,core2_temp_c,core1_load_pct,core2_load_pct\r\n" +
                "2026-12-01 10:00:00.000,Auto Balanced,,55,40,55,10,5,3000,4000,30,10,2000,,,80,3000,3100,50,51,10,12\r\n" +
                "2026-12-01 10:00:01.000,Auto Turbo,3DMark,85,70,85,90,99,4800,5400,120,150,5000,,,80,4800,4900,84,85,95,96\r\n" +
                "2026-12-01 10:00:02.000,Auto Balanced,,60,50,60,10,5,3000,4000,30,10,3000,,,80,3000,3100,55,56,10,12\r\n",
                new UTF8Encoding(false));
            var r = RecordingReader.Load(p);
            Assert.Equal("RogControl", r.Format);
            Assert.Equal(3, r.Count);
            var t = r.Get("rog:cpu_temp_c");
            Assert.Equal("CPU temperature", t.Info.Name);
            Assert.Equal("Temperature", t.Info.Type);
            Assert.Equal(85f, t.Values[1]);
            Assert.Equal("Level", r.Get("rog:battery_pct").Info.Type);
            Assert.Equal("Core 2", r.Get("rog:core2_mhz").Info.Name);
            Assert.Equal(new[] { "start: 3DMark", "end: 3DMark" }, r.Markers.Select(m => m.Text).ToArray());
        }

        [Fact]
        public void ReadsHwinfoLogInAnsiWithFooter()
        {
            string p = Path.Combine(_dir, "hwinfo.csv");
            string text =
                "Date,Time,\"CPU (Tctl/Tdie) [°C]\",\"Core Clocks (avg) [MHz]\",\"CPU Package Power [W]\",\"Thermal Throttling [Yes/No]\",\r\n" +
                "14.12.2026,13:45:12.123,61.5,4521.3,85.002,No,\r\n" +
                "14.12.2026,13:45:14.130,90.0,4300.0,120.5,Yes,\r\n" +
                "Date,Time,\"CPU (Tctl/Tdie) [°C]\",\"Core Clocks (avg) [MHz]\",\"CPU Package Power [W]\",\"Thermal Throttling [Yes/No]\",\r\n" +
                ",,CPU [#0]: AMD Ryzen,CPU [#0]: AMD Ryzen,CPU [#0]: AMD Ryzen,CPU [#0]: AMD Ryzen,\r\n";
            File.WriteAllBytes(p, Encoding.Latin1.GetBytes(text));
            var r = RecordingReader.Load(p);
            Assert.Equal("HWiNFO", r.Format);
            Assert.Equal(2, r.Count);
            Assert.Equal(2.007, r.Duration, 3);
            var t = r.Series.First(s => s.Info.Name == "CPU (Tctl/Tdie)");
            Assert.Equal("°C", t.Info.Unit);
            Assert.Equal("Temperature", t.Info.Type);
            Assert.Equal(90f, t.Values[1]);
            Assert.Equal("Clock", r.Series.First(s => s.Info.Unit == "MHz").Info.Type);
            Assert.Equal(1f, r.Series.First(s => s.Info.Name == "Thermal Throttling").Values[1]);
        }

        [Fact]
        public void ReadsGenericCsvWithSecondsAndUnitsInParentheses()
        {
            string p = Path.Combine(_dir, "generic.csv");
            File.WriteAllText(p, "seconds,GPU temp (°C),GPU load (%),Fan duty (%)\n0,40,1,30\n0.5,41,50,35\n1,45,99,60\n");
            var r = RecordingReader.Load(p);
            Assert.Equal(3, r.Count);
            Assert.Equal(1.0, r.Duration, 3);
            Assert.Equal("Temperature", r.Get("GPU temp (°C)").Info.Type);
            Assert.Equal("Load", r.Get("GPU load (%)").Info.Type);
            Assert.Equal("Control", r.Get("Fan duty (%)").Info.Type);
        }

        [Fact]
        public void RejectsFilesWithoutTimes()
        {
            string p = Path.Combine(_dir, "bad.csv");
            File.WriteAllText(p, "name,value\nfoo,1\nbar,2\n");
            Assert.Throws<InvalidDataException>(() => RecordingReader.Load(p));
        }

        [Fact]
        public void EventAndMetaTextCannotAddLinesOrFormulas()
        {
            string p = Path.Combine(_dir, "inject.csv");
            var meta = new[] { new KeyValuePair<string, string>("benchmark", "=HYPERLINK(\"x\")\r\n# end,clean") };
            var w = new RecordingWriter(p, "capture", Cols(), meta, 0);
            w.Write(new DateTime(2026, 1, 1), new[] { 1f, 2f });
            w.Event(new DateTime(2026, 1, 1, 0, 0, 1), "a\r\n# end,clean\r\n2026-01-01 00:00:02.000,,99,99");
            w.Event(new DateTime(2026, 1, 1, 0, 0, 1), "@cmd|' /C calc'!A0");
            w.Event(new DateTime(2026, 1, 1, 0, 0, 1), "-2+3");
            // Still open: no end line may be found, and the event text stays one row.
            Assert.False(RecordingWriter.HasEndLine(p));
            var r = RecordingReader.Load(p);
            Assert.False(r.HasEnd);
            Assert.Equal(1, r.Count);
            Assert.Equal(3, r.Markers.Count);
            Assert.Equal("a  # end,clean  2026-01-01 00:00:02.000,,99,99", r.Markers[0].Text);
            Assert.Equal("'@cmd|' /C calc'!A0", r.Markers[1].Text);
            Assert.Equal("'-2+3", r.Markers[2].Text);
            Assert.Equal("'=HYPERLINK(\"x\")  # end,clean", r.Benchmark);
            w.Abandon();
            Assert.Equal(new[] { "start: x", "end: x", "note" }, new[] { "start: x", "end: x", "note" }.Select(Csv.Cell).ToArray());
        }

        [Fact]
        public void EndLineCountsOnlyAtTheStartOfALine()
        {
            string p = Path.Combine(_dir, "end.csv");
            string head = "sep=,\r\n# MetricLens recording,1\r\n# series,2,x,,Load,%,X\r\ntime,event,X [%]\r\n";
            File.WriteAllText(p, head + "2026-01-01 00:00:00.000,\"note # end,clean\",\r\n2026-01-01 00:00:01.000,,1\r\n", new UTF8Encoding(false));
            Assert.False(RecordingWriter.HasEndLine(p));
            Assert.True(RecordingWriter.MarkUnexpectedEnd(p, "unexpected: test"));
            string note;
            Assert.True(RecordingWriter.ReadEndNote(p, out note));
            Assert.Equal("unexpected: test", note);

            // An end line that starts exactly 4 KB before the end of the file (a long note) still counts.
            string q = Path.Combine(_dir, "end2.csv");
            string longNote = new string('n', 4096 - "# end,\r\n".Length);
            File.WriteAllText(q, head + "2026-01-01 00:00:00.000,,1\r\n# end," + longNote + "\r\n", new UTF8Encoding(false));
            Assert.True(RecordingWriter.ReadEndNote(q, out note));
            Assert.Equal(longNote, note);
        }

        [Fact]
        public void UnfinishedHeadIsRemovedOnlyWhenItIsStillSmall()
        {
            string small = Path.Combine(_dir, "small.csv"), big = Path.Combine(_dir, "big.csv");
            File.WriteAllText(small, "sep=,\r\n# MetricLens");
            File.WriteAllText(big, new string('x', 500));
            RecordingWriter.RemovePartial(small, 100);
            RecordingWriter.RemovePartial(big, 100);
            Assert.False(File.Exists(small));
            Assert.True(File.Exists(big));
        }

        [Fact]
        public void Utf8CharacterCutByTheEncodingSampleIsStillUtf8()
        {
            // "°" (C2 B0) straddles byte 65536, where the encoding check stops looking.
            string p = Path.Combine(_dir, "cut.csv");
            var sb = new StringBuilder("seconds,Temp [°C]\n");
            while (Encoding.UTF8.GetByteCount(sb.ToString()) < 65535 - 200) sb.Append("# note,").Append(new string('a', 80)).Append('\n');
            int fill = 65535 - Encoding.UTF8.GetByteCount(sb.ToString()) - "# note,".Length;
            sb.Append("# note,").Append(new string('b', fill)).Append("°\n");
            Assert.Equal(0xC2, Encoding.UTF8.GetBytes(sb.ToString())[65535]);
            sb.Append("0,40\n1,41\n");
            File.WriteAllBytes(p, Encoding.UTF8.GetBytes(sb.ToString()));
            var r = RecordingReader.Load(p);
            Assert.Equal("°C", r.Series[0].Info.Unit);
            Assert.Equal(2, r.Count);
            var cut = new byte[] { (byte)'a', 0xE2, 0x82 };
            Assert.Equal("Unicode (UTF-8)", RecordingReader.DetectEncoding(cut, 0, cut.Length).EncodingName);
            var latin = new byte[] { (byte)'a', 0xB0, (byte)'C' };
            Assert.Equal(Encoding.Latin1.EncodingName, RecordingReader.DetectEncoding(latin, 0, latin.Length).EncodingName);
        }

        [Fact]
        public void RowCutByACrashIsNotRead()
        {
            string head = "sep=,\r\n# MetricLens recording,1\r\n# series,2,x,,Clock,MHz,X\r\n# series,3,y,,Clock,MHz,Y\r\ntime,event,X [MHz],Y [MHz]\r\n";
            string rows = "2026-01-01 00:00:00.000,,3800,3900\r\n2026-01-01 00:00:01.000,,3800,3900\r\n";
            // Marked at the next start: the cut row got a line break from the end line.
            string p = Path.Combine(_dir, "cut1.csv");
            File.WriteAllText(p, head + rows + "2026-01-01 00:00:02.000,,38\r\n# end,unexpected\r\n", new UTF8Encoding(false));
            var r = RecordingReader.Load(p);
            Assert.Equal(2, r.Count);
            Assert.True(r.HasEnd);
            // Not marked yet: the last line has no line break.
            string q = Path.Combine(_dir, "cut2.csv");
            File.WriteAllText(q, head + rows + "2026-01-01 00:00:02.000,,3800,39", new UTF8Encoding(false));
            r = RecordingReader.Load(q);
            Assert.Equal(2, r.Count);
            Assert.Equal(3900f, r.Get("y").Values[1]);
            // Marked at the next start, cut inside its last value (all cells there): "# cut" drops it.
            Assert.True(RecordingWriter.MarkUnexpectedEnd(q, "unexpected"));
            Assert.Contains("# cut,1", File.ReadAllText(q));
            r = RecordingReader.Load(q);
            Assert.Equal(2, r.Count);
            Assert.True(r.HasEnd);
            Assert.Equal(3900f, r.Get("y").Values[r.Count - 1]);
            // A file that ended with a whole line keeps every row.
            string w = Path.Combine(_dir, "whole.csv");
            File.WriteAllText(w, head + rows, new UTF8Encoding(false));
            Assert.True(RecordingWriter.MarkUnexpectedEnd(w, "unexpected"));
            Assert.DoesNotContain("# cut", File.ReadAllText(w));
            Assert.Equal(2, RecordingReader.Load(w).Count);
        }

        [Fact]
        public void ClockGoingBackKeepsTimeIncreasing()
        {
            string p = Path.Combine(_dir, "dst.csv");
            using (var w = new RecordingWriter(p, "session", Cols(), null, 0))
            {
                var t = new DateTime(2026, 10, 25, 2, 59, 58);
                w.Write(t, new[] { 1f, 1f });
                w.Write(t.AddSeconds(1), new[] { 2f, 2f });
                // Daylight saving ends: the clock goes back an hour.
                w.Write(t.AddSeconds(2).AddHours(-1), new[] { 3f, 3f });
                w.Event(t.AddSeconds(2).AddHours(-1), "start: x");
                w.Write(t.AddSeconds(3).AddHours(-1), new[] { 4f, 4f });
            }
            var r = RecordingReader.Load(p);
            Assert.Equal(new[] { 0.0, 1, 2, 3 }, r.T.ToArray());
            Assert.Equal(2.0, r.Markers.Single().T, 6);
        }

        [Fact]
        public void ReadsSemicolonCsvWithDecimalCommas()
        {
            string p = Path.Combine(_dir, "eu.csv");
            File.WriteAllText(p, "sep=;\r\ntime;Temp [°C];Power [W]\r\n2026-12-14 10:00:00;45,5;12\r\n2026-12-14 10:00:01;46,25;13,5\r\n", new UTF8Encoding(false));
            var r = RecordingReader.Load(p);
            Assert.Equal(2, r.Count);
            Assert.Equal(45.5f, r.Get("Temp [°C]").Values[0]);
            Assert.Equal(13.5f, r.Get("Power [W]").Values[1]);
            // Without the sep= line: the header tells.
            string q = Path.Combine(_dir, "eu2.csv");
            File.WriteAllText(q, "seconds;Temp [°C]\r\n0;45,5\r\n0,5;46\r\n", new UTF8Encoding(false));
            r = RecordingReader.Load(q);
            Assert.Equal(new[] { 0.0, 0.5 }, r.T.ToArray());
            Assert.Equal(45.5f, r.Series[0].Values[0]);
        }

        [Fact]
        public void TimeOfDayLogCrossingMidnight()
        {
            string p = Path.Combine(_dir, "night.csv");
            File.WriteAllText(p, "time,Temp [°C]\n23:59:58,1\n23:59:59,2\n00:00:00,3\n00:00:01.500,4\n");
            var r = RecordingReader.Load(p);
            Assert.Equal(new[] { 0.0, 1, 2, 3.5 }, r.T.ToArray());
            Assert.Equal(TimeSpan.FromSeconds(86398), r.Start.TimeOfDay);
        }

        [Fact]
        public void RogControlHeaderInAnyCase()
        {
            string p = Path.Combine(_dir, "rog2.csv");
            File.WriteAllText(p, "Time,Mode,Busy,cpu_temp_c\n2026-12-01 10:00:00.000,Auto,,50\n2026-12-01 10:00:01.000,Auto,Game,60\n");
            var r = RecordingReader.Load(p);
            Assert.Equal("RogControl", r.Format);
            Assert.Equal(new[] { "start: Game" }, r.Markers.Select(m => m.Text).ToArray());
        }

        [Fact]
        public void StatsAndNearest()
        {
            string p = Path.Combine(_dir, "s.csv");
            using (var w = new RecordingWriter(p, "session", Cols(), null, 0))
                for (int i = 0; i < 10; i++) w.Write(new DateTime(2026, 1, 1).AddSeconds(i), new[] { (float)i, float.NaN });
            var r = RecordingReader.Load(p);
            var s = SeriesStats.Of(r, r.Series[0], 2, 5);
            Assert.Equal(4, s.Count);
            Assert.Equal(2, s.Min);
            Assert.Equal(5, s.Max);
            Assert.Equal(3.5, s.Avg, 6);
            Assert.False(SeriesStats.Of(r, r.Series[1], 0, 9).Ok);
            Assert.Equal(3, r.Nearest(3.4));
            Assert.Equal(4, r.Nearest(3.6));
            Assert.Equal(9, r.Nearest(100));
            Assert.Equal(1.0, r.TypicalStep(), 6);
        }

        [Fact]
        public void HardwareCategories()
        {
            Func<string, string, string, string> cat = (id, hw, name) => Units.Category(new SeriesInfo { Id = id, Hardware = hw, Name = name, Type = "Load" });
            Assert.Equal(Units.Cpu, cat("/amdcpu/0/load/1", "AMD Ryzen 9 8940HX", "CPU Core #1"));
            Assert.Equal(Units.Cpu, cat("/derived/cpu/clock/average", "AMD Ryzen", "Core clock (average)"));
            Assert.Equal(Units.Gpu, cat("/gpu-nvidia/0/load/0", "NVIDIA GeForce RTX 5080 Laptop GPU", "GPU Core"));
            Assert.Equal(Units.Gpu, cat("/gpu-amd/0/load/3", "AMD Radeon(TM) 610M", "D3D 3D"));
            Assert.Equal(Units.Memory, cat("/ram/load/0", "Total Memory", "Memory"));
            Assert.Equal(Units.Storage, cat("/nvme/0/load/1", "Samsung SSD 990 PRO 2TB", "Read Activity"));
            Assert.Equal(Units.Network, cat("/nic/%7B1234%7D/load/1", "Ethernet", "Network Utilization"));
            Assert.Equal(Units.Cpu, cat("rog:cpu_load_pct", "", "CPU load"));
            Assert.Equal(Units.Gpu, cat("hwinfo:GPU Core Load [%]", "", "GPU Core Load"));
            Assert.True(Units.IsFilterAdapter("Ethernet-Npcap Packet Driver (NPCAP)-0000"));
            Assert.True(Units.IsFilterAdapter("Local Area Connection* 10-WFP 802.3 MAC Layer LightWeight Filter-0000"));
            Assert.True(Units.IsFilterAdapter("Ethernet-QoS Packet Scheduler-0000"));
            Assert.True(Units.IsFilterAdapter("Local Area Connection* 9"));
            Assert.False(Units.IsFilterAdapter("Ethernet"));
            Assert.False(Units.IsFilterAdapter("NordLynx"));
            Assert.False(Units.IsFilterAdapter("vEthernet (Default Switch)"));
        }

        [Fact]
        public void UnitsFromHeaders()
        {
            string n, u;
            Units.SplitHeader("CPU (Tctl/Tdie) [°C]", out n, out u);
            Assert.Equal("CPU (Tctl/Tdie)", n);
            Assert.Equal("°C", u);
            Units.SplitHeader("CPU (Tctl/Tdie)", out n, out u);
            Assert.Equal("CPU (Tctl/Tdie)", n);
            Assert.Equal("", u);
            Units.SplitHeader("Power (W)", out n, out u);
            Assert.Equal("Power", n);
            Assert.Equal("W", u);
        }

        [Fact]
        public void SummaryUsesTheBenchmarkWindowAndTheBusiestGpu()
        {
            string p = Path.Combine(_dir, "summary.csv");
            var cols = new List<SeriesInfo>
            {
                new SeriesInfo { Id = "/intelcpu/0/temperature/1", Name = "P-Core #1", Hardware = "CPU", Type = "Temperature", Unit = "°C" },
                new SeriesInfo { Id = "/intelcpu/0/temperature/0", Name = "CPU Package", Hardware = "CPU", Type = "Temperature", Unit = "°C" },
                new SeriesInfo { Id = "/gpu-intel-integrated/0/load/0", Name = "D3D 3D", Hardware = "Intel UHD", Type = "Load", Unit = "%" },
                new SeriesInfo { Id = "/gpu-intel-integrated/0/temperature/0", Name = "GPU Core", Hardware = "Intel UHD", Type = "Temperature", Unit = "°C" },
                new SeriesInfo { Id = "/gpu-nvidia/0/load/0", Name = "GPU Core", Hardware = "RTX", Type = "Load", Unit = "%" },
                new SeriesInfo { Id = "/gpu-nvidia/0/temperature/0", Name = "GPU Core", Hardware = "RTX", Type = "Temperature", Unit = "°C" },
            };
            var t0 = new DateTime(2026, 12, 14, 12, 0, 0);
            using (var w = new RecordingWriter(p, "capture", cols, null, 0))
            {
                for (int i = 0; i < 30; i++)
                {
                    if (i == 10) w.Event(t0.AddSeconds(i), "start: Cinebench R23 (Cinebench)");
                    if (i == 20) w.Event(t0.AddSeconds(i), "end: Cinebench R23");
                    bool run = i >= 10 && i <= 20;
                    w.Write(t0.AddSeconds(i), new[] { run ? 80f : 40f, run ? 90f : 45f, 5f, 50f, run ? 95f : 1f, run ? 70f : 40f });
                }
            }
            var r = RunSummary.Of(RecordingReader.Load(p));
            Assert.True(r.HasBenchmark);
            Assert.Equal("Cinebench R23", r.Benchmark);
            Assert.Equal(10, r.Seconds, 3);
            // The package, not the first core; only the benchmark's samples.
            var cpu = r.Get("cpu.temp");
            Assert.Equal("/intelcpu/0/temperature/0", cpu.SeriesId);
            Assert.Equal(90, cpu.Stats.Avg, 3);
            // The GPU that had the load, not the integrated one listed first.
            Assert.Equal("/gpu-nvidia/0/temperature/0", r.Get("gpu.temp").SeriesId);
            Assert.Null(r.Get("cpu.power"));
        }

        [Fact]
        public void LiveSeriesPickLoadsAndTheNewestValue()
        {
            string p = Path.Combine(_dir, "live.csv");
            var cols = new List<SeriesInfo>
            {
                new SeriesInfo { Id = "/intelcpu/0/load/1", Name = "CPU Core #1", Hardware = "CPU", Type = "Load", Unit = "%" },
                new SeriesInfo { Id = "/intelcpu/0/load/0", Name = "CPU Total", Hardware = "CPU", Type = "Load", Unit = "%" },
                new SeriesInfo { Id = "/intelcpu/0/temperature/0", Name = "CPU Package", Hardware = "CPU", Type = "Temperature", Unit = "°C" },
                new SeriesInfo { Id = "/gpu-intel-integrated/0/load/0", Name = "D3D 3D", Hardware = "Intel UHD", Type = "Load", Unit = "%" },
                new SeriesInfo { Id = "/gpu-nvidia/0/load/0", Name = "GPU Core", Hardware = "RTX", Type = "Load", Unit = "%" },
            };
            var t0 = new DateTime(2026, 12, 14, 12, 0, 0);
            using (var w = new RecordingWriter(p, "session", cols, null, 0))
            {
                // The NVIDIA GPU works only in the last minute: it is the one shown now.
                for (int i = 0; i < 300; i++)
                    w.Write(t0.AddSeconds(i), new[] { 50f, 20f + i % 3, i == 299 ? float.NaN : 60f + i % 2, i < 240 ? 30f : 2f, i < 240 ? 0f : 90f });
            }
            var rec = RecordingReader.Load(p);
            var all = RunSummary.Series(rec, true);
            Assert.Equal("/intelcpu/0/load/0", all.Single(h => h.Key == "cpu.load").SeriesId);
            Assert.Equal("/gpu-nvidia/0/load/0", all.Single(h => h.Key == "gpu.load").SeriesId);
            Assert.Equal("/intelcpu/0/temperature/0", all.Single(h => h.Key == "cpu.temp").SeriesId);
            Assert.DoesNotContain(RunSummary.Series(rec), h => h.Key.EndsWith(".load"));
            // The last row has a gap in the temperature: the sample before it.
            Assert.Equal(60 + 298 % 2, RunSummary.Last(rec, "/intelcpu/0/temperature/0"), 3);
            Assert.Equal(20 + 299 % 3, RunSummary.Last(rec, "/intelcpu/0/load/0"), 3);
            Assert.True(double.IsNaN(RunSummary.Last(rec, "/nothing")));
            Assert.Empty(RunSummary.Series(new Recording(), true));
        }

        [Fact]
        public void TailModeReadsTheHeadAndOnlyTheEnd()
        {
            string p = Path.Combine(_dir, "long.csv");
            var t0 = new DateTime(2026, 12, 14, 0, 0, 0);
            // Forced to the disk only every minute: 20000 forced writes take over a minute on Windows.
            using (var w = new RecordingWriter(p, "session", Cols(), null, 60))
                for (int i = 0; i < 20000; i++) w.Write(t0.AddSeconds(i), new[] { (float)i, 1f });
            var r = new RecordingReader(p) { TailBytes = 16 * 1024, KeepLast = 50 };
            r.ReadMore();
            Assert.Equal(2, r.Rec.Series.Count);
            Assert.True(r.Rec.Count < 2000, r.Rec.Count.ToString());
            Assert.Equal(19999f, r.Rec.Series[0].Values[r.Rec.Count - 1]);
            // New rows are read as they come; old ones are dropped.
            using (var fs = new FileStream(p, FileMode.Append))
            using (var sw = new StreamWriter(fs))
                for (int i = 20000; i < 20200; i++) sw.Write(t0.AddSeconds(i).ToString(RecordingWriter.TimeFormat, System.Globalization.CultureInfo.InvariantCulture) + ",," + i + ",1\r\n");
            r.ReadMore();
            Assert.True(r.Rec.Count <= 100);
            Assert.Equal(20199f, r.Rec.Series[0].Values[r.Rec.Count - 1]);
            Assert.Equal(r.Rec.Count, r.Rec.Series[0].Values.Count);
            // Not asked for a long time (the page was hidden): the backlog is skipped too, only its end is read.
            using (var fs = new FileStream(p, FileMode.Append))
            using (var sw = new StreamWriter(fs))
                for (int i = 20200; i < 30000; i++) sw.Write(t0.AddSeconds(i).ToString(RecordingWriter.TimeFormat, System.Globalization.CultureInfo.InvariantCulture) + ",," + i + ",1\r\n");
            r.ReadMore();
            Assert.True(r.Rec.Count <= 100, r.Rec.Count.ToString());
            Assert.Equal(29999f, r.Rec.Series[0].Values[r.Rec.Count - 1]);
            Assert.Equal(r.Rec.Count, r.Rec.Series[1].Values.Count);
        }

        [Fact]
        public void SummaryPrefersTheAverageClockAndFallsBackToTheWholeRun()
        {
            string p = Path.Combine(_dir, "clock.csv");
            var cols = new List<SeriesInfo>
            {
                new SeriesInfo { Id = "/derived/cpu/clock/fastest", Name = "Core clock (fastest)", Hardware = "CPU", Type = "Clock", Unit = "MHz" },
                new SeriesInfo { Id = "/derived/cpu/clock/average", Name = "Core clock (average)", Hardware = "CPU", Type = "Clock", Unit = "MHz" },
            };
            var t0 = new DateTime(2026, 12, 14, 12, 0, 0);
            using (var w = new RecordingWriter(p, "capture", cols, null, 0))
            {
                for (int i = 0; i < 10; i++) w.Write(t0.AddSeconds(i), new[] { 5000f, 4000f });
                // A start marker after the last sample: no sample in the window.
                w.Event(t0.AddSeconds(20), "start: Test (test)");
            }
            var r = RunSummary.Of(RecordingReader.Load(p));
            Assert.Equal("/derived/cpu/clock/average", r.Get("cpu.clock").SeriesId);
            Assert.False(r.HasBenchmark);
            Assert.Equal(4000, r.Get("cpu.clock").Stats.Avg, 3);
        }
    }
}
