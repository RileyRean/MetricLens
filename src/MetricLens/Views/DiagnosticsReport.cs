using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using MetricLens.Collector;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // "Copy diagnostics" (Settings > Collector and Home's checklist): a plain text report for a bug report, put on the
    // clipboard. Everything is read on a worker thread (sc.exe, the registry, the sensor list, the end of both logs);
    // Core's Diagnostics formats it.
    public static class DiagnosticsReport
    {
        static bool _busy;

        static DiagnosticsInfo Gather()
        {
            var i = new DiagnosticsInfo { Made = DateTime.Now };
            i.Version = Updater.CurrentText;
            try { i.Os = System.Runtime.InteropServices.RuntimeInformation.OSDescription + " (" + System.Runtime.InteropServices.RuntimeInformation.OSArchitecture + ")"; } catch { }
            try
            {
                using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                    i.Elevated = new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { }
            try { i.ServiceState = ServiceControl.State(); } catch (Exception ex) { i.ServiceState = "unknown (" + ex.Message + ")"; }
            var st = CollectorState.Load();
            if (st != null)
            {
                i.CollectorAlive = st.IsAlive();
                i.CollectorVersion = st.Version ?? "";
                i.CollectorMessage = st.Message ?? "";
                i.RecordedSensors = st.Columns;
            }
            try { var c = SensorCatalog.Load(); if (c != null && c.Sensors != null) i.CatalogSensors = c.Sensors.Count; } catch { }
            try { i.PawnIoInstalled = PawnIo.IsInstalled(); if (i.PawnIoInstalled) i.PawnIoVersion = PawnIo.Version(); } catch { }
            var settings = CollectorSettings.Load();
            i.RecordingsFolder = Paths.RecordingsBase(settings) + (st != null && !string.IsNullOrEmpty(st.RecordingsBase) && !Paths.SameFolder(st.RecordingsBase, Paths.RecordingsBase(settings)) ? " (the collector writes to " + st.RecordingsBase + ")" : "");
            i.DataFolder = Paths.Root;
            i.DataFreeBytes = Free(Paths.Root);
            i.RecordingsFreeBytes = Free(Paths.RecordingsBase(settings));
            i.CollectorLog = Diagnostics.Tail(Paths.CollectorLog);
            i.ViewerLog = Diagnostics.Tail(Paths.ViewerLog);
            return i;
        }

        static long Free(string folder)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(folder));
                return string.IsNullOrEmpty(root) ? -1 : new DriveInfo(root).AvailableFreeSpace;
            }
            catch { return -1; }
        }

        public static Task<string> BuildAsync() { return Task.Run(() => Diagnostics.Format(Gather())); }

        // Builds the report and copies it; say gets what happened (status line or a text block).
        public static async void Copy(Action<string> say)
        {
            if (_busy) return;
            _busy = true;
            try
            {
                if (say != null) say(Loc.T("Collecting diagnostics…"));
                string text = await BuildAsync();
                for (int attempt = 0; ; attempt++)
                {
                    try { Clipboard.SetText(text); break; }
                    // Another program holds the clipboard for a moment.
                    catch (System.Runtime.InteropServices.COMException) when (attempt < 3) { await Task.Delay(150); }
                }
                Log.Info("Diagnostics copied to the clipboard (" + text.Length + " characters).");
                if (say != null) say(Loc.F("Diagnostics copied to the clipboard ({0} lines). Paste them into a bug report; they hold folder paths and log lines, no personal files.", text.Split('\n').Length));
            }
            catch (Exception ex) { if (say != null) say(Loc.F("Diagnostics not copied: {0}", ex.Message)); }
            finally { _busy = false; }
        }
    }
}
