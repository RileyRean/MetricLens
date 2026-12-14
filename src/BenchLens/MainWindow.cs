using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using BenchLens.Collector;
using Microsoft.Win32;

namespace BenchLens.Viewer
{
    // Toolbar on top; below it the runs/recordings/sensors column, the graphs, and the values table.
    public sealed class MainWindow : Window
    {
        public readonly Workspace Workspace = new Workspace();
        readonly SidePanel _side;
        readonly ChartsPanel _charts;
        readonly ReadoutPanel _readout;
        readonly TextBlock _collector = new TextBlock { Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TextBlock _message = new TextBlock { Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(14, 0, 14, 0) };
        readonly Button _capture = Ui.Button("Start capture", "Save a capture now (until you stop it), for a test no benchmark rule catches.");
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        CollectorState _state;

        public MainWindow()
        {
            Title = "BenchLens";
            Background = Ui.Page;
            Width = Math.Max(1000, Workspace.S.Width);
            Height = Math.Max(640, Workspace.S.Height);
            MinWidth = 1000;
            MinHeight = 600;
            if (Workspace.S.Maximized) WindowState = WindowState.Maximized;
            AllowDrop = true;

            _side = new SidePanel(Workspace);
            _charts = new ChartsPanel(Workspace);
            _readout = new ReadoutPanel(Workspace);

            // ---------- toolbar ----------
            var overlay = new RadioButton { Content = "Overlay", GroupName = "layout", VerticalAlignment = VerticalAlignment.Center, ToolTip = "All runs in one graph; runs differ by line style." };
            var stacked = new RadioButton { Content = "Side by side", GroupName = "layout", VerticalAlignment = VerticalAlignment.Center, ToolTip = "One graph per run, one above the other, on the same scales." };
            overlay.IsChecked = !Workspace.S.Stacked;
            stacked.IsChecked = Workspace.S.Stacked;
            overlay.Checked += (s, a) => { Workspace.S.Stacked = false; Workspace.S.Save(); Workspace.FireRebuild(); };
            stacked.Checked += (s, a) => { Workspace.S.Stacked = true; Workspace.S.Save(); Workspace.FireRebuild(); };
            var fit = Ui.Button("Show all", "Show every run from start to end (or double-click a graph).");
            var zoomOut = Ui.Button("Zoom out");
            var image = Ui.Button("Save image…", "Save the graphs as a PNG picture.");
            var marker = Ui.Button("Add marker…", "Write a note into the recording now (for example 'side panel open').");
            var collector = Ui.Button("Collector…", "Install the collector service and choose what it records.");
            fit.Click += (s, a) => Workspace.Fit();
            zoomOut.Click += (s, a) => Workspace.Zoom((Workspace.XMin + Workspace.XMax) / 2, 2);
            image.Click += (s, a) => SaveImage();
            marker.Click += (s, a) => AddMarker();
            _capture.Click += (s, a) => ToggleCapture();
            collector.Click += (s, a) => { new CollectorWindow(this).ShowDialog(); _side.FillLibrary(); };

            var bar = new DockPanel { Margin = new Thickness(14, 10, 14, 0), LastChildFill = true };
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            left.Children.Add(new TextBlock { Text = "BenchLens", FontSize = 18, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 22, 0) });
            left.Children.Add(overlay);
            left.Children.Add(stacked);
            foreach (var b in new[] { fit, zoomOut, image, marker, _capture, collector }) { b.Margin = new Thickness(0, 0, 8, 0); left.Children.Add(b); }
            DockPanel.SetDock(left, Dock.Left);
            bar.Children.Add(left);
            _collector.HorizontalAlignment = HorizontalAlignment.Right;
            bar.Children.Add(_collector);

            var status = new Border { Background = Ui.Br("#202024"), Padding = new Thickness(0, 5, 0, 5), Child = _message };

            // ---------- columns ----------
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 400 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360), MinWidth = 260 });
            var sideScroll = new ScrollViewer { Content = _side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var chartScroll = new ScrollViewer { Content = _charts, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var readScroll = new ScrollViewer { Content = _readout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
            Grid.SetColumn(chartScroll, 1);
            Grid.SetColumn(readScroll, 2);
            grid.Children.Add(sideScroll);
            grid.Children.Add(chartScroll);
            grid.Children.Add(readScroll);
            var splitter = new GridSplitter { Width = 4, HorizontalAlignment = HorizontalAlignment.Left, Background = System.Windows.Media.Brushes.Transparent, ResizeBehavior = GridResizeBehavior.PreviousAndCurrent };
            Grid.SetColumn(splitter, 2);
            grid.Children.Add(splitter);

            var root = new DockPanel();
            DockPanel.SetDock(bar, Dock.Top);
            DockPanel.SetDock(status, Dock.Bottom);
            root.Children.Add(bar);
            root.Children.Add(status);
            root.Children.Add(grid);
            Content = root;

            Workspace.Message += m => _message.Text = m;
            _message.Text = "Open recordings to compare: double-click one on the left, press 'Open file…', or drop log files here. Point at a graph to compare the runs at that moment.";
            Drop += OnDrop;
            PreviewKeyDown += (s, a) =>
            {
                if (a.Key == Key.Escape && Workspace.Pinned) { Workspace.Unpin(); a.Handled = true; }
                else if (a.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) { a.Handled = true; OpenDialog(); }
            };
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

        void ShowCollector()
        {
            _state = CollectorState.Load();
            bool alive = _state != null && _state.IsAlive();
            if (!alive)
            {
                _collector.Text = "Collector not running";
                _collector.Foreground = Ui.Warn;
                _capture.IsEnabled = false;
                return;
            }
            _collector.Text = "Collecting " + _state.Columns + " sensors every " + (_state.IntervalMs / 1000.0).ToString("0.##") + " s"
                + (_state.CaptureName.Length > 0 ? "  ·  capturing " + _state.CaptureName : "")
                + (_state.Message.Length > 0 ? "  ·  " + _state.Message : "");
            _collector.Foreground = _state.Message.Length > 0 ? Ui.Warn : _state.CaptureName.Length > 0 ? Ui.Good : Ui.Muted;
            _capture.IsEnabled = true;
            _capture.Content = _state.CaptureName.Length > 0 ? "Stop capture" : "Start capture";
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
            var dlg = new SaveFileDialog { Filter = "PNG picture (*.png)|*.png", FileName = "BenchLens " + DateTime.Now.ToString("yyyy-MM-dd HH-mm") + ".png" };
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
