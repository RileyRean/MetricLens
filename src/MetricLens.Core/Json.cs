using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace MetricLens
{
    public static class Json
    {
        public static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = true,
            IncludeFields = false,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        public static T Read<T>(string path) where T : class
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    return JsonSerializer.Deserialize<T>(fs, Options);
            }
            catch (Exception ex)
            {
                Log.Warn("Could not read " + path + ": " + ex.Message);
                return null;
            }
        }

        // Writes to a temporary file first and then replaces the target, so a reader never sees half a file
        // and a crash in the middle leaves the old file.
        public static void Write<T>(string path, T value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options), new UTF8Encoding(false));
            File.Move(tmp, path, true);
        }
    }
}
