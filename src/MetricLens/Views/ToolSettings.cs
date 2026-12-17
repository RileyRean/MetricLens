using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MetricLens.Rtss;
using MetricLens.Tools;

namespace MetricLens.Viewer
{
    // Settings cards of the outside tools: frame times through PresentMon (in the Benchmarks section) and the in-game
    // overlay through RTSS (its own section, Overlay). Kept here so SettingsPage only adds them.
    public static class ToolSettings
    {
        // "Record frame times" with PresentMon's state and the button that downloads it. The box is saved with the page.
        public static UIElement FramesCard(CheckBox record, MainWindow owner)
        {
            var state = Ui.Status();
            var get = Ui.Button(Loc.T("Get PresentMon"), Loc.F("Downloads Intel's PresentMon {0} (MIT license) from its GitHub release into {1}, checks its SHA-256 against the one built into MetricLens, and only then puts it in place.", PinnedTool.PresentMon.Version, PinnedTool.PresentMon.Dir));
            var folder = Ui.Button(Loc.T("Open folder"));
            folder.Click += (s, a) => Ui.OpenInExplorer(System.IO.Directory.Exists(PinnedTool.PresentMon.Dir) ? PinnedTool.PresentMon.Dir : ToolPaths.Root);
            Func<Task> show = async () =>
            {
                bool ready = false, missing = false;
                string d = await Task.Run(() => ToolDownload.Describe(PinnedTool.PresentMon, out ready, out missing));
                state.Text = Loc.F("PresentMon: {0}.", d);
                state.Foreground = ready ? Ui.Good : missing ? Ui.Muted : Ui.Warn;
                get.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
            };
            get.Click += async (s, a) =>
            {
                get.IsEnabled = false;
                string why = await ToolDownload.GetAsync(PinnedTool.PresentMon, m => { state.Text = m; state.Foreground = Ui.Muted; });
                get.IsEnabled = true;
                if (why != null)
                {
                    owner.Workspace.Say(why);
                    MessageBox.Show(Window.GetWindow(get), why, Loc.T("PresentMon"), MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else owner.Workspace.Say(Loc.F("PresentMon {0} is ready: the next capture of a known program records its frame times.", PinnedTool.PresentMon.Version));
                await show();
            };
            _ = show();
            return Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("Frame times")),
                Ui.Note(Loc.T("While a capture runs for a program MetricLens knows (a benchmark rule, or the program you name for a manual capture), the collector can record every frame with Intel's PresentMon: frame rate, frame time and display latency go on the graphs, and the capture gets average FPS, 1% low and 0.1% low. PresentMon is not part of MetricLens: get it once here. The collector runs only that exact build, from the admin-only tools folder, after checking its SHA-256 before every start.")),
                record,
                state,
                Ui.Buttons(get, folder)));
        }

        // The Overlay section: on/off and the values, saved at once (the viewer's own choice, like Startup).
        public static UIElement OverlayCard(ViewerSettings vs)
        {
            var on = Ui.Check(Loc.T("Show values in the RTSS overlay"));
            on.IsChecked = vs.RtssOverlay;
            var status = Ui.Status();
            var values = new WrapPanel { Margin = new Thickness(20, 2, 0, 2) };
            foreach (var k in RtssText.All)
            {
                string key = k;
                var cb = Ui.Check(RtssText.Label(key));
                cb.Margin = new Thickness(0, 4, 18, 4);
                cb.IsChecked = vs.RtssValues.Contains(key);
                cb.Click += (s, a) =>
                {
                    vs.RtssValues.RemoveAll(x => x == key);
                    if (cb.IsChecked == true) vs.RtssValues.Add(key);
                    vs.Save();
                };
                values.Children.Add(cb);
            }
            values.IsEnabled = vs.RtssOverlay;
            Action showStatus = () =>
            {
                var o = RtssOverlay.Current;
                status.Text = o != null ? o.Status : "";
                status.Foreground = o != null && o.Showing ? Ui.Good : Ui.Muted;
            };
            on.Click += (s, a) =>
            {
                vs.RtssOverlay = on.IsChecked == true;
                values.IsEnabled = vs.RtssOverlay;
                vs.Save();
                status.Text = vs.RtssOverlay ? Loc.T("Looking for RTSS…") : Loc.T("Off.");
            };
            var panel = Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("In-game overlay")),
                Ui.Note(Loc.T("MetricLens can put a line of live values into RivaTuner Statistics Server's on-screen display (RTSS, the overlay MSI Afterburner uses): the values the collector records now, and the frame rate while a capture records frame times. RTSS must be installed and running; MetricLens only writes its own line into RTSS's overlay and removes it when you switch this off or quit.")),
                on,
                values,
                status));
            Action changed = () => panel.Dispatcher.BeginInvoke(showStatus);
            panel.Loaded += (s, a) => { if (RtssOverlay.Current != null) RtssOverlay.Current.Changed += changed; showStatus(); };
            panel.Unloaded += (s, a) => { if (RtssOverlay.Current != null) RtssOverlay.Current.Changed -= changed; };
            return panel;
        }
    }
}
