using System;
using System.IO;
using System.Linq;
using Microsoft.Win32.SafeHandles;

namespace MetricLens
{
    // The data folder (%ProgramData%\MetricLens): settings, state, commands, log and the default recordings. The SYSTEM
    // service creates, replaces and deletes files there, so only Administrators and SYSTEM may change anything in it;
    // users may read. ProgramData lets every user create folders, so a folder of that name that is not locked like that
    // (somebody else made it, or it was open to users) is moved aside as a whole, never taken over: what it holds may
    // have been put there by anyone.
    public static class DataFolder
    {
        // Creates the folder locked when it is missing (the elevated viewer calls this before it writes there). Does not
        // change an existing folder: the service checks that at its start (Secure).
        //
        // An existing folder is checked by its handle (not a link, owner Administrators or SYSTEM, nothing inherited, only
        // they may change it). One that fails is made safe as the service does (Secure moves it aside whole and makes a
        // new one): ProgramData lets every user create a MetricLens folder before the service ever ran, and the elevated
        // viewer must not write its settings, commands or files there. Only the root is checked here, so this never
        // touches the files the running service is writing. Throws when the folder cannot be made safe.
        // Returns what it changed, for the log (null when nothing), as it may run before the log is set up.
        public static string EnsureCreated()
        {
            string root = Paths.Root;
            if (!OperatingSystem.IsWindows()) { Directory.CreateDirectory(root); return null; }
            string full = Path.GetFullPath(root).TrimEnd('\\');
            // Created with its permissions in one step, then checked like an existing one: a link somebody put there in
            // between would make the create succeed without making anything.
            if (!Directory.Exists(full) && !File.Exists(full)) new DirectoryInfo(full).Create(WinAcl.Locked(true));
            string why = RootProblem(full);
            if (why == null) return null;
            string failed = Secure();
            if (failed != null) throw new IOException(failed + " If the collector service runs, stop it (Settings, Collector) and start MetricLens again.");
            return "The data folder " + root + " was not safe (" + why + "); it was moved aside and made again (see collector.log).";
        }

        // The viewer's own folder in the data folder (users\<SID>): only SYSTEM and Administrators may change it, and of
        // the other accounts only its user may read it (the data folder lets every user read). Made in one step when
        // missing; an existing one is left as it is.
        public static void EnsureUserDir(string dir, System.Security.Principal.SecurityIdentifier user)
        {
            if (!OperatingSystem.IsWindows()) { Directory.CreateDirectory(dir); return; }
            string parent = Path.GetDirectoryName(dir);
            if (!Directory.Exists(parent)) new DirectoryInfo(parent).Create(WinAcl.Locked(true));
            if (Directory.Exists(dir)) return;
            var inherit = System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit;
            var sec = WinAcl.Locked(false);
            sec.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(user, System.Security.AccessControl.FileSystemRights.ReadAndExecute, inherit, System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
            new DirectoryInfo(dir).Create(sec);
        }

        // Why the data folder itself is not locked as it must be, or null when it is.
        static string RootProblem(string root)
        {
            SafeFileHandle h;
            try { h = WinAcl.Open(root, false); }
            catch (IOException ex) when (ex.HResult == 5) { return "it shuts the collector out"; }
            if (h == null) return "it is missing";
            using (h)
            {
                var attr = WinAcl.Attributes(h);
                var sd = WinAcl.Read(h);
                if ((attr & FileAttributes.ReparsePoint) != 0) return "it is a link";
                if ((attr & FileAttributes.Directory) == 0) return "it is a file";
                if (!WinAcl.Trusted(sd.Owner)) return "it belongs to " + WinAcl.Name(sd.Owner);
                if (!WinAcl.Protected(sd) || WinAcl.Untrusted(sd.DiscretionaryAcl, WinAcl.Changing, false) != null) return "other users could change it";
            }
            return null;
        }

        // At the service start: makes sure the folder is locked (owner Administrators or SYSTEM, nothing inherited from
        // ProgramData, nobody else may change it) and that nothing in it lets others change what the service writes.
        // Returns null when done, else why the folder could not be made safe (the service then does not run).
        public static string Secure()
        {
            try
            {
                if (!OperatingSystem.IsWindows())
                {
                    Directory.CreateDirectory(Paths.Root);
                    Directory.CreateDirectory(Paths.Commands);
                    return null;
                }
                string root = Path.GetFullPath(Paths.Root).TrimEnd('\\');
                // Logged once the folder is locked: the log lives in it and would create it with ProgramData's permissions.
                string moved = null, why = RootProblem(root);
                if (why == "it is missing") why = null;
                if (why != null) moved = MoveAside(root);
                if (!Directory.Exists(root))
                {
                    // In one step: the folder never exists with ProgramData's permissions.
                    new DirectoryInfo(root).Create(WinAcl.Locked(true));
                    string problem = WinAcl.ItemProblem(root);
                    if (problem != null) return root + " could not be created safely (" + problem + ").";
                }
                if (moved != null) Log.Warn("Moved " + root + " to " + moved + " (" + why + ") and made a new one. Settings and recordings in it are not used.");

                foreach (var entry in Directory.EnumerateFileSystemEntries(root).ToList())
                {
                    if (Path.GetFileName(entry).IndexOf(".untrusted-", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    try { Clean(entry); }
                    catch (Exception ex)
                    {
                        // Not readable for SYSTEM (its permissions shut SYSTEM out): taken away through the folder, which
                        // SYSTEM may always change.
                        Log.Warn(entry + " could not be checked (" + ex.Message + "); moving it aside.");
                        MoveAside(entry);
                    }
                }
                Directory.CreateDirectory(Paths.Commands);
                return null;
            }
            catch (Exception ex) { return "The data folder " + Paths.Root + " could not be made safe: " + ex.Message; }
        }

        // One item directly in the locked data folder. Only administrators can have made it, unless it dates from a
        // version that let users write somewhere (commands\ in 0.0.1). Never changes an access list that is passed on to
        // what is inside (Windows would apply it to every file below).
        //   - a link: removed (only the link, never what it points to); a second name of a file (hard link): removed;
        //   - a folder others may change: moved aside (whatever is inside may come from anyone);
        //   - a file others may change: locked;
        //   - owned by an administrator's own account (a Windows policy): owner set to Administrators.
        static void Clean(string path)
        {
            bool isDir, link, many, others, foreignOwner;
            using (var h = WinAcl.Open(path, false))
            {
                if (h == null) return;
                var attr = WinAcl.Attributes(h);
                isDir = (attr & FileAttributes.Directory) != 0;
                link = (attr & FileAttributes.ReparsePoint) != 0;
                many = !isDir && !link && WinAcl.NameCount(h) > 1;
                var sd = WinAcl.Read(h);
                others = WinAcl.Untrusted(sd.DiscretionaryAcl, WinAcl.Changing, false) != null;
                foreignOwner = !WinAcl.Trusted(sd.Owner);
            }
            if (link)
            {
                if (isDir) Directory.Delete(path, false); else File.Delete(path);
                Log.Warn("Removed the link " + path + " from the data folder.");
                return;
            }
            if (many) { RemoveName(path); return; }
            if (isDir && others) { Log.Warn("Moved " + path + " to " + MoveAside(path) + ": other users could change it."); return; }
            if (!others && !foreignOwner) return;
            using (var h = WinAcl.Open(path, true))
            {
                if (h == null || WinAcl.IsLink(h)) return;
                if (others) WinAcl.Write(h, WinAcl.LockedFile(true));
                else WinAcl.SetOwner(h, WinAcl.Sids.Admins);
            }
        }

        // Deletes a file name; if that fails (read-only), renames it aside. Never changes the file itself: with a hard link
        // that would change the other file.
        static void RemoveName(string path)
        {
            try { File.Delete(path); Log.Warn("Removed " + path + " from the data folder: a second name of another file."); }
            catch { Log.Warn("Moved " + path + " to " + MoveAside(path) + ": a second name of another file."); }
        }

        // Renames a folder, file or link to <name>.untrusted-<time>-<id>: never used again, left for an administrator.
        static string MoveAside(string path)
        {
            string aside = path + ".untrusted-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            if (File.Exists(path)) File.Move(path, aside); else Directory.Move(path, aside);
            return aside;
        }
    }
}
