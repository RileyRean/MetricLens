using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace MetricLens.Tests
{
    // The translation system (Loc) and its files: lang/template.json must list exactly the texts of the viewer's Loc.T,
    // Loc.F and Loc.K calls. To write it after changing texts: METRICLENS_WRITE_TEMPLATE=1 dotnet test --filter LocTests
    public class LocTests
    {
        static string Viewer { get { return Path.Combine(SourceTree.Root, "src", "MetricLens"); } }
        static string TemplatePath { get { return Path.Combine(Viewer, "lang", "template.json"); } }

        // Every text of a Loc call in the viewer's code, and the calls that are not one plain string literal.
        internal static SortedSet<string> Keys(out List<string> bad)
        {
            var keys = new SortedSet<string>(StringComparer.Ordinal);
            bad = new List<string>();
            foreach (var f in SourceTree.Files(Viewer, "*.cs"))
            {
                string src = File.ReadAllText(f);
                foreach (Match m in Regex.Matches(src, @"(?<![\w.])Loc\.([TFK])\("))
                {
                    int i = m.Index + m.Length;
                    string where = Path.GetFileName(f) + ":" + (src.Take(m.Index).Count(c => c == '\n') + 1);
                    while (i < src.Length && char.IsWhiteSpace(src[i])) i++;
                    string text;
                    int end;
                    if (i >= src.Length || src[i] != '"' || !Literal(src, i, out text, out end)) { bad.Add(where + " (not a plain \"...\" literal)"); continue; }
                    while (end < src.Length && char.IsWhiteSpace(src[end])) end++;
                    char next = end < src.Length ? src[end] : '\0';
                    if (next != ')' && !(m.Groups[1].Value == "F" && next == ',')) { bad.Add(where + " (more than one literal: \"" + text + "\")"); continue; }
                    if (text.Trim().Length == 0) { bad.Add(where + " (empty text)"); continue; }
                    keys.Add(text);
                }
            }
            return keys;
        }

        // A regular C# string literal starting at src[at] (the quote): its value and the index after it.
        static bool Literal(string src, int at, out string value, out int end)
        {
            var sb = new StringBuilder();
            int i = at + 1;
            value = null;
            end = -1;
            while (i < src.Length)
            {
                char c = src[i];
                if (c == '"') { value = sb.ToString(); end = i + 1; return true; }
                if (c == '\n') return false;
                if (c != '\\') { sb.Append(c); i++; continue; }
                if (i + 1 >= src.Length) return false;
                char e = src[i + 1];
                i += 2;
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case '0': sb.Append('\0'); break;
                    case '\\': sb.Append('\\'); break;
                    case '"': sb.Append('"'); break;
                    case '\'': sb.Append('\''); break;
                    case 'u':
                        if (i + 4 > src.Length) return false;
                        sb.Append((char)int.Parse(src.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: return false;
                }
            }
            return false;
        }

        internal static string TemplateText(IEnumerable<string> keys)
        {
            var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                w.WriteStartObject();
                w.WriteString("@language", "");
                w.WriteString("@about", "Every text of the MetricLens viewer. Copy this file to <code>.json (de.json, fr.json, ...), put the language's own name in @language and the translations in the values. An empty value shows the English text. Keep {0}, {1} ... and line breaks (\\n). Written by the tests (LocTests).");
                foreach (var k in keys) w.WriteString(k, "");
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray()).Replace("\r\n", "\n") + "\n";
        }

        [Fact]
        public void EveryLocCallIsOnePlainLiteral()
        {
            List<string> bad;
            Keys(out bad);
            Assert.True(bad.Count == 0, "Loc calls that the template cannot list: " + string.Join("; ", bad));
        }

        // Texts that look like English prose but are not shown as such (font names, keys).
        static readonly HashSet<string> NotShown = new HashSet<string>(StringComparer.Ordinal) { "Segoe MDL2 Assets", "Start of the recording" };

        // A guard for code added later: a string literal that reads like a sentence (a capitalised word and two more) must
        // go through Loc, unless it is on a log line, in a throw, or in the picture mode (UiShots, not shown to users).
        [Fact]
        public void SentencesInTheViewerGoThroughLoc()
        {
            var sentence = new Regex("\"([A-Z][a-z'’]+(?: [A-Za-z'’…,.:;()0-9-]+){2,})\"");
            var found = new List<string>();
            foreach (var f in SourceTree.Files(Viewer, "*.cs"))
            {
                if (Path.GetFileName(f) == "UiShots.cs") continue;
                int n = 0;
                foreach (var line in File.ReadLines(f))
                {
                    n++;
                    string t = line.Trim();
                    if (t.StartsWith("//", StringComparison.Ordinal) || line.Contains("Log.") || line.Contains("throw ")) continue;
                    foreach (Match m in sentence.Matches(line))
                    {
                        if (NotShown.Contains(m.Groups[1].Value)) continue;
                        if (Regex.IsMatch(line.Substring(0, m.Index), @"Loc\.[TFK]\(\s*$")) continue;
                        found.Add(Path.GetFileName(f) + ":" + n + " " + m.Value);
                    }
                }
            }
            Assert.True(found.Count == 0, "Texts not going through Loc.T / Loc.F: " + string.Join("; ", found.Take(20)));
        }

        [Fact]
        public void TemplateListsEveryText()
        {
            List<string> bad;
            var keys = Keys(out bad);
            Assert.True(keys.Count > 100, "Hardly any texts found: " + keys.Count);
            string want = TemplateText(keys);
            if (Environment.GetEnvironmentVariable("METRICLENS_WRITE_TEMPLATE") == "1")
            {
                Directory.CreateDirectory(Path.GetDirectoryName(TemplatePath));
                File.WriteAllText(TemplatePath, want, new UTF8Encoding(false));
            }
            Assert.True(File.Exists(TemplatePath), "lang/template.json is missing: METRICLENS_WRITE_TEMPLATE=1 dotnet test --filter LocTests");
            string have = File.ReadAllText(TemplatePath).Replace("\r\n", "\n");
            if (have == want) return;
            string name;
            var listed = new HashSet<string>(Loc.Parse(have, out name).Keys, StringComparer.Ordinal);
            var missing = keys.Where(k => !listed.Contains(k)).Take(20).ToList();
            var extra = listed.Where(k => !keys.Contains(k)).Take(20).ToList();
            Assert.Fail("lang/template.json is out of date (METRICLENS_WRITE_TEMPLATE=1 dotnet test --filter LocTests writes it). Missing: "
                + string.Join(" | ", missing) + ". No longer used: " + string.Join(" | ", extra));
        }

        [Fact]
        public void LanguageFilesFitTheTemplate()
        {
            List<string> bad;
            var keys = Keys(out bad);
            string dir = Path.Combine(Viewer, "lang");
            foreach (var f in Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json") : new string[0])
            {
                if (Path.GetFileName(f) == "template.json") continue;
                string name;
                Dictionary<string, string> map;
                using (var s = File.OpenRead(f)) map = Loc.Parse(s, out name);
                Assert.False(string.IsNullOrWhiteSpace(name), Path.GetFileName(f) + " has no @language name");
                foreach (var kv in map)
                {
                    Assert.True(keys.Contains(kv.Key), Path.GetFileName(f) + ": not a text of the viewer (any more): " + kv.Key);
                    if (!string.IsNullOrEmpty(kv.Value))
                        Assert.True(Loc.Placeholders(kv.Key) == Loc.Placeholders(kv.Value), Path.GetFileName(f) + ": the placeholders differ in " + kv.Key);
                }
            }
        }

        [Fact]
        public void TranslatesAndFallsBackToEnglish()
        {
            string name;
            var map = Loc.Parse("{ \"@language\": \"Test\", \"Open\": \"Öffnen\", \"Empty\": \"\", \"{0} runs\": \"{0} Läufe\", \"{0} of {1}\": \"{0} von {2}\" }", out name);
            Assert.Equal("Test", name);
            Assert.False(map.ContainsKey("@language"));
            try
            {
                Loc.Use("xx", map);
                Assert.Equal("xx", Loc.Code);
                Assert.Equal("Öffnen", Loc.T("Open"));
                Assert.Equal("Empty", Loc.T("Empty"));
                Assert.Equal("Not there", Loc.T("Not there"));
                Assert.Equal("3 Läufe", Loc.F("{0} runs", 3));
                // A translation with a wrong placeholder: the English text, not an exception.
                Assert.Equal("1 of 2", Loc.F("{0} of {1}", 1, 2));
                Assert.Equal("Home", Loc.K("Home"));
            }
            finally { Loc.Use("en", null); }
            Assert.Equal("en", Loc.Code);
            Assert.Equal("Open", Loc.T("Open"));
        }

        [Fact]
        public void RefusesBadFiles()
        {
            string name;
            Assert.ThrowsAny<Exception>(() => Loc.Parse("[\"a\"]", out name));
            Assert.ThrowsAny<Exception>(() => Loc.Parse("{ \"a\": 1 }", out name));
            Assert.ThrowsAny<Exception>(() => Loc.Parse(new MemoryStream(new byte[Loc.MaxFileBytes + 10]), out name));
        }

        [Fact]
        public void PicksTheWindowsLanguage()
        {
            var codes = new[] { "de", "pt-BR" };
            Assert.Equal("de", Loc.Pick(new CultureInfo("de-AT"), codes));
            Assert.Equal("pt-BR", Loc.Pick(new CultureInfo("pt-BR"), codes));
            Assert.Null(Loc.Pick(new CultureInfo("fr-FR"), codes));
            Assert.Equal("0,1", Loc.Placeholders("{1:0.0} and {0} {{not}}"));
        }
    }
}
