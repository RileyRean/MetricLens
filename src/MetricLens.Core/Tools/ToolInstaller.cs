using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace MetricLens.Tools
{
    // Puts a downloaded tool into place, only after it matched its pin: the download (in tools\download\) is checked for
    // its pinned size and SHA-256 first; a single program is then moved into a new folder, a zip is unpacked into a new
    // folder (only plain files under the zip's own top folder, no "..", no absolute names, at most MaxUnpacked bytes), every
    // pinned file is checked again, and only then is the folder renamed to its final name. Nothing that failed a check is
    // ever moved into place; the download is deleted either way. The viewer (elevated) runs this; the folders are made
    // admin-only (ToolPaths.Prepare).
    public static class ToolInstaller
    {
        public const long MaxUnpacked = 400L * 1024 * 1024;
        public const int MaxEntries = 2000;

        // Creates tools\ and tools\download\ admin-only, or checks existing ones: real folders owned by Administrators or
        // SYSTEM that nobody else may change. An existing folder's access list is never rewritten (Windows would push an
        // inheritable list onto everything below, AI_README rule 4): one that fails the check is refused.
        public static void Prepare()
        {
            SecureDir(ToolPaths.Root);
            SecureDir(ToolPaths.Staging);
        }

        static void SecureDir(string path)
        {
            if (!OperatingSystem.IsWindows()) { Directory.CreateDirectory(path); if (Paths.HasLink(path)) throw new IOException(path + " is a link."); return; }
            if (!Directory.Exists(path)) new DirectoryInfo(path).Create(WinAcl.Locked(false));
            using (var h = WinAcl.Open(path, false))
            {
                if (h == null) throw new IOException(path + " could not be created.");
                if (WinAcl.IsLink(h)) throw new IOException(path + " is a link, not a folder. Delete it and try again.");
                var sd = WinAcl.Read(h);
                if (!WinAcl.Trusted(sd.Owner)) throw new IOException(path + " is not owned by Administrators. Delete it and try again.");
                string who = WinAcl.Untrusted(sd.DiscretionaryAcl, WinAcl.Changing, false);
                if (who != null) throw new IOException(path + " may be changed by " + who + ". Delete it and try again.");
            }
        }

        static void NewDir(string path)
        {
            if (OperatingSystem.IsWindows()) new DirectoryInfo(path).Create(WinAcl.Locked(false));
            else Directory.CreateDirectory(path);
        }

        // A new file name in the staging folder for a download.
        public static string DownloadPath(PinnedTool pin)
        {
            return Path.Combine(ToolPaths.Staging, pin.Folder + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".part");
        }

        // Installs from a finished download. Null when the tool is in place and verified, else why not. The download is
        // deleted in any case.
        public static string InstallFrom(string downloaded, PinnedTool pin)
        {
            string stage = null;
            try
            {
                string why;
                using (var fs = new FileStream(downloaded, FileMode.Open, FileAccess.Read, FileShare.None))
                    why = PinnedTool.Problem(fs, pin.Size, pin.Sha256);
                if (why != null) return "The download is not the pinned " + pin.Name + " " + pin.Version + " (" + why + "). Nothing was installed.";

                // Already there and good: nothing to do.
                if (Directory.Exists(pin.Dir) && pin.Verify() == null) return null;

                stage = Path.Combine(ToolPaths.Staging, pin.Folder + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                NewDir(stage);
                if (pin.IsZip)
                {
                    why = Unpack(downloaded, stage, pin);
                    if (why != null) return why;
                }
                else File.Move(downloaded, Path.Combine(stage, pin.Exe));

                // Checked again in the folder that will be moved into place.
                why = VerifyIn(stage, pin);
                if (why != null) return why;

                if (Directory.Exists(pin.Dir))
                {
                    // A folder of that name that does not verify (an earlier, broken attempt): moved aside, then removed.
                    string old = Path.Combine(ToolPaths.Staging, pin.Folder + "-old-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    Directory.Move(pin.Dir, old);
                    try { Directory.Delete(old, true); } catch (Exception ex) { Log.Warn("Old " + old + " not removed: " + ex.Message); }
                }
                Directory.Move(stage, pin.Dir);
                stage = null;
                why = pin.Verify();
                if (why != null) return why;
                Log.Info(pin.Name + " " + pin.Version + " installed in " + pin.Dir);
                return null;
            }
            catch (Exception ex)
            {
                Log.Warn(pin.Name + " not installed: " + ex);
                return pin.Name + " could not be installed: " + ex.Message;
            }
            finally
            {
                try { if (File.Exists(downloaded)) File.Delete(downloaded); } catch { }
                if (stage != null) { try { Directory.Delete(stage, true); } catch { } }
            }
        }

        // Every pinned file in a folder that is not the final one yet.
        static string VerifyIn(string dir, PinnedTool pin)
        {
            foreach (var f in pin.Checked)
            {
                string p = Path.Combine(dir, f.Path.Replace('\\', Path.DirectorySeparatorChar));
                if (!File.Exists(p)) return pin.Name + ": " + f.Path + " is missing from the download.";
                using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    string why = PinnedTool.Problem(fs, f.Size, f.Sha256);
                    if (why != null) return pin.Name + ": " + f.Path + " is not the pinned file (" + why + ").";
                }
            }
            return null;
        }

        // Unpacks the zip's own top folder ("y-cruncher v0.8.7.9547b/...") into dir. Refuses names that would leave dir.
        public static string Unpack(string zipPath, string dir, PinnedTool pin)
        {
            string root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            long total = 0;
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                if (zip.Entries.Count > MaxEntries) return "The zip has too many files.";
                string top = null;
                foreach (var e in zip.Entries)
                {
                    string name = e.FullName.Replace('\\', '/');
                    int slash = name.IndexOf('/');
                    string first = slash < 0 ? name : name.Substring(0, slash);
                    if (top == null) top = first;
                    if (!string.Equals(first, top, StringComparison.Ordinal)) return "The zip has more than one top folder.";
                    string rest = slash < 0 ? "" : name.Substring(slash + 1);
                    if (rest.Length == 0 || rest.EndsWith("/")) continue; // a folder
                    string why = SafeName(rest);
                    if (why != null) return "The zip has a file that cannot be unpacked safely (" + e.FullName + ": " + why + ").";
                    total += e.Length;
                    if (e.Length < 0 || total > MaxUnpacked) return "The zip unpacks to more than " + (MaxUnpacked / 1024 / 1024) + " MB.";
                    string target = Path.GetFullPath(Path.Combine(dir, rest.Replace('/', Path.DirectorySeparatorChar)));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return "The zip has a file outside its folder (" + e.FullName + ").";
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (var src = e.Open())
                    using (var dst = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        // At most the size the entry claims, so a lying header cannot fill the disk.
                        var buf = new byte[81920];
                        long left = e.Length;
                        int r;
                        while ((r = src.Read(buf, 0, (int)Math.Min(buf.Length, left + 1))) > 0)
                        {
                            if (r > left) return "The zip entry " + e.FullName + " is larger than it says.";
                            dst.Write(buf, 0, r);
                            left -= r;
                        }
                    }
                }
            }
            return null;
        }

        // Null when a path inside the zip is a plain relative name: no "..", no ".", no drive or root, no ':' (streams),
        // no control characters, no device names.
        public static string SafeName(string rel)
        {
            if (string.IsNullOrEmpty(rel) || rel.Length > 200) return "name length";
            if (rel.StartsWith("/") || rel.Contains(":") || rel.Contains("\\")) return "absolute or special name";
            foreach (var part in rel.Split('/'))
            {
                if (part.Length == 0 || part == "." || part == "..") return "'..' or an empty part";
                if (part.EndsWith(".") || part.EndsWith(" ")) return "a name Windows changes";
                foreach (char c in part) if (c < 0x20 || c == '<' || c == '>' || c == '"' || c == '|' || c == '?' || c == '*') return "invalid character";
                string stem = part.Split('.')[0].ToUpperInvariant();
                if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")))) return "device name";
            }
            return null;
        }

        // Whether a tool is downloaded and matches its pin (for the settings and the stress test page; reads every file).
        public static string Status(PinnedTool pin)
        {
            if (!Directory.Exists(pin.Dir)) return null;
            return pin.Verify();
        }
    }
}
