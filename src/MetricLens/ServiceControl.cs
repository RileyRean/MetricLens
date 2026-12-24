using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace MetricLens.Viewer
{
    // Installs and controls the collector as the Windows service "MetricLens" with sc.exe. The viewer runs as administrator.
    public static class ServiceControl
    {
        // The service states State() returns, as keys of their translations (shown through Loc.Of).
        internal static readonly string[] StateNames = { Loc.K("not installed"), Loc.K("running"), Loc.K("stopped"), Loc.K("starting"), Loc.K("stopping"), Loc.K("unknown") };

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

        // The service runs as SYSTEM, so anybody who can change its program files, or rename a folder on their path, can
        // run code as SYSTEM. Null when only Administrators, SYSTEM and TrustedInstaller can (Program Files is such a
        // place; a user profile, Downloads, or a new folder directly on C: is not), else why not (WinAcl.WhoMayChange).
        public static string FolderProblem()
        {
            try { return WinAcl.WhoMayChange(AppContext.BaseDirectory); }
            catch (Exception ex) { return Loc.F("the permissions of the program folder could not be checked ({0})", ex.Message); }
        }

        public static string SafePlace { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MetricLens"); } }

        // The text for the user when FolderProblem is not null.
        public static string FolderAdvice(string problem)
        {
            return Loc.F("The collector service runs with full system rights, so it is only installed from a folder that only administrators can change. {0} is not ({1}). Install MetricLens with MetricLens-Setup.exe, which puts it into {2}.", AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), problem, SafePlace);
        }

        public static string Install()
        {
            if (!File.Exists(CollectorExe)) return Loc.T("MetricLens.Collector.exe is missing next to MetricLens.exe.");
            string problem = FolderProblem();
            if (problem != null) { Log.Warn("Service not installed: " + problem); return Loc.F("Not installed: {0}", FolderAdvice(problem)); }
            string o;
            // The first test builds were called BenchLens: remove their service so two collectors do not run at once.
            if (Run("query " + LegacyName, out o) != 1060)
            {
                Run("stop " + LegacyName, out o);
                Run("delete " + LegacyName, out o);
                Log.Info("Removed the old BenchLens collector service.");
            }
            int code = Run("create " + Name + " binPath= \"\\\"" + CollectorExe + "\\\"\" start= auto DisplayName= \"MetricLens metrics collector\"", out o);
            if (code != 0) return Loc.F("Not installed: {0}", o.Trim());
            Run("description " + Name + " \"Records hardware sensors from every start of Windows for the MetricLens viewer.\"", out o);
            // Restart after a crash: 5 s, 5 s, then 1 min; the failure count resets after a day.
            Run("failure " + Name + " reset= 86400 actions= restart/5000/restart/5000/restart/60000", out o);
            // Also when the service stops by itself with an exit code other than 0 (the collector after an error), not only
            // when its process crashes.
            Run("failureflag " + Name + " 1", out o);
            return Start();
        }

        // The program the installed service runs (from sc qc), or "" when unknown.
        public static string ProgramPath()
        {
            string o;
            if (Run("qc " + Name, out o) != 0) return "";
            foreach (var line in o.Split('\n'))
            {
                int at = line.IndexOf("BINARY_PATH_NAME", StringComparison.OrdinalIgnoreCase);
                if (at < 0) continue;
                int colon = line.IndexOf(':', at);
                return colon < 0 ? "" : line.Substring(colon + 1).Trim().Trim('"');
            }
            return "";
        }

        // Installs the service, starts one that runs this program, or installs it again when it runs another copy of
        // MetricLens (an older one, perhaps from a folder that was not safe).
        public static string InstallOrStart()
        {
            string st = State();
            if (st == "not installed") return Install();
            string path = ProgramPath();
            if (path.Length > 0 && string.Equals(Path.GetFullPath(path), Path.GetFullPath(CollectorExe), StringComparison.OrdinalIgnoreCase)) return Start();
            string problem = FolderProblem();
            if (problem != null) return Loc.F("Not installed: {0}", FolderAdvice(problem));
            Log.Info("The collector service ran " + (path.Length > 0 ? path : "another program") + "; installing it again from " + CollectorExe + ".");
            string o;
            Run("stop " + Name, out o);
            for (int i = 0; i < 30 && State() == "stopping"; i++) System.Threading.Thread.Sleep(500);
            Run("delete " + Name, out o);
            for (int i = 0; i < 20 && State() != "not installed"; i++) System.Threading.Thread.Sleep(500);
            return Install();
        }

        public static string Uninstall()
        {
            string o;
            Run("stop " + Name, out o);
            int code = Run("delete " + Name, out o);
            return code == 0 ? Loc.F("The collector service was removed. Recordings stay in {0}.", Paths.Root) : Loc.F("Not removed: {0}", o.Trim());
        }

        public static string Start()
        {
            string o;
            int code = Run("start " + Name, out o);
            return code == 0 || code == 1056 ? Loc.T("The collector is starting.") : Loc.F("Not started: {0}", o.Trim());
        }

        public static string Stop()
        {
            bool stopping;
            return Stop(out stopping);
        }

        // stopping: sc.exe stopped the service, or it was not running (callers test this, never the text).
        public static string Stop(out bool stopping)
        {
            string o;
            int code = Run("stop " + Name, out o);
            stopping = code == 0 || code == 1062;
            return stopping ? Loc.T("The collector is stopping; its files are closed properly.") : Loc.F("Not stopped: {0}", o.Trim());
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
                    // Both streams are read while sc.exe runs (a full pipe would block it), and the wait has a limit: a
                    // ReadToEnd first would wait for the end of sc.exe with no time limit at all.
                    var so = p.StandardOutput.ReadToEndAsync();
                    var se = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(15000))
                    {
                        try { p.Kill(true); } catch { }
                        output = Loc.T("sc.exe did not finish within 15 seconds.");
                        return -1;
                    }
                    p.WaitForExit();
                    output = so.Result + se.Result;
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
