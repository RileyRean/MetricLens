using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace MetricLens
{
    // The viewer's translations. Every text the viewer shows is written in English in the code and goes through here:
    //   Loc.T("Open")                     a fixed text;
    //   Loc.F("{0} runs open", n)         a text with values (string.Format with the current culture, so numbers and dates
    //                                     keep the user's format);
    //   Loc.K("Home")                     marks a text that is kept as a key (menu items, section names) and shown later
    //                                     through Loc.Of(key).
    // The English text is the key. A language is one JSON file in src/MetricLens/lang (embedded in the viewer):
    // { "@language": "Deutsch", "Open": "Öffnen", ... }; a missing or empty entry shows the English text.
    // lang/template.json lists every key and is written by the tests from the code (LocTests), which fail when it is out of
    // date, when a Loc call's text is not one plain string literal, or when a translation drops or adds a {0} placeholder.
    // Not translated: the recording format, file names, series ids, log lines, and what the collector writes into files.
    public static class Loc
    {
        // The largest language file read (a translation of every text is well below this).
        public const int MaxFileBytes = 2 * 1024 * 1024;

        static Dictionary<string, string> _map;

        // The language in use: "en" or a language file's code.
        public static string Code { get; private set; } = "en";

        public static string T(string english)
        {
            string t;
            var m = _map;
            if (m != null && english != null && m.TryGetValue(english, out t) && !string.IsNullOrEmpty(t)) return t;
            return english;
        }

        public static string F(string english, params object[] args)
        {
            string f = T(english);
            try { return string.Format(CultureInfo.CurrentCulture, f, args); }
            catch (FormatException)
            {
                // A broken translation must not break the page: the English text instead.
                return string.Format(CultureInfo.CurrentCulture, english, args);
            }
        }

        // A text kept as a key (shown through Of): listed in the template, returned unchanged.
        public static string K(string english) { return english; }

        // The translation of a key that was marked with K (or any text that may have one).
        public static string Of(string key) { return T(key); }

        // English (map null) or a language read with Parse.
        public static void Use(string code, Dictionary<string, string> map)
        {
            _map = map != null && map.Count > 0 ? map : null;
            Code = _map != null && !string.IsNullOrEmpty(code) ? code : "en";
        }

        // A language file: its entries (keys starting with '@' are about the file, not texts) and its "@language" name.
        // Throws on a file that is not a JSON object of strings or is too large.
        public static Dictionary<string, string> Parse(Stream s, out string name)
        {
            var mem = new MemoryStream();
            var buf = new byte[81920];
            int n;
            while ((n = s.Read(buf, 0, buf.Length)) > 0)
            {
                if (mem.Length + n > MaxFileBytes) throw new InvalidDataException("The language file is larger than " + MaxFileBytes + " bytes.");
                mem.Write(buf, 0, n);
            }
            return Parse(Encoding.UTF8.GetString(mem.GetBuffer(), 0, (int)mem.Length), out name);
        }

        public static Dictionary<string, string> Parse(string json, out string name)
        {
            name = null;
            if (json != null && json.Length > MaxFileBytes) throw new InvalidDataException("The language file is too large.");
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            using (var doc = JsonDocument.Parse(json ?? "", new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("A language file is one JSON object.");
                foreach (var p in doc.RootElement.EnumerateObject())
                {
                    if (p.Value.ValueKind != JsonValueKind.String) throw new InvalidDataException("\"" + p.Name + "\" is not a text.");
                    string v = p.Value.GetString();
                    if (p.Name == "@language") { name = v; continue; }
                    if (p.Name.StartsWith("@", StringComparison.Ordinal)) continue;
                    map[p.Name] = v;
                }
            }
            return map;
        }

        // The {0}, {1:0.0} ... placeholders of a text, sorted ("{{" is not one), to compare a translation with its key.
        public static string Placeholders(string text)
        {
            var list = new List<string>();
            if (text == null) return "";
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '{')
                {
                    if (i + 1 < text.Length && text[i + 1] == '{') { i++; continue; }
                    int end = text.IndexOf('}', i);
                    if (end < 0) break;
                    string inner = text.Substring(i + 1, end - i - 1);
                    int cut = inner.IndexOfAny(new[] { ',', ':' });
                    list.Add(cut >= 0 ? inner.Substring(0, cut) : inner);
                    i = end;
                }
            }
            list.Sort(StringComparer.Ordinal);
            return string.Join(",", list);
        }

        // The language for a Windows UI culture among the ones there are ("de-AT" -> "de"), or null for English.
        public static string Pick(CultureInfo ui, IEnumerable<string> codes)
        {
            if (ui == null) return null;
            string best = null;
            foreach (var c in codes)
            {
                if (string.Equals(c, ui.Name, StringComparison.OrdinalIgnoreCase)) return c;
                if (best == null && string.Equals(c, ui.TwoLetterISOLanguageName, StringComparison.OrdinalIgnoreCase)) best = c;
            }
            return best;
        }
    }
}
