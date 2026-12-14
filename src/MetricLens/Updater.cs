using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;
using MetricLens.Update;

namespace MetricLens.Viewer
{
    // Checks the latest GitHub release and installs it. Ported from RogControl (Services/UpdateService.cs):
    //   - download MetricLens.zip and MetricLens.zip.sha256 (a release without the checksum is refused) into
    //     %ProgramData%\MetricLens Update\<time>, a folder only Administrators and SYSTEM can change (the script runs elevated);
    //   - check the checksum, unpack, check the program folder is MetricLens's own (the install mirrors it);
    //   - a cmd script waits for the viewer to exit, stops the collector service, keeps the old version in <folder>.previous,
    //     copies the new files (restoring .previous on failure), starts the service again and starts the viewer.
    // The repository is public, so no access token is needed.
    public sealed class Updater
    {
        static readonly HttpClient Http = Make();

        static HttpClient Make()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MetricLens-Updater");
            c.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
            return c;
        }

        readonly ViewerSettings _s;
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        bool _busy;

        public string Status = "Not checked yet.";
        public UpdateRelease Latest;
        public event Action Changed;

        public Updater(ViewerSettings s)
        {
            _s = s;
            // First look a minute after start, then every 30 minutes whether a check is due.
            _timer.Interval = TimeSpan.FromMinutes(1);
            _timer.Tick += async (a, b) =>
            {
                _timer.Interval = TimeSpan.FromMinutes(30);
                if (Due()) await CheckAsync();
            };
            _timer.Start();
        }

        public static Version Current
        {
            get
            {
                var asm = Assembly.GetEntryAssembly();
                return UpdateRelease.Norm(asm != null ? asm.GetName().Version : null);
            }
        }

        public static string CurrentText { get { var v = Current; return v.Major + "." + v.Minor + "." + v.Build; } }

        public string Repo { get { return string.IsNullOrWhiteSpace(_s.UpdateRepo) ? UpdateRelease.DefaultRepo : _s.UpdateRepo.Trim(); } }

        bool Due()
        {
            switch ((_s.UpdateCheck ?? "daily").ToLowerInvariant())
            {
                case "off": return false;
                case "weekly": return DateTime.Now - _s.UpdateLastCheck >= TimeSpan.FromDays(7);
                default: return DateTime.Now - _s.UpdateLastCheck >= TimeSpan.FromDays(1);
            }
        }

        string Set(string m)
        {
            Status = m;
            var h = Changed;
            if (h != null) h();
            return m;
        }

        public async Task<UpdateRelease> CheckAsync()
        {
            if (_busy) { Set("Another update step is running."); return Latest; }
            _busy = true;
            var info = new UpdateRelease();
            try
            {
                if (Repo.IndexOf('/') <= 0) { Set("Set the repository as owner/name."); return info; }
                Set("Checking " + Repo + "…");
                var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/" + Repo + "/releases/latest");
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                using (var resp = await Http.SendAsync(req))
                {
                    string body = await resp.Content.ReadAsStringAsync();
                    if (resp.StatusCode == HttpStatusCode.NotFound) { Set("No release published yet in " + Repo + "."); return info; }
                    if (!resp.IsSuccessStatusCode) { Set("GitHub answered " + (int)resp.StatusCode + " " + resp.ReasonPhrase + "."); return info; }
                    info = UpdateRelease.Parse(body, Current);
                }
                if (!info.Found) Set("The latest release has no version tag like v0.2.0.");
                else if (info.Newer) Set("Update available: " + info.Tag + (info.AssetUrl.Length == 0 ? " (its MetricLens.zip is not attached yet)" : "") + ".");
                else Set("Up to date (installed " + CurrentText + ", latest release " + info.Tag + ").");
            }
            catch (Exception ex)
            {
                Log.Warn("Update check failed: " + ex.Message);
                Set("Update check failed: " + ex.Message);
            }
            finally
            {
                _s.UpdateLastCheck = DateTime.Now;
                _s.Save();
                Latest = info;
                _busy = false;
                var h = Changed;
                if (h != null) h();
            }
            return info;
        }

        // Release assets of a public repository: the API address answers with a redirect to the file, which HttpClient follows.
        static async Task Download(string apiUrl, string path)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            req.Headers.Accept.ParseAdd("application/octet-stream");
            using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead))
            {
                if (!resp.IsSuccessStatusCode) throw new IOException("download failed: HTTP " + (int)resp.StatusCode + " " + resp.ReasonPhrase);
                using (var fs = File.Create(path)) await resp.Content.CopyToAsync(fs);
            }
        }

        static readonly SecurityIdentifier Admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        static readonly SecurityIdentifier SystemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);

        static DirectorySecurity AdminOnly(bool owner)
        {
            var ds = new DirectorySecurity();
            ds.SetAccessRuleProtection(true, false);
            foreach (var sid in new[] { Admins, SystemSid })
                ds.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            if (owner) ds.SetOwner(Admins);
            return ds;
        }

        // Creates the folder admin-only, or checks that an existing one is a real folder owned by Administrators or SYSTEM
        // (a folder a user made in ProgramData beforehand is owned by that user and is refused), and sets admin-only access.
        static void SecureDir(string path)
        {
            var di = new DirectoryInfo(path);
            if (!di.Exists) { di.Create(AdminOnly(true)); di.Refresh(); }
            if ((di.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(path + " is a link, not a folder. Delete it and try again.");
            var o = di.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
            if (o == null || (!o.Equals(Admins) && !o.Equals(SystemSid))) throw new IOException(path + " is not owned by Administrators. Delete it and try again.");
            di.SetAccessControl(AdminOnly(false));
        }

        static string[] KnownFolders()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return new[]
            {
                home, Path.Combine(home, "Downloads"),
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.System), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Path.GetTempPath()
            };
        }

        // Returns true when the script was started; the caller then closes the viewer.
        public async Task<bool> InstallAsync()
        {
            var info = Latest;
            if (_busy) { Set("Another update step is running."); return false; }
            if (info == null || !info.Found || !info.Newer) { Set("There is no newer version to install."); return false; }
            if (info.AssetUrl.Length == 0) { Set("The release has no MetricLens.zip attached."); return false; }
            if (info.ShaUrl.Length == 0) { Set("The release has no " + info.AssetName + ".sha256, so the download cannot be checked. Update cancelled."); return false; }
            _busy = true;
            try
            {
                try { Directory.SetCurrentDirectory(AppContext.BaseDirectory); } catch { }
                string baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MetricLens Update");
                SecureDir(baseDir);
                foreach (var d in Directory.GetDirectories(baseDir)) { try { Directory.Delete(d, true); } catch { } }
                string work = Path.Combine(baseDir, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                new DirectoryInfo(work).Create(AdminOnly(true));

                string zip = Path.Combine(work, "update.zip"), shaFile = Path.Combine(work, "update.sha256");
                Set("Downloading " + info.AssetName + "…");
                await Download(info.AssetUrl, zip);
                await Download(info.ShaUrl, shaFile);
                string want = UpdateRelease.ShaFrom(File.ReadAllText(shaFile));
                string got;
                using (var sha = SHA256.Create())
                using (var fs = File.OpenRead(zip)) got = Convert.ToHexString(sha.ComputeHash(fs));
                if (want.Length != 64 || !string.Equals(want, got, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Error("Update checksum mismatch: expected " + want + ", got " + got);
                    Set("The download does not match its checksum. Update cancelled.");
                    return false;
                }

                string files = Path.Combine(work, "files");
                ZipFile.ExtractToDirectory(zip, files);
                string src = files;
                if (Directory.GetFiles(files).Length == 0 && Directory.GetDirectories(files).Length == 1) src = Directory.GetDirectories(files)[0];
                foreach (var need in new[] { "MetricLens.exe", "MetricLens.Collector.exe" })
                    if (!File.Exists(Path.Combine(src, need))) { Set("The zip does not contain " + need + ". Update cancelled."); return false; }

                string dst = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
                string problem = UpdateRelease.InstallFolderProblem(dst, src, KnownFolders());
                if (problem != null)
                {
                    Log.Warn("Update not installed into " + dst + ": " + problem);
                    Set("Update not installed: " + dst + " is not a folder of its own (" + problem + "). The update replaces everything in that folder, so move MetricLens into a folder that holds only MetricLens (C:\\Program Files\\MetricLens) and try again.");
                    return false;
                }
                bool restart = ServiceControl.State() == "running";
                string cmd = Path.Combine(work, "update.cmd");
                File.WriteAllLines(cmd, UpdateRelease.Script(src, dst, Path.Combine(dst, "MetricLens.exe"), Environment.ProcessId, ServiceControl.Name, restart), new UTF8Encoding(false));
                Process.Start(new ProcessStartInfo("cmd.exe", "/c \"\"" + cmd + "\"\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work });
                Log.Info("Installing " + info.Tag + ": the viewer exits, the collector service is stopped" + (restart ? " and started again" : "") + "; the old version is kept in " + dst + ".previous");
                Set("Installing " + info.Tag + ": MetricLens restarts now.");
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Update failed: " + ex);
                Set("Update failed: " + ex.Message);
                return false;
            }
            finally { _busy = false; }
        }

        // A message the last update script left next to the program folder (copy failed, restored, ...), or null.
        public static string LastFailure()
        {
            try
            {
                string f = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar) + ".update-failed.txt";
                return File.Exists(f) ? File.ReadAllText(f).Trim() : null;
            }
            catch { return null; }
        }
    }
}
