using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MetricLens.Collector;
using Microsoft.Win32;

namespace MetricLens.Viewer
{
    // The main window: RogControl's title bar (logo, collector status, update, settings, window buttons), a toolbar with
    // the commands in groups (open, layout and zoom, collector actions, export), then three columns: runs with the
    // recordings and sensors tabs, the graphs, and the values table. A status bar at the bottom shows messages and how
    // the mouse works on the graphs.
    public sealed class MainWindow : Window
    {
        public readonly Workspace Workspace = new Workspace();
        public readonly Updater Updater;
        readonly Button _update = new Button { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 8, 0), ToolTip = "A newer MetricLens is available." };
        readonly SidePanel _side;
        readonly ChartsPanel _charts;
        readonly ReadoutPanel _readout;
        readonly TextBlock _collectorText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 };
        readonly System.Windows.Shapes.Ellipse _collectorDot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _message = new TextBlock { Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(14, 0, 14, 0) };
        readonly Button _capture;
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        CollectorState _state;

        public MainWindow()
        {
            Title = "MetricLens";
            Background = Ui.Page;
            Width = Math.Max(1100, Workspace.S.Width);
            Height = Math.Max(680, Workspace.S.Height);
            MinWidth = 1000;
            MinHeight = 600;
            if (Workspace.S.Maximized) WindowState = WindowState.Maximized;
            AllowDrop = true;

            Updater = new Updater(Workspace.S);
            _side = new SidePanel(Workspace);
            _charts = new ChartsPanel(Workspace);
            _readout = new ReadoutPanel(Workspace);

            // ---------- toolbar: open | layout and zoom | collector | export ----------
            var open = Ui.Tool(Ui.GlyphOpen, "Open", "Open log files (Ctrl+O): MetricLens, RogControl, HWiNFO or CSV. You can also drop files on the window.");
            var live = Ui.Tool(Ui.GlyphLive, "Live", "Follow what the collector records right now.");
            var stacked = new RadioButton { Content = "Side by side", ToolTip = "One graph per run, one above the other, on the same scales." };
            var overlay = new RadioButton { Content = "Overlay", ToolTip = "All runs in one graph; runs differ by line style." };
            stacked.IsChecked = Workspace.S.Stacked;
            overlay.IsChecked = !Workspace.S.Stacked;
            stacked.Checked += (s, a) => { Workspace.S.Stacked = true; Workspace.S.Save(); Workspace.FireRebuild(); };
            overlay.Checked += (s, a) => { Workspace.S.Stacked = false; Workspace.S.Save(); Workspace.FireRebuild(); };
            var fit = Ui.Tool(Ui.GlyphFit, "All", "Show every run from start to end (or double-click a graph).");
            var zoomOut = Ui.Tool(Ui.GlyphZoomOut, null, "Zoom out (or turn the mouse wheel down over a graph).");
            var marker = Ui.Tool(Ui.GlyphMarker, "Marker", "Write a note into the recording now, for example 'side panel off'.");
            _capture = Ui.Tool(Ui.GlyphRecord, "Capture", "Save a capture now, until you stop it: for a test no benchmark rule catches.");
            var image = Ui.Tool(Ui.GlyphImage, "Save image", "Save the graphs as a PNG picture.");
            open.Click += (s, a) => OpenDialog();
            live.Click += (s, a) => Workspace.OpenLive();
            fit.Click += (s, a) => Workspace.Fit();
            zoomOut.Click += (s, a) => Workspace.Zoom((Workspace.XMin + Workspace.XMax) / 2, 2);
            marker.Click += (s, a) => AddMarker();
            _capture.Click += (s, a) => ToggleCapture();
            image.Click += (s, a) => SaveImage();

            var tools = new StackPanel { Orientation = Orientation.Horizontal };
            tools.Children.Add(open);
            tools.Children.Add(live);
            tools.Children.Add(Ui.Divider());
            tools.Children.Add(Ui.Segmented("layout", stacked, overlay));
            tools.Children.Add(new Border { Width = 8 });
            tools.Children.Add(fit);
            tools.Children.Add(zoomOut);
            tools.Children.Add(Ui.Divider());
            tools.Children.Add(marker);
            tools.Children.Add(_capture);
            var toolbar = new DockPanel { Margin = new Thickness(10, 6, 10, 6) };
            DockPanel.SetDock(image, Dock.Right);
            toolbar.Children.Add(image);
            toolbar.Children.Add(tools);
            var toolbarBox = new Border { Child = toolbar, Background = Ui.Br("#18181C"), BorderBrush = Ui.Br("#2A2A30"), BorderThickness = new Thickness(0, 0, 0, 1) };

            // ---------- status bar ----------
            var hint = new TextBlock
            {
                Text = "Wheel: zoom   ·   Drag: zoom to a range   ·   Right-drag: move   ·   Click: pin the cursor   ·   Double-click: everything",
                Foreground = Ui.Muted, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0)
            };
            var statusDock = new DockPanel();
            DockPanel.SetDock(hint, Dock.Right);
            statusDock.Children.Add(hint);
            statusDock.Children.Add(_message);
            var status = new Border { Background = Ui.Br("#141414"), Padding = new Thickness(0, 5, 0, 5), Child = statusDock, BorderBrush = Ui.Br("#2A2A30"), BorderThickness = new Thickness(0, 1, 0, 0) };

            // ---------- columns ----------
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330), MinWidth = 260 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 400 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(370), MinWidth = 260 });
            var chartScroll = new ScrollViewer { Content = _charts, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var readScroll = new ScrollViewer { Content = _readout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
            Grid.SetColumn(chartScroll, 1);
            Grid.SetColumn(readScroll, 2);
            grid.Children.Add(_side);
            grid.Children.Add(chartScroll);
            grid.Children.Add(readScroll);
            foreach (int col in new[] { 1, 2 })
            {
                var splitter = new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Left, Background = System.Windows.Media.Brushes.Transparent, ResizeBehavior = GridResizeBehavior.PreviousAndCurrent, ToolTip = "Drag to resize" };
                Grid.SetColumn(splitter, col);
                grid.Children.Add(splitter);
            }

            var body = new DockPanel();
            DockPanel.SetDock(toolbarBox, Dock.Top);
            DockPanel.SetDock(status, Dock.Bottom);
            body.Children.Add(toolbarBox);
            body.Children.Add(status);
            body.Children.Add(grid);

            // ---------- title bar: collector status, update, settings ----------
            var pillContent = new StackPanel { Orientation = Orientation.Horizontal };
            pillContent.Children.Add(_collectorDot);
            pillContent.Children.Add(_collectorText);
            var pill = new Border
            {
                Child = pillContent, Background = Ui.Br("#1F2129"), CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 3, 12, 3),
                Margin = new Thickness(0, 0, 10, 0), Cursor = Cursors.Hand, ToolTip = "The collector records in the background from every start of Windows. Click for its settings."
            };
            pill.MouseLeftButtonUp += (s, a) => OpenSettings();
            _update.Click += (s, a) => InstallUpdate();
            var gear = new Button { Content = Ui.GlyphSettings, ToolTip = "Settings: collector, what it records, storage, PawnIO, updates", Style = (Style)Application.Current.FindResource("CaptionBtn"), FontSize = 14 };
            gear.Click += (s, a) => OpenSettings();
            Content = Chrome.Frame(this, "MetricLens", new UIElement[] { pill, _update, gear }, true, body);

            Workspace.Message += m => _message.Text = m;
            _message.Text = "Pick a recording on the left to start. Point at a graph to compare the runs at that moment.";
            Drop += OnDrop;
            PreviewKeyDown += (s, a) =>
            {
                if (a.Key == Key.Escape && Workspace.Pinned) { Workspace.Unpin(); a.Handled = true; }
                else if (a.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) { a.Handled = true; OpenDialog(); }
            };
            Updater.Changed += ShowUpdate;
            string failed = Updater.LastFailure();
            if (failed != null) _message.Text = failed;
            _timer.Tick += (s, a) => ShowCollector();
            _timer.Start();
            ShowCollector();
            Closing += (s, a) =>
            {
                Workspace.S.Maximized = WindowState == WindowState.Maximized;
                if (WindowState == WindowState.Normal) { Workspace.S.Width = Width; Workspace.S.Height = Height; }
                Workspace.S.Save();
            };
        }

        public void OpenSettings()
        {
            new SettingsWindow(this).ShowDialog();
            _side.FillLibrary();
            ShowCollector();
        }

        void ShowUpdate()
        {
            var u = Updater.Latest;
            bool newer = u != null && u.Newer && u.AssetUrl.Length > 0;
            _update.Visibility = newer ? Visibility.Visible : Visibility.Collapsed;
            if (newer) _update.Content = "Update to " + u.Tag;
            if (newer) _update.Foreground = Ui.Good;
        }

        // Asks, then installs: MetricLens closes, the update script stops the collector service, copies the new version
        // and starts both again.
        public async void InstallUpdate()
        {
            var u = Updater.Latest;
            if (u == null || !u.Newer) return;
            string notes = (u.Notes ?? "").Trim();
            if (notes.Length > 700) notes = notes.Substring(0, 700) + "…";
            var r = MessageBox.Show(this,
                "Install MetricLens " + u.Tag + " (installed: " + Updater.CurrentText + ")?\n\n" +
                "MetricLens closes and the collector stops for a few seconds (its session file is closed properly and a new one starts). Both start again with the new version. The current version is kept in " + AppContext.BaseDirectory.TrimEnd('\\') + ".previous.\n\n" +
                (notes.Length > 0 ? "What changed:\n" + notes : ""),
                "Update MetricLens", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
            Workspace.Say("Downloading the update…");
            if (await Updater.InstallAsync()) Application.Current.Shutdown();
            else Workspace.Say(Updater.Status);
        }

        void OpenDialog()
        {
            var dlg = new OpenFileDialog { Filter = "Logs (*.csv;*.txt)|*.csv;*.txt|All files|*.*", Multiselect = true };
            if (dlg.ShowDialog(this) == true) foreach (var f in dlg.FileNames) Workspace.OpenFile(f);
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null) return;
            foreach (var f in files.Where(File.Exists)) Workspace.OpenFile(f);
        }

        // The pill in the title bar: green dot while collecting, orange when capturing or something needs attention.
        void ShowCollector()
        {
            _state = CollectorState.Load();
            bool alive = _state != null && _state.IsAlive();
            if (!alive)
            {
                _collectorText.Text = "Collector not running";
                _collectorText.Foreground = Ui.Warn;
                _collectorDot.Fill = Ui.Warn;
                _capture.IsEnabled = false;
                return;
            }
            bool capturing = _state.CaptureName.Length > 0;
            _collectorText.Text = capturing
                ? "Capturing " + _state.CaptureName
                : "Recording " + _state.Columns + " sensors every " + (_state.IntervalMs / 1000.0).ToString("0.##") + " s";
            if (_state.Message.Length > 0) _collectorText.Text += "  ·  " + _state.Message;
            _collectorText.ToolTip = _state.Message.Length > 0 ? _state.Message : null;
            _collectorText.Foreground = _state.Message.Length > 0 ? Ui.Warn : Ui.Text;
            _collectorDot.Fill = _state.Message.Length > 0 || capturing ? Ui.Warn : Ui.Good;
            _capture.IsEnabled = true;
            Ui.SetTool(_capture, capturing ? Ui.GlyphStop : Ui.GlyphRecord, capturing ? "Stop capture" : "Capture");
        }

        void ToggleCapture()
        {
            try
            {
                if (_state != null && _state.CaptureName.Length > 0)
                {
                    CollectorCommand.Send(CollectorCommand.CaptureStop, "");
                    Workspace.Say("Asked the collector to finish the capture of " + _state.CaptureName + ".");
                }
                else
                {
                    string name = InputDialog.Ask(this, "Start capture", "Name of this test (for the file name and the start marker):", "Manual test");
                    if (name == null) return;
                    CollectorCommand.Send(CollectorCommand.CaptureStart, name);
                    Workspace.Say("Asked the collector to capture '" + name + "', with the last " + CollectorSettings.Load().PreRollSeconds + " s before now.");
                }
            }
            catch (Exception ex) { Workspace.Say("The collector could not be asked: " + ex.Message); }
        }

        void AddMarker()
        {
            if (_state == null || !_state.IsAlive()) { Workspace.Say("Markers go into the collector's recording, and it is not running."); return; }
            string text = InputDialog.Ask(this, "Add marker", "Text of the marker (shown on the graphs at this moment):", "");
            if (text == null) return;
            try { CollectorCommand.Send(CollectorCommand.Marker, text); Workspace.Say("Marker sent: " + text); }
            catch (Exception ex) { Workspace.Say("The collector could not be asked: " + ex.Message); }
        }

        void SaveImage()
        {
            if (Workspace.Runs.Count == 0) { Workspace.Say("Open a recording first."); return; }
            var dlg = new SaveFileDialog { Filter = "PNG picture (*.png)|*.png", FileName = "MetricLens " + DateTime.Now.ToString("yyyy-MM-dd HH-mm") + ".png" };
            if (dlg.ShowDialog(this) != true) return;
            try { Workspace.Say(_charts.SaveImage(dlg.FileName)); }
            catch (Exception ex) { Workspace.Say("Not saved: " + ex.Message); }
        }
    }

    // A one-line text question.
    public sealed class InputDialog : Window
    {
        readonly TextBox _box = new TextBox { Margin = new Thickness(0, 6, 0, 10) };

        InputDialog(Window owner, string title, string question, string value)
        {
            Owner = owner;
            Title = title;
            Width = 440;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = Ui.Page;
            var ok = Ui.Button("OK");
            var cancel = Ui.Button("Cancel");
            ok.IsDefault = true;
            cancel.IsCancel = true;
            ok.Click += (s, a) => { DialogResult = true; };
            _box.Text = value ?? "";
            Content = new Border { Padding = new Thickness(16), Child = Ui.Stack(new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap }, _box, Ui.Buttons(ok, cancel)) };
            Loaded += (s, a) => { _box.Focus(); _box.SelectAll(); };
        }

        public static string Ask(Window owner, string title, string question, string value)
        {
            var d = new InputDialog(owner, title, question, value);
            return d.ShowDialog() == true ? d._box.Text.Trim() : null;
        }
    }
}
