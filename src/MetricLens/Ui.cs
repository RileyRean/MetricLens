using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MetricLens.Viewer
{
    // The card kit from RogControl (Views/UiKit.cs): one look for every card, title, note, row and fold-out.
    public static class Ui
    {
        static readonly Dictionary<string, Brush> Cache = new Dictionary<string, Brush>(StringComparer.OrdinalIgnoreCase);

        // Frozen and cached: charts ask for the same colours at every frame.
        public static Brush Br(string hex)
        {
            lock (Cache)
            {
                Brush b;
                // The light theme's value of a dark colour (ThemeColors); the cache holds both themes' brushes.
                hex = ThemeColors.Map(hex, Theme.IsLight);
                if (Cache.TryGetValue(hex, out b)) return b;
                b = (Brush)new BrushConverter().ConvertFromString(hex);
                b.Freeze();
                Cache[hex] = b;
                return b;
            }
        }

        // The named colours, written as their dark values and set again for the theme (Theme.Apply calls Refresh).
        public static Brush Text { get; private set; }
        public static Brush Muted { get; private set; }
        public static Brush Good { get; private set; }
        public static Brush Warn { get; private set; }
        public static Brush Bad { get; private set; }
        public static Brush Accent { get; private set; }
        public static Brush Surface { get; private set; }
        public static Brush Page { get; private set; }

        // Categorical series colours in fixed order: the dataviz reference palette's dark steps, validated on the #242424
        // card (lightness band, chroma, colour-blind separation of neighbours, contrast); in the light theme the same hues
        // in darker steps, each at least 3:1 on the white card (ThemeColors.LightSlots, checked by ThemeTests). A ninth
        // series in one chart is grey.
        public static Brush[] Slots { get; private set; }
        public static Brush Extra { get; private set; }

        static Ui() { Refresh(); }

        internal static void Refresh()
        {
            Text = Br("#E6E6E6");
            Muted = Br("#A8A8A8");
            Good = Br("#7BD88F");
            Warn = Br("#FFB74D");
            Bad = Br("#FF6E6E");
            Accent = Br("#3A5FCD");
            Surface = Br("#242424");
            Page = Br("#1B1B1F");
            var slots = new Brush[ThemeColors.DarkSlots.Length];
            for (int i = 0; i < slots.Length; i++) slots[i] = Br(ThemeColors.DarkSlots[i]);
            Slots = slots;
            Extra = Br("#8A8A8A");
        }

        public static Border Card(UIElement child, double bottom = 12)
        {
            return new Border
            {
                Child = child,
                Background = Surface,
                BorderBrush = Br("#373737"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 10, 14, 12),
                Margin = new Thickness(0, 0, 0, bottom)
            };
        }

        // ---------- result kit: stat tiles and run badges (Home, Recordings result cards, Compare header) ----------

        // One headline number: a small label on top, the value large with its unit, a muted line below (peak, a
        // difference). Text stays in text colours; colour only marks identity (a run badge next to it).
        public static Border StatTile(string label, string value, string unit, string sub = null, UIElement badge = null)
        {
            var top = new DockPanel();
            if (badge != null) { DockPanel.SetDock(badge, Dock.Right); top.Children.Add(badge); }
            top.Children.Add(new TextBlock { Text = label, Foreground = Muted, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
            var num = new TextBlock { Foreground = Text, VerticalAlignment = VerticalAlignment.Bottom };
            var valueRun = new System.Windows.Documents.Run(value) { FontSize = 26, FontWeight = FontWeights.SemiBold };
            num.Inlines.Add(valueRun);
            if (!string.IsNullOrEmpty(unit)) num.Inlines.Add(new System.Windows.Documents.Run(" " + unit) { FontSize = 13, Foreground = Muted });
            Fmt.Tabular(num);
            var stack = new StackPanel();
            stack.Children.Add(top);
            stack.Children.Add(num);
            if (!string.IsNullOrEmpty(sub)) stack.Children.Add(Fmt.Tabular(new TextBlock { Text = sub, Foreground = Muted, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis }));
            return new Border
            {
                Child = stack, Background = Br("#1E1F24"), BorderBrush = Br("#34353C"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8, 12, 9), Margin = new Thickness(0, 0, 8, 8), MinWidth = 120,
                // The large number, for StatTileValue (not found by position, so the layout can change).
                Tag = valueRun
            };
        }

        // The large number of a StatTile, to change it in place (live tiles), or null for anything else.
        public static System.Windows.Documents.Run StatTileValue(Border tile)
        {
            return tile != null ? tile.Tag as System.Windows.Documents.Run : null;
        }

        // Opens a folder, shows a file in its folder (selected), or opens an https web page, through Windows Explorer
        // started by its full path without the shell. The viewer runs as administrator: ShellExecute from here would look up
        // the file type's or the protocol's handler in the user's own registry (HKCU, writable by the user's unelevated
        // programs) and start it elevated. explorer.exe hands the request to the user's running, unelevated shell instead.
        // A file is never opened itself, only shown in its folder.
        public static void OpenInExplorer(string pathOrUrl, bool select = false)
        {
            try
            {
                string arg = ExplorerArgument(pathOrUrl, select);
                if (arg == null) return;
                string exe = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, arg) { UseShellExecute = false })) { }
            }
            catch (Exception e) { MetricLens.Log.Info("Could not open " + pathOrUrl + " in Explorer: " + e.Message); }
        }

        // explorer.exe's command line for OpenInExplorer, or null when there is nothing safe to open.
        static string ExplorerArgument(string pathOrUrl, bool select)
        {
            if (string.IsNullOrWhiteSpace(pathOrUrl) || pathOrUrl.IndexOf('"') >= 0) return null;
            if (pathOrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                Uri u;
                foreach (char c in pathOrUrl) if (char.IsWhiteSpace(c) || char.IsControl(c)) return null;
                return Uri.TryCreate(pathOrUrl, UriKind.Absolute, out u) && u.Scheme == Uri.UriSchemeHttps ? u.AbsoluteUri.Replace(",", "%2C") : null;
            }
            if (!System.IO.Path.IsPathFullyQualified(pathOrUrl)) return null;
            if (System.IO.File.Exists(pathOrUrl)) return "/select,\"" + pathOrUrl + "\"";
            if (!System.IO.Directory.Exists(pathOrUrl)) return null;
            // No backslash before the closing quote (it would escape it); a drive root has no spaces and needs no quotes.
            string f = pathOrUrl.TrimEnd('\\');
            if (f.EndsWith(":", StringComparison.Ordinal)) return f + "\\";
            return select ? "/select,\"" + f + "\"" : "\"" + f + "\"";
        }

        // Tiles in rows of equal columns.
        public static System.Windows.Controls.Primitives.UniformGrid Tiles(int columns, params UIElement[] tiles)
        {
            var g = new System.Windows.Controls.Primitives.UniformGrid { Columns = columns };
            foreach (var t in tiles) g.Children.Add(t);
            return g;
        }

        // A run's letter (A to D) in a small rounded box: how runs are named everywhere.
        public static Border RunBadge(string letter)
        {
            return new Border
            {
                Child = new TextBlock { Text = letter, FontWeight = FontWeights.Bold, FontSize = 12, Foreground = Text, HorizontalAlignment = HorizontalAlignment.Center },
                Background = Br("#2C2E36"), BorderBrush = Br("#4A4C57"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
                Width = 22, Height = 20, Padding = new Thickness(0, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center
            };
        }

        public static UIElement Title(string text, params UIElement[] right)
        {
            var t = new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            if (right == null || right.Length == 0) return t;
            var dock = new DockPanel { LastChildFill = true };
            var bar = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var r in right) { var fe = r as FrameworkElement; if (fe != null) fe.Margin = new Thickness(6, 0, 0, 0); bar.Children.Add(r); }
            DockPanel.SetDock(bar, Dock.Right);
            dock.Children.Add(bar);
            dock.Children.Add(t);
            return dock;
        }

        public static TextBlock Section(string text)
        {
            return new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 2) };
        }

        public static TextBlock Note(string text)
        {
            return new TextBlock { Text = text, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) };
        }

        // A line for what just happened or is going on; it takes no room while it is empty.
        public static TextBlock Status()
        {
            var t = new TextBlock { Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
            t.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding("Text") { RelativeSource = System.Windows.Data.RelativeSource.Self, Converter = new HideEmpty() });
            return t;
        }

        sealed class HideEmpty : System.Windows.Data.IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            {
                return string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;
            }

            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) { return System.Windows.Data.Binding.DoNothing; }
        }

        public static CheckBox Check(string text, double indent = 0)
        {
            return new CheckBox { Content = text, Margin = new Thickness(indent, 4, 0, 4) };
        }

        public static TextBox Number(double width = 64)
        {
            return new TextBox { Width = width, Margin = new Thickness(0, 2, 8, 2), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        }

        public static StackPanel Row(string label, params UIElement[] items)
        {
            var r = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
            if (!string.IsNullOrEmpty(label)) r.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            foreach (var i in items) r.Children.Add(i);
            return r;
        }

        public static WrapPanel Buttons(params Button[] buttons)
        {
            var w = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var b in buttons) { b.Margin = new Thickness(0, 0, 8, 4); w.Children.Add(b); }
            return w;
        }

        public static Button Button(string text, string tip = null)
        {
            var b = new Button { Content = text };
            if (tip != null) b.ToolTip = tip;
            return b;
        }

        // Segoe MDL2 glyphs used in the toolbar.
        public const string GlyphOpen = "\uE8E5", GlyphLive = "\uE768", GlyphFit = "\uE9A6", GlyphZoomOut = "\uE71F",
            GlyphMarker = "\uE7C1", GlyphRecord = "\uE7C8", GlyphStop = "\uE71A", GlyphImage = "\uE722", GlyphSettings = "\uE713",
            GlyphUpdate = "\uE896", GlyphCopy = "\uE8C8";

        // A flat toolbar button with an icon and an optional text.
        // The one main action of a page or window, filled with the accent (App.xaml 'Primary').
        public static Button Primary(Button b)
        {
            var st = Application.Current.TryFindResource("Primary") as Style;
            if (st != null) b.Style = st;
            return b;
        }

        public static Button Tool(string glyph, string text, string tip)
        {
            var b = new Button { Style = (Style)Application.Current.FindResource("Tool"), ToolTip = tip };
            SetTool(b, glyph, text);
            return b;
        }

        public static void SetTool(Button b, string glyph, string text)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            p.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            if (!string.IsNullOrEmpty(text)) p.Children.Add(new TextBlock { Text = text, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            b.Content = p;
            // Screen readers would read the icon font's glyph: the button's name is its text, or its tooltip.
            string name = !string.IsNullOrEmpty(text) ? text : b.ToolTip as string;
            if (!string.IsNullOrEmpty(name)) System.Windows.Automation.AutomationProperties.SetName(b, name);
        }

        // A thin vertical line between groups of toolbar buttons.
        public static UIElement Divider()
        {
            return new Border { Width = 1, Height = 22, Background = Br("#34353C"), Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        }

        // Options of which exactly one is chosen, side by side in one rounded box (layouts, modes, tabs).
        public static Border Segmented(string group, params RadioButton[] options)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var style = (Style)Application.Current.FindResource("Segment");
            foreach (var o in options) { o.GroupName = group; o.Style = style; row.Children.Add(o); }
            return new Border { Child = row, Background = Br("#1E1F24"), BorderBrush = Br("#34353C"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        }

        public static Expander Advanced(UIElement content, string header = null, bool open = false)
        {
            return new Expander
            {
                Header = new TextBlock { Text = header ?? Loc.T("Advanced settings"), FontWeight = FontWeights.SemiBold, Foreground = Muted },
                Content = content,
                IsExpanded = open,
                Margin = new Thickness(0, 10, 0, 0)
            };
        }

        public static StackPanel Stack(params UIElement[] items)
        {
            var s = new StackPanel();
            foreach (var i in items) if (i != null) s.Children.Add(i);
            return s;
        }

        // "1:05", "-0:30", "1:02:03" (seconds -> text). With tenths when the step is below a second.
        public static string Dur(double sec, bool tenths = false)
        {
            // Not a number, or beyond what a TimeSpan holds (about 29,000 years): no duration to show.
            if (double.IsNaN(sec) || double.IsInfinity(sec) || Math.Abs(sec) > 9e11) return "–";
            string sign = sec < 0 ? "-" : "";
            sec = Math.Abs(sec);
            var t = TimeSpan.FromSeconds(sec);
            string s = t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" + t.ToString("mm\\:ss") : ((int)t.TotalMinutes) + ":" + t.ToString("ss");
            if (tenths) s += "." + ((long)(sec * 10) % 10);
            return sign + s;
        }

        // A value with as many decimals as makes sense for its size.
        public static string Num(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "–";
            double a = Math.Abs(v);
            string f = a >= 1000 ? "0" : a >= 100 ? "0.#" : a >= 10 ? "0.#" : a >= 1 ? "0.##" : "0.###";
            return v.ToString(f, System.Globalization.CultureInfo.CurrentCulture);
        }
    }
}
