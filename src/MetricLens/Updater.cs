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
    //   - a cmd script waits for the viewer to exit, stops the collector service, keeps the old version in
    //     %ProgramData%\MetricLens Update\previous, copies the new files (restoring the old ones on failure), starts the
    //     service again and starts the viewer.
    // The repository is public, so no access token is needed. It is fixed: the viewer runs as administrator, and its
    // settings file can be changed without administrator rights, so a setting must not choose what gets installed.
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

        public string Status = Loc.T("Not checked yet.");
        public UpdateRelease Latest;
        public event Action Changed;
        // What the viewer is busy with (moving recordings), or null: the update waits for it, it would be cut short.
        public Func<string> Busy;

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

        // The window that made this checker is made again (App.Rebuild): the new window has its own.
        public void Stop() { _timer.Stop(); }

        public static Version Current
        {
            get
            {
                var asm = Assembly.GetEntryAssembly();
                return UpdateRelease.Norm(asm != null ? asm.GetName().Version : null);
            }
        }

        public static string CurrentText { get { var v = Current; return v.Major + "." + v.Minor + "." + v.Build; } }

        public string Repo { get { return UpdateRelease.DefaultRepo; } }

        static string UpdateFolder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MetricLens Update"); } }
        // The old version after an update, and what the update script reports when it fails.
        public static string Backup { get { return Path.Combine(UpdateFolder, "previous"); } }
        static string FailNote { get { return Path.Combine(UpdateFolder, "update-failed.txt"); } }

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
            if (_busy) { Set(Loc.T("Another update step is running.")); return Latest; }
            _busy = true;
            var info = new UpdateRelease();
            bool answered = false;
            try
            {
                if (Repo.IndexOf('/') <= 0) { Set(Loc.T("Set the repository as owner/name.")); return info; }
                Set(Loc.F("Checking {0}…", Repo));
                var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/" + Repo + "/releases/latest");
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                using (var resp = await Http.SendAsync(req))
                {
                    string body = await resp.Content.ReadAsStringAsync();
                    if (resp.StatusCode == HttpStatusCode.NotFound) { Set(Loc.F("No release published yet in {0}.", Repo)); return info; }
                    if (!resp.IsSuccessStatusCode) { Set(Loc.F("GitHub answered {0} {1}.", (int)resp.StatusCode, resp.ReasonPhrase)); return info; }
                    info = UpdateRelease.Parse(body, Current);
                    answered = true;
                }
                if (!info.Found) Set(Loc.T("The latest release has no version tag like v0.2.0."));
                else if (info.Newer) Set(info.AssetUrl.Length == 0 ? Loc.F("Update available: {0} (its MetricLens.zip is not attached yet).", info.Tag) : Loc.F("Update available: {0}.", info.Tag));
                else Set(Loc.F("Up to date (installed {0}, latest release {1}).", CurrentText, info.Tag));
            }
            catch (Exception ex)
            {
                Log.Warn("Update check failed: " + ex.Message);
                Set(Loc.F("Update check failed: {0}", ex.Message));
            }
            finally
            {
                _s.UpdateLastCheck = DateTime.Now;
                _s.Save();
                // A failed check keeps what the last good one found.
                if (answered) Latest = info;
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
                using (var src = await resp.Content.ReadAsStreamAsync())
                using (var fs = File.Create(path)) await StallGuard.CopyAsync(src, fs, StallGuard.Limit);
            }
        }

        // Creates the folder admin-only, or checks that an existing one is a real folder owned by Administrators or SYSTEM
        // (a folder a user made in ProgramData beforehand is owned by that user and is refused), and sets admin-only access.
        // Checked and set through one handle to the folder itself, so it cannot be swapped for a link in between.
        static void SecureDir(string path)
        {
            if (!Directory.Exists(path)) new DirectoryInfo(path).Create(WinAcl.Locked(false));
            using (var h = WinAcl.Open(path, true))
            {
                if (h == null) throw new IOException(path + " could not be created.");
                if (WinAcl.IsLink(h)) throw new IOException(path + " is a link, not a folder. Delete it and try again.");
                if (!WinAcl.Trusted(WinAcl.Read(h).Owner)) throw new IOException(path + " is not owned by Administrators. Delete it and try again.");
                WinAcl.Write(h, WinAcl.Locked(false));
            }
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
            if (_busy) { Set(Loc.T("Another update step is running.")); return false; }
            if (info == null || !info.Found || !info.Newer) { Set(Loc.T("There is no newer version to install.")); return false; }
            if (info.AssetUrl.Length == 0) { Set(Loc.T("The release has no MetricLens.zip attached.")); return false; }
            if (info.ShaUrl.Length == 0) { Set(Loc.F("The release has no {0}.sha256, so the download cannot be checked. Update cancelled.", info.AssetName)); return false; }
            _busy = true;
            try
            {
                try { Directory.SetCurrentDirectory(AppContext.BaseDirectory); } catch { }
                string baseDir = UpdateFolder;
                SecureDir(baseDir);
                // Earlier downloads go; the old version kept by the last update stays until this one replaces it.
                foreach (var d in Directory.GetDirectories(baseDir))
                    if (!Paths.SameFolder(d, Backup)) { try { Directory.Delete(d, true); } catch { } }
                string work = Path.Combine(baseDir, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                new DirectoryInfo(work).Create(WinAcl.Locked(false));

                string zip = Path.Combine(work, "update.zip"), shaFile = Path.Combine(work, "update.sha256");
                Set(Loc.F("Downloading {0}…", info.AssetName));
                await Download(info.AssetUrl, zip);
                await Download(info.ShaUrl, shaFile);
                string want = UpdateRelease.ShaFrom(File.ReadAllText(shaFile));
                Set(Loc.T("Checking the download…"));
                string got = await Task.Run(() =>
                {
                    using (var sha = SHA256.Create())
                    using (var fs = File.OpenRead(zip)) return Convert.ToHexString(sha.ComputeHash(fs));
                });
                if (want.Length != 64 || !string.Equals(want, got, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Error("Update checksum mismatch: expected " + want + ", got " + got);
                    Set(Loc.T("The download does not match its checksum. Update cancelled."));
                    return false;
                }

                string files = Path.Combine(work, "files");
                await Task.Run(() => ZipFile.ExtractToDirectory(zip, files));
                string src = files;
                if (Directory.GetFiles(files).Length == 0 && Directory.GetDirectories(files).Length == 1) src = Directory.GetDirectories(files)[0];
                foreach (var need in new[] { "MetricLens.exe", "MetricLens.Collector.exe" })
                    if (!File.Exists(Path.Combine(src, need))) { Set(Loc.F("The zip does not contain {0}. Update cancelled.", need)); return false; }

                string dst = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
                string problem = UpdateRelease.InstallFolderProblem(dst, src, KnownFolders());
                if (problem != null)
                {
                    Log.Warn("Update not installed into " + dst + ": " + problem);
                    Set(Loc.F("Update not installed: {0} is not a folder of its own ({1}). The update replaces everything in that folder, so install MetricLens with MetricLens-Setup.exe, which puts it into a folder of its own (C:\\Program Files\\MetricLens), and try again.", dst, problem));
                    return false;
                }
                string service = await Task.Run(() => ServiceControl.State());
                bool restart = service == "running" || service == "starting";
                if (File.Exists(FailNote)) File.Delete(FailNote);
                string cmd = Path.Combine(work, "update.cmd");
                File.WriteAllLines(cmd, UpdateRelease.Script(src, dst, Path.Combine(dst, "MetricLens.exe"), Environment.ProcessId, ServiceControl.Name, restart, Backup, FailNote), new UTF8Encoding(false));
                string busy = Busy != null ? Busy() : null;
                if (busy != null) { Set(Loc.F("Update not installed: MetricLens is {0}. Install it when that has finished.", busy)); return false; }
                // cmd.exe by its full path. /d: no AutoRun command from the registry (HKCU's is the user's, and this runs
                // elevated); /e:on /v:off: the script's syntax as written, whatever the user's registry says.
                // ComSpec too: cmd runs the script's pipes through it, and the user's environment could name another program.
                string shell = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                var psi = new ProcessStartInfo(shell, "/d /e:on /v:off /c \"\"" + cmd + "\"\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work };
                psi.Environment["ComSpec"] = shell;
                Process.Start(psi);
                Log.Info("Installing " + info.Tag + ": the viewer exits, the collector service is stopped" + (restart ? " and started again" : "") + "; the old version is kept in " + Backup);
                Set(Loc.F("Installing {0}: MetricLens restarts now.", info.Tag));
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Update failed: " + ex);
                Set(Loc.F("Update failed: {0}", ex.Message));
                return false;
            }
            finally { _busy = false; }
        }

        // A message the last update script left (copy failed, restored, ...), or null.
        public static string LastFailure()
        {
            try
            {
                return File.Exists(FailNote) ? File.ReadAllText(FailNote).Trim() : null;
            }
            catch { return null; }
        }
    }
}
