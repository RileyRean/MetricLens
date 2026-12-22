using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MetricLens.Collector;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // The small panel above the clock, from RogControl: what the collector does, the CPU's and GPU's values now, and
    // capture, marker and pause, without opening the window. A left click on the tray icon opens it; clicking elsewhere or
    // Esc closes it. The right-click menu stays.
    public sealed class TrayPanel : Window
    {
        static TrayPanel _open;
        static DateTime _closedAt = DateTime.MinValue;

        readonly MainWindow _w;
        readonly Border _head = new Border { Padding = new Thickness(20, 14, 20, 16), CornerRadius = new CornerRadius(10, 10, 0, 0) };
        readonly TextBlock _name = new TextBlock { FontSize = 34, FontWeight = FontWeights.Bold, Foreground = Ui.Br(NowText.OnFill) };
        readonly TextBlock _detail = new TextBlock { FontWeight = FontWeights.Medium, Foreground = Ui.Br(NowText.OnFill), TextWrapping = TextWrapping.Wrap };
        readonly Dictionary<string, TextBlock> _values = new Dictionary<string, TextBlock>();
        readonly Button _capture = Ui.Button(Loc.T("Capture")), _marker = Ui.Button(Loc.T("Add marker"));
        readonly CheckBox _on = Ui.Check(Loc.T("Record"));
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        RecordingReader _reader;
        string _readerPath = "";
        bool _reading, _closing;

        // Opens the panel, or closes it when it is open. The click on the icon that takes the focus away has already closed it.
        public static void Toggle(MainWindow w)
        {
            if (_open != null) { _open.CloseOnce(); return; }
            if ((DateTime.UtcNow - _closedAt).TotalMilliseconds < 400) return;
            _open = new TrayPanel(w);
            _open.Show();
            _open.Activate();
        }

        public static void CloseOpen() { if (_open != null) _open.CloseOnce(); }

        // For the UI pictures.
        internal static TrayPanel ForShot(MainWindow w) { return new TrayPanel(w) { ShowActivated = false }; }

        TrayPanel(MainWindow w)
        {
            _w = w;
            Title = Loc.T("MetricLens");
            Width = 360;
            SizeToContent = SizeToContent.Height;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            Ui.SetFont(this);
            Foreground = Ui.Text;

            _head.Child = Ui.Stack(_name, _detail);
            var now = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            now.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
            for (int i = 0; i < 3; i++) now.ColumnDefinitions.Add(new ColumnDefinition());
            foreach (var row in new[] { "cpu", "gpu" })
            {
                now.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                int r = now.RowDefinitions.Count - 1, c = 0;
                Action<TextBlock> put = t => { Grid.SetRow(t, r); Grid.SetColumn(t, c++); now.Children.Add(t); };
                put(new TextBlock { Text = row == "cpu" ? Loc.T("CPU") : Loc.T("GPU"), Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center });
                foreach (var kind in new[] { "temp", "power", "load" })
                {
                    var t = Fmt.Tabular(new TextBlock { Text = "–", FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 3, 0, 3) });
                    _values[row + "." + kind] = t;
                    put(t);
                }
            }

            // The questions for a name or a text belong to the main window; the panel closes under them.
            _capture.Click += (s, a) => { CloseOnce(); _w.ToggleCapture(); };
            _marker.Click += (s, a) => { CloseOnce(); _w.AddMarker(); };
            _on.Click += async (s, a) =>
            {
                _on.IsEnabled = false;
                try { await RecordingControl.Set(_w, _on.IsChecked == true); }
                finally { _on.IsEnabled = true; if (!_closing) Refresh(); }
            };
            var open = Ui.Primary(Ui.Button(Loc.T("Open MetricLens")));
            open.Click += (s, a) => { CloseOnce(); _w.ShowFromTray(); };
            var quit = Ui.Button(Loc.T("Quit"));
            quit.Click += (s, a) => { CloseOnce(); App.Quit(); };
            open.Margin = quit.Margin = new Thickness(0);
            var foot = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = false };
            DockPanel.SetDock(quit, Dock.Right);
            foot.Children.Add(quit);
            foot.Children.Add(open);

            var body = Ui.Stack(now, Ui.Buttons(_capture, _marker), _on, foot);
            body.Margin = new Thickness(20, 14, 20, 18);
            Content = new Border
            {
                CornerRadius = new CornerRadius(11), BorderBrush = Ui.Br("#434953"), BorderThickness = new Thickness(1), Background = Ui.Page,
                Child = Ui.Stack(_head, body)
            };

            ShowState(null, true);
            Refresh();
            _timer.Tick += (s, a) => Refresh();
            _timer.Start();
            SizeChanged += (s, a) => Place();
            Loaded += (s, a) => Place();
            Deactivated += (s, a) => CloseOnce();
            PreviewKeyDown += (s, a) => { if (a.Key == Key.Escape) { a.Handled = true; CloseOnce(); } };
            // Closing takes the focus away, which would close it a second time.
            Closing += (s, a) => _closing = true;
            Closed += (s, a) => { _timer.Stop(); if (_open == this) { _open = null; _closedAt = DateTime.UtcNow; } };
        }

        // Bottom right of the screen's free area, next to the clock.
        void Place()
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - 12;
            Top = Math.Max(area.Top, area.Bottom - ActualHeight - 12);
        }

        void CloseOnce()
        {
            if (_closing) return;
            _closing = true;
            Close();
        }

        // The state and the newest values, read on a worker.
        async void Refresh()
        {
            if (_reading) return;
            _reading = true;
            try
            {
                var st = await Task.Run(() => CollectorState.Load());
                ShowState(st, false);
                string path = NowText.Alive(st) ? st.SessionPath ?? "" : "";
                if (!string.Equals(path, _readerPath, StringComparison.OrdinalIgnoreCase))
                {
                    _readerPath = path;
                    // Only the newest values: the head and the end of the file, as on Home.
                    _reader = path.Length > 0 ? new RecordingReader(path) { TailBytes = 512 * 1024, KeepLast = 300 } : null;
                }
                var now = new Dictionary<string, string>();
                var r = _reader;
                if (r != null)
                    await Task.Run(() =>
                    {
                        r.ReadMore();
                        if (r.Rec == null || r.Rec.Count == 0) return;
                        foreach (var h in RunSummary.Series(r.Rec, true))
                            if (_values.ContainsKey(h.Key)) now[h.Key] = Fmt.Value(RunSummary.Last(r.Rec, h.SeriesId), h.Type) + " " + h.Unit;
                    });
                foreach (var v in _values) { string text; v.Value.Text = now.TryGetValue(v.Key, out text) ? text : "–"; }
            }
            catch (Exception ex) { Log.Info("Tray panel: " + ex.Message); }  // the file gone or locked for a moment
            finally { _reading = false; }
        }

        void ShowState(CollectorState st, bool reading)
        {
            _head.Background = NowText.Fill(st);
            _name.Text = reading ? "…" : NowText.Name(st);
            _detail.Text = reading ? " " : NowText.Detail(st);
            bool alive = NowText.Alive(st);
            _capture.IsEnabled = _marker.IsEnabled = alive;
            _capture.Content = NowText.Capturing(st) ? Loc.T("Stop capture") : Loc.T("Capture");
            if (!RecordingControl.Busy) _on.IsChecked = RecordingControl.IsOn(st);
        }
    }
}
