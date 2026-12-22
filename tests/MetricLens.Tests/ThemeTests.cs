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
            foreach (var c in ThemeColors.DarkSlots) Assert.True(ThemeColors.Contrast(c, ThemeColors.DarkSurface) >= 3.0, c + " on the dark card");
            // The extra (ninth) series' grey too.
            Assert.True(ThemeColors.Contrast(Lt("#98A2B0"), ThemeColors.LightSurface) >= 3.0);
            // Each dark slot maps to its light step.
            for (int i = 0; i < ThemeColors.DarkSlots.Length; i++) Assert.Equal(ThemeColors.LightSlots[i], Lt(ThemeColors.DarkSlots[i]));
        }

        [Fact]
        public void TextIsReadableInBothThemes()
        {
            foreach (bool light in new[] { false, true })
            {
                Func<string, string> c = hex => ThemeColors.Map(hex, light);
                // Card, page, the left rail and insets, boxes to fill in.
                foreach (var bg in new[] { "#2D3137", "#24272C", "#1D2024", "#1B1E22" }.Select(c))
                {
                    Assert.True(ThemeColors.Contrast(c("#F0F1F3"), bg) >= 7, "text on " + bg);
                    Assert.True(ThemeColors.Contrast(c("#C8CED6"), bg) >= 7, "menu items on " + bg);
                    Assert.True(ThemeColors.Contrast(c("#B2B9C3"), bg) >= 4.5, "muted text on " + bg);
                    foreach (var status in new[] { "#5CC49C", "#F0C064", "#F6A599" })
                        Assert.True(ThemeColors.Contrast(c(status), bg) >= 4.0, status + " on " + bg);
                }
                // Borders of boxes to fill in, against the box itself.
                Assert.True(ThemeColors.Contrast(c("#6B7380"), c("#1B1E22")) >= 3, "control borders");
                // The text of the main button on its fill, also while the mouse is over it.
                foreach (var fill in new[] { "#F0F1F3", "#DDE0E5" }) Assert.True(ThemeColors.Contrast(c("#16181B"), c(fill)) >= 7, "main button");
            }
        }

        [Fact]
        public void TextOnTheCollectorsColoursIsReadable()
        {
            // Recording, capturing, not recording: dark text on all three, the same in both themes; its main button is dark.
            foreach (var fill in new[] { "#3FAE86", "#E0912A", "#9AA3B0" }) Assert.True(ThemeColors.Contrast("#111315", fill) >= 4.5, fill);
            Assert.True(ThemeColors.Contrast("#F1F2F4", "#111315") >= 7);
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
