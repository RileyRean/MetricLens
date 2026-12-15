using System;
using System.IO;
using System.Linq;

namespace MetricLens
{
    // The data folder (%ProgramData%\MetricLens): settings, state, commands, log and the default recordings. The SYSTEM
    // service creates, replaces and deletes files there, so only Administrators and SYSTEM may change anything in it;
    // users may read. ProgramData lets every user create folders, so a folder of that name that somebody else made first
    // (or a link put there) is moved aside, never used.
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
                var h = WinAcl.Open(root, true);
                if (h != null && (WinAcl.IsLink(h) || !WinAcl.Trusted(WinAcl.Read(h).Owner)))
                {
                    h.Dispose();
                    h = null;
                    moved = MoveAside(root);
                }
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
                    wasOpen = !WinAcl.Protected(WinAcl.Read(h)) || WinAcl.Untrusted(WinAcl.Read(h).DiscretionaryAcl, WinAcl.Changing, false) != null;
                    WinAcl.Write(h, WinAcl.Locked(true));
                }
                if (moved != null) Log.Warn("Moved " + root + " to " + moved + ": it was not made by MetricLens.");

                foreach (var entry in Directory.EnumerateFileSystemEntries(root).ToList())
                    Clean(entry, wasOpen, true);
                Directory.CreateDirectory(Paths.Commands);
                return null;
            }
            catch (Exception ex) { return "The data folder " + Paths.Root + " could not be made safe: " + ex.Message; }
        }

        // An item of the data folder (deep: one level further for folders): a link is removed (only the link), a file or
        // folder that belongs to someone else is removed or moved aside, a folder others may change is locked and its
        // contents checked. open: the data folder itself was open to users, so everything in it is checked.
        static void Clean(string path, bool open, bool deep)
        {
            string name = Path.GetFileName(path);
            if (name.IndexOf(".untrusted-", StringComparison.OrdinalIgnoreCase) >= 0) return;
            bool isDir, link, ownerOk, others;
            using (var h = WinAcl.Open(path, false))
            {
                if (h == null) return;
                var attr = WinAcl.Attributes(h);
                isDir = (attr & FileAttributes.Directory) != 0;
                link = (attr & FileAttributes.ReparsePoint) != 0;
                var sd = WinAcl.Read(h);
                ownerOk = WinAcl.Trusted(sd.Owner);
                others = WinAcl.Untrusted(sd.DiscretionaryAcl, WinAcl.Changing, false) != null;
            }
            if (link)
            {
                // Deletes the link itself, never what it points to.
                if (isDir) Directory.Delete(path, false); else File.Delete(path);
                Log.Warn("Removed the link " + path + " from the data folder.");
                return;
            }
            if (!isDir)
            {
                if (ownerOk && !others) return;
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
                Log.Warn("Removed " + path + ": it was not made by MetricLens.");
                return;
            }
            if (!ownerOk) { Log.Warn("Moved " + path + " to " + MoveAside(path) + ": it was not made by MetricLens."); return; }
            if (others)
            {
                using (var h = WinAcl.Open(path, true)) if (h != null) WinAcl.Write(h, WinAcl.Locked(true));
                open = true;
            }
            if (open && deep)
                foreach (var entry in Directory.EnumerateFileSystemEntries(path).ToList()) Clean(entry, true, false);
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
