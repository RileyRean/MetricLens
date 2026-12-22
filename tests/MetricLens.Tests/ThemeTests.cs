using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace MetricLens.Tests
{
    // The light theme's colours (ThemeColors): contrast on the light card, and a light value for every colour the viewer's
    // sources use, so nothing stays dark in the light theme by being forgotten.
    public class ThemeTests
    {
        static string Lt(string dark) { return ThemeColors.Map(dark, true); }

        [Fact]
        public void LightSeriesColoursHaveThreeToOneOnTheLightBackgrounds()
        {
            Assert.Equal(ThemeColors.DarkSlots.Length, ThemeColors.LightSlots.Length);
            foreach (var c in ThemeColors.LightSlots)
            {
                Assert.True(ThemeColors.Contrast(c, ThemeColors.LightSurface) >= 3.0, c + " on the light card");
                Assert.True(ThemeColors.Contrast(c, ThemeColors.LightPage) >= 3.0, c + " on the light page");
            }
            // The extra (ninth) series' grey too.
            Assert.True(ThemeColors.Contrast(Lt("#8A8A8A"), ThemeColors.LightSurface) >= 3.0);
            // Each dark slot maps to its light step.
            for (int i = 0; i < ThemeColors.DarkSlots.Length; i++) Assert.Equal(ThemeColors.LightSlots[i], Lt(ThemeColors.DarkSlots[i]));
        }

        [Fact]
        public void LightTextIsReadable()
        {
            foreach (var bg in new[] { ThemeColors.LightSurface, ThemeColors.LightPage, Lt("#1E1F24") })
            {
                Assert.True(ThemeColors.Contrast(Lt("#E6E6E6"), bg) >= 7, "text on " + bg);
                Assert.True(ThemeColors.Contrast(Lt("#A8A8A8"), bg) >= 4.5, "muted text on " + bg);
                foreach (var status in new[] { "#7BD88F", "#FFB74D", "#FF6E6E" })
                    Assert.True(ThemeColors.Contrast(Lt(status), bg) >= 4.0, status + " on " + bg);
            }
            // The left menu: headings and items on its panel (over the page), dark and light; borders of boxes to fill in.
            Assert.True(ThemeColors.Contrast("#F4F4F6", "#121214") >= 7 && ThemeColors.Contrast(Lt("#F4F4F6"), ThemeColors.LightPage) >= 7, "menu headings");
            Assert.True(ThemeColors.Contrast("#C4C4CA", "#121214") >= 7 && ThemeColors.Contrast(Lt("#C4C4CA"), ThemeColors.LightPage) >= 7, "menu items");
            Assert.True(ThemeColors.Contrast("#707070", "#242424") >= 3 && ThemeColors.Contrast(Lt("#707070"), ThemeColors.LightSurface) >= 3, "control borders");
            // White text on the accent stays readable (Primary buttons, chosen segments).
            Assert.True(ThemeColors.Contrast("#FFFFFF", "#3A5FCD") >= 4.5);
        }

        [Fact]
        public void DarkStaysAsItIs()
        {
            foreach (var kv in ThemeColors.Light) Assert.Equal(kv.Key, ThemeColors.Map(kv.Key, false));
        }

        [Fact]
        public void EveryColourInTheViewerHasALightValue()
        {
            string viewer = Path.Combine(SourceTree.Root, "src", "MetricLens");
            var files = SourceTree.Files(viewer, "*.cs").Concat(SourceTree.Files(viewer, "*.xaml")).ToList();
            Assert.Contains(files, f => f.EndsWith("App.xaml", StringComparison.Ordinal));
            var missing = files.SelectMany(f => Regex.Matches(File.ReadAllText(f), "[\"']#([0-9A-Fa-f]{8}|[0-9A-Fa-f]{6})[\"']").Cast<Match>()
                    .Select(m => m.Value.Trim('"', '\'').ToUpperInvariant() + " in " + Path.GetFileName(f)))
                .Where(x => { string hex = x.Substring(0, x.IndexOf(' ')); return !ThemeColors.Light.ContainsKey(hex) && !ThemeColors.Same.Contains(hex); })
                .Distinct().ToList();
            Assert.True(missing.Count == 0, "Colours without a light value (add them to ThemeColors.Light or Same): " + string.Join(", ", missing));
        }
    }

    // The repository's source files, for tests that check the code itself.
    static class SourceTree
    {
        public static string Root
        {
            get
            {
                var d = new DirectoryInfo(AppContext.BaseDirectory);
                while (d != null && !File.Exists(Path.Combine(d.FullName, "MetricLens.sln"))) d = d.Parent;
                if (d == null) throw new InvalidOperationException("MetricLens.sln not found above " + AppContext.BaseDirectory);
                return d.FullName;
            }
        }

        // Files below a folder, without build output.
        public static string[] Files(string dir, string pattern)
        {
            string sep = Path.DirectorySeparatorChar.ToString();
            return Directory.GetFiles(dir, pattern, SearchOption.AllDirectories)
                .Where(f => !f.Contains(sep + "obj" + sep) && !f.Contains(sep + "bin" + sep))
                .OrderBy(f => f, StringComparer.Ordinal).ToArray();
        }
    }
}
