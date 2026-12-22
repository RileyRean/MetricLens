using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MetricLens.Viewer
{
    // The bar at the bottom of the window, from RogControl: it appears when a collector setting on any page differs from
    // the saved one, lists what changed and saves or discards all of it together.
    public sealed class PendingBar : Border
    {
        readonly MainWindow _w;
        readonly TextBlock _head = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 16 };
        readonly TextBlock _list = new TextBlock { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, MaxHeight = 62, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
        readonly TextBlock _problem = new TextBlock { Foreground = Ui.Bad, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        readonly Button _save = Ui.Primary(new Button { Content = Loc.T("Save"), MinWidth = 96 });
        readonly Button _discard = Ui.Button(Loc.T("Discard"));
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        string _shown = "";

        public PendingBar(MainWindow w)
        {
            _w = w;
            Background = Ui.Inset;
            Padding = new Thickness(28, 12, 28, 14);
            Visibility = Visibility.Collapsed;
            AutomationProperties.SetLiveSetting(_head, AutomationLiveSetting.Polite);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0) };
            _discard.Margin = new Thickness(0, 0, 8, 0);
            _save.Margin = new Thickness(0);
            buttons.Children.Add(_discard);
            buttons.Children.Add(_save);
            var dock = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Right);
            dock.Children.Add(buttons);
            dock.Children.Add(Ui.Stack(_head, _list, _problem));
            Child = dock;

            _save.Click += async (s, a) =>
            {
                var page = _w.SettingsPages;
                if (page == null) return;
                _save.IsEnabled = _discard.IsEnabled = false;
                try { await page.Save(); }
                finally { _shown = ""; Check(); }
            };
            _discard.Click += (s, a) => _w.DiscardSettings();
            _timer.Tick += (s, a) => { if (_w.IsVisible && _w.WindowState != WindowState.Minimized) Check(); };
        }

        // From the first time the settings pages exist: before that nothing can have changed.
        public void Start() { _timer.Start(); Check(); }
        public void Stop() { _timer.Stop(); }

        public void Check()
        {
            var page = _w.SettingsPages;
            if (page != null && page.Saving) return;
            var changes = page != null ? page.Changes() : null;
            string problem = page != null ? page.Problem : null;
            if (page == null || (changes.Count == 0 && problem == null)) { Visibility = Visibility.Collapsed; _shown = ""; return; }
            string key = problem + "\n" + string.Join("\n", changes);
            if (key == _shown) return;
            _shown = key;
            _head.Text = changes.Count == 0 ? Loc.T("A value cannot be used") : changes.Count == 1 ? Loc.T("1 change not saved yet") : Loc.F("{0} changes not saved yet", changes.Count);
            _list.Text = string.Join("     ", changes);
            _list.ToolTip = changes.Count > 0 ? string.Join(Environment.NewLine, changes) : null;
            _list.Visibility = changes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _problem.Text = problem ?? "";
            _problem.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
            _save.IsEnabled = problem == null;
            _discard.IsEnabled = true;
            Visibility = Visibility.Visible;
        }
    }
}
