using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace MetricLens
{
    // The settings RogControl (the same author's laptop control app) has in effect, published by RogControl in a small
    // file so each capture can say how the laptop was set up: %ProgramData%\RogControl\state.json, for example
    //   { "version": 1, "updated": "2026-12-17T19:30:00Z", "profile": "Performance", "powerMode": "Turbo",
    //     "fanMode": "Turbo", "gpuMode": "Ultimate", "curveOptimizer": [-20, -20, -15, -15, -10, -10, -10, -10] }
    // When a capture starts and the file is there, the collector writes each known field as a "# rog.<field>,<value>"
    // line into the capture. The collector runs as SYSTEM and the capture can be read by every user, so the file is read
    // only when it is a plain file (no link, one name), at most MaxBytes, fresh (updated within MaxAge) and, on Windows,
    // only Administrators, SYSTEM or TrustedInstaller can change it and its folder. Values are cut short; unknown fields
    // are ignored.
    public static class RogControlState
    {
        public const long MaxBytes = 64 * 1024;
        public const int MaxValue = 64, MaxCores = 64;
        public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);
        public const string Prefix = "rog.";

        // The fields read, in the order they are written and shown, with their labels.
        public static readonly string[] Fields = { "profile", "powerMode", "fanMode", "gpuMode", "curveOptimizer", "cpuBoost", "cpuPowerLimitW", "gpuPowerLimitW" };
        static readonly string[] Labels = { "Profile", "Power", "Fans", "GPU", "CO", "Boost", "CPU limit", "GPU limit" };

        public static string DefaultPath
        {
            get
            {
                string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                if (string.IsNullOrEmpty(pd)) pd = "/var/lib";
                return Path.Combine(pd, "RogControl", "state.json");
            }
        }

        // The meta lines for a capture, or an empty list with the reason in why (no file is not an error: why is "").
        // Never throws.
        public static List<KeyValuePair<string, string>> Read(string path, DateTime nowUtc, out string why)
        {
            why = "";
            var none = new List<KeyValuePair<string, string>>();
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return none;
                if (!Paths.IsPlainFile(path)) { why = "it is a link to another place"; return none; }
                string dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (Paths.HasLink(dir)) { why = "its folder is a link to another place"; return none; }
                byte[] bytes;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (OperatingSystem.IsWindows())
                    {
                        why = WindowsCheck(fs, path, dir);
                        if (why != null) return none;
                        why = "";
                    }
                    if (fs.Length > MaxBytes) { why = "it is larger than " + (MaxBytes / 1024) + " KB"; return none; }
                    bytes = new byte[MaxBytes + 1];
                    int n = 0;
                    while (n < bytes.Length) { int r = fs.Read(bytes, n, bytes.Length - n); if (r <= 0) break; n += r; }
                    if (n > MaxBytes) { why = "it is larger than " + (MaxBytes / 1024) + " KB"; return none; }
                    Array.Resize(ref bytes, n);
                }
                return Parse(bytes, nowUtc, out why);
            }
            catch (Exception ex)
            {
                why = "it could not be read (" + ex.Message + ")";
                return none;
            }
        }

        // On Windows: the open file must be the file itself (no link) with one name (a second name could be any file the
        // writer could read but other users cannot), and nobody but Administrators, SYSTEM and TrustedInstaller may change it
        // or its folder (a user could otherwise write values that show up in every capture).
        // Tests replace who-may-change checks (their temporary folders are open to the test user); null means WinAcl.ItemProblem.
        internal static Func<string, string> AclProblem;

        static string WindowsCheck(FileStream fs, string path, string dir)
        {
            Func<string, string> problem = AclProblem ?? (x => WinAcl.ItemProblem(x));
            if (WinAcl.IsLink(fs.SafeFileHandle)) return "it is a link to another place";
            if (WinAcl.NameCount(fs.SafeFileHandle) != 1) return "it has more than one name (a hard link)";
            string p = problem(dir);
            if (p != null) return "its folder may be changed by others (" + p + ")";
            p = problem(path);
            if (p != null) return "it may be changed by others (" + p + ")";
            return null;
        }

        public static List<KeyValuePair<string, string>> Parse(byte[] json, DateTime nowUtc, out string why)
        {
            why = "";
            var list = new List<KeyValuePair<string, string>>();
            if (json == null || json.Length == 0) { why = "it is empty"; return list; }
            if (json.Length > MaxBytes) { why = "it is larger than " + (MaxBytes / 1024) + " KB"; return list; }
            JsonDocument doc;
            try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
            catch (Exception ex) { why = "it is not valid JSON (" + ex.Message + ")"; return list; }
            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) { why = "it is not a JSON object"; return list; }
                JsonElement updated;
                DateTimeOffset when;
                if (!TryGet(root, "updated", out updated) || updated.ValueKind != JsonValueKind.String
                    || !DateTimeOffset.TryParse(updated.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out when))
                {
                    why = "it has no \"updated\" time";
                    return list;
                }
                var age = nowUtc - when.UtcDateTime;
                if (age > MaxAge) { why = "it is stale (updated " + Math.Round(age.TotalMinutes) + " minutes ago)"; return list; }
                if (age < TimeSpan.FromMinutes(-2)) { why = "its \"updated\" time is in the future"; return list; }
                foreach (var f in Fields)
                {
                    JsonElement v;
                    if (!TryGet(root, f, out v)) continue;
                    string s = Value(v);
                    if (s.Length > 0) list.Add(new KeyValuePair<string, string>(Prefix + f, s));
                }
                if (list.Count == 0) why = "it names no known setting";
            }
            return list;
        }

        static bool TryGet(JsonElement o, string name, out JsonElement v)
        {
            foreach (var p in o.EnumerateObject())
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) { v = p.Value; return true; }
            v = default(JsonElement);
            return false;
        }

        // A string, number or boolean as text; an array of numbers (curve optimizer per core) as "-20 -20 -15". Cut to
        // MaxValue characters, one line, no separators that would end a cell.
        static string Value(JsonElement v)
        {
            string s;
            switch (v.ValueKind)
            {
                case JsonValueKind.String: s = v.GetString() ?? ""; break;
                case JsonValueKind.Number: s = Number(v); break;
                case JsonValueKind.True: s = "on"; break;
                case JsonValueKind.False: s = "off"; break;
                case JsonValueKind.Array:
                    var parts = new List<string>();
                    foreach (var x in v.EnumerateArray())
                    {
                        if (parts.Count >= MaxCores) break;
                        if (x.ValueKind != JsonValueKind.Number) return "";
                        parts.Add(Number(x));
                    }
                    // The same value on every core reads as one all-core value.
                    s = parts.Count > 0 && parts.All(p => p == parts[0]) ? parts[0] : string.Join(" ", parts);
                    break;
                default: return "";
            }
            var sb = new StringBuilder(s.Length);
            foreach (char c in s) sb.Append(c < 0x20 || c == 0x7F || c == ',' || c == '"' || c == ';' ? ' ' : c);
            s = sb.ToString().Trim();
            return s.Length > MaxValue ? s.Substring(0, MaxValue).TrimEnd() : s;
        }

        static string Number(JsonElement x)
        {
            double d;
            return x.TryGetDouble(out d) && !double.IsNaN(d) && !double.IsInfinity(d) ? d.ToString("0.##", CultureInfo.InvariantCulture) : "";
        }

        // The RogControl settings of a recording (its rog.* meta lines) as labelled pairs for the viewer, in Fields order:
        // ("Profile", "Performance"), ("CO", "-20"). Empty when the recording has none.
        public static List<KeyValuePair<string, string>> Describe(IDictionary<string, string> meta)
        {
            var list = new List<KeyValuePair<string, string>>();
            if (meta == null) return list;
            for (int i = 0; i < Fields.Length; i++)
            {
                string v;
                if (!meta.TryGetValue(Prefix + Fields[i], out v) || string.IsNullOrWhiteSpace(v)) continue;
                v = v.Trim();
                // Csv.Cell put ' before a value starting with - (a negative curve optimizer) so Excel does not take it as a formula.
                if (v.StartsWith("'")) v = v.Substring(1);
                if (Fields[i].EndsWith("W", StringComparison.Ordinal) && v.Length > 0 && char.IsDigit(v[v.Length - 1])) v += " W";
                list.Add(new KeyValuePair<string, string>(Labels[i], v));
            }
            return list;
        }

        // "Profile Performance · Power Turbo · CO -20", or "" when there is nothing.
        public static string Line(IDictionary<string, string> meta)
        {
            return string.Join("  ·  ", Describe(meta).Select(kv => kv.Key + " " + kv.Value));
        }
    }
}
