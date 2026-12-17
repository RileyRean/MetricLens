using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace MetricLens.Viewer
{
    // Settings, Appearance: dark or light colours (or Windows' app mode) and the language. Saved for this user at once;
    // the window is made again in the new look straight away (App.Restyle), with the open runs and this page.
    public static class AppearanceSection
    {
        public static UIElement Build(MainWindow owner)
        {
            var vs = owner.Workspace.S;
            var dark = new RadioButton { Content = Loc.T("Dark"), ToolTip = Loc.T("Light text on dark grey, like RogControl.") };
            var light = new RadioButton { Content = Loc.T("Light"), ToolTip = Loc.T("Dark text on white and light grey.") };
            var system = new RadioButton { Content = Loc.T("Follow Windows"), ToolTip = Loc.T("Light or dark like Windows' app mode (Settings, Personalization, Colors), also when it changes.") };
            string mode = (vs.Theme ?? "").ToLowerInvariant();
            (mode == Theme.Light ? light : mode == Theme.FollowWindows ? system : dark).IsChecked = true;
            Action<string> setTheme = m =>
            {
                if (string.Equals(vs.Theme, m, StringComparison.OrdinalIgnoreCase)) return;
                vs.Theme = m;
                vs.Save();
                Later(() => App.Restyle("Appearance"));
            };
            dark.Checked += (s, a) => setTheme(Theme.Dark);
            light.Checked += (s, a) => setTheme(Theme.Light);
            system.Checked += (s, a) => setTheme(Theme.FollowWindows);

            var langs = Languages.Available();
            var pick = new ComboBox { MinWidth = 200 };
            pick.Items.Add(new ComboBoxItem { Content = Loc.T("Windows' display language"), Tag = Languages.WindowsLanguage });
            foreach (var l in langs) pick.Items.Add(new ComboBoxItem { Content = l.Name, Tag = l.Code });
            pick.SelectedItem = pick.Items.Cast<ComboBoxItem>().FirstOrDefault(i => string.Equals((string)i.Tag, vs.Language ?? "", StringComparison.OrdinalIgnoreCase)) ?? pick.Items[0];
            pick.SelectionChanged += (s, a) =>
            {
                var it = pick.SelectedItem as ComboBoxItem;
                string code = it != null ? (string)it.Tag : "";
                if (string.Equals(vs.Language ?? "", code, StringComparison.OrdinalIgnoreCase)) return;
                vs.Language = code;
                vs.Save();
                Later(() => App.Restyle("Appearance"));
            };
            string languages = langs.Count > 1
                ? Loc.T("The window is made again in the chosen language at once. Numbers, dates and times always follow Windows' regional format.")
                : Loc.T("MetricLens is in English so far; more languages come as files in a later version. Numbers, dates and times always follow Windows' regional format.");
            return Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("Colours")),
                Ui.Note(Loc.T("The window is made again in the new colours at once; open runs stay open. Series keep their colours, in darker steps on the light background.")),
                Ui.Row(Loc.T("Theme"), Ui.Segmented("theme", dark, light, system)),
                Ui.Section(Loc.T("Language")),
                Ui.Note(languages),
                Ui.Row(Loc.T("Language"), pick)));
        }

        // After the click has finished (the window that owns the button is closed by the rebuild).
        static void Later(Action a)
        {
            Application.Current.Dispatcher.BeginInvoke(a, System.Windows.Threading.DispatcherPriority.Background);
        }
    }
}
