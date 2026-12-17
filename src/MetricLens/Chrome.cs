using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

namespace MetricLens.Viewer
{
    // The window frame from RogControl: no Windows title bar, a dark 44 px bar of our own with the logo and name on the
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
        // barBackground: RogControl's main window uses a see-through bar over its dotted backdrop; dialogs a plain one.
        public static DockPanel Frame(Window w, string title, IEnumerable<UIElement> right, bool minMax, UIElement body, Brush barBackground = null)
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

            var bar = new Grid { Height = BarHeight, Background = barBackground ?? Ui.Br("#141414") };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 0, 0) };
            left.Children.Add(Logo(22));
            left.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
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
            Button max = null;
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
            bar.Children.Add(buttons);

            var root = new DockPanel();
            DockPanel.SetDock(bar, Dock.Top);
            root.Children.Add(bar);
            root.Children.Add(body);

            // A maximized frameless window reaches past the screen by its resize border: pad it back in (as RogControl does).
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
            return root;
        }

        static Button Caption(string glyph, string tip, string style)
        {
            var b = new Button { Content = glyph, ToolTip = tip, Style = (Style)Application.Current.FindResource(style) };
            WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            return b;
        }
    }
}
