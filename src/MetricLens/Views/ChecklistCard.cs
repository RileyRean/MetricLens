using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MetricLens.Collector;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // Home's first-run checklist: what is still missing (service installed and running, PawnIO, a CPU temperature, the
    // recordings folder, a first capture), each with its next step as a button. Hidden once everything is done, or with
    // Hide (ViewerSettings.ChecklistHidden). Checked on a worker when Home is shown (sc.exe and the registry are slow).
    public sealed class ChecklistCard : Border
    {
        readonly MainWindow _main;
        readonly Action _runSetup;
        readonly StackPanel _rows = new StackPanel();
        readonly TextBlock _status = Ui.Status();
        bool _checking;

        public ChecklistCard(MainWindow main, Action runSetup)
        {
            _main = main;
            _runSetup = runSetup;
            Visibility = Visibility.Collapsed;
            var hide = Ui.Button(Loc.T("Hide"), Loc.T("Hide this list (it also goes away by itself once everything is done)."));
            hide.Click += (s, a) => { _main.Workspace.S.ChecklistHidden = true; _main.Workspace.S.Save(); Visibility = Visibility.Collapsed; OffersSetup = false; };
            var diag = Ui.Button(Loc.T("Copy diagnostics"), Loc.T("Copy versions, states and the end of both logs to the clipboard, for a bug report."));
            diag.Click += (s, a) => DiagnosticsReport.Copy(m => { _status.Text = m; _main.Workspace.Say(m); });
            var card = Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("Getting started"), diag, hide),
                Ui.Note(Loc.T("A few things MetricLens needs to record every benchmark by itself. Each line has its next step.")),
                _rows, _status));
            card.Margin = new Thickness(0);
            Child = card;
            Margin = new Thickness(0, 4, 0, 12);
        }

        // Reads the state on a worker, then shows what is missing (or hides itself).
        // The list shows a Run setup button now (Home then leaves out its own).
        public bool OffersSetup { get; private set; }

        public async void Refresh()
        {
            if (_main.Workspace.S.ChecklistHidden) { Visibility = Visibility.Collapsed; OffersSetup = false; return; }
            if (_checking) return;
            _checking = true;
            List<ChecklistItem> items;
            try { items = await Task.Run(() => Checklist.Build(Gather())); }
            catch (Exception ex) { Log.Warn("Checklist: " + ex.Message); return; }
            finally { _checking = false; }
            Show(items);
        }

        public void Show(List<ChecklistItem> items)
        {
            if (_main.Workspace.S.ChecklistHidden || Checklist.AllDone(items)) { Visibility = Visibility.Collapsed; OffersSetup = false; return; }
            Visibility = Visibility.Visible;
            OffersSetup = items.Any(x => !x.Done && x.Action == Checklist.ActSetup && x.ActionText.Length > 0);
            _rows.Children.Clear();
            foreach (var it in items) _rows.Children.Add(Row(it));
        }

        static ChecklistInput Gather()
        {
            var i = new ChecklistInput();
            try { i.ServiceState = ServiceControl.State(); } catch { }
            var st = CollectorState.Load();
            i.CollectorAlive = st != null && st.IsAlive();
            try { i.PawnIoInstalled = PawnIo.IsInstalled(); } catch { }
            var cat = SensorCatalog.Load();
            if (cat != null && cat.Sensors != null && cat.Sensors.Count > 0)
                i.CpuTemperature = cat.Sensors.Any(s => s != null && s.Type == "Temperature" && (s.HardwareType ?? "").StartsWith("Cpu", StringComparison.OrdinalIgnoreCase)
                    && s.Value.HasValue && !double.IsNaN(s.Value.Value) && s.Value.Value > 0);
            var settings = CollectorSettings.Load();
            string bas = Paths.RecordingsBase(settings);
            i.RecordingsFolder = bas;
            i.RecordingsFolderOk = Directory.Exists(bas);
            i.HasCapture = HasCapture(settings);
            return i;
        }

        // Any recording in captures\ or kept\ of the folders in use (names only, no file is opened).
        static bool HasCapture(CollectorSettings s)
        {
            var bases = new List<string> { Paths.RecordingsBase(s), Paths.Root };
            foreach (var b in bases)
                foreach (var d in new[] { Paths.CapturesIn(b), Paths.KeptIn(b) })
                    try { if (Directory.Exists(d) && Directory.EnumerateFiles(d, "*.csv").Any(f => !Library.IsSideFile(Path.GetFileName(f)))) return true; } catch { }
            return false;
        }

        UIElement Row(ChecklistItem it)
        {
            var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var mark = new TextBlock
            {
                Text = it.Done ? "\uE73E" : "\uE91F", FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"), FontSize = 13,
                Foreground = it.Done ? Ui.Good : Ui.Warn, VerticalAlignment = VerticalAlignment.Center
            };
            g.Children.Add(mark);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = it.Done || it.Todo.Length == 0 ? it.Title : it.Todo, Foreground = it.Done ? Ui.Muted : Ui.Text, FontWeight = it.Done ? FontWeights.Normal : FontWeights.SemiBold });
            if (!it.Done) text.Children.Add(new TextBlock { Text = it.Next, Foreground = Ui.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(text, 1);
            g.Children.Add(text);
            if (!it.Done && it.ActionText.Length > 0)
            {
                var b = Ui.Button(it.ActionText);
                b.VerticalAlignment = VerticalAlignment.Center;
                b.Margin = new Thickness(8, 0, 0, 0);
                string act = it.Action;
                b.Click += (s, a) => Do(act, b);
                Grid.SetColumn(b, 2);
                g.Children.Add(b);
            }
            return g;
        }

        async void Do(string action, Button b)
        {
            switch (action)
            {
                case Checklist.ActSetup: _runSetup(); Refresh(); break;
                case Checklist.ActStartService:
                    b.IsEnabled = false;
                    _status.Text = Loc.T("Starting the collector service…");
                    _status.Text = await Task.Run(() => ServiceControl.Start());
                    await Task.Delay(3000);
                    Refresh();
                    break;
                case Checklist.ActPawnIo:
                    b.IsEnabled = false;
                    await App.InstallPawnIo(_main, m => { _status.Text = m; Refresh(); });
                    break;
                case Checklist.ActSensors: _main.ShowPage("Collector"); break;
                case Checklist.ActStorage: _main.ShowPage("Storage"); break;
                case Checklist.ActBenchmarks: _main.ShowPage("Benchmarks"); break;
            }
        }
    }
}
