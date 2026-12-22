using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using MetricLens.Tools;

namespace MetricLens.Viewer
{
    // Downloads a pinned tool (PresentMon, y-cruncher) on request, like the PawnIO install: from the address fixed in
    // PinnedTool, into the admin-only tools\download\ folder, at most the pinned size, then ToolInstaller checks size and
    // SHA-256 before anything is moved into place. Nothing from settings or the network chooses the file.
    public static class ToolDownload
    {
        static readonly HttpClient Http = Make();
        static bool _busy;

        static HttpClient Make()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MetricLens-Tools");
            return c;
        }

        // Null when the tool is in place and verified, else why not. progress gets short status texts (UI thread).
        public static async Task<string> GetAsync(PinnedTool pin, Action<string> progress)
        {
            if (_busy) return Loc.T("Another download is running.");
            if (!pin.Url.StartsWith("https://github.com/", StringComparison.Ordinal)) return Loc.F("Not a GitHub address: {0}", pin.Url);
            _busy = true;
            string file = null;
            try
            {
                if (progress != null) progress(Loc.F("Checking {0}…", pin.Name));
                if (await Task.Run(() => ToolInstaller.Status(pin)) == null && Directory.Exists(pin.Dir)) return null;
                await Task.Run(() => ToolInstaller.Prepare());
                file = ToolInstaller.DownloadPath(pin);
                if (progress != null) progress(Loc.F("Downloading {0} {1} ({2} MB)…", pin.Name, pin.Version, (pin.Size / 1024.0 / 1024.0).ToString("0.#")));
                using (var resp = await Http.GetAsync(pin.Url, HttpCompletionOption.ResponseHeadersRead))
                {
                    if (!resp.IsSuccessStatusCode) return Loc.F("Download failed: HTTP {0} {1}", (int)resp.StatusCode, resp.ReasonPhrase);
                    long? len = resp.Content.Headers.ContentLength;
                    if (len.HasValue && len.Value != pin.Size) return Loc.F("The download has {0} bytes, not the pinned {1}. Nothing was installed.", len.Value, pin.Size);
                    using (var src = await resp.Content.ReadAsStreamAsync())
                    using (var dst = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        var buf = new byte[81920];
                        long total = 0;
                        int r;
                        while ((r = await StallGuard.ReadAsync(src, buf, StallGuard.Limit)) > 0)
                        {
                            total += r;
                            // Never more than the pinned size on the disk.
                            if (total > pin.Size) return Loc.F("The download is larger than the pinned {0} bytes. Nothing was installed.", pin.Size);
                            await dst.WriteAsync(buf, 0, r);
                        }
                    }
                }
                if (progress != null) progress(Loc.T("Checking the download…"));
                string f = file;
                file = null;
                string why = await Task.Run(() => ToolInstaller.InstallFrom(f, pin));
                return why;
            }
            catch (Exception ex)
            {
                Log.Warn(pin.Name + " download failed: " + ex.Message);
                return Loc.F("{0} could not be downloaded: {1}", pin.Name, ex.Message);
            }
            finally
            {
                if (file != null) { try { if (File.Exists(file)) File.Delete(file); } catch { } }
                _busy = false;
            }
        }

        // "ready (2.6.0)", "not downloaded", or the problem. Reads and hashes the files: call off the UI thread.
        public static string Describe(PinnedTool pin)
        {
            bool ready, missing;
            return Describe(pin, out ready, out missing);
        }

        public static string Describe(PinnedTool pin, out bool ready, out bool missing)
        {
            ready = false;
            missing = !Directory.Exists(pin.Dir);
            if (missing) return Loc.T("not downloaded");
            string why = pin.Verify();
            ready = why == null;
            return why == null ? Loc.F("ready ({0} {1}, checked against its pinned SHA-256)", pin.Name, pin.Version) : Loc.F("not usable: {0}", why);
        }
    }
}
