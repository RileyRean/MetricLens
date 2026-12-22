using System;
using System.Collections.Generic;
using MetricLens.Data;
using System.Linq;

namespace MetricLens.Viewer
{
    // The viewer's choices, per Windows user: %ProgramData%\MetricLens\users\<SID>\viewer.json.
    public sealed class ViewerSettings
    {
        // Series shown, by id (the same id in every recording of the same sensor).
        public List<string> Selected { get; set; } = new List<string>();
        // Colour slot per series id, kept so a series keeps its colour when others are switched on or off.
        public Dictionary<string, int> Colors { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public bool Stacked { get; set; } = true;
        // How runs are compared on Compare: "manual" (the graphs, lined up by the user), "summary" (test by test, no graphs) or
        // "both". Everything that asks goes through ShowsGraphs and ShowsSummary.
        public string CompareView { get; set; } = Both;
        public const string Manual = "manual", Summary = "summary", Both = "both";
        public bool ShowsGraphs() { return CompareView != Summary; }
        public bool ShowsSummary() { return CompareView != Manual; }
        // Graphs folded to their title (by group key).
        public List<string> Collapsed { get; set; } = new List<string>();
        public bool StatsMode { get; set; } = false;
        // Compare's values table: a drawer under the graphs, closed by default, and its height when open.
        public bool TableOpen { get; set; } = false;
        public double TableHeight { get; set; } = 260;

        // A drawer height that fits a window: 120 to 900 px, 260 for anything not a number.
        public static double TableHeightOk(double h) { return double.IsNaN(h) || double.IsInfinity(h) ? 260 : Math.Max(120, Math.Min(900, h)); }
        public double Width { get; set; } = 1500;
        public double Height { get; set; } = 900;
        public bool Maximized { get; set; } = false;
        public string LastFolder { get; set; } = "";
        // The first-run setup finished, or the user chose "Not now" (then it is not shown at start again).
        public bool SetupDone { get; set; } = false;
        public bool SetupDismissed { get; set; } = false;

        // Startup and tray (Settings, App). StartWithWindows mirrors this user's scheduled task (StartupTask), which is
        // checked at every start. StartInTray: started with Windows, the window stays hidden behind the tray icon.
        // MinimizeToTray / CloseToTray: minimize or the close button hide the window to the tray instead (Quit is on the
        // tray icon's menu then).
        public bool StartWithWindows { get; set; } = false;
        public bool StartInTray { get; set; } = true;
        public bool MinimizeToTray { get; set; } = false;
        public bool CloseToTray { get; set; } = false;
        // A Windows notification from the tray icon for new alerts and hardware errors the collector lists in state.json
        // (Settings, Alerts).
        public bool Notifications { get; set; } = true;

        // Updates: how often to look for a new release (daily, weekly or off), when it last looked, and where.
        public string UpdateCheck { get; set; } = "daily";
        public DateTime UpdateLastCheck { get; set; } = DateTime.MinValue;
        // No longer used: updates always come from UpdateRelease.DefaultRepo (kept so older viewer.json files still load).
        public string UpdateRepo { get; set; } = "";

        // When a run counts as at a thermal, power or current limit (Compare, Limits; the Compare page's bands and
        // "Time at limit").
        public LimitSettings Limits { get; set; } = new LimitSettings();
        // The value of the Visible range table's "Above" column per unit ("°C" -> 95); a unit without one shows none.
        public Dictionary<string, double> Above { get; set; } = new Dictionary<string, double> { { "°C", 95 } };
        // In-game overlay through RivaTuner Statistics Server (Settings, In-game overlay): on or off, and which values (RtssText keys).
        public bool RtssOverlay { get; set; } = false;
        public List<string> RtssValues { get; set; } = new List<string>(MetricLens.Rtss.RtssText.Default);
        // Stress test page: the Cinebench program chosen last (checked again before every start), tool and length.
        public string CinebenchPath { get; set; } = "";
        public string StressTool { get; set; } = "y-cruncher";
        public int StressMinutes { get; set; } = 10;
        // Home's first-run checklist was hidden with its Hide button (it also hides itself once everything is done).
        public bool ChecklistHidden { get; set; } = false;

        // The last comparison on the Compare page: its runs (full paths) with their alignment, for "Reopen last
        // comparison" on Home and on the empty Compare page. Saved whenever the runs or their alignment change.
        public List<LastRun> LastCompare { get; set; } = new List<LastRun>();

        public sealed class LastRun
        {
            public string Path { get; set; } = "";
            // The event that is time 0 ("" for the start of the recording) and its time in the recording, and the shift.
            public string AnchorText { get; set; } = "";
            public double AnchorT { get; set; }
            public double Offset { get; set; }
            // Whether the user lined the run up; null in settings saved before runs were lined up by themselves.
            public bool? ByHand { get; set; }
        }
        // Custom sensors (Compare, Custom sensors): sums, differences, ratios and products of other sensors, computed when a
        // run is opened and shown as /derived/custom/<slug> series (MetricLens.Data.CustomSensors).
        public List<MetricLens.Data.CustomSensorDef> CustomSensors { get; set; } = new List<MetricLens.Data.CustomSensorDef>();
        // Replay speed on Compare (1, 5, 20 or 60 times real time).
        public int ReplaySpeed { get; set; } = 5;
        // Appearance (Settings, App): "dark", "light" or "system" (Windows' app mode), and the language: "" for
        // Windows' display language (when MetricLens has it), "en", or a language file's code (Languages).
        public string Theme { get; set; } = "dark";
        public string Language { get; set; } = "";

        public static ViewerSettings Load()
        {
            // Picture mode: what it changed stays in memory (a window made again for a new look sees it).
            if (ReadOnly && _inMemory != null) return _inMemory;
            var s = Json.Read<ViewerSettings>(Paths.ViewerSettings) ?? Legacy() ?? new ViewerSettings();
            if (s.CompareView != Manual && s.CompareView != Summary) s.CompareView = Both;
            if (s.Selected == null) s.Selected = new List<string>();
            if (s.Collapsed == null) s.Collapsed = new List<string>();
            if (s.RtssValues == null) s.RtssValues = new List<string>(MetricLens.Rtss.RtssText.Default);
            if (s.LastCompare == null) s.LastCompare = new List<LastRun>();
            s.LastCompare = s.LastCompare.Where(r => r != null && !string.IsNullOrWhiteSpace(r.Path)).Take(4).ToList();
            if (s.CustomSensors == null) s.CustomSensors = new List<MetricLens.Data.CustomSensorDef>();
            s.CustomSensors.RemoveAll(d => d == null);
            if (s.CustomSensors.Count > MetricLens.Data.CustomSensors.MaxDefinitions) s.CustomSensors.RemoveRange(MetricLens.Data.CustomSensors.MaxDefinitions, s.CustomSensors.Count - MetricLens.Data.CustomSensors.MaxDefinitions);
            if (s.Colors == null) s.Colors = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            else s.Colors = new Dictionary<string, int>(s.Colors, StringComparer.OrdinalIgnoreCase);
            s.Limits = (s.Limits ?? new LimitSettings()).Clean();
            if (s.Above == null) s.Above = new Dictionary<string, double>();
            foreach (var k in new List<string>(s.Above.Keys)) if (double.IsNaN(s.Above[k]) || double.IsInfinity(s.Above[k])) s.Above.Remove(k);
            return s;
        }

        // viewer.json of 0.1.0 and earlier, from %APPDATA% (read only, and only a plain file: never through a link the
        // user's programs may have put there). Saved to the new place by the next Save.
        static ViewerSettings Legacy()
        {
            try
            {
                string dir = Paths.LegacyUserDir, file = System.IO.Path.Combine(dir, "viewer.json");
                if (ReadOnly || Paths.HasLink(dir)) return null;
                var fi = new System.IO.FileInfo(file);
                if (!fi.Exists || fi.LinkTarget != null || (fi.Attributes & System.IO.FileAttributes.ReparsePoint) != 0 || fi.Length > 1024 * 1024) return null;
                var s = Json.Read<ViewerSettings>(file);
                if (s != null) Log.Info("Viewer settings taken over from " + file);
                return s;
            }
            catch { return null; }
        }

        // Set by the picture mode (UiShots): nothing it changes is saved over the user's own settings.
        public static bool ReadOnly;
        static ViewerSettings _inMemory;

        public void Save()
        {
            if (ReadOnly) { _inMemory = this; return; }
            try { Json.Write(Paths.ViewerSettings, this); }
            catch (Exception ex) { Log.Warn("Viewer settings not saved: " + ex.Message); }
        }
    }
}
