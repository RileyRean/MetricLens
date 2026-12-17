using System;
using System.Collections.Generic;

namespace MetricLens.Viewer
{
    // The viewer's choices, per Windows user: %APPDATA%\MetricLens\viewer.json.
    public sealed class ViewerSettings
    {
        // Series shown, by id (the same id in every recording of the same sensor).
        public List<string> Selected { get; set; } = new List<string>();
        // Colour slot per series id, kept so a series keeps its colour when others are switched on or off.
        public Dictionary<string, int> Colors { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public bool Stacked { get; set; } = true;
        // Graphs folded to their title (by group key).
        public List<string> Collapsed { get; set; } = new List<string>();
        public bool StatsMode { get; set; } = false;
        public double Width { get; set; } = 1500;
        public double Height { get; set; } = 900;
        public bool Maximized { get; set; } = false;
        public string LastFolder { get; set; } = "";
        // The first-run setup finished, or the user chose "Not now" (then it is not shown at start again).
        public bool SetupDone { get; set; } = false;
        public bool SetupDismissed { get; set; } = false;

        // Startup and tray (Settings, Startup). StartWithWindows mirrors this user's scheduled task (StartupTask), which is
        // checked at every start. StartInTray: started with Windows, the window stays hidden behind the tray icon.
        // MinimizeToTray / CloseToTray: minimize or the close button hide the window to the tray instead (Quit is on the
        // tray icon's menu then).
        public bool StartWithWindows { get; set; } = false;
        public bool StartInTray { get; set; } = true;
        public bool MinimizeToTray { get; set; } = false;
        public bool CloseToTray { get; set; } = false;

        // Updates: how often to look for a new release (daily, weekly or off), when it last looked, and where.
        public string UpdateCheck { get; set; } = "daily";
        public DateTime UpdateLastCheck { get; set; } = DateTime.MinValue;
        // No longer used: updates always come from UpdateRelease.DefaultRepo (kept so older viewer.json files still load).
        public string UpdateRepo { get; set; } = "";

        public static ViewerSettings Load()
        {
            var s = Json.Read<ViewerSettings>(Paths.ViewerSettings) ?? new ViewerSettings();
            if (s.Selected == null) s.Selected = new List<string>();
            if (s.Collapsed == null) s.Collapsed = new List<string>();
            if (s.Colors == null) s.Colors = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            else s.Colors = new Dictionary<string, int>(s.Colors, StringComparer.OrdinalIgnoreCase);
            return s;
        }

        // Set by the picture mode (UiShots): nothing it changes is saved over the user's own settings.
        public static bool ReadOnly;

        public void Save()
        {
            if (ReadOnly) return;
            try { Json.Write(Paths.ViewerSettings, this); }
            catch (Exception ex) { Log.Warn("Viewer settings not saved: " + ex.Message); }
        }
    }
}
