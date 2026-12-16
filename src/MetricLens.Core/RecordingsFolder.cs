using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace MetricLens
{
    // A chosen recordings folder, made safe by construction for the SYSTEM service that creates, appends to and deletes
    // files in it (and for the elevated viewer that moves files there).
    //
    // The folder sits directly on the root of a local NTFS drive (D:\MetricLens). When it does not exist it is created
    // with its permissions in one step: owner Administrators, nothing inherited from the drive, SYSTEM and Administrators
    // full control, Users read only. Nobody else can then rename it, replace it with a link, or change what is inside,
    // and the drive root does not let users delete or rename folders they do not own. An existing folder is never
    // changed: it is used only when it already looks exactly like that (MetricLens made it), otherwise it is refused.
    // Off Windows (tests) the folders are created and links are refused.
    public static class RecordingsFolder
    {
        static readonly string[] Subfolders = { "sessions", "captures", "kept" };

        // Tests only (set by the storage tests): folders below this one are used like folders on other systems (created
        // as they are, links refused), so the collector's folder handling can be tested on Windows without a drive of its
        // own. Null in the programs.
        internal static string TestRoot;

        internal static bool UnderTestRoot(string path)
        {
            string root = TestRoot;
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(path)) return false;
            try
            {
                string full = Path.GetFullPath(path).TrimEnd('\\', '/');
                string r = Path.GetFullPath(root).TrimEnd('\\', '/');
                return full.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        // Makes the folder ready (creating it locked when it is missing). Returns null when the service may use it,
        // else a short reason for the user.
        public static string Prepare(string baseDir)
        {
            try
            {
                if (!OperatingSystem.IsWindows() || UnderTestRoot(baseDir)) return PrepareElsewhere(baseDir);
                string full = Path.GetFullPath(baseDir).TrimEnd('\\');
                string why = Place(full);
                if (why != null) return why;
                var dir = new DirectoryInfo(full);
                if (!dir.Exists)
                {
                    // One step: the folder never exists with the drive's permissions (which let users delete it).
                    dir.Create(Locked());
                    dir.Refresh();
                }
                why = Guarded(dir, true);
                if (why != null) return why;
                foreach (var name in Subfolders)
                {
                    var sub = new DirectoryInfo(Path.Combine(full, name));
                    // Inside the locked folder only administrators can create anything, so a new subfolder is safe.
                    if (!sub.Exists) { sub.Create(); sub.Refresh(); }
                    why = Guarded(sub, false);
                    if (why != null) return why;
                }
                return null;
            }
            catch (Exception ex) { return "The folder could not be prepared (" + ex.Message + ")."; }
        }

        // The same checks without creating or changing anything: null when the service may write and delete there.
        public static string Check(string baseDir)
        {
            try
            {
                if (!OperatingSystem.IsWindows() || UnderTestRoot(baseDir))
                {
                    if (!Directory.Exists(baseDir)) return "It does not exist.";
                    return Paths.HasLinkInChain(baseDir) ? "It holds a link to another place." : null;
                }
                string full = Path.GetFullPath(baseDir).TrimEnd('\\');
                string why = Place(full);
                if (why != null) return why;
                var dir = new DirectoryInfo(full);
                if (!dir.Exists) return "It does not exist.";
                why = Guarded(dir, true);
                if (why != null) return why;
                foreach (var name in Subfolders)
                {
                    var sub = new DirectoryInfo(Path.Combine(full, name));
                    if (!sub.Exists) continue;
                    why = Guarded(sub, false);
                    if (why != null) return why;
                }
                return null;
            }
            catch (Exception ex) { return "The folder could not be checked (" + ex.Message + ")."; }
        }

        static string PrepareElsewhere(string baseDir)
        {
            const string link = "It holds a link to another place, or is inside one.";
            if (Paths.HasLinkInChain(baseDir)) return link;
            Directory.CreateDirectory(baseDir);
            foreach (var name in Subfolders) Directory.CreateDirectory(Path.Combine(baseDir, name));
            return Paths.HasLinkInChain(baseDir) ? link : null;
        }

        // Directly on the root of a ready, local NTFS drive whose root does not let other users rename or delete folders
        // they do not own (a drive formatted elsewhere can give Everyone full control).
        static string Place(string full)
        {
            string root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return "Choose a folder on a local drive.";
            if (!string.Equals(Path.GetDirectoryName(full)?.TrimEnd('\\') + "\\", root, StringComparison.OrdinalIgnoreCase))
                return "Choose a folder directly on a drive, such as D:\\MetricLens.";
            var drive = new DriveInfo(root);
            if (!drive.IsReady || drive.DriveType != DriveType.Fixed || !string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                return "MetricLens needs a local NTFS drive for its recordings.";
            using (var h = WinAcl.Open(root, false))
            {
                string who = h == null ? "it cannot be opened" : WinAcl.Untrusted(WinAcl.Read(h).DiscretionaryAcl, WinAcl.ParentTakeover, true);
                if (who != null) return "The drive " + root + " lets other users rename or delete folders on it (" + who + "). Choose another drive.";
            }
            return null;
        }

        static DirectorySecurity Locked() { return WinAcl.Locked(true); }

        // A real folder (not a link) that gives nobody but Administrators, SYSTEM and TrustedInstaller the right to change
        // it. top: the recordings folder itself must also be owned by one of them and not inherit anything from the drive.
        // Read through one handle to the folder itself, so a folder swapped for a link meanwhile is seen as the link.
        static string Guarded(DirectoryInfo d, bool top)
        {
            const string foreign = " already exists and was not made by MetricLens. Choose another drive, or delete or rename that folder first.";
            using (var h = WinAcl.Open(d.FullName, false))
            {
                if (h == null) return d.FullName + " does not exist.";
                if (WinAcl.IsLink(h)) return d.FullName + " is a link to another place.";
                var sd = WinAcl.Read(h);
                // The owner matters for the recordings folder itself. Inside it only administrators can create anything, so a
                // subfolder's owner may also be the administrator's own account (a Windows policy decides which).
                if (top && (!WinAcl.Trusted(sd.Owner) || !WinAcl.Protected(sd))) return d.FullName + foreign;
                return WinAcl.Untrusted(sd.DiscretionaryAcl, WinAcl.Changing, false) != null ? d.FullName + foreign : null;
            }
        }
    }
}
