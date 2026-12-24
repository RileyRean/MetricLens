using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;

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
        // Given to MetricLens.exe by MetricLensStart.exe, so it knows it was started with Windows (see ViewerSettings.StartInTray).
        public const string AutostartArg = "--autostart";

        static string Sid
        {
            get { using (var id = WindowsIdentity.GetCurrent()) return id.User.Value; }
        }

        public static string TaskName { get { return "MetricLens viewer " + Sid; } }

        // What the task starts: MetricLensStart.exe, a small native program next to MetricLens.exe (src/MetricLensStart). The
        // task runs with administrator rights and no prompt, but with the user's own environment, and .NET acts on some of
        // its variables before any MetricLens code runs (a profiler DLL, EventPipe and dump files). The starter removes
        // them and starts MetricLens.exe --autostart. A task that starts MetricLens.exe directly is made again.
        public static string Exe { get { return Path.Combine(AppContext.BaseDirectory, "MetricLensStart.exe"); } }

        // Task Scheduler's own COM interface (the one schtasks uses): no XML file anybody could swap on its way, and no
        // console text to read (which is in the language of Windows). Error 0x80070002 is "no such task".
        const int CreateOrUpdate = 6, InteractiveToken = 3;
        const int NotFound = unchecked((int)0x80070002);

        static dynamic Root()
        {
            var type = Type.GetTypeFromProgID("Schedule.Service", true);
            dynamic svc = Activator.CreateInstance(type);
            svc.Connect();
            return svc.GetFolder("\\");
        }

        // The program the task starts, "" when there is no task.
        static string TaskProgram()
        {
            dynamic task;
            try { task = Root().GetTask(TaskName); }
            catch (COMException ex) when (ex.HResult == NotFound) { return ""; }
            foreach (dynamic action in task.Definition.Actions)
                if ((int)action.Type == 0) return (string)action.Path ?? "?";
            return "?";
        }

        static bool IsThis(string program)
        {
            try { return string.Equals(Path.GetFullPath(program.Trim('"')), Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        // Creates (or replaces) the task. Null when done, else why not, in words for the user.
        public static string Enable()
        {
            string problem = ServiceControl.FolderProblem();
            if (problem != null)
                return Loc.F("MetricLens starts with Windows with administrator rights, so this only works from a folder that only administrators can change. {0} is not ({1}). Install MetricLens with MetricLens-Setup.exe, which puts it into {2}.", AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), problem, ServiceControl.SafePlace);
            if (!File.Exists(Exe)) return Loc.T("MetricLensStart.exe is missing next to MetricLens.exe: download MetricLens again.");
            try
            {
                // The access list goes in both ways (the XML's and the argument), so it holds whichever Windows applies.
                Root().RegisterTask(TaskName, StartupTaskXml.Build(Exe, Sid, ""), CreateOrUpdate, null, null, InteractiveToken, StartupTaskXml.Sddl(Sid));
                Log.Info("Startup task created for " + Exe);
                return null;
            }
            catch (Exception ex) { Log.Warn("Startup task not created: " + ex.Message); return Loc.F("Windows did not create the startup task: {0}", ex.Message); }
        }

        // Removes the task. Null when done (or there was none), else why not.
        public static string Disable()
        {
            try
            {
                Root().DeleteTask(TaskName, 0);
                Log.Info("Startup task removed");
                return null;
            }
            catch (COMException ex) when (ex.HResult == NotFound) { return null; }
            catch (Exception ex) { Log.Warn("Startup task not removed: " + ex.Message); return Loc.F("Windows did not remove the startup task: {0}", ex.Message); }
        }

        // At start, when the user chose "Start with Windows". Returns the choice to keep:
        //   - the task was deleted in Task Scheduler: the choice is cleared;
        //   - the program folder is no longer admin-only: the task is removed (it would start a program anybody may swap
        //     with administrator rights and no prompt), and the choice cleared;
        //   - the task starts another copy (the folder was moved): made again for this one, if this folder is safe; if not,
        //     the other copy's task is left as it is, and so is the choice.
        public static bool Check()
        {
            try
            {
                string program = TaskProgram();
                if (program.Length == 0) { Log.Info("The startup task is gone: Start with Windows is off now."); return false; }
                string problem = ServiceControl.FolderProblem();
                if (IsThis(program))
                {
                    if (problem == null) return true;
                    Log.Warn("Removing the startup task: other users could change " + AppContext.BaseDirectory + " (" + problem + ").");
                    return Disable() != null;
                }
                if (problem != null) { Log.Info("The startup task starts " + program + "; this copy is not in a safe folder, so it is left as it is."); return true; }
                Log.Info("The startup task starts " + program + "; making it again for " + Exe);
                Enable();
                return true;
            }
            catch (Exception ex) { Log.Warn("Startup task check failed: " + ex.Message); return true; }
        }
    }
}
