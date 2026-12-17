using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace MetricLens.Update
{
    // The latest GitHub release, as the updater sees it. Ported from RogControl (Services/UpdateService.cs).
    public sealed class UpdateRelease
    {
        public const string AssetPrefix = "MetricLens";
        public const string DefaultRepo = "RileyRean/MetricLens";

        public bool Found;
        public bool Newer;
        public string Tag = "";
        public Version Latest;
        public string Notes = "";
        public string PageUrl = "";
        public string AssetName = "";
        public string AssetUrl = "";
        public string ShaUrl = "";

        public static Version Norm(Version v)
        {
            if (v == null) return new Version(0, 0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
        }

        static string Str(JsonElement e, string name)
        {
            JsonElement v;
            return e.TryGetProperty(name, out v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
        }

        // Reads GitHub's "latest release" answer. Tags look like v0.2.0 (a suffix such as -beta1 is ignored for the comparison).
        public static UpdateRelease Parse(string json, Version current)
        {
            var info = new UpdateRelease();
            using (var doc = JsonDocument.Parse(json))
            {
                var root = doc.RootElement;
                info.Tag = Str(root, "tag_name");
                info.Notes = Str(root, "body");
                info.PageUrl = Str(root, "html_url");
                Version v;
                string t = info.Tag.TrimStart('v', 'V').Split('-', '+')[0];
                if (Version.TryParse(t, out v))
                {
                    info.Latest = Norm(v);
                    info.Found = true;
                    info.Newer = info.Latest > Norm(current);
                }
                JsonElement assets;
                if (root.TryGetProperty("assets", out assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in assets.EnumerateArray())
                    {
                        string name = Str(a, "name");
                        if (info.AssetUrl.Length == 0 && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && name.StartsWith(AssetPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            info.AssetName = name;
                            info.AssetUrl = Str(a, "url");
                        }
                    }
                    if (info.AssetName.Length > 0)
                        foreach (var a in assets.EnumerateArray())
                            if (string.Equals(Str(a, "name"), info.AssetName + ".sha256", StringComparison.OrdinalIgnoreCase)) info.ShaUrl = Str(a, "url");
                }
            }
            return info;
        }

        // The first word of a "<sha256>  <file>" line.
        public static string ShaFrom(string text)
        {
            return (text ?? "").Split(new[] { ' ', '\t', '\r', '\n', '*' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        }

        static readonly string[] ExeTypes = { ".exe", ".msi", ".com", ".bat", ".cmd", ".ps1", ".vbs", ".lnk" };
        static readonly string[] LeftoverTypes = { ".dll", ".pdb", ".json", ".config" };
        const int MaxForeign = 3;

        // The install mirrors the new files into the program folder, which deletes everything else in it. So it is refused
        // unless the folder looks like MetricLens's own (RogControl's rule): not a drive root or a known Windows or user folder,
        // no folder and no program file the release does not have, and at most 3 other files that are neither in the release
        // nor older build files. Returns why, or null when it is safe. known: folders that must never be the program folder.
        public static string InstallFolderProblem(string dst, string src, IEnumerable<string> known)
        {
            string chars = ScriptPathProblem(dst, src);
            if (chars != null) return chars;
            string full = Path.GetFullPath(dst).TrimEnd(Path.DirectorySeparatorChar);
            string root = (Path.GetPathRoot(full) ?? "").TrimEnd(Path.DirectorySeparatorChar);
            if (full.Length <= root.Length) return "it is the root of a drive";
            if (known.Any(k => !string.IsNullOrEmpty(k) && string.Equals(k.TrimEnd(Path.DirectorySeparatorChar), full, StringComparison.OrdinalIgnoreCase)))
                return "it is a Windows or user folder";

            var release = new HashSet<string>(Directory.EnumerateFileSystemEntries(src).Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
            var foreign = new List<string>();
            foreach (var d in Directory.EnumerateDirectories(full))
            {
                string n = Path.GetFileName(d);
                if (release.Contains(n) || n.Equals("runtimes", StringComparison.OrdinalIgnoreCase) || IsCulture(n)) continue;
                return "it contains the folder '" + n + "', which is not part of MetricLens";
            }
            foreach (var f in Directory.EnumerateFiles(full))
            {
                string n = Path.GetFileName(f), ext = Path.GetExtension(n);
                if (release.Contains(n) || n.StartsWith("MetricLens", StringComparison.OrdinalIgnoreCase)) continue;
                if (ExeTypes.Contains(ext, StringComparer.OrdinalIgnoreCase)) return "it contains the program file '" + n + "', which is not part of MetricLens";
                if (!LeftoverTypes.Contains(ext, StringComparer.OrdinalIgnoreCase)) foreign.Add(n);
            }
            if (foreign.Count > MaxForeign) return "it contains " + foreign.Count + " files that are not part of MetricLens (" + string.Join(", ", foreign.Take(5)) + (foreign.Count > 5 ? ", ..." : "") + ")";
            return null;
        }

        // Characters cmd would read as more than text inside the script's quoted set "X=..." lines and "%X%" uses: % (a
        // variable), ! (a variable with delayed expansion), ^ (escape) and " (the end of the quotes). A folder with one of
        // them is refused, not escaped. Returns why, or null.
        public static string ScriptPathProblem(params string[] paths)
        {
            foreach (var p in paths)
            {
                if (p == null) continue;
                int at = p.IndexOfAny(ScriptUnsafe);
                if (at >= 0) return "its path " + p + " contains '" + p[at] + "', which the update script cannot use";
                foreach (char c in p) if (char.IsControl(c)) return "its path " + p + " contains a control character";
            }
            return null;
        }

        static readonly char[] ScriptUnsafe = { '%', '^', '!', '"' };

        static bool IsCulture(string n)
        {
            try { return n.Length >= 2 && n.Length <= 10 && System.Globalization.CultureInfo.GetCultureInfo(n, true) != null; }
            catch (System.Globalization.CultureNotFoundException) { return false; }
        }

        // The cmd script that replaces the program: it waits for the viewer to exit, stops the collector service (so its
        // files close properly and its program file is free), backs the program folder up to backup, mirrors the new files
        // in (restoring the backup if that fails), writes what went wrong to failNote, starts the service again if it was
        // running, and starts the viewer. backup and failNote lie in the admin-only update folder, never next to the program
        // folder: the folder above it (C:\ for example) may let users put a link there first, and the script runs elevated.
        // No parenthesised blocks: a ')' in a folder name would end them. Ported from RogControl's Script.
        // Programs are named by their full path in system32 (default Environment.SystemDirectory), never looked up through
        // PATH or the current folder. Paths with %, ^, ! or " are refused (ArgumentException; see ScriptPathProblem). Run it
        // with cmd.exe /d /e:on /v:off: no AutoRun command and no delayed expansion from the user's registry.
        public static string[] Script(string src, string dst, string exe, int pid, string service, bool restartService, string backup, string failNote, string system32 = null)
        {
            system32 = (system32 ?? Environment.SystemDirectory ?? "").TrimEnd('\\', '/');
            if (system32.Length == 0) throw new ArgumentException("The system folder is not known.");
            string problem = ScriptPathProblem(src, dst, exe, service, backup, failNote, system32);
            if (problem != null) throw new ArgumentException("Update script not written: " + problem + ".");
            string Sys(string name) { return "\"" + system32 + "\\" + name + "\""; }
            string chcp = Sys("chcp.com"), tasklist = Sys("tasklist.exe"), findstr = Sys("findstr.exe"), timeout = Sys("timeout.exe"),
                sc = Sys("sc.exe"), find = Sys("find.exe"), robocopy = Sys("robocopy.exe");
            const string Opt = " /MIR /R:3 /W:2 /NFL /NDL /NJH /NJS /NP >nul";
            return new[]
            {
                "@echo off",
                // cmd starts each side of a pipe through %COMSPEC%, which the user's own environment could set.
                "set \"COMSPEC=" + system32 + "\\cmd.exe\"",
                chcp + " 65001 >nul",
                "set \"SRC=" + src + "\"",
                "set \"DST=" + dst + "\"",
                "set \"EXE=" + exe + "\"",
                "set \"SVC=" + service + "\"",
                "set \"RESTART=" + (restartService ? "1" : "0") + "\"",
                "set \"BAK=" + backup + "\"",
                "set \"NOTE=" + failNote + "\"",
                "set /a N=0",
                ":wait",
                tasklist + " /FI \"PID eq " + pid + "\" /NH 2>nul | " + findstr + " /C:\" " + pid + " \" >nul",
                "if errorlevel 1 goto stopsvc",
                "set /a N+=1",
                "if %N% GEQ 40 goto stopsvc",
                timeout + " /t 1 /nobreak >nul",
                "goto wait",
                ":stopsvc",
                sc + " query \"%SVC%\" >nul 2>&1",
                "if errorlevel 1 goto copy",
                sc + " stop \"%SVC%\" >nul 2>&1",
                "set /a M=0",
                ":waitsvc",
                sc + " query \"%SVC%\" | " + find + " \"STOPPED\" >nul",
                "if not errorlevel 1 goto copy",
                "set /a M+=1",
                "if %M% GEQ 30 goto copy",
                timeout + " /t 1 /nobreak >nul",
                "goto waitsvc",
                ":copy",
                robocopy + " \"%DST%\" \"%BAK%\"" + Opt,
                "if errorlevel 8 goto nobackup",
                robocopy + " \"%SRC%\" \"%DST%\"" + Opt,
                "if errorlevel 8 goto fail",
                "if exist \"%NOTE%\" del \"%NOTE%\"",
                "goto finish",
                ":nobackup",
                "echo Update not installed: the backup to %BAK% failed. Nothing was changed. > \"%NOTE%\"",
                "goto finish",
                ":fail",
                robocopy + " \"%BAK%\" \"%DST%\"" + Opt,
                "if errorlevel 8 goto norestore",
                "echo Update copy failed. The previous version was restored from %BAK% > \"%NOTE%\"",
                "goto finish",
                ":norestore",
                "echo Update copy failed and the previous version could not be restored. It is in %BAK% > \"%NOTE%\"",
                ":finish",
                "if \"%RESTART%\"==\"1\" " + sc + " start \"%SVC%\" >nul 2>&1",
                "cd /d \"%DST%\"",
                "start \"\" \"%EXE%\"",
                "exit /b 0"
            };
        }
    }
}
