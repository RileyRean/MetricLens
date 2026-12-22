using System;
using System.IO;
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
        // and a crash in the middle leaves the old file. The text is on the disk before the rename: after a power cut the
        // new name must not lead to an empty file (state.json tells the next start which recordings a crash left open).
        public static void Write<T>(string path, T value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            byte[] text = JsonSerializer.SerializeToUtf8Bytes(value, Options);
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                fs.Write(text, 0, text.Length);
                fs.Flush(true);
            }
            File.Move(tmp, path, true);
        }
    }
}
