using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MetricLens.Collector;
using Xunit;

namespace MetricLens.Tests
{
    // The changes bar's list (SettingsChanges): nothing for a copy, one line for each changed setting, and no setting that
    // can change without a line.
    public class SettingsChangesTests
    {
        [Fact]
        public void ACopyHasNoChanges()
        {
            var s = new CollectorSettings();
            Assert.Empty(SettingsChanges.Diff(s, SettingsChanges.Copy(s)));
        }

        [Fact]
        public void ACopySharesNothing()
        {
            var s = new CollectorSettings();
            var c = SettingsChanges.Copy(s);
            c.Benchmarks[0].Processes.Add("other");
            c.AutoTypes.Clear();
            Assert.DoesNotContain("other", s.Benchmarks[0].Processes);
            Assert.NotEmpty(s.AutoTypes);
        }

        [Fact]
        public void ShowsOldAndNewValues()
        {
            var a = new CollectorSettings { IntervalMs = 1000, KeepCapturesDays = 90, CaptureGames = true };
            var b = SettingsChanges.Copy(a);
            b.IntervalMs = 2000;
            b.KeepCapturesDays = 0;
            b.CaptureGames = false;
            Assert.Equal(new[] { "Reading interval: 1 s → 2 s", "Game captures: on → off", "Delete captures after: 90 days → never" },
                SettingsChanges.Diff(a, b).Select(c => c.ToString()).ToArray());
        }

        [Fact]
        public void TheOrderOfChosenSensorsIsNoChange()
        {
            var a = new CollectorSettings { Include = new List<string> { "/a", "/b" } };
            var b = SettingsChanges.Copy(a);
            b.Include.Reverse();
            Assert.Empty(SettingsChanges.Diff(a, b));
            b.Include.Remove("/a");
            Assert.Equal("Recorded sensors", Assert.Single(SettingsChanges.Diff(a, b)).ToString());
        }

        // Settings added later must get a line too: every property but the ones that are not choices.
        [Fact]
        public void EverySettingIsListed()
        {
            var notChoices = new[] { "Version", "OldRecordingsFolders" };
            foreach (var p in typeof(CollectorSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite && !notChoices.Contains(p.Name)))
            {
                var a = new CollectorSettings();
                var b = new CollectorSettings();
                object v = p.GetValue(b);
                if (v is bool) p.SetValue(b, !(bool)v);
                else if (v is int) p.SetValue(b, (int)v + 7);
                else if (v is string) p.SetValue(b, "D:\\Other");
                else if (v is List<string>) ((List<string>)v).Add("something new");
                else if (v is List<BenchmarkRule>) ((List<BenchmarkRule>)v).Add(new BenchmarkRule("New", "new"));
                else if (v is List<AlertRule>) ((List<AlertRule>)v).RemoveAt(0);
                else Assert.Fail("No example for " + p.Name);
                Assert.True(SettingsChanges.Diff(a, b).Count == 1, p.Name + " has no line in SettingsChanges");
            }
        }
    }
}
