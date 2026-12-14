using System;
using System.IO;
using System.Text;

namespace MetricLens
{
    // A small text log. The file is set once at start (collector or viewer); it moves to *.old at 2 MB.
    public static class Log
    {
        static readonly object Gate = new object();
        static string _file;
        const long MaxBytes = 2 * 1024 * 1024;

        public static event Action<string> Written;

        public static void Init(string file)
        {
            lock (Gate) _file = file;
        }

        public static void Info(string m) { Write("INFO", m); }
        public static void Warn(string m) { Write("WARN", m); }
        public static void Error(string m) { Write("ERROR", m); }

        static void Write(string level, string m)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + level + " " + m;
            lock (Gate)
            {
                if (_file == null) return;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_file));
                    var fi = new FileInfo(_file);
                    if (fi.Exists && fi.Length > MaxBytes)
                    {
                        string old = _file + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(_file, old);
                    }
                    File.AppendAllText(_file, line + Environment.NewLine, Encoding.UTF8);
                }
                catch { }
            }
            var h = Written;
            if (h != null) try { h(line); } catch { }
        }
    }
}
