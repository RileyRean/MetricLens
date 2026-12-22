using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace MetricLens.Viewer
{
    // A text box with a grey hint while empty and a short delay before it reports a change (typing stays smooth on long
    // lists). Esc empties it. Used by the Recordings search and the Settings search.
    public sealed class SearchBox : Grid
    {
        public readonly TextBox Box = new TextBox { VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(22, 2, 6, 2) };
        readonly TextBlock _hint = new TextBlock { Foreground = Ui.Muted, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(26, 0, 8, 0), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly DispatcherTimer _delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };

        // The text after the user stopped typing (or at once on Enter and Esc).
        public event Action<string> Search;
        // Enter was pressed (Settings: the next hit).
        public event Action Next;

        public SearchBox(string hint, double width = 260)
        {
            Width = width;
            VerticalAlignment = VerticalAlignment.Center;
            _hint.Text = hint;
            var glass = new TextBlock { Text = "\uE721", FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"), Foreground = Ui.Muted, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 0, 0), FontSize = 12 };
            Children.Add(Box);
            Children.Add(glass);
            Children.Add(_hint);
            Box.TextChanged += (s, a) =>
            {
                _hint.Visibility = Box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                _delay.Stop();
                _delay.Start();
            };
            _delay.Tick += (s, a) => { _delay.Stop(); Fire(); };
            Box.PreviewKeyDown += (s, a) =>
            {
                if (a.Key == Key.Escape && Box.Text.Length > 0) { Box.Text = ""; _delay.Stop(); Fire(); a.Handled = true; }
                else if (a.Key == Key.Enter)
                {
                    a.Handled = true;
                    if (_delay.IsEnabled) { _delay.Stop(); Fire(); }
                    else { var n = Next; if (n != null) n(); }
                }
            };
        }

        public string Text { get { return Box.Text ?? ""; } set { Box.Text = value ?? ""; } }

        void Fire()
        {
            var h = Search;
            if (h != null) h(Text.Trim());
        }

        public void FocusBox()
        {
            Box.Focus();
            Box.SelectAll();
        }
    }
}
