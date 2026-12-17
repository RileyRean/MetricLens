using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace MetricLens.Tools
{
    // An outside program MetricLens downloads on request and runs: PresentMon (frame times, run by the SYSTEM collector)
    // and y-cruncher (stress test, run by the elevated viewer). Everything about the download is fixed here, in code:
    // version, address, size and SHA-256. Nothing from settings, the network or the user chooses what runs. The files go
    // into an admin-only folder of the data folder (ToolPaths), and are checked against the pin before every start.
    public sealed class PinnedTool
    {
        public string Name = "";
        public string Version = "";
        // https only, github.com release assets.
        public string Url = "";
        public long Size;
        public string Sha256 = "";
        // The folder below ToolPaths.Root, and the program in it.
        public string Folder = "";
        public string Exe = "";
        // For a zip: the files that must be in it (path inside the folder, size, SHA-256). Every one is checked before each
        // start, not only the program: y-cruncher's launcher starts one of the programs in Binaries\.
        public List<PinnedFile> Files = new List<PinnedFile>();
        public string License = "";

        public bool IsZip { get { return Url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase); } }
        public string Dir { get { return Path.Combine(ToolPaths.Root, Folder); } }
        public string ExePath { get { return Path.Combine(Dir, Exe); } }

        // PresentMon 2.6.0 (Intel, MIT license), the console program. github.com/GameTechDev/PresentMon/releases/tag/v2.6.0,
        // asset PresentMon-2.6.0-x64.exe. The SHA-256 was computed from the downloaded file and matches the digest GitHub
        // lists for the asset.
        public static readonly PinnedTool PresentMon = new PinnedTool
        {
            Name = "PresentMon",
            Version = "2.6.0",
            Url = "https://github.com/GameTechDev/PresentMon/releases/download/v2.6.0/PresentMon-2.6.0-x64.exe",
            Size = 980320,
            Sha256 = "b2a706bc6ad475749e3b7e3409263aa1e6906d45bdcf993f6dbc0f660188f1af",
            Folder = "PresentMon-2.6.0",
            Exe = "PresentMon-2.6.0-x64.exe",
            License = "MIT",
        };

        // y-cruncher v0.8.7.9547b (Alexander J. Yee, freeware: free for non-commercial use and technology reviews).
        // github.com/Mysticial/y-cruncher/releases/tag/v0.8.7.9547b, asset y-cruncher.v0.8.7.9547b.zip. The zip's SHA-256
        // matches GitHub's digest; the files' hashes were computed from that zip.
        public static readonly PinnedTool YCruncher = new PinnedTool
        {
            Name = "y-cruncher",
            Version = "0.8.7.9547b",
            Url = "https://github.com/Mysticial/y-cruncher/releases/download/v0.8.7.9547b/y-cruncher.v0.8.7.9547b.zip",
            Size = 47198240,
            Sha256 = "3be696c1cc44907f2ea73aac35de4a5d45048255308f34ed4410a743163a4f87",
            Folder = "y-cruncher-0.8.7.9547b",
            Exe = "y-cruncher.exe",
            License = "y-cruncher license (free for non-commercial and review use)",
            Files = new List<PinnedFile>
            {
                F("y-cruncher.exe", 108032, "4e51f8de944f26e7aab17233b9fd9f1c5f2a3da22fe1cbafdf9f6c5b3aa8401c"),
                F(@"Binaries\00-x86.exe", 5815296, "8bca04cce29192877e63e1be3c9bee85ed43ed16722b41357a19e7953ab13882"),
                F(@"Binaries\04-P4P.exe", 6522368, "131a84a705a971e7f3189c5da3c0e8e481e9e040270d9d95ad38517a8f73d238"),
                F(@"Binaries\05-A64 ~ Kasumi.exe", 9560064, "944f5f917e016cc1ca90ffdeb1ca34d554c061aac4a88f1f5d4d50b14abfe645"),
                F(@"Binaries\08-NHM ~ Ushio.exe", 9802240, "9370a6bd057ff6fc6df251fc444c8df05ab7142a9a31cf90ed903cbe55e401b8"),
                F(@"Binaries\11-SNB ~ Hina.exe", 11193856, "e3fd7420c3881620b291a0dc95c1555d850d5bdc0e4bd93ebe82c8b22a4651c0"),
                F(@"Binaries\12-BD2 ~ Miyu.exe", 11665920, "c41239bd3f20d0e50dc5b4e964238c597bf0d212c8d178e9acc59863eebc2cb2"),
                F(@"Binaries\13-HSW ~ Airi.exe", 11868160, "5f16e338481bc66d55571bab4f1df13da8ce130364c118cb48b541b483ff56de"),
                F(@"Binaries\14-BDW ~ Kurumi.exe", 11807744, "52a76455a67351b9123052aee69cb1885fca5ece6428160cf047570e702450bf"),
                F(@"Binaries\17-SKX ~ Kotori.exe", 15371264, "5b0b5a400e42bc80bfa63559b9ba79259e675c9ebd38028f206d75027b304229"),
                F(@"Binaries\17-ZN1 ~ Yukina.exe", 10160640, "b2aa5c025b832a699b8050c487bb6b4546c61d58f3a93562f248a111d2b9388c"),
                F(@"Binaries\18-CNL ~ Shinoa.exe", 14380032, "9b1152257b911fb65b097debe4a9aa285a88c47a62ee51b28c79a5242e84ff99"),
                F(@"Binaries\19-ZN2 ~ Kagari.exe", 11764736, "6c245a9c26d269c5ba3f66d92e91b3abea41743727996c29fe5bee07e290fe01"),
                F(@"Binaries\22-ZN4 ~ Kizuna.exe", 14027776, "63413c70bf143ee50f86016157baf4ebe89eb4032bcaf2f0406b8f215479ee51"),
                F(@"Binaries\24-ZN5 ~ Komari.exe", 14456832, "9214957b5714ded07872bea4f2252a356afc11a76a13fc2d98dfeec46b40e14e"),
                F(@"Binaries\cilkrts20.dll", 313560, "d9365c1a83c21801aab3001ac47850b2677ce72e722a9109ab176ad1a60f3890"),
                F(@"Binaries\CilkWrapper.dll", 109568, "8f5eb02c1cc9054b64c7355baa38300cf2eddf5ef7d42c4b7603975a860ed3b8"),
                F(@"Binaries\tbb12.dll", 1137672, "9e439505b9d487737decdf6ebec872f1b25298c7b452a9894f8d8ff0ca549c08"),
                F(@"Binaries\TbbWrapper.dll", 194048, "abf0eced67aff21d85d8f533597afbedb2cd2cbd5d804c1fa0d40ebcbe8bf2b5"),
            },
        };

        static PinnedFile F(string path, long size, string sha) { return new PinnedFile { Path = path, Size = size, Sha256 = sha }; }

        // The pin of the program itself (for a single-file tool: the download).
        public PinnedFile ExePin
        {
            get
            {
                foreach (var f in Files) if (string.Equals(f.Path, Exe, StringComparison.OrdinalIgnoreCase)) return f;
                return new PinnedFile { Path = Exe, Size = Size, Sha256 = Sha256 };
            }
        }

        // Every file checked before a start: the program and, for a zip, every pinned file.
        public IEnumerable<PinnedFile> Checked
        {
            get
            {
                if (Files.Count == 0) { yield return ExePin; yield break; }
                foreach (var f in Files) yield return f;
            }
        }

        // ---------- checks ----------

        // Null when the stream holds exactly the pinned bytes (size first, then SHA-256), else why not. Reads at most one
        // byte more than the pinned size.
        public static string Problem(Stream s, long size, string sha256)
        {
            if (s == null) return "missing";
            if (size <= 0 || string.IsNullOrEmpty(sha256) || sha256.Length != 64) return "no pin";
            using (var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buf = new byte[81920];
                long total = 0;
                int r;
                while ((r = s.Read(buf, 0, (int)Math.Min(buf.Length, size + 1 - total))) > 0)
                {
                    total += r;
                    if (total > size) return "larger than the pinned " + size + " bytes";
                    h.AppendData(buf, 0, r);
                }
                if (total != size) return "size " + total + " bytes, pinned " + size;
                string got = Convert.ToHexString(h.GetHashAndReset());
                return string.Equals(got, sha256, StringComparison.OrdinalIgnoreCase) ? null : "SHA-256 " + got.ToLowerInvariant() + " does not match the pinned " + sha256;
            }
        }

        // Whether the tool is in place and every checked file matches its pin. Null when it may run, else why not.
        // Windows: each file through a handle that does not follow links (see ToolFile.Open). Never throws.
        public string Verify()
        {
            var held = new List<ToolFile>();
            try { return VerifyAndHold(held); }
            finally { foreach (var h in held) h.Dispose(); }
        }

        // Verify, keeping every checked file open without write or delete sharing until the caller disposes them: nobody
        // can change or replace them between the check and the start of the program.
        public string VerifyAndHold(List<ToolFile> held)
        {
            try
            {
                if (!Directory.Exists(Dir)) return Name + " is not downloaded.";
                if (Paths.HasLink(Dir)) return Dir + " is a link to another place.";
                string dirWhy = ToolPaths.FolderProblem(Dir);
                if (dirWhy != null) return dirWhy;
                foreach (var f in Checked)
                {
                    string p = Path.Combine(Dir, f.Path.Replace('\\', Path.DirectorySeparatorChar));
                    var tf = ToolFile.Open(p);
                    if (tf == null) return p + " is missing.";
                    held.Add(tf);
                    if (tf.Problem != null) return p + ": " + tf.Problem;
                    tf.Stream.Position = 0;
                    string why = Problem(tf.Stream, f.Size, f.Sha256);
                    if (why != null) return p + " is not the pinned " + Name + " " + Version + ": " + why + ".";
                }
                return null;
            }
            catch (Exception ex) { return Name + " could not be checked: " + ex.Message; }
        }
    }

    public sealed class PinnedFile
    {
        public string Path = "";
        public long Size;
        public string Sha256 = "";
    }

    // Where downloaded tools live: %ProgramData%\MetricLens\tools (admin-only like the whole data folder; the viewer creates
    // it locked, owner Administrators, SYSTEM and Administrators only).
    public static class ToolPaths
    {
        public static string Root { get { return Path.Combine(Paths.Root, "tools"); } }
        // Downloads are made and checked here before they are moved into place.
        public static string Staging { get { return Path.Combine(Root, "download"); } }

        // Null when the folder (and tools\ above it) may hold programs that run with full rights: on Windows a real folder,
        // owned by Administrators, SYSTEM or TrustedInstaller, that nobody else may change.
        public static string FolderProblem(string dir)
        {
            if (!OperatingSystem.IsWindows()) return Paths.HasLink(dir) ? dir + " is a link." : null;
            foreach (var d in new[] { Root, dir })
            {
                string why = WinAcl.ItemProblem(d);
                if (why != null) return d + " may be changed by others (" + why + ").";
            }
            return null;
        }
    }

    // One file of a tool, opened for reading without write or delete sharing and without following links (Windows:
    // FILE_FLAG_OPEN_REPARSE_POINT; a link is refused, so is a file with a second name or one others may change).
    public sealed class ToolFile : IDisposable
    {
        public FileStream Stream;
        public string Problem;

        public static ToolFile Open(string path)
        {
            if (!File.Exists(path)) return null;
            if (!OperatingSystem.IsWindows())
            {
                var fi = new FileInfo(path);
                var tf = new ToolFile { Stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read) };
                if (fi.LinkTarget != null) tf.Problem = "a link";
                return tf;
            }
            var h = CreateFileW(path, GenericRead | ReadControl, FileShareRead, IntPtr.Zero, OpenExisting, OpenReparsePoint, IntPtr.Zero);
            if (h.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                h.Dispose();
                if (err == 2 || err == 3) return null;
                throw new IOException(path + " could not be opened (Windows error " + err + ").", err);
            }
            var t = new ToolFile { Stream = new FileStream(h, FileAccess.Read) };
            try
            {
                if (WinAcl.IsLink(h)) t.Problem = "a link, not a file";
                else if (WinAcl.NameCount(h) > 1) t.Problem = "the file has a second name (hard link)";
                else
                {
                    var sd = WinAcl.Read(h);
                    if (!WinAcl.Trusted(sd.Owner)) t.Problem = "not owned by Administrators or SYSTEM";
                    else
                    {
                        string who = sd.DiscretionaryAcl != null ? WinAcl.Untrusted(sd.DiscretionaryAcl, WinAcl.Changing, true) : "anyone (no access list)";
                        if (who != null) t.Problem = "may be changed by " + who;
                    }
                }
            }
            catch (Exception ex) { t.Problem = "could not be checked (" + ex.Message + ")"; }
            return t;
        }

        public void Dispose() { try { Stream?.Dispose(); } catch { } }

        const uint GenericRead = 0x80000000, ReadControl = 0x20000, FileShareRead = 1, OpenExisting = 3, OpenReparsePoint = 0x200000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    }
}
