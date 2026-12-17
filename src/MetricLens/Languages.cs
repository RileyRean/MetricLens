using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MetricLens.Viewer
{
    // The languages built into the viewer: lang/<code>.json files embedded as resources (English is the code itself, so it
    // has no file; lang/template.json lists every text and is not embedded). Settings, Appearance chooses one, or "System"
    // for Windows' display language when there is a file for it. See MetricLens.Loc.
    public static class Languages
    {
        public const string WindowsLanguage = "", English = "en";
        const string Prefix = "MetricLens.Viewer.lang.", Suffix = ".json";

        public sealed class Entry
        {
            public string Code = "", Name = "";
        }

        // English first, then the embedded languages by name.
        public static List<Entry> Available()
        {
            var list = new List<Entry>();
            foreach (string code in Codes())
            {
                string name;
                try { if (Read(code, out name) == null) continue; }
                catch (Exception ex) { Log.Warn("Language " + code + " not usable: " + ex.Message); continue; }
                list.Add(new Entry { Code = code, Name = string.IsNullOrWhiteSpace(name) ? code : name });
            }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            list.Insert(0, new Entry { Code = English, Name = "English" });
            return list;
        }

        static IEnumerable<string> Codes()
        {
            foreach (string r in typeof(Languages).Assembly.GetManifestResourceNames())
                if (r.StartsWith(Prefix, StringComparison.Ordinal) && r.EndsWith(Suffix, StringComparison.Ordinal))
                {
                    string code = r.Substring(Prefix.Length, r.Length - Prefix.Length - Suffix.Length);
                    if (code != "template" && code != English) yield return code;
                }
        }

        static Dictionary<string, string> Read(string code, out string name)
        {
            name = null;
            using (var s = typeof(Languages).Assembly.GetManifestResourceStream(Prefix + code + Suffix))
                return s == null ? null : Loc.Parse(s, out name);
        }

        // The language for a setting: a language's code, English, or System (Windows' display language when there is a
        // file for it, else English).
        public static string Resolve(string setting)
        {
            if (string.Equals(setting, English, StringComparison.OrdinalIgnoreCase)) return English;
            var codes = Codes().ToList();
            if (!string.IsNullOrEmpty(setting))
                return codes.FirstOrDefault(c => string.Equals(c, setting, StringComparison.OrdinalIgnoreCase)) ?? English;
            return Loc.Pick(CultureInfo.CurrentUICulture, codes) ?? English;
        }

        // Switches the texts. True when the language changed (the caller rebuilds the window).
        public static bool Apply(string setting)
        {
            string code = Resolve(setting);
            if (code == Loc.Code) return false;
            Dictionary<string, string> map = null;
            if (code != English)
            {
                string name;
                try { map = Read(code, out name); }
                catch (Exception ex) { Log.Warn("Language " + code + " not loaded: " + ex.Message); map = null; }
            }
            string before = Loc.Code;
            Loc.Use(code, map);
            return Loc.Code != before;
        }
    }
}
