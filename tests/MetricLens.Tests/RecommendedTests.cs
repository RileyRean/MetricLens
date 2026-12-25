using System.Collections.Generic;
using System.Linq;
using MetricLens.Data;
using Xunit;

namespace MetricLens.Tests
{
    public class RecommendedTests
    {
        static SeriesInfo S(string id, string name, string type) { return new SeriesInfo { Id = id, Name = name, Type = type, Hardware = "Test" }; }

        static List<string> Names(IEnumerable<SeriesInfo> series) { return Recommended.Pick(series).Select(s => s.Name).ToList(); }

        [Fact]
        public void Amd_cores_and_effective_clocks_are_left_out_but_their_average_stays()
        {
            var list = new List<SeriesInfo>
            {
                S("/amdcpu/0/temperature/2", "Core (Tctl/Tdie)", "Temperature"), S("/amdcpu/0/load/0", "CPU Total", "Load"), S("/amdcpu/0/load/1", "CPU Core Max", "Load"),
                S("/amdcpu/0/power/0", "Package", "Power"), S("/amdcpu/0/clock/1", "Cores (Average)", "Clock"), S("/amdcpu/0/clock/2", "Cores (Average Effective)", "Clock"),
                S(SensorHub.ClockAvgId, "Core clock (average)", "Clock"), S("/lpc/x/0/fan/0", "Fan #1", "Fan")
            };
            for (int c = 1; c <= 8; c++)
            {
                list.Add(S("/amdcpu/0/clock/" + (10 + c), "Core #" + c, "Clock"));
                list.Add(S("/amdcpu/0/clock/" + (30 + c), "Core #" + c + " (Effective)", "Clock"));
                list.Add(S("/amdcpu/0/power/" + c, "Core #" + c, "Power"));
            }
            Assert.Equal(new[] { "Core (Tctl/Tdie)", "CPU Total", "Package", "Cores (Average Effective)", "Core clock (average)", "Fan #1" }, Names(list));
        }

        [Fact]
        public void The_cpus_average_clock_stays_when_metriclens_has_none()
        {
            var list = Enumerable.Range(1, 16).Select(c => S("/amdcpu/0/clock/" + c, "Core #" + c, "Clock")).ToList();
            list.Add(S("/amdcpu/0/clock/99", "Cores (Average)", "Clock"));
            Assert.Equal(new[] { "Cores (Average)" }, Names(list));
        }

        [Fact]
        public void Intel_core_temperatures_and_virtual_memory_are_left_out()
        {
            var list = new List<SeriesInfo> { S("/intelcpu/0/temperature/0", "CPU Package", "Temperature"), S("/ram/load/0", "Memory", "Load"), S("/vram/load/0", "Memory", "Load"), S("/gpu-nvidia/0/temperature/2", "GPU Hot Spot", "Temperature") };
            for (int c = 1; c <= 8; c++)
            {
                list.Add(S("/intelcpu/0/temperature/" + c, "CPU Core #" + c, "Temperature"));
                list.Add(S("/intelcpu/0/temperature/" + (20 + c), "CPU Core #" + c + " Distance to TjMax", "Temperature"));
            }
            Assert.Equal(new[] { "/intelcpu/0/temperature/0", "/ram/load/0", "/gpu-nvidia/0/temperature/2" }, Recommended.Pick(list).Select(s => s.Id));
        }

        [Fact]
        public void A_small_or_unknown_recording_is_never_empty()
        {
            Assert.Empty(Recommended.Pick(null));
            var small = Enumerable.Range(1, Recommended.ShowAll).Select(i => S("x" + i, "Value " + i, "Value")).ToList();
            Assert.Equal(small.Count, Recommended.Pick(small).Count);
            small.Add(S("y", "Value y", "Value"));
            Assert.Equal(8, Recommended.Pick(small).Count);
        }

        [Fact]
        public void Recommended_recording_is_a_new_installations_choice_and_has_every_core()
        {
            var s = new CollectorSettings();
            Assert.True(s.HasRecommendedSensors());
            var core = new SensorInfo { Id = "/amdcpu/0/clock/5", Name = "Core #5 (Effective)", Type = "Clock" };
            s.SetRecorded(core, false);
            Assert.False(s.HasRecommendedSensors());
            s.AutoTypes.Add("Voltage");
            s.Derived = false;
            s.KeepSessionsDays = 12;
            s.UseRecommendedSensors();
            Assert.True(s.HasRecommendedSensors());
            Assert.True(s.IsRecorded(core));
            Assert.Equal(new CollectorSettings().ColumnsKey(), s.ColumnsKey());
            Assert.Equal(12, s.KeepSessionsDays);
        }
    }
}
