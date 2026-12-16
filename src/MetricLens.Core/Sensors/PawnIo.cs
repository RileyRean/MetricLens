using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MetricLens
{
    // The PawnIO driver (https://pawnio.eu, namazso) gives LibreHardwareMonitor its way into the CPU's registers and the
    // motherboard's sensor chip: CPU temperatures, core clocks, package power, board fans and voltages need it.
    // GPU, load, battery and drive sensors do not. RogControl uses the same driver (and installs it the same way), and
    // both programs can run together: they share the driver and take turns through LibreHardwareMonitor's global locks.
    // Detection and the winget install follow RogControl (Services/PawnIoCheck.cs and the starter in Launcher/Program.cs).
    public static class PawnIo
    {
        public const string WingetId = "namazso.PawnIO";
        public const string ManualCommand = "winget install namazso.PawnIO";

        public static bool IsInstalled()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO"))
                    if (k != null) return true;
            }
            catch { }
            try
            {
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                return pf.Length > 0 && Directory.Exists(Path.Combine(pf, "PawnIO"));
            }
            catch { return false; }
        }

        // The installed version from Windows' list of programs, or "" when it is not listed.
        public static string Version()
        {
            foreach (var root in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
            {
                try
                {
                    using (var k = Registry.LocalMachine.OpenSubKey(root))
                    {
                        if (k == null) continue;
                        foreach (var name in k.GetSubKeyNames())
                            using (var app = k.OpenSubKey(name))
                            {
                                string dn = app?.GetValue("DisplayName") as string;
                                if (dn != null && dn.StartsWith("PawnIO", StringComparison.OrdinalIgnoreCase))
                                    return (app.GetValue("DisplayVersion") as string) ?? "";
                            }
                    }
                }
                catch { }
            }
            return "";
        }

        public static string Describe()
        {
            if (!IsInstalled()) return "PawnIO driver: not installed. Without it there are no CPU temperatures, core clocks, CPU power or motherboard sensors.";
            string v = Version();
            return "PawnIO driver: installed" + (v.Length > 0 ? " (" + v + ")" : "") + ".";
        }

        // Installs the driver with winget (needs administrator rights). Blocks for up to 15 minutes: call it off the UI thread.
        public static bool Install(out string message)
        {
            if (IsInstalled()) { message = "PawnIO is already installed."; return true; }
            string o;
            int code = Winget("install --id " + WingetId + " --exact --source winget --accept-source-agreements --accept-package-agreements --disable-interactivity --silent", 15 * 60000, out o);
            bool ok = IsInstalled();
            Log.Info("PawnIO install with winget: exit " + code + ", " + (ok ? "installed" : "NOT installed") + ": " + o);
            message = ok
                ? "PawnIO is installed. The collector picks it up within a minute."
                : "PawnIO was not installed (winget exit code " + code + (o.Length > 0 ? ": " + o : "") + "). Install it yourself: " + ManualCommand + ", or from pawnio.eu.";
            return ok;
        }

        static int Winget(string args, int timeoutMs, out string output)
        {
            output = "";
            // By full path only: the viewer runs as administrator, and a search through PATH or the current folder could
            // start a winget.exe that somebody else put there.
            foreach (var exe in WingetPaths())
            {
                try
                {
                    var psi = new ProcessStartInfo(exe, args)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8
                    };
                    using (var p = Process.Start(psi))
                    {
                        var so = p.StandardOutput.ReadToEndAsync();
                        var se = p.StandardError.ReadToEndAsync();
                        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } output = "timeout"; return -1; }
                        p.WaitForExit();
                        output = Clean(so.Result + " " + se.Result);
                        return p.ExitCode;
                    }
                }
                catch (System.ComponentModel.Win32Exception) { continue; }
            }
            output = "winget was not found (install 'App Installer' from the Microsoft Store)";
            return -2;
        }

        // App Installer's alias for the administrator's account, then App Installer itself (admin-only Program Files).
        static System.Collections.Generic.IEnumerable<string> WingetPaths()
        {
            string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
            if (File.Exists(alias)) yield return alias;
            string[] found = new string[0];
            try
            {
                string apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
                found = Directory.GetDirectories(apps, "Microsoft.DesktopAppInstaller_*_x64__8wekyb3d8bbwe")
                    .Select(d => Path.Combine(d, "winget.exe")).Where(File.Exists).OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
            }
            catch { }
            foreach (var f in found) yield return f;
        }

        // winget draws progress bars with carriage returns and block characters; keep the readable words.
        static string Clean(string s)
        {
            s = Regex.Replace(s ?? "", @"[▀-▟\-\\/|]{3,}|\r", " ");
            s = Regex.Replace(s, @"\s+", " ").Trim();
            return s.Length > 300 ? s.Substring(s.Length - 300) : s;
        }
    }
}
