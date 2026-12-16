using System;
using System.IO;
using System.Linq;
using MetricLens.Update;
using Xunit;

namespace MetricLens.Tests
{
    public class UpdateTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "metriclens-update-" + Guid.NewGuid().ToString("N"));

        public UpdateTests() { Directory.CreateDirectory(_dir); }
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        const string Release = @"{
            ""tag_name"": ""v0.2.0"", ""html_url"": ""https://github.com/RileyRean/MetricLens/releases/tag/v0.2.0"", ""body"": ""Notes"",
            ""assets"": [
                { ""name"": ""MetricLens.zip.sha256"", ""url"": ""https://api.github.com/assets/2"" },
                { ""name"": ""MetricLens.zip"", ""url"": ""https://api.github.com/assets/1"" },
                { ""name"": ""Other.zip"", ""url"": ""https://api.github.com/assets/3"" }
            ] }";

        [Fact]
        public void FindsNewerReleaseAndItsAssets()
        {
            var r = UpdateRelease.Parse(Release, new Version(0, 1, 0, 0));
            Assert.True(r.Found);
            Assert.True(r.Newer);
            Assert.Equal(new Version(0, 2, 0, 0), r.Latest);
            Assert.Equal("MetricLens.zip", r.AssetName);
            Assert.Equal("https://api.github.com/assets/1", r.AssetUrl);
            Assert.Equal("https://api.github.com/assets/2", r.ShaUrl);
            Assert.False(UpdateRelease.Parse(Release, new Version(0, 2, 0)).Newer);
            Assert.True(UpdateRelease.Parse(Release.Replace("v0.2.0\"", "v0.3.0-beta1\""), new Version(0, 2, 0)).Newer);
            Assert.False(UpdateRelease.Parse(Release.Replace("v0.2.0\"", "latest\""), new Version(0, 1, 0)).Found);
        }

        [Fact]
        public void ReadsChecksumLine()
        {
            Assert.Equal("abc123", UpdateRelease.ShaFrom("abc123  MetricLens.zip\r\n"));
            Assert.Equal("", UpdateRelease.ShaFrom(""));
        }

        [Fact]
        public void RefusesFoldersThatAreNotMetricLensOwn()
        {
            string src = Path.Combine(_dir, "src"), dst = Path.Combine(_dir, "MetricLens");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(dst);
            foreach (var f in new[] { "MetricLens.exe", "MetricLens.Collector.exe", "MetricLens.Core.dll", "README.md" }) File.WriteAllText(Path.Combine(src, f), "");
            foreach (var f in new[] { "MetricLens.exe", "Old.dll", "README.md" }) File.WriteAllText(Path.Combine(dst, f), "");
            Assert.Null(UpdateRelease.InstallFolderProblem(dst, src, new string[0]));

            File.WriteAllText(Path.Combine(dst, "game.exe"), "");
            Assert.Contains("game.exe", UpdateRelease.InstallFolderProblem(dst, src, new string[0]));
            File.Delete(Path.Combine(dst, "game.exe"));

            Directory.CreateDirectory(Path.Combine(dst, "Saves"));
            Assert.Contains("Saves", UpdateRelease.InstallFolderProblem(dst, src, new string[0]));
            Directory.Delete(Path.Combine(dst, "Saves"));

            Assert.NotNull(UpdateRelease.InstallFolderProblem(dst, src, new[] { dst }));
            Assert.Equal("it is the root of a drive", UpdateRelease.InstallFolderProblem(Path.GetPathRoot(dst), src, new string[0]));
        }

        [Fact]
        public void ScriptStopsAndRestartsTheService()
        {
            var lines = UpdateRelease.Script(@"C:\up\files", @"C:\Program Files\MetricLens", @"C:\Program Files\MetricLens\MetricLens.exe", 1234, "MetricLens", true, @"C:\ProgramData\MetricLens Update\previous", @"C:\ProgramData\MetricLens Update\update-failed.txt");
            string all = string.Join("\n", lines);
            int stop = Array.FindIndex(lines, l => l.StartsWith("sc stop"));
            int copy = Array.FindIndex(lines, l => l.Contains("\"%SRC%\" \"%DST%\""));
            int start = Array.FindIndex(lines, l => l.Contains("sc start"));
            Assert.True(stop >= 0 && copy > stop && start > copy);
            Assert.Contains("set \"RESTART=1\"", all);
            Assert.DoesNotContain(lines, l => l.TrimStart().StartsWith("if") && l.Contains("("));
            // Nothing is written next to the program folder (the folder above it may be open to users).
            Assert.DoesNotContain(".previous", all);
            Assert.DoesNotContain("%DST%.", all);
        }
    }
}
