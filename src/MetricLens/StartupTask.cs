using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace MetricLens.Viewer
{
    // "Start with Windows": a scheduled task that starts MetricLens.exe when this Windows user signs in, as RogControl does.
    // The viewer runs as administrator (app.manifest), and Windows skips such programs in the Run key, so a task with the
    // highest rights is the only way to start it at sign-in without a UAC prompt. One task per user (named by the user's
    // SID, which only holds letters, digits and dashes), started only by that user's sign-in.
    //
    // Security: the task starts this program with administrator rights and no prompt. It is only made when the program
    // folder can be changed by administrators alone (the same rule as the collector service, ServiceControl.FolderProblem):
    // otherwise any program of the user could swap MetricLens.exe and be started as administrator at the next sign-in.
    public static class StartupTask
    {
        // Given to MetricLens.exe by the task, so it knows it was started with Windows (see ViewerSettings.StartInTray).
        public const string AutostartArg = "--autostart";

        static string Sid
        {
            get { using (var id = WindowsIdentity.GetCurrent()) return id.User.Value; }
        }

        public static string TaskName { get { return "MetricLens viewer " + Sid; } }

        public static string Exe { get { return Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MetricLens.exe"); } }

        // Whether this user's task exists and starts this copy of MetricLens. Null when it could not be asked.
        public static bool? IsSetFor(out bool otherProgram)
        {
            otherProgram = false;
            string o;
            int code = Run("/Query /TN \"" + TaskName + "\" /XML", out o);
            if (code != 0) return o.IndexOf("cannot find", StringComparison.OrdinalIgnoreCase) >= 0 ? (bool?)false : null;
            otherProgram = o.IndexOf("<Command>" + SecurityElement.Escape(Exe) + "</Command>", StringComparison.OrdinalIgnoreCase) < 0;
            return true;
        }

        // Creates (or replaces) the task. Null when done, else why not, in words for the user.
        public static string Enable()
        {
            string problem = ServiceControl.FolderProblem();
            if (problem != null)
                return "MetricLens starts with Windows with administrator rights, so this only works from a folder that only administrators can change. " +
                       AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar) + " is not (" + problem + "). Copy the MetricLens folder to " + ServiceControl.SafePlace + " and start it from there.";
            // schtasks runs as administrator and reads exactly this file, so it goes into the admin-only data folder, never
            // into %TEMP% (the user's own programs could change it between the write and the read). A new name each time.
            string tmp = Path.Combine(Paths.Root, "startup-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                DataFolder.EnsureCreated();
                using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var w = new StreamWriter(f, Encoding.Unicode))
                    w.Write(StartupTaskXml.Build(Exe, Sid, AutostartArg));
                string o;
                int code = Run("/Create /TN \"" + TaskName + "\" /XML \"" + tmp + "\" /F", out o);
                if (code != 0) { Log.Warn("Startup task not created: " + o.Trim()); return "Windows did not create the startup task: " + o.Trim(); }
                Log.Info("Startup task created for " + Exe);
                return null;
            }
            catch (Exception ex) { Log.Warn("Startup task not created: " + ex.Message); return "The startup task could not be created: " + ex.Message; }
            finally { try { File.Delete(tmp); } catch { } }
        }

        // Removes the task. Null when done (or there was none), else why not.
        public static string Disable()
        {
            string o;
            int code = Run("/Delete /TN \"" + TaskName + "\" /F", out o);
            bool none = IsSetFor(out _) == false;
            if (code == 0 || none) { Log.Info("Startup task removed"); return null; }
            Log.Warn("Startup task not removed: " + o.Trim());
            return "Windows did not remove the startup task: " + o.Trim();
        }

        // At start, when the user chose "Start with Windows": a task that starts another copy (the folder was moved or
        // copied) is made again for this one; one that was deleted in Task Scheduler is left deleted and the choice cleared.
        // Returns the choice to keep.
        public static bool Check()
        {
            try
            {
                bool other;
                var set = IsSetFor(out other);
                if (set == false) { Log.Info("The startup task is gone: Start with Windows is off now."); return false; }
                if (set == true && other)
                {
                    Log.Info("The startup task starts another copy of MetricLens; making it again for " + Exe);
                    return Enable() == null;
                }
            }
            catch (Exception ex) { Log.Warn("Startup task check failed: " + ex.Message); }
            return true;
        }

        static int Run(string args, out string output)
        {
            output = "";
            try
            {
                // By its full path: never a schtasks.exe found first on the PATH or in the current folder.
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    var err = p.StandardError.ReadToEndAsync();
                    output = p.StandardOutput.ReadToEnd() + err.Result;
                    if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return -1; }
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
