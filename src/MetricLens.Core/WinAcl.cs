using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace MetricLens
{
    // Windows permissions, read and set through a handle to the item itself (never what a link points to), so the item
    // that is checked is the item that is changed: a folder cannot be swapped for a link between the check and the use.
    // Windows only; nothing here runs in the tests on other systems.
    public static class WinAcl
    {
        // Created only when Windows code first uses them: these types do not exist on other systems (tests).
        public static class Sids
        {
            public static readonly SecurityIdentifier Admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            public static readonly SecurityIdentifier LocalSystem = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            public static readonly SecurityIdentifier Users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            public static readonly SecurityIdentifier CreatorOwner = new SecurityIdentifier(WellKnownSidType.CreatorOwnerSid, null);
            // NT SERVICE\TrustedInstaller.
            public static readonly SecurityIdentifier TrustedInstaller = new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
        }

        public static bool Trusted(SecurityIdentifier sid)
        {
            return sid != null && (sid.Equals(Sids.Admins) || sid.Equals(Sids.LocalSystem) || sid.Equals(Sids.TrustedInstaller));
        }


        // Rights that let someone change an item, what is in it, or who may do so: write data / add file, append data /
        // add folder, write extended attributes, delete child, write attributes, delete, write DACL, write owner, and the
        // generic write and all bits.
        public const int Changing = 0x2 | 0x4 | 0x10 | 0x40 | 0x100 | 0x10000 | 0x40000 | 0x80000 | 0x40000000 | 0x10000000;
        // Rights on a parent folder that let someone rename or delete what is in it, or take the folder over.
        public const int ParentTakeover = 0x40 | 0x40000 | 0x80000 | 0x10000000;

        // The allowed entry that gives someone other than Administrators, SYSTEM and TrustedInstaller one of these rights,
        // as text, or null. selfOnly: only entries that apply to the item itself (not the inherit-only ones for new items).
        public static string Untrusted(RawAcl acl, int rights, bool selfOnly)
        {
            if (acl == null) return "it has no access list (everyone may change it)";
            foreach (GenericAce ace in acl)
            {
                bool inheritOnly = (ace.AceFlags & AceFlags.InheritOnly) != 0;
                if (selfOnly && inheritOnly) continue;
                var q = ace as QualifiedAce;
                if (q == null) return "it has an access entry of an unknown kind";
                if (q.AceQualifier != AceQualifier.AccessAllowed) continue;
                if (Trusted(q.SecurityIdentifier)) continue;
                // CREATOR OWNER only matters in entries passed on to new items, which only the others can create here.
                if (inheritOnly && q.SecurityIdentifier.Equals(Sids.CreatorOwner)) continue;
                if ((q.AccessMask & rights) != 0) return Name(q.SecurityIdentifier) + " may change it";
            }
            return null;
        }

        public static string Name(SecurityIdentifier sid)
        {
            try { return sid.Translate(typeof(NTAccount)).Value; } catch { return sid.Value; }
        }

        // Owner and access list of a new folder only administrators and SYSTEM may change: owner Administrators, nothing
        // inherited from above, SYSTEM and Administrators full control, Users read (users: false leaves Users out).
        public static DirectorySecurity Locked(bool users)
        {
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            sec.AddAccessRule(new FileSystemAccessRule(Sids.LocalSystem, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(Sids.Admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            if (users) sec.AddAccessRule(new FileSystemAccessRule(Sids.Users, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.SetOwner(Sids.Admins);
            return sec;
        }

        // The same for a file (no inheritance).
        public static FileSecurity LockedFile(bool users)
        {
            var sec = new FileSecurity();
            sec.SetAccessRuleProtection(true, false);
            sec.AddAccessRule(new FileSystemAccessRule(Sids.LocalSystem, FileSystemRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(Sids.Admins, FileSystemRights.FullControl, AccessControlType.Allow));
            if (users) sec.AddAccessRule(new FileSystemAccessRule(Sids.Users, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
            sec.SetOwner(Sids.Admins);
            return sec;
        }

        // ---------- through a handle ----------

        const uint ReadControl = 0x20000, WriteDac = 0x40000, WriteOwner = 0x80000, ReadAttributes = 0x80;
        const uint ShareAll = 1 | 2 | 4, OpenExisting = 3;
        const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
        const uint OwnerInfo = 1, DaclInfo = 4, ProtectedDacl = 0x80000000;
        const int FileObject = 1;

        // Opens the file or folder itself (a link is opened as the link). change: also to set its owner and access list.
        // Null when it does not exist.
        public static SafeFileHandle Open(string path, bool change)
        {
            uint access = ReadControl | ReadAttributes | (change ? WriteDac | WriteOwner : 0);
            var h = CreateFileW(path, access, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
            if (!h.IsInvalid) return h;
            int err = Marshal.GetLastWin32Error();
            h.Dispose();
            if (err == 2 || err == 3) return null;
            throw new IOException(path + " could not be opened (Windows error " + err + ").", err);
        }

        public static FileAttributes Attributes(SafeFileHandle h)
        {
            ByHandleInfo info;
            if (!GetFileInformationByHandle(h, out info)) throw new IOException("The attributes could not be read (Windows error " + Marshal.GetLastWin32Error() + ").");
            return (FileAttributes)info.Attributes;
        }

        public static bool IsLink(SafeFileHandle h) { return (Attributes(h) & FileAttributes.ReparsePoint) != 0; }

        // How many names the file has (more than 1: a hard link, which may be another file somewhere else).
        public static int NameCount(SafeFileHandle h)
        {
            ByHandleInfo info;
            if (!GetFileInformationByHandle(h, out info)) throw new IOException("The file information could not be read (Windows error " + Marshal.GetLastWin32Error() + ").");
            return (int)info.Links;
        }

        // Owner and access list (Owner, DiscretionaryAcl, ControlFlags).
        public static RawSecurityDescriptor Read(SafeFileHandle h)
        {
            IntPtr owner, group, dacl, sacl, sd;
            uint err = GetSecurityInfo(h, FileObject, OwnerInfo | DaclInfo, out owner, out group, out dacl, out sacl, out sd);
            if (err != 0) throw new IOException("The permissions could not be read (Windows error " + err + ").");
            try
            {
                var bytes = new byte[GetSecurityDescriptorLength(sd)];
                Marshal.Copy(sd, bytes, 0, bytes.Length);
                return new RawSecurityDescriptor(bytes, 0);
            }
            finally { LocalFree(sd); }
        }

        public static bool Protected(RawSecurityDescriptor sd) { return (sd.ControlFlags & ControlFlags.DiscretionaryAclProtected) != 0; }

        // Sets owner and access list (not inherited from above) of the item the handle is open on.
        public static void Write(SafeFileHandle h, ObjectSecurity sec)
        {
            var sd = new RawSecurityDescriptor(sec.GetSecurityDescriptorBinaryForm(), 0);
            var ownerBytes = new byte[sd.Owner.BinaryLength];
            sd.Owner.GetBinaryForm(ownerBytes, 0);
            var daclBytes = new byte[sd.DiscretionaryAcl.BinaryLength];
            sd.DiscretionaryAcl.GetBinaryForm(daclBytes, 0);
            IntPtr o = Marshal.AllocHGlobal(ownerBytes.Length), d = Marshal.AllocHGlobal(daclBytes.Length);
            try
            {
                Marshal.Copy(ownerBytes, 0, o, ownerBytes.Length);
                Marshal.Copy(daclBytes, 0, d, daclBytes.Length);
                uint err = SetSecurityInfo(h, FileObject, OwnerInfo | DaclInfo | ProtectedDacl, o, IntPtr.Zero, d, IntPtr.Zero);
                if (err != 0) throw new IOException("The permissions could not be set (Windows error " + err + ").");
            }
            finally { Marshal.FreeHGlobal(o); Marshal.FreeHGlobal(d); }
        }

        // Sets only the owner (the access list stays, so nothing is passed on to what is inside).
        public static void SetOwner(SafeFileHandle h, SecurityIdentifier owner)
        {
            var bytes = new byte[owner.BinaryLength];
            owner.GetBinaryForm(bytes, 0);
            IntPtr o = Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes, 0, o, bytes.Length);
                uint err = SetSecurityInfo(h, FileObject, OwnerInfo, o, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (err != 0) throw new IOException("The owner could not be set (Windows error " + err + ").");
            }
            finally { Marshal.FreeHGlobal(o); }
        }

        // Why someone other than Administrators, SYSTEM and TrustedInstaller could change a program folder, or null:
        //   - the folder, every folder and file in it: real items (no links), owned by one of them, nobody else may change;
        //   - every folder above it up to the drive: owned by one of them, nobody else may rename or delete it or what is
        //     in it (a renamed folder above could be replaced by one with other programs in it).
        // The signed-in administrator's own account does not count: programs of that account that run without
        // administrator rights could then change what runs as SYSTEM.
        public static string WhoMayChange(string folder)
        {
            string full = Path.GetFullPath(folder).TrimEnd('\\');
            string why = Item(full, Changing, false, true);
            if (why != null) return why;
            // Recursion does not enter links; a link itself is refused by Item.
            foreach (var entry in Directory.EnumerateFileSystemEntries(full, "*", SearchOption.AllDirectories))
            {
                why = Item(entry, Changing, false, false);
                if (why != null) return why;
            }
            for (string up = Path.GetDirectoryName(full); !string.IsNullOrEmpty(up); up = Path.GetDirectoryName(up))
            {
                why = Item(up, ParentTakeover | 0x10000, true, true);
                if (why != null) return why;
            }
            return null;
        }

        // Why someone other than Administrators, SYSTEM and TrustedInstaller could change this one item, or null.
        public static string ItemProblem(string path) { return Item(path, Changing, false, true); }

        static string Item(string path, int rights, bool selfOnly, bool mustExist)
        {
            using (var h = Open(path, false))
            {
                if (h == null) return mustExist ? path + " does not exist" : null;
                if (IsLink(h)) return path + " is a link to another place";
                var sd = Read(h);
                if (!Trusted(sd.Owner)) return path + " belongs to " + Name(sd.Owner);
                string who = Untrusted(sd.DiscretionaryAcl, rights, selfOnly);
                return who != null ? path + ": " + who : null;
            }
        }

        // ---------- Windows functions ----------

        [StructLayout(LayoutKind.Sequential)]
        struct ByHandleInfo
        {
            public uint Attributes;
            public uint CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
            public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle h, out ByHandleInfo info);

        [DllImport("advapi32.dll")]
        static extern uint GetSecurityInfo(SafeFileHandle h, int type, uint info, out IntPtr owner, out IntPtr group, out IntPtr dacl, out IntPtr sacl, out IntPtr sd);

        [DllImport("advapi32.dll")]
        static extern uint SetSecurityInfo(SafeFileHandle h, int type, uint info, IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);

        [DllImport("advapi32.dll")]
        static extern uint GetSecurityDescriptorLength(IntPtr sd);

        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr p);
    }
}
