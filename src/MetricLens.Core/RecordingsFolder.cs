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

        // Makes the folder ready (creating it locked when it is missing). Returns null when the service may use it,
        // else a short reason for the user.
        public static string Prepare(string baseDir)
        {
            try
            {
                if (!OperatingSystem.IsWindows()) return PrepareElsewhere(baseDir);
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
                if (!OperatingSystem.IsWindows())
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

        // Directly on the root of a ready, local NTFS drive.
        static string Place(string full)
        {
            string root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return "Choose a folder on a local drive.";
            if (!string.Equals(Path.GetDirectoryName(full)?.TrimEnd('\\') + "\\", root, StringComparison.OrdinalIgnoreCase))
                return "Choose a folder directly on a drive, such as D:\\MetricLens.";
            var drive = new DriveInfo(root);
            if (!drive.IsReady || drive.DriveType != DriveType.Fixed || !string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                return "MetricLens needs a local NTFS drive for its recordings.";
            return null;
        }

        // Created only when Windows code first uses them: these types do not exist on other systems (tests).
        static class Sids
        {
            public static readonly SecurityIdentifier Admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            public static readonly SecurityIdentifier LocalSystem = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            public static readonly SecurityIdentifier Users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            // NT SERVICE\TrustedInstaller.
            public static readonly SecurityIdentifier TrustedInstaller = new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
        }

        static DirectorySecurity Locked()
        {
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            sec.AddAccessRule(new FileSystemAccessRule(Sids.LocalSystem, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(Sids.Admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(Sids.Users, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.SetOwner(Sids.Admins);
            return sec;
        }

        static bool Trusted(SecurityIdentifier sid)
        {
            return sid != null && (sid.Equals(Sids.Admins) || sid.Equals(Sids.LocalSystem) || sid.Equals(Sids.TrustedInstaller));
        }

        // Rights that let someone change a folder, what is in it, or who may do so.
        const FileSystemRights Changing = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete
            | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership
            | FileSystemRights.WriteAttributes | FileSystemRights.WriteExtendedAttributes;
        const int GenericWriteOrAll = 0x40000000 | 0x10000000;

        // A real folder (not a link) that gives nobody but Administrators, SYSTEM and TrustedInstaller the right to change
        // it. top: the recordings folder itself must also be owned by Administrators or SYSTEM and not inherit anything
        // from the drive.
        static string Guarded(DirectoryInfo d, bool top)
        {
            const string foreign = " already exists and was not made by MetricLens. Choose another drive, or delete or rename that folder first.";
            if ((d.Attributes & FileAttributes.ReparsePoint) != 0) return d.FullName + " is a link to another place.";
            var sec = d.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
            // The owner matters for the recordings folder itself. Inside it only administrators can create anything, so a
            // subfolder's owner may also be the administrator's own account (a Windows policy decides which).
            var owner = sec.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if (top && !Trusted(owner)) return d.FullName + foreign;
            if (top && !sec.AreAccessRulesProtected) return d.FullName + foreign;
            foreach (FileSystemAccessRule r in sec.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (r.AccessControlType != AccessControlType.Allow) continue;
                var sid = r.IdentityReference as SecurityIdentifier;
                if (Trusted(sid)) continue;
                // CREATOR OWNER only matters in entries passed on to new items, which can only be made by administrators here.
                if (sid != null && sid.IsWellKnown(WellKnownSidType.CreatorOwnerSid) && (r.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
                int mask = (int)r.FileSystemRights;
                if ((mask & (int)Changing) != 0 || (mask & GenericWriteOrAll) != 0) return d.FullName + foreign;
            }
            return null;
        }
    }
}
