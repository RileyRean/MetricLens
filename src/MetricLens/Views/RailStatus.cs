using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using MetricLens.Collector;

namespace MetricLens.Viewer
{
    // The collector's state in words and in one colour, the same in the left rail, on Home and in the tray panel.
    public static class NowText
    {
        public static bool Alive(CollectorState st) { return st != null && st.IsAlive(); }
        public static bool Capturing(CollectorState st) { return Alive(st) && st.CaptureName.Length > 0; }

        // Green while recording, orange while a benchmark is captured, grey when nothing is recorded. Dark text is on it.
        public static Brush Fill(CollectorState st) { return Ui.Br(!Alive(st) ? "#9AA3B0" : Capturing(st) ? "#E0912A" : "#3FAE86"); }

        public static readonly string OnFill = "#111315";

        public static string Name(CollectorState st)
        {
            if (Alive(st)) return Capturing(st) ? Loc.T("Capturing") : Loc.T("Recording");
            return RecordingControl.Paused ? Loc.T("Paused") : st == null ? Loc.T("Not set up") : Loc.T("Not recording");
        }

        public static string Every(CollectorState st) { return (st.IntervalMs / 1000.0).ToString("0.##", CultureInfo.CurrentCulture); }

        public static string Detail(CollectorState st)
        {
            if (!Alive(st)) return Loc.T("The collector is not running.");
            if (Capturing(st)) return st.CaptureName + (string.IsNullOrEmpty(st.Frames) ? "" : "  ·  " + st.Frames);
            return Loc.F("{0} sensors, every {1} s", st.Columns, Every(st));
        }
    }

    // The bottom of the left rail: what the collector does now (a click opens its page) and the switch that pauses and
    // resumes recording. The main window hands it the state every 2 s.
    public sealed class RailStatus : StackPanel
    {
        readonly Border _mark = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 5, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        readonly TextBlock _name = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 16 };
        readonly TextBlock _sub = new TextBlock { Foreground = Ui.Muted, FontSize = 14, TextWrapping = TextWrapping.Wrap, MaxHeight = 60, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TextBlock _problem = new TextBlock { Foreground = Ui.Warn, FontSize = 14, TextWrapping = TextWrapping.Wrap, MaxHeight = 60, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly CheckBox _on = Ui.Check(Loc.T("Record"), 10);
        readonly Button _open;

        public RailStatus(MainWindow w)
        {
            var row = new DockPanel();
            row.Children.Add(_mark);
            row.Children.Add(Ui.Stack(_name, _sub, _problem));
            _open = new Button { Style = (Style)Application.Current.FindResource("Tool"), Content = row, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 8, 6, 8), Margin = new Thickness(0, 6, 0, 2), ToolTip = Loc.T("The collector records in the background from every start of Windows. Click for its page.") };
            _open.Click += (s, a) => w.ShowPage("Collector");
            _on.FontWeight = FontWeights.SemiBold;
            _on.ToolTip = Loc.T("Pause or resume recording (stops or starts the collector service; its files are closed properly).");
            _on.Click += async (s, a) =>
            {
                _on.IsEnabled = false;
                try { await RecordingControl.Set(w, _on.IsChecked == true); }
                finally { _on.IsEnabled = true; w.RefreshCollector(); }
            };
            Children.Add(new Border { Height = 1, Background = Ui.Br("#434953") });
            Children.Add(_open);
            Children.Add(_on);
        }

        public void Show(CollectorState st)
        {
            _mark.Background = NowText.Fill(st);
            _name.Text = NowText.Name(st);
            _sub.Text = NowText.Detail(st);
            string problem = NowText.Alive(st) ? st.Message : "";
            _problem.Text = problem;
            _problem.ToolTip = problem.Length > 0 ? problem : null;
            _problem.Visibility = problem.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(_open, _name.Text + ", " + _sub.Text);
            // A click on it is answered with IsEnabled off; the state must not flip it back meanwhile.
            if (!RecordingControl.Busy) _on.IsChecked = RecordingControl.IsOn(st);
        }
    }
}
