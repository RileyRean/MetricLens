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

        // The service runs as SYSTEM, so anybody who can change its program files can run code as SYSTEM. Null when only
        // Administrators, SYSTEM and TrustedInstaller can change the program folder, its files and its place (Program
        // Files is such a place; a user profile, or a new folder directly on C:, is not), else why not. The administrator
        // running the viewer counts as one of them (Windows often makes the account that copied the files their owner).
        public static string FolderProblem()
        {
            try
            {
                string dir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
                var me = System.Security.Principal.WindowsIdentity.GetCurrent().User;
                string why = WinAcl.WhoMayChange(dir, true, me);
                if (why != null) return why;
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    string ext = Path.GetExtension(f);
                    if (!ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                    using (var h = WinAcl.Open(f, false))
                    {
                        if (h == null) continue;
                        if (WinAcl.IsLink(h)) return f + " is a link to another place";
                        var sd = WinAcl.Read(h);
                        if (!WinAcl.Trusted(sd.Owner) && !sd.Owner.Equals(me)) return f + " belongs to " + WinAcl.Name(sd.Owner);
                        string who = WinAcl.Untrusted(sd.DiscretionaryAcl, WinAcl.Changing, false, me);
                        if (who != null) return f + ": " + who;
                    }
                }
                return null;
            }
            catch (Exception ex) { return "the permissions of the program folder could not be checked (" + ex.Message + ")"; }
        }

        public static string SafePlace { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MetricLens"); } }

        // The text for the user when FolderProblem is not null.
        public static string FolderAdvice(string problem)
        {
            return "The collector service runs with full system rights, so it is only installed from a folder that only administrators can change. " +
                   AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar) + " is not (" + problem + "). Copy the MetricLens folder to " + SafePlace +
                   " and start MetricLens from there.";
        }

        // Kept for the callers that ask before installing.
        public static bool InUserFolder() { return FolderProblem() != null; }

        public static string Install()
        {
            if (!File.Exists(CollectorExe)) return "MetricLens.Collector.exe is missing next to MetricLens.exe.";
            string problem = FolderProblem();
            if (problem != null) { Log.Warn("Service not installed: " + problem); return "Not installed: " + FolderAdvice(problem); }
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
