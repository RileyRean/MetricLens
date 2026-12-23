using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MetricLens.Viewer
{
    // One part of a place. Key is the name ShowPage takes; Label is what its tab shows. FromSettings: its cards are made by
    // SettingsPage, on the first visit.
    public sealed class TabDef
    {
        public readonly string Key, Label;
        public readonly bool FromSettings;
        // Not something to look at but a choice of what the tabs before it show: set apart from them, after "Options".
        public bool Option;
        public TabDef(string key, string label, bool fromSettings = false) { Key = key; Label = label; FromSettings = fromSettings; }
    }

    // One of the six places in the left rail.
    public sealed class PlaceDef
    {
        public readonly string Name, Icon, Intro;
        public readonly TabDef[] Tabs;
        public PlaceDef(string name, string icon, string intro, params TabDef[] tabs) { Name = name; Icon = icon; Intro = intro; Tabs = tabs; }
    }

    // The window's map, laid out like RogControl's: six places, some with tabs. What belongs together is in one place:
    //   Home
    //   Results:     the recordings, a benchmark over time
    //   Compare:     up to four runs with their graphs, many runs in a table; apart from them, under Options, what decides what they show (sensors, custom sensors, limits)
    //   Stress test
    //   Collector:   everything the recording service does (its state, sensors, captures, alerts, storage)
    //   Settings:    the MetricLens window itself (look and startup, in-game overlay, updates, help with problems)
    // Texts in other files name these places and tabs: a renamed one needs those texts changed too.
    public static class Places
    {
        public static readonly PlaceDef[] All =
        {
            new PlaceDef(Loc.K("Home"), "M3,9 L10,3 L17,9 V17 H3 Z", null, new TabDef("Home", "")),
            new PlaceDef(Loc.K("Results"), "M4,3 H16 V17 H4 Z M7,7 H13 M7,10 H13 M7,13 H10", null,
                new TabDef("Recordings", Loc.K("Recordings")), new TabDef("History", Loc.K("History"))),
            new PlaceDef(Loc.K("Compare"), "M3,3 V17 H17 M6,13 L9,8 L12,11 L16,5", null,
                new TabDef("Compare", Loc.K("Up to 4 runs")), new TabDef("Many runs", Loc.K("Many runs")), new TabDef("Shown sensors", Loc.K("Shown sensors")) { Option = true },
                new TabDef("Custom sensors", Loc.K("Custom sensors"), true) { Option = true }, new TabDef("Limits", Loc.K("Limits"), true) { Option = true }),
            new PlaceDef(Loc.K("Stress test"), "M11,2 L4,11 H9 L8,18 L16,8 H11 Z", Loc.K("Load the PC for a fixed time and record it, to check temperatures, clocks and stability."), new TabDef("Stress test", "")),
            new PlaceDef(Loc.K("Collector"), "M10,3 A7,7 0 1 0 10,17 A7,7 0 1 0 10,3 M10,8 A2,2 0 1 0 10,12 A2,2 0 1 0 10,8", null,
                new TabDef("Collector", Loc.K("Status"), true), new TabDef("Recorded sensors", Loc.K("Recorded sensors"), true),
                new TabDef("Captures", Loc.K("Captures"), true), new TabDef("Alerts", Loc.K("Alerts"), true), new TabDef("Storage", Loc.K("Storage"), true)),
            new PlaceDef(Loc.K("Settings"), "M10,7 A3,3 0 1 0 10,13 A3,3 0 0 0 10,7 M10,2 V4 M10,16 V18 M2,10 H4 M16,10 H18 M4.3,4.3 L5.8,5.8 M14.2,14.2 L15.7,15.7 M4.3,15.7 L5.8,14.2 M14.2,5.8 L15.7,4.3", null,
                new TabDef("App", Loc.K("App"), true), new TabDef("Overlay", Loc.K("In-game overlay"), true),
                new TabDef("Updates", Loc.K("Updates"), true), new TabDef("Problems", Loc.K("When something is wrong"), true)),
        };

        // The tab with this key; for a place's own name (Results, Settings) null: ShowPage then opens the tab used last.
        public static TabDef Tab(string key) { return All.SelectMany(p => p.Tabs).FirstOrDefault(t => t.Key == key); }
    }

    // A place in the window: its title and tabs on top, the chosen tab's page below. Only that page is visible, so the
    // others' timers rest.
    public sealed class PlaceView : DockPanel
    {
        // Pages of settings do not get wider than this; the text would be hard to read on a maximised window.
        const double MaxPage = 1240;

        public sealed class Tab
        {
            public TabDef Def;
            public PlaceView Place;
            public RadioButton Pick;
            public readonly Border Host = new Border { Visibility = Visibility.Collapsed };
            // Around the cards of settings pages; other pages scroll themselves.
            public ScrollViewer Scroll;
            public FrameworkElement Content;
            public string Where { get { return Loc.Of(Place.Def.Name) + (Def.Label.Length > 0 ? ", " + Loc.Of(Def.Label) : ""); } }
        }

        public readonly PlaceDef Def;
        public readonly RadioButton Nav;
        public readonly List<Tab> Tabs = new List<Tab>();
        public Tab Current;

        public PlaceView(PlaceDef def, Action<Tab> pick)
        {
            Def = def;
            Visibility = Visibility.Collapsed;
            Nav = new RadioButton { Content = Loc.Of(def.Name), GroupName = "nav", Tag = Geometry.Parse(def.Icon), Style = Application.Current.TryFindResource("NavItem") as Style };
            foreach (var t in def.Tabs) Tabs.Add(new Tab { Def = t, Place = this });
            Current = Tabs[0];
            Nav.Click += (s, a) => pick(Current);

            if (def.Name != "Home")
            {
                var title = new TextBlock { Text = Loc.Of(def.Name), FontSize = 26, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 22, 0) };
                System.Windows.Automation.AutomationProperties.SetHeadingLevel(title, System.Windows.Automation.AutomationHeadingLevel.Level1);
                // Title and tabs share a line, so the graphs keep their height; the tabs wrap below on a narrow window.
                var row = new WrapPanel();
                row.Children.Add(title);
                if (Tabs.Count > 1)
                {
                    foreach (var t in Tabs)
                    {
                        var tab = t;
                        tab.Pick = new RadioButton { Content = Loc.Of(tab.Def.Label) };
                        tab.Pick.Click += (s, a) => pick(tab);
                    }
                    row.Children.Add(Ui.Segmented("tabs " + def.Name, Tabs.Where(t => !t.Def.Option).Select(t => t.Pick).ToArray()));
                    var options = Tabs.Where(t => t.Def.Option).Select(t => t.Pick).ToArray();
                    if (options.Length > 0)
                    {
                        // The label and its tabs wrap together. Show sets the chosen tab of both boxes.
                        var box = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 0, 0, 0) };
                        box.Children.Add(new TextBlock { Text = Loc.T("Options"), Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
                        box.Children.Add(Ui.Segmented("options " + def.Name, options));
                        row.Children.Add(box);
                    }
                }
                var head = Ui.Stack(row);
                if (def.Intro != null) head.Children.Add(new TextBlock { Text = Loc.Of(def.Intro), Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
                head.Margin = new Thickness(28, 2, 28, 12);
                SetDock(head, Dock.Top);
                Children.Add(head);
            }
            var hosts = new Grid();
            foreach (var t in Tabs) hosts.Children.Add(t.Host);
            Children.Add(hosts);
        }

        public void Show(Tab tab)
        {
            Current = tab;
            foreach (var t in Tabs)
            {
                t.Host.Visibility = t == tab ? Visibility.Visible : Visibility.Collapsed;
                if (t.Pick != null) t.Pick.IsChecked = t == tab;
            }
            Nav.IsChecked = true;
        }

        // Puts a page into a tab. Cards of settings scroll, with a widest width, in line with the title.
        public static void Fill(Tab tab, FrameworkElement content, bool cards)
        {
            tab.Content = content;
            if (!cards) { tab.Host.Child = content; return; }
            var grid = new Grid { Margin = new Thickness(28, 2, 22, 12) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = MaxPage });
            grid.Children.Add(content);
            tab.Scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = grid, Focusable = false };
            tab.Scroll.PreviewMouseWheel += OnWheel;
            tab.Host.Child = tab.Scroll;
        }

        // The page scrolls with the wheel everywhere, also over a text box or list, unless that box can still scroll itself
        // in that direction.
        static void OnWheel(object sender, MouseWheelEventArgs e)
        {
            var page = (ScrollViewer)sender;
            var inner = InnerScroller(e.OriginalSource as DependencyObject, page);
            if (inner != null && inner.ScrollableHeight > 0
                && ((e.Delta > 0 && inner.VerticalOffset > 0) || (e.Delta < 0 && inner.VerticalOffset < inner.ScrollableHeight))) return;
            page.ScrollToVerticalOffset(page.VerticalOffset - e.Delta);
            e.Handled = true;
        }

        static ScrollViewer InnerScroller(DependencyObject d, ScrollViewer page)
        {
            while (d != null && d != page)
            {
                var sv = d as ScrollViewer;
                if (sv != null) return sv;
                d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return null;
        }
    }
}
