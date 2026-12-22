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
        // The left rail, tool bars and boxes inside a card.
        public static Brush Inset { get; private set; }

        static FontFamily _font;
        // The app's font (App.xaml AppFont), also for text drawn in graphs.
        public static FontFamily Font
        {
            get { return _font ?? (_font = (Application.Current == null ? null : Application.Current.TryFindResource("AppFont") as FontFamily) ?? new FontFamily("Segoe UI")); }
        }

        // The font of a window: every window calls this (Chrome does), so dialogs match the main window.
        public static void SetFont(Window w)
        {
            w.FontFamily = Font;
            w.FontSize = 15;
            w.UseLayoutRounding = true;
        }

        // Categorical series colours in fixed order: the dataviz reference palette's dark steps, at least 3:1 on the #2D3137
        // card (lightness band, chroma, colour-blind separation of neighbours, contrast); in the light theme the same hues
        // in darker steps, each at least 3:1 on the white card (ThemeColors.LightSlots, checked by ThemeTests). A ninth
        // series in one chart is grey.
        public static Brush[] Slots { get; private set; }
        public static Brush Extra { get; private set; }

        static Ui() { Refresh(); }

        internal static void Refresh()
        {
            Text = Br("#F0F1F3");
            Muted = Br("#B2B9C3");
            Good = Br("#5CC49C");
            Warn = Br("#F0C064");
            Bad = Br("#F6A599");
            Accent = Br("#F0F1F3");
            Surface = Br("#2D3137");
            Page = Br("#24272C");
            Inset = Br("#1D2024");
            var slots = new Brush[ThemeColors.DarkSlots.Length];
            for (int i = 0; i < slots.Length; i++) slots[i] = Br(ThemeColors.DarkSlots[i]);
            Slots = slots;
            Extra = Br("#98A2B0");
        }

        // A panel a little lighter than the page, with round corners and a gap below.
        public static Border Card(UIElement child, double bottom = 14)
        {
            return new Border
            {
                Child = child,
                Background = Surface,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(20, 16, 20, 18),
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
            top.Children.Add(new TextBlock { Text = label, Foreground = Muted, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            var num = new TextBlock { Foreground = Text, VerticalAlignment = VerticalAlignment.Bottom };
            var valueRun = new System.Windows.Documents.Run(value) { FontSize = 26, FontWeight = FontWeights.SemiBold };
            num.Inlines.Add(valueRun);
            if (!string.IsNullOrEmpty(unit)) num.Inlines.Add(new System.Windows.Documents.Run(" " + unit) { FontSize = 14, Foreground = Muted });
            Fmt.Tabular(num);
            var stack = new StackPanel();
            stack.Children.Add(top);
            stack.Children.Add(num);
            if (!string.IsNullOrEmpty(sub)) stack.Children.Add(Fmt.Tabular(new TextBlock { Text = sub, Foreground = Muted, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis }));
            return new Border
            {
                Child = stack, Background = Inset,
                CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 10, 14, 11), Margin = new Thickness(0, 0, 8, 8), MinWidth = 120,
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
                Child = new TextBlock { Text = letter, FontWeight = FontWeights.Bold, FontSize = 14, Foreground = Text, HorizontalAlignment = HorizontalAlignment.Center },
                Background = Br("#3A4049"), BorderBrush = Br("#6B7380"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
                Width = 22, Height = 20, Padding = new Thickness(0, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center
            };
        }

        public static UIElement Title(string text, params UIElement[] right)
        {
            var t = new TextBlock { Text = text, FontSize = 17, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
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
            return new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 4) };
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

        // An on/off setting: a switch.
        public static CheckBox Check(string text, double indent = 0)
        {
            return new CheckBox { Content = text, Margin = new Thickness(indent, 6, 0, 6), Style = Application.Current.TryFindResource("Switch") as Style };
        }

        // One of several items that are chosen or not (kinds of hardware, sensor types, values): a tick box.
        public static CheckBox Tick(string text)
        {
            return new CheckBox { Content = text, Margin = new Thickness(0, 5, 20, 5) };
        }

        public static TextBox Number(double width = 64)
        {
            return new TextBox { Width = width, Margin = new Thickness(0, 2, 8, 2), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        }

        // A label followed by controls on one line; it wraps on a narrow window.
        public static Panel Row(string label, params UIElement[] items)
        {
            var r = new WrapPanel { Margin = new Thickness(0, 3, 0, 3) };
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

        // The one main action of a page or window: a light fill (App.xaml 'Primary').
        public static Button Primary(Button b) { return Styled(b, "Primary"); }

        // A button that deletes, removes or gives something up: a red outline (App.xaml 'Danger').
        public static Button Danger(Button b) { return Styled(b, "Danger"); }

        public static Button Styled(Button b, string style)
        {
            var st = Application.Current.TryFindResource(style) as Style;
            if (st != null) b.Style = st;
            return b;
        }

        // A flat toolbar button with an icon and an optional text.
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
            return new Border { Width = 1, Height = 22, Background = Br("#434953"), Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        }

        // Options of which exactly one is chosen, side by side in one rounded box (layouts, modes, tabs).
        public static Border Segmented(string group, params RadioButton[] options)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var style = (Style)Application.Current.FindResource("Segment");
            foreach (var o in options) { o.GroupName = group; o.Style = style; row.Children.Add(o); }
            return new Border { Child = row, Background = Inset, CornerRadius = new CornerRadius(8), Padding = new Thickness(3), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        }

        // The longer explanation of a card, folded away under its short note.
        public static Expander More(string text)
        {
            var e = Advanced(Note(text), Loc.T("How it works"));
            e.Margin = new Thickness(0, 0, 0, 6);
            return e;
        }

        public static Expander Advanced(UIElement content, string header = null, bool open = false)
        {
            var e = new Expander
            {
                Header = new TextBlock { Text = header ?? Loc.T("Advanced settings"), FontWeight = FontWeights.SemiBold, Foreground = Muted },
                Content = content,
                IsExpanded = open,
                Margin = new Thickness(0, 10, 0, 0)
            };
            // The header is a text block: screen readers get its text as the fold-out's name.
            System.Windows.Automation.AutomationProperties.SetName(e, header ?? Loc.T("Advanced settings"));
            return e;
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
