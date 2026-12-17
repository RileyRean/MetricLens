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
            var lines = UpdateRelease.Script(@"C:\up\files", @"C:\Program Files\MetricLens", @"C:\Program Files\MetricLens\MetricLens.exe", 1234, "MetricLens", true, @"C:\ProgramData\MetricLens Update\previous", @"C:\ProgramData\MetricLens Update\update-failed.txt", @"C:\Windows\System32");
            string all = string.Join("\n", lines);
            int stop = Array.FindIndex(lines, l => l.StartsWith("\"C:\\Windows\\System32\\sc.exe\" stop"));
            int copy = Array.FindIndex(lines, l => l.Contains("\"%SRC%\" \"%DST%\""));
            int start = Array.FindIndex(lines, l => l.Contains("sc.exe\" start"));
            Assert.True(stop >= 0 && copy > stop && start > copy);
            Assert.Contains("set \"RESTART=1\"", all);
            Assert.DoesNotContain(lines, l => l.TrimStart().StartsWith("if") && l.Contains("("));
            // Nothing is written next to the program folder (the folder above it may be open to users).
            Assert.DoesNotContain(".previous", all);
            Assert.DoesNotContain("%DST%.", all);
        }

        // The script runs elevated: every program by its full path in system32, never found through PATH or the current
        // folder, and never %SystemRoot% (an environment variable).
        [Fact]
        public void ScriptNamesProgramsByFullPath()
        {
            var lines = UpdateRelease.Script(@"C:\up\files", @"C:\Program Files\MetricLens", @"C:\Program Files\MetricLens\MetricLens.exe", 1234, "MetricLens", true, @"C:\ProgramData\MetricLens Update\previous", @"C:\ProgramData\MetricLens Update\update-failed.txt", @"C:\Windows\System32\");
            string all = string.Join("\n", lines);
            foreach (var tool in new[] { "chcp.com", "tasklist.exe", "findstr.exe", "timeout.exe", "sc.exe", "find.exe", "robocopy.exe" })
                Assert.Contains("\"C:\\Windows\\System32\\" + tool + "\"", all);
            Assert.DoesNotContain("SystemRoot", all, StringComparison.OrdinalIgnoreCase);
            // Pipes start cmd through %COMSPEC%: set before the first pipe.
            int comspec = Array.FindIndex(lines, l => l == "set \"COMSPEC=C:\\Windows\\System32\\cmd.exe\"");
            Assert.True(comspec >= 0 && comspec < Array.FindIndex(lines, l => l.Contains("|")));
            var bare = new System.Text.RegularExpressions.Regex(@"(^|[|&]\s*|\s)(chcp|tasklist|findstr|timeout|sc|find|robocopy)(\.exe|\.com)?\s");
            foreach (var l in lines)
                if (!l.StartsWith("set ") && !l.StartsWith("echo ")) Assert.DoesNotMatch(bare, l);
        }

        [Theory]
        [InlineData(@"C:\Program Files\Metric%PATH%Lens")]
        [InlineData(@"C:\Program Files\Metric^Lens")]
        [InlineData(@"C:\Program Files\Metric!Lens")]
        [InlineData("C:\\Program Files\\Metric\"Lens")]
        public void PathsCmdWouldReadAsCodeAreRefused(string bad)
        {
            Assert.Contains("cannot use", UpdateRelease.ScriptPathProblem(bad));
            Assert.Null(UpdateRelease.ScriptPathProblem(@"C:\Program Files\MetricLens (x64) & co"));
            Assert.Throws<ArgumentException>(() => UpdateRelease.Script(@"C:\up\files", bad, bad + @"\MetricLens.exe", 1, "MetricLens", false, @"C:\b", @"C:\n.txt", @"C:\Windows\System32"));
            Assert.Throws<ArgumentException>(() => UpdateRelease.Script(@"C:\up\files", @"C:\MetricLens", @"C:\MetricLens\MetricLens.exe", 1, "MetricLens", false, bad, @"C:\n.txt", @"C:\Windows\System32"));
            Assert.Throws<ArgumentException>(() => UpdateRelease.Script(bad, @"C:\MetricLens", @"C:\MetricLens\MetricLens.exe", 1, "MetricLens", false, @"C:\b", @"C:\n.txt", @"C:\Windows\System32"));
        }

        [Fact]
        public void InstallFolderWithScriptCharactersIsRefused()
        {
            string src = Path.Combine(_dir, "src"), dst = Path.Combine(_dir, "Metric%Lens");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(dst);
            File.WriteAllText(Path.Combine(src, "MetricLens.exe"), "");
            Assert.Contains("'%'", UpdateRelease.InstallFolderProblem(dst, src, new string[0]));
            Assert.Contains("'!'", UpdateRelease.InstallFolderProblem(Path.Combine(_dir, "MetricLens"), Path.Combine(_dir, "s!rc"), new string[0]));
        }
    }
}
