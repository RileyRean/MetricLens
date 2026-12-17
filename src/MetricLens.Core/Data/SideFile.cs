using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MetricLens.Data
{
    // File-level checks for a recording's side files (RunMeta notes, FrameLog frame times), which the elevated viewer
    // writes, moves and deletes. The folder must already pass Library.WritableBase; this makes sure the side file itself
    // is a plain file with one name: on Windows through a handle opened without following links (FILE_FLAG_OPEN_REPARSE_
    // POINT, like ToolFile.Open and WinAcl.Open), and a delete goes through that same handle (FileDispositionInfo), so the
    // item checked is the item deleted.
    public static class SideFile
    {
        // Null when nothing is at path or it is a plain file with one name; otherwise why it must not be touched.
        public static string Problem(string path)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    using (var h = OpenWin(path, ReadAttributes))
                    {
                        if (h == null) return null;
                        return Check(h);
                    }
                }
                var fi = new FileInfo(path);
                if (fi.LinkTarget != null) return path + " is a link";
                if (!fi.Exists) return Directory.Exists(path) ? path + " is a folder" : null;
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) return path + " is a link";
                return null;
            }
            catch (Exception ex) { return path + " could not be checked (" + ex.Message + ")"; }
        }

        // Deletes a plain side file (never a link or a file with a second name). True when deleted; false when it was not
        // there or must not be touched (logged). Throws only on errors of the delete itself.
        public static bool Delete(string path)
        {
            if (OperatingSystem.IsWindows())
            {
                using (var h = OpenWin(path, ReadAttributes | DeleteAccess))
                {
                    if (h == null) return false;
                    string why = Check(h);
                    if (why != null) { Log.Warn("Not deleted: " + why); return false; }
                    var info = new DispositionInfo { DeleteFile = 1 };
                    if (!SetFileInformationByHandle(h, FileDispositionInfoClass, ref info, Marshal.SizeOf<DispositionInfo>()))
                        throw new IOException(path + " could not be deleted (Windows error " + Marshal.GetLastWin32Error() + ").");
                    return true;
                }
            }
            string p = Problem(path);
            if (p != null) { Log.Warn("Not deleted: " + p); return false; }
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }

        // Moves a plain side file to another name, replacing a plain file there. False when there is nothing to move or
        // either side must not be touched (logged). On Windows the source stays open (sharing delete, so the move can
        // happen) while it is moved, after it was checked through that handle.
        public static bool Move(string from, string to)
        {
            string target = Problem(to);
            if (target != null) { Log.Warn("Not moved over: " + target); return false; }
            if (OperatingSystem.IsWindows())
            {
                using (var h = OpenWin(from, ReadAttributes))
                {
                    if (h == null) return false;
                    string why = Check(h);
                    if (why != null) { Log.Warn("Not moved: " + why); return false; }
                    File.Move(from, to, true);
                    return true;
                }
            }
            string p = Problem(from);
            if (p != null) { Log.Warn("Not moved: " + p); return false; }
            if (!File.Exists(from)) return false;
            File.Move(from, to, true);
            return true;
        }

        static string Check(SafeFileHandle h)
        {
            if (WinAcl.IsLink(h)) return "a link, not a file";
            if ((WinAcl.Attributes(h) & FileAttributes.Directory) != 0) return "a folder, not a file";
            if (WinAcl.NameCount(h) > 1) return "the file has a second name (hard link)";
            return null;
        }

        // The item itself (a link is opened as the link); null when it does not exist.
        static SafeFileHandle OpenWin(string path, uint access)
        {
            var h = CreateFileW(path, access, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
            if (!h.IsInvalid) return h;
            int err = Marshal.GetLastWin32Error();
            h.Dispose();
            if (err == 2 || err == 3) return null;
            throw new IOException(path + " could not be opened (Windows error " + err + ").", err);
        }

        const uint ReadAttributes = 0x80, DeleteAccess = 0x10000;
        const uint ShareAll = 1 | 2 | 4, OpenExisting = 3;
        const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
        const int FileDispositionInfoClass = 4;

        [StructLayout(LayoutKind.Sequential)]
        struct DispositionInfo { public byte DeleteFile; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle h, int infoClass, ref DispositionInfo info, int size);
    }
}
