using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MetricLens.Data
{
    // The search box of the Recordings page (and the Settings search): every word typed must be found somewhere.
    // "time spy CO" finds a Time Spy run labelled "CO -20". A word starting with # must match a tag ("#repaste").
    // Case and accents do not matter.
    public static class RunSearch
    {
        // The words of a query: split at blanks, "quoted words" kept together.
        public static List<string> Words(string query)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(query)) return list;
            var cur = new System.Text.StringBuilder();
            bool quoted = false;
            foreach (char c in query)
            {
                if (c == '"') { quoted = !quoted; Flush(cur, list); continue; }
                if (!quoted && char.IsWhiteSpace(c)) { Flush(cur, list); continue; }
                cur.Append(c);
            }
            Flush(cur, list);
            return list;
        }

        static void Flush(System.Text.StringBuilder sb, List<string> list)
        {
            string w = sb.ToString().Trim();
            if (w.Length > 0 && w != "#") list.Add(w);
            sb.Clear();
        }

        static readonly CompareInfo Cmp = CultureInfo.InvariantCulture.CompareInfo;
        const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth;

        public static bool Contains(string text, string word)
        {
            return !string.IsNullOrEmpty(text) && !string.IsNullOrEmpty(word) && Cmp.IndexOf(text, word, Loose) >= 0;
        }

        // Whether every word of the query is in one of the texts. An empty query matches everything.
        public static bool Matches(string query, params string[] texts)
        {
            return Matches(Words(query), texts, null);
        }

        // words: from Words(query) (made once for a whole list). Words starting with # look only at the tags.
        public static bool Matches(List<string> words, IList<string> texts, IList<string> tags)
        {
            if (words == null || words.Count == 0) return true;
            foreach (var w in words)
            {
                bool found = false;
                if (w.Length > 1 && w[0] == '#')
                {
                    string t = w.Substring(1);
                    if (tags != null) foreach (var tag in tags) if (Contains(tag, t)) { found = true; break; }
                }
                else
                {
                    if (texts != null) foreach (var x in texts) if (Contains(x, w)) { found = true; break; }
                    if (!found && tags != null) foreach (var tag in tags) if (Contains(tag, w)) { found = true; break; }
                }
                if (!found) return false;
            }
            return true;
        }

        // A recording and what the user said about it: name, benchmark, label, note and tags.
        public static bool Matches(List<string> words, LibraryItem it, RunMeta meta)
        {
            if (words == null || words.Count == 0) return true;
            if (it == null) return false;
            var texts = new List<string> { it.Title, it.Name, it.Benchmark };
            if (meta != null) { texts.Add(meta.Label); texts.Add(meta.Note); }
            return Matches(words, texts, meta != null ? meta.Tags : null);
        }

        // "CO -20, repaste": tags as typed back into the editor.
        public static string TagsText(IEnumerable<string> tags)
        {
            return tags == null ? "" : string.Join(", ", tags.Where(t => !string.IsNullOrWhiteSpace(t)));
        }

        // One line for cards and headers: label, tags and the start of the note ("CO -20 · #repaste · fans on turbo…").
        public static string Summary(RunMeta m, int noteChars = 80)
        {
            if (m == null) return "";
            var parts = new List<string>();
            if (m.Label.Length > 0) parts.Add(m.Label);
            foreach (var t in m.Tags) parts.Add("#" + t);
            if (m.Note.Length > 0)
            {
                string n = m.Note.Replace('\r', ' ').Replace('\n', ' ');
                parts.Add(n.Length > noteChars ? n.Substring(0, noteChars).TrimEnd() + "…" : n);
            }
            return string.Join("  ·  ", parts);
        }
    }
}
