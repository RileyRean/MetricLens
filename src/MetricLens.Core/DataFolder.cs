using System;
using System.IO;
using System.Linq;
using Microsoft.Win32.SafeHandles;

namespace MetricLens
{
    // The data folder (%ProgramData%\MetricLens): settings, state, commands, log and the default recordings. The SYSTEM
    // service creates, replaces and deletes files there, so only Administrators and SYSTEM may change anything in it;
    // users may read. ProgramData lets every user create folders, so a folder of that name that somebody else made first
    // is taken over and checked, and a link put there is moved aside.
    public static class DataFolder
    {
        // Creates the folder locked when it is missing (the elevated viewer calls this before it writes there). Does not
        // change an existing folder: the service does that at its start (Secure).
        public static void EnsureCreated()
        {
            string root = Paths.Root;
            if (Directory.Exists(root)) return;
            if (OperatingSystem.IsWindows()) new DirectoryInfo(root).Create(WinAcl.Locked(true));
            else Directory.CreateDirectory(root);
        }

        // At the service start: makes the folder admin-only (owner Administrators, nothing inherited from ProgramData) and
        // removes what other users may have put into it while it was not. Returns null when done, else why it could not
        // be made safe (the service then does not run).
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
                string moved = null;
                SafeFileHandle h = null;
                // A folder somebody else made is taken over (owner Administrators, locked) when SYSTEM may still do that,
                // and what is inside is checked; a link, or a folder that shuts SYSTEM out, is moved aside.
                try { h = WinAcl.Open(root, true); }
                catch (IOException) { moved = MoveAside(root); }
                if (h != null && WinAcl.IsLink(h)) { h.Dispose(); h = null; moved = MoveAside(root); }
                if (h == null)
                {
                    new DirectoryInfo(root).Create(WinAcl.Locked(true));
                    h = WinAcl.Open(root, true);
                    if (h == null || WinAcl.IsLink(h) || !WinAcl.Trusted(WinAcl.Read(h).Owner))
                    {
                        if (h != null) h.Dispose();
                        return root + " could not be created safely.";
                    }
                }
                bool wasOpen;
                using (h)
                {
                    var sd = WinAcl.Read(h);
                    wasOpen = !WinAcl.Trusted(sd.Owner) || !WinAcl.Protected(sd) || WinAcl.Untrusted(sd.DiscretionaryAcl, WinAcl.Changing, false) != null;
                    WinAcl.Write(h, WinAcl.Locked(true));
                }
                if (moved != null) Log.Warn("Moved " + root + " to " + moved + ": it was a link or not accessible to the collector.");
                if (wasOpen) Log.Warn("Locked " + root + ": other users could change it; checking what is in it.");

                foreach (var entry in Directory.EnumerateFileSystemEntries(root).ToList())
                    Clean(entry, wasOpen, true);
                Directory.CreateDirectory(Paths.Commands);
                return null;
            }
            catch (Exception ex) { return "The data folder " + Paths.Root + " could not be made safe: " + ex.Message; }
        }

        // An item of the data folder (deep: one level further for folders). A link is removed (only the link, never what
        // it points to), and so is a second name of a file (a hard link). An item another account owns or may change is
        // locked (owner Administrators); a file that cannot be locked is removed, a folder moved aside. open: the folder
        // it is in was open to users, so a folder's contents are checked too.
        static void Clean(string path, bool open, bool deep)
        {
            string name = Path.GetFileName(path);
            if (name.IndexOf(".untrusted-", StringComparison.OrdinalIgnoreCase) >= 0) return;
            bool isDir, link, fix;
            using (var h = WinAcl.Open(path, false))
            {
                if (h == null) return;
                var attr = WinAcl.Attributes(h);
                isDir = (attr & FileAttributes.Directory) != 0;
                link = (attr & FileAttributes.ReparsePoint) != 0;
                if (!isDir && !link && WinAcl.NameCount(h) > 1)
                {
                    h.Dispose();
                    RemoveName(path);
                    return;
                }
                var sd = WinAcl.Read(h);
                fix = !WinAcl.Trusted(sd.Owner) || WinAcl.Untrusted(sd.DiscretionaryAcl, WinAcl.Changing, false) != null;
            }
            if (link)
            {
                if (isDir) Directory.Delete(path, false); else File.Delete(path);
                Log.Warn("Removed the link " + path + " from the data folder.");
                return;
            }
            if (!isDir)
            {
                if (fix && !TryLock(path, false)) RemoveName(path);
                return;
            }
            if (fix)
            {
                if (!TryLock(path, true)) { Log.Warn("Moved " + path + " to " + MoveAside(path) + ": the collector cannot lock it."); return; }
                open = true;
            }
            if (open && deep)
                foreach (var entry in Directory.EnumerateFileSystemEntries(path).ToList()) Clean(entry, true, false);
        }

        static bool TryLock(string path, bool dir)
        {
            try
            {
                using (var h = WinAcl.Open(path, true))
                {
                    if (h == null || WinAcl.IsLink(h)) return false;
                    if (dir) WinAcl.Write(h, WinAcl.Locked(true)); else WinAcl.Write(h, WinAcl.LockedFile(true));
                    return true;
                }
            }
            catch { return false; }
        }

        // Deletes a file name; if that fails (read-only), renames it aside. Never changes the file itself: with a hard link
        // that would change the other file.
        static void RemoveName(string path)
        {
            try { File.Delete(path); Log.Warn("Removed " + path + " from the data folder: it was not made by MetricLens."); }
            catch
            {
                string aside = path + ".untrusted-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Move(path, aside);
                Log.Warn("Moved " + path + " to " + aside + ": it was not made by MetricLens.");
            }
        }

        // Renames the folder (or the link) to <name>.untrusted-<time>: never used again, left for an administrator.
        static string MoveAside(string path)
        {
            string aside = path + ".untrusted-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            Directory.Move(path, aside);
            return aside;
        }
    }
}
