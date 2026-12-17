using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Markup;

namespace MetricLens.Viewer
{
    // Dark or light look (Settings, Appearance). Every colour in the viewer is written as its dark value; the light theme
    // swaps each through MetricLens.ThemeColors (one table for code and App.xaml):
    // - Ui.Br maps the colour it is asked for, and Ui's named brushes are set again by Ui.Refresh;
    // - classes that keep brushes or pens in static fields (charts, tables) set them in a Theme.Use callback, which runs
    //   at once and again at every change, so they stay frozen and are not looked up per frame;
    // - App.xaml's styles: for the light theme its resources are parsed again from the same file (embedded) with the
    //   colours swapped, and replace Application.Resources; the compiled dark ones come back for the dark theme.
    // Elements already made keep the brushes they were given, so a change rebuilds the main window (App.Rebuild).
    public static class Theme
    {
        public const string Dark = "dark", Light = "light", FollowWindows = "system";
        const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        public static bool IsLight { get; private set; }
        static bool _applied;
        static ResourceDictionary _darkResources, _lightResources;
        static event Action Changed;

        // Runs refresh now and again after every theme change (for brushes and pens kept in static fields).
        public static void Use(Action refresh)
        {
            refresh();
            Changed += refresh;
        }

        // "dark", "light" or "system" (anything else counts as dark) -> whether the light theme is meant.
        public static bool Resolve(string mode)
        {
            if (string.Equals(mode, Light, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(mode, FollowWindows, StringComparison.OrdinalIgnoreCase)) return WindowsUsesLight();
            return false;
        }

        // Windows' app mode (Settings, Personalization, Colors). Only this one DWORD is read and only to pick colours: the
        // key is the user's own (HKCU, rule 10), so its value decides nothing else, and anything odd counts as dark.
        public static bool WindowsUsesLight()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(PersonalizeKey, false))
                {
                    object v = k != null ? k.GetValue("AppsUseLightTheme") : null;
                    return v is int && (int)v == 1;
                }
            }
            catch { return false; }
        }

        // Switches the colours. True when they changed (the caller rebuilds what was made with the old ones).
        public static bool Apply(bool light)
        {
            if (_applied && light == IsLight) return false;
            _applied = true;
            IsLight = light;
            Ui.Refresh();
            ApplyStyles();
            var h = Changed;
            if (h != null) h();
            return true;
        }

        static void ApplyStyles()
        {
            var app = Application.Current;
            if (app == null) return;
            if (_darkResources == null) _darkResources = app.Resources;
            if (!IsLight) { if (app.Resources != _darkResources) app.Resources = _darkResources; return; }
            try
            {
                if (_lightResources == null) _lightResources = LightResources();
                app.Resources = _lightResources;
            }
            catch (Exception ex)
            {
                // The styles stay dark; everything made in code is light. Logged so it can be fixed.
                Log.Warn("Light styles not loaded: " + ex.Message);
            }
        }

        // App.xaml's resources with each colour swapped for its light value.
        static ResourceDictionary LightResources()
        {
            string xaml;
            using (var s = typeof(Theme).Assembly.GetManifestResourceStream("MetricLens.Viewer.AppStyles.xaml"))
            {
                if (s == null) throw new InvalidOperationException("App.xaml is not embedded.");
                using (var r = new StreamReader(s)) xaml = r.ReadToEnd();
            }
            const string open = "<Application.Resources>", close = "</Application.Resources>";
            int a = xaml.IndexOf(open, StringComparison.Ordinal), b = xaml.LastIndexOf(close, StringComparison.Ordinal);
            if (a < 0 || b < a) throw new InvalidOperationException("App.xaml has no resources.");
            string inner = xaml.Substring(a + open.Length, b - a - open.Length);
            inner = Regex.Replace(inner, "#[0-9A-Fa-f]{8}\\b|#[0-9A-Fa-f]{6}\\b", m => ThemeColors.Map(m.Value.ToUpperInvariant(), true));
            string dict = "<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>"
                + inner + "</ResourceDictionary>";
            return (ResourceDictionary)XamlReader.Parse(dict);
        }

        // Follow Windows: a change of Windows' app mode while MetricLens runs rebuilds the window in the new colours.
        public static void WatchWindows(Func<string> mode, Action changed)
        {
            try
            {
                Microsoft.Win32.SystemEvents.UserPreferenceChanged += (s, a) =>
                {
                    if (a.Category != Microsoft.Win32.UserPreferenceCategory.General) return;
                    var app = Application.Current;
                    if (app == null) return;
                    app.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!string.Equals(mode(), FollowWindows, StringComparison.OrdinalIgnoreCase)) return;
                        if (WindowsUsesLight() != IsLight) changed();
                    }));
                };
            }
            catch (Exception ex) { Log.Warn("Windows' colour mode is not followed while MetricLens runs: " + ex.Message); }
        }
    }
}
