using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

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
            string refused;
            foreach (var exe in WingetPaths(out refused))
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
                        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } output = "timeout"; return -1; }
                        p.WaitForExit();
                        output = Clean(so.Result + " " + se.Result);
                        return p.ExitCode;
                    }
                }
                catch (System.ComponentModel.Win32Exception) { continue; }
            }
            output = refused ?? "winget was not found (install 'App Installer' from the Microsoft Store)";
            return -2;
        }

        // App Installer's alias for the administrator's account, then App Installer itself (admin-only Program Files).
        // refused: why the alias was not used, or null.
        static System.Collections.Generic.List<string> WingetPaths(out string refused)
        {
            refused = null;
            var paths = new System.Collections.Generic.List<string>();
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            // %LOCALAPPDATA%\Microsoft\WindowsApps is the user's own folder: any program of the user, unelevated, can put a
            // winget.exe there, and this elevated viewer would run it with administrator rights. Only App Installer's own
            // alias is run: an App Execution Alias reparse point whose target is winget.exe in App Installer's package
            // folder under Program Files\WindowsApps (admin-only); Windows starts that target, whatever the link's folder.
            // Left: between this check and the start an unelevated program of the user could still swap the alias for a
            // plain file. That needs a program already running as the user that watches for this moment; the Program Files
            // copy below has no such gap but cannot always be started directly, so the alias stays first.
            string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
            if (File.Exists(alias))
            {
                string why = CheckAlias(alias, pf);
                if (why == null) paths.Add(alias);
                else
                {
                    refused = "winget was not started: " + alias + " is not App Installer's alias (" + why + "). Install PawnIO by hand: " + ManualCommand + ", or from pawnio.eu.";
                    Log.Info("PawnIO install: " + refused);
                }
            }
            string[] found = new string[0];
            try
            {
                string apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
                found = Directory.GetDirectories(apps, "Microsoft.DesktopAppInstaller_*_x64__8wekyb3d8bbwe")
                    .Select(d => Path.Combine(d, "winget.exe")).Where(File.Exists).OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
            }
            catch { }
            paths.AddRange(found);
            return paths;
        }

        // ---------- App Execution Alias check ----------

        const uint AppExecLinkTag = 0x8000001B;
        const string AppInstallerPrefix = "Microsoft.DesktopAppInstaller_";
        const string AppInstallerPublisher = "_8wekyb3d8bbwe";

        // Null when the file is an App Execution Alias of App Installer's winget.exe, else why not.
        static string CheckAlias(string path, string programFiles)
        {
            if (!OperatingSystem.IsWindows()) return "not Windows";
            byte[] data;
            string err = ReadReparseData(path, out data);
            if (err != null) return err;
            string package, app, target;
            if (!ParseAppExecLink(data, data.Length, out package, out app, out target)) return "a plain file or another kind of link";
            if (!IsAppInstallerWinget(package, target, programFiles)) return "it points to " + target;
            return null;
        }

        // The reparse data of the file itself (the link is not followed).
        static string ReadReparseData(string path, out byte[] data)
        {
            data = null;
            using (SafeFileHandle h = CreateFileW(path, FileReadAttributes, 7, IntPtr.Zero, 3, BackupSemantics | OpenReparsePoint, IntPtr.Zero))
            {
                if (h.IsInvalid) return "it could not be opened (Windows error " + Marshal.GetLastWin32Error() + ")";
                var buf = new byte[16 * 1024];
                uint got;
                if (!DeviceIoControl(h, FsctlGetReparsePoint, IntPtr.Zero, 0, buf, (uint)buf.Length, out got, IntPtr.Zero))
                {
                    int e = Marshal.GetLastWin32Error();
                    return e == 4390 ? "not a link" : "its link could not be read (Windows error " + e + ")";
                }
                data = new byte[got];
                Array.Copy(buf, data, (int)got);
                return null;
            }
        }

        // Reads an App Execution Alias reparse buffer (REPARSE_DATA_BUFFER with tag IO_REPARSE_TAG_APPEXECLINK): the tag
        // (4 bytes), the data length (2), reserved (2), then the data: version 3 (4 bytes) and NUL-separated UTF-16 strings,
        // the package id, the app user model id and the target path. False for anything else.
        internal static bool ParseAppExecLink(byte[] buf, int length, out string packageId, out string appId, out string target)
        {
            packageId = appId = target = null;
            if (buf == null || length < 12 || length > buf.Length) return false;
            if (BitConverter.ToUInt32(buf, 0) != AppExecLinkTag) return false;
            int end = 8 + BitConverter.ToUInt16(buf, 4);
            if (end > length || end < 12) return false;
            if (BitConverter.ToUInt32(buf, 8) != 3) return false;
            var parts = new string[3];
            int at = 12;
            for (int k = 0; k < 3; k++)
            {
                int stop = at;
                while (stop + 1 < end && (buf[stop] != 0 || buf[stop + 1] != 0)) stop += 2;
                if (stop + 1 >= end) return false; // no NUL: cut short
                parts[k] = Encoding.Unicode.GetString(buf, at, stop - at);
                at = stop + 2;
            }
            if (parts[0].Length == 0 || parts[2].Length == 0) return false;
            packageId = parts[0];
            appId = parts[1];
            target = parts[2];
            return true;
        }

        // Whether the link's package and target are App Installer's winget.exe: package Microsoft.DesktopAppInstaller_*
        // from Microsoft's store publisher, target <Program Files>\WindowsApps\Microsoft.DesktopAppInstaller_<one folder>\winget.exe.
        internal static bool IsAppInstallerWinget(string packageId, string target, string programFiles)
        {
            if (string.IsNullOrEmpty(packageId) || string.IsNullOrEmpty(target) || string.IsNullOrEmpty(programFiles)) return false;
            var ic = StringComparison.OrdinalIgnoreCase;
            if (!packageId.StartsWith(AppInstallerPrefix, ic) || !packageId.EndsWith(AppInstallerPublisher, ic)) return false;
            if (target.IndexOf('/') >= 0 || target.IndexOf('\0') >= 0) return false;
            string prefix = programFiles.TrimEnd('\\') + @"\WindowsApps\" + AppInstallerPrefix;
            const string exe = @"\winget.exe";
            if (!target.StartsWith(prefix, ic) || !target.EndsWith(exe, ic) || target.Length <= prefix.Length + exe.Length) return false;
            string folder = target.Substring(prefix.Length, target.Length - prefix.Length - exe.Length);
            if (folder.IndexOf('\\') >= 0 || folder.IndexOf(':') >= 0 || folder.Contains("..")) return false;
            return folder.EndsWith(AppInstallerPublisher, ic);
        }

        const uint FileReadAttributes = 0x80, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000, FsctlGetReparsePoint = 0x000900A8;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, uint inSize, byte[] outBuf, uint outSize, out uint returned, IntPtr overlapped);

        // winget draws progress bars with carriage returns and block characters; keep the readable words.
        static string Clean(string s)
        {
            s = Regex.Replace(s ?? "", @"[▀-▟\-\\/|]{3,}|\r", " ");
            s = Regex.Replace(s, @"\s+", " ").Trim();
            return s.Length > 300 ? s.Substring(s.Length - 300) : s;
        }
    }
}
