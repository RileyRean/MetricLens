using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

namespace MetricLens.Viewer
{
    // The window frames from RogControl. Dialogs (Frame): no Windows title bar, a dark 44 px bar of our own with the logo and name on the
    // left, the window's own controls on the right, then minimize, maximize and close (Segoe MDL2 glyphs, red close).
    // Dragging the bar moves the window, double-clicking it maximizes (WindowChrome does both).
    public static class Chrome
    {
        public const double BarHeight = 44;
        static readonly Uri IconUri = new Uri("pack://application:,,,/Assets/MetricLens.ico");
        static readonly Uri LogoUri = new Uri("pack://application:,,,/Assets/logo-256.png");

        public static void SetIcon(Window w)
        {
            try { w.Icon = BitmapFrame.Create(IconUri); } catch (Exception ex) { Log.Warn("Window icon: " + ex.Message); }
        }

        static UIElement Logo(double size)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = LogoUri;
                bmp.DecodePixelWidth = (int)(size * 2);
                bmp.EndInit();
                var img = new Image { Source = bmp, Width = size, Height = size, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                return img;
            }
            catch { return new Border(); }
        }

        // Makes the window frameless and returns its content: the title bar on top, body below.
        // right: controls shown before the caption buttons (they stay clickable inside the bar).
        public static DockPanel Frame(Window w, string title, IEnumerable<UIElement> right, bool minMax, UIElement body)
        {
            WindowChrome.SetWindowChrome(w, new WindowChrome
            {
                CaptionHeight = BarHeight,
                ResizeBorderThickness = new Thickness(w.ResizeMode == ResizeMode.NoResize ? 0 : 6),
                GlassFrameThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false
            });
            SetIcon(w);
            Ui.SetFont(w);

            var bar = new Grid { Height = BarHeight, Background = Ui.Inset };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 0, 0) };
            left.Children.Add(Logo(22));
            left.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            bar.Children.Add(left);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            Grid.SetColumn(buttons, 1);
            if (right != null)
                foreach (var e in right)
                {
                    WindowChrome.SetIsHitTestVisibleInChrome(e, true);
                    var fe = e as FrameworkElement;
                    if (fe != null) fe.VerticalAlignment = VerticalAlignment.Center;
                    buttons.Children.Add(e);
                }
            Button max;
            AddCaptions(w, buttons, minMax, out max);
            bar.Children.Add(buttons);

            var root = new DockPanel();
            DockPanel.SetDock(bar, Dock.Top);
            root.Children.Add(bar);
            root.Children.Add(body);

            KeepOnScreen(w, root, max);
            return root;
        }

        // The main window's frame, as in RogControl: the rail on the left over the whole height with the name on top, a row
        // with the search and the window's buttons, and the body below that. The free part of the row moves the window.
        public static UIElement MainFrame(Window w, UIElement rail, FrameworkElement search, FrameworkElement extra, UIElement body)
        {
            const double top = 64;
            WindowChrome.SetWindowChrome(w, new WindowChrome
            {
                CaptionHeight = top - 6, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false
            });
            SetIcon(w);
            Ui.SetFont(w);

            var name = new StackPanel { Orientation = Orientation.Horizontal, Height = top, Margin = new Thickness(10, 0, 0, 0) };
            name.Children.Add(Logo(24));
            name.Children.Add(new TextBlock { Text = "MetricLens", FontSize = 19, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
            var left = new DockPanel { Margin = new Thickness(10, 0, 10, 12) };
            DockPanel.SetDock(name, Dock.Top);
            left.Children.Add(name);
            left.Children.Add(rail);
            var leftBox = new Border { Background = Ui.Inset, Child = left };

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            Button max;
            AddCaptions(w, buttons, true, out max);
            foreach (var e in new[] { search, extra }) { WindowChrome.SetIsHitTestVisibleInChrome(e, true); e.VerticalAlignment = VerticalAlignment.Center; }
            var row = new DockPanel { Height = top, Margin = new Thickness(28, 0, 0, 0) };
            DockPanel.SetDock(buttons, Dock.Right);
            DockPanel.SetDock(extra, Dock.Right);
            row.Children.Add(buttons);
            row.Children.Add(extra);
            // The search starts at the left, in line with the page, up to its widest width.
            var searchCell = new Grid();
            searchCell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = search.MaxWidth });
            searchCell.Children.Add(search);
            row.Children.Add(searchCell);
            var right = new DockPanel();
            DockPanel.SetDock(row, Dock.Top);
            right.Children.Add(row);
            right.Children.Add(body);

            var root = new Grid { Background = Ui.Page };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(196) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(right, 1);
            root.Children.Add(leftBox);
            root.Children.Add(right);
            KeepOnScreen(w, root, max);
            return root;
        }

        // Minimize, maximize and close.
        static void AddCaptions(Window w, Panel buttons, bool minMax, out Button max)
        {
            max = null;
            if (minMax)
            {
                var min = Caption("", Loc.T("Minimize"), "CaptionBtn");
                min.Click += (s, a) => w.WindowState = WindowState.Minimized;
                max = Caption("", Loc.T("Maximize"), "CaptionBtn");
                max.Click += (s, a) => w.WindowState = w.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                buttons.Children.Add(min);
                buttons.Children.Add(max);
            }
            var close = Caption("", Loc.T("Close"), "CaptionClose");
            close.Click += (s, a) => w.Close();
            buttons.Children.Add(close);
        }

        // A maximized frameless window reaches past the screen by its resize border: pad it back in (as RogControl does).
        static void KeepOnScreen(Window w, FrameworkElement root, Button max)
        {
            Action update = () =>
            {
                bool isMax = w.WindowState == WindowState.Maximized;
                var t = SystemParameters.WindowResizeBorderThickness;
                root.Margin = isMax ? new Thickness(t.Left, t.Top, t.Right, t.Bottom) : new Thickness(0);
                if (max != null)
                {
                    max.Content = isMax ? "" : "";
                    max.ToolTip = isMax ? Loc.T("Restore") : Loc.T("Maximize");
                }
            };
            w.StateChanged += (s, a) => update();
            update();
        }

        static Button Caption(string glyph, string tip, string style)
        {
            var b = new Button { Content = glyph, ToolTip = tip, Style = (Style)Application.Current.FindResource(style) };
            WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            return b;
        }
    }
}
