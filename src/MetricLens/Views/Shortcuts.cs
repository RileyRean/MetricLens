using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace MetricLens.Viewer
{
    // Keyboard shortcuts of the main window: Ctrl+1..6 for the pages, F9 starts or stops a manual capture, M (or Ctrl+M)
    // adds a marker, Ctrl+F searches (Recordings and Settings), F1 lists them. Keys without Ctrl are left to text boxes
    // and lists while one has the focus, so typing an "m" in a note never adds a marker.
    public static class Shortcuts
    {
        // Ctrl+1 .. Ctrl+6, in the order of the menu.
        public static readonly string[] Pages = { "Home", "Compare", "Recordings", "History", "Sensors", "Collector" };

        public static readonly string[][] List =
        {
            new[] { "Ctrl+1 … Ctrl+6", "Home, Compare, Recordings, History, Sensors, Settings" },
            new[] { "F9", "Start or stop a manual capture" },
            new[] { "M  or  Ctrl+M", "Add a marker to the collector's recording now" },
            new[] { "Ctrl+F", "Search (Recordings, Settings)" },
            new[] { "Ctrl+O", "Open log files" },
            new[] { "Esc", "Free the pinned cursor; clear the choice or the search" },
            new[] { "← →", "Move the pinned cursor by one sample (Compare)" },
            new[] { "Enter / Delete / Ctrl+A", "Compare, delete or choose all recordings (Recordings)" },
            new[] { "Ctrl+Enter", "Save in the notes window" },
            new[] { "F1", "This list" },
        };

        // Whether the keyboard is in something the user types into (a key without Ctrl belongs to it then).
        public static bool Typing()
        {
            var f = Keyboard.FocusedElement as DependencyObject;
            if (f is TextBoxBase || f is PasswordBox) return true;
            var cb = f as ComboBox;
            if (cb != null && cb.IsEditable) return true;
            return f is ComboBoxItem || (f is ComboBox);
        }

        // The page for Ctrl+<digit>, or null.
        public static string PageFor(Key key)
        {
            int n = key >= Key.D1 && key <= Key.D9 ? key - Key.D1 : key >= Key.NumPad1 && key <= Key.NumPad9 ? key - Key.NumPad1 : -1;
            return n >= 0 && n < Pages.Length ? Pages[n] : null;
        }

        public static void ShowHelp(Window owner)
        {
            var w = new Window
            {
                Owner = owner, Title = "Keyboard shortcuts", Width = 520, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Ui.Page
            };
            w.Content = Chrome.Frame(w, "Keyboard shortcuts", null, false, Body(w));
            w.PreviewKeyDown += (s, a) => { if (a.Key == Key.Escape || a.Key == Key.F1) { a.Handled = true; w.Close(); } };
            w.ShowDialog();
        }

        // For the UI pictures.
        public static Window ForShot(Window owner)
        {
            var w = new Window { Owner = owner, Title = "Keyboard shortcuts", Width = 520, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, Background = Ui.Page, ShowActivated = false };
            w.Content = Chrome.Frame(w, "Keyboard shortcuts", null, false, Body(w));
            return w;
        }

        static UIElement Body(Window w)
        {
            var g = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foreach (var row in List)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                int r = g.RowDefinitions.Count - 1;
                var k = new TextBlock { Text = row[0], FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 12, 4) };
                var d = new TextBlock { Text = row[1], Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
                Grid.SetRow(k, r);
                Grid.SetRow(d, r);
                Grid.SetColumn(d, 1);
                g.Children.Add(k);
                g.Children.Add(d);
            }
            var close = Ui.Button("Close");
            close.IsCancel = true;
            close.Click += (s, a) => w.Close();
            return new Border { Padding = new Thickness(18, 10, 18, 14), Child = Ui.Stack(g, Ui.Buttons(close)) };
        }
    }
}
