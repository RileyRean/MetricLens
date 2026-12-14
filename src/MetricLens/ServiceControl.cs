using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace MetricLens.Viewer
{
    // Installs and controls the collector as the Windows service "MetricLens" with sc.exe. The viewer runs as administrator.
    public static class ServiceControl
    {
        public const string Name = "MetricLens";
        const string LegacyName = "BenchLens";

        public static string CollectorExe { get { return Path.Combine(AppContext.BaseDirectory, "MetricLens.Collector.exe"); } }

        // "running", "stopped", "starting", "stopping", "not installed" or "unknown".
        public static string State()
        {
            string o;
            int code = Run("query " + Name, out o);
            if (code == 1060) return "not installed";
            if (o.Contains("RUNNING")) return "running";
            if (o.Contains("STOPPED")) return "stopped";
            if (o.Contains("START_PENDING")) return "starting";
            if (o.Contains("STOP_PENDING")) return "stopping";
            return "unknown";
        }

        // The service runs as SYSTEM, so anybody who can change its program file can run code as SYSTEM.
        // A folder inside a user profile (Downloads, Desktop) is such a place; Program Files is not.
        public static bool InUserFolder()
        {
            string dir = AppContext.BaseDirectory;
            string users = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? "";
            return users.Length > 0 && dir.StartsWith(users + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        public static string Install()
        {
            if (!File.Exists(CollectorExe)) return "MetricLens.Collector.exe is missing next to MetricLens.exe.";
            string o;
            // The first test builds were called BenchLens: remove their service so two collectors do not run at once.
            if (Run("query " + LegacyName, out o) != 1060)
            {
                Run("stop " + LegacyName, out o);
                Run("delete " + LegacyName, out o);
                Log.Info("Removed the old BenchLens collector service.");
            }
            int code = Run("create " + Name + " binPath= \"\\\"" + CollectorExe + "\\\"\" start= auto DisplayName= \"MetricLens metrics collector\"", out o);
            if (code != 0) return "Not installed: " + o.Trim();
            Run("description " + Name + " \"Records hardware sensors from every start of Windows for the MetricLens viewer.\"", out o);
            // Restart after a crash: 5 s, 5 s, then 1 min; the failure count resets after a day.
            Run("failure " + Name + " reset= 86400 actions= restart/5000/restart/5000/restart/60000", out o);
            return Start();
        }

        public static string Uninstall()
        {
            string o;
            Run("stop " + Name, out o);
            int code = Run("delete " + Name, out o);
            return code == 0 ? "The collector service was removed. Recordings stay in " + Paths.Root + "." : "Not removed: " + o.Trim();
        }

        public static string Start()
        {
            string o;
            int code = Run("start " + Name, out o);
            return code == 0 || code == 1056 ? "The collector is starting." : "Not started: " + o.Trim();
        }

        public static string Stop()
        {
            string o;
            int code = Run("stop " + Name, out o);
            return code == 0 || code == 1062 ? "The collector is stopping; its files are closed properly." : "Not stopped: " + o.Trim();
        }

        static int Run(string args, out string output)
        {
            output = "";
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.Default
                };
                using (var p = Process.Start(psi))
                {
                    output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                    p.WaitForExit(15000);
                    // sc.exe prints "FAILED 1060:" and exits with the Win32 error code.
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                output = ex.Message;
                return -1;
            }
        }
    }
}
