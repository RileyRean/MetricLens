using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MetricLens.Collector;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // MetricLens.exe --ui-shots <folder>: writes demo recordings into the data folder (set METRICLENS_DATA to an empty
    // folder first), goes through the pages, saves a PNG of each into <folder> and exits. For checking the look on a
    // machine nobody sits at (the Windows CI); not part of normal use.
    public static class UiShots
    {
        public const string Arg = "--ui-shots";

        static readonly SensorInfo[] Sensors =
        {
            S("/intelcpu/0/temperature/0", "CPU Package", "Intel Core i9-13980HX", "Cpu", "Temperature", "°C"),
            S("/intelcpu/0/temperature/1", "P-Core #1", "Intel Core i9-13980HX", "Cpu", "Temperature", "°C"),
            S("/intelcpu/0/temperature/2", "P-Core #2", "Intel Core i9-13980HX", "Cpu", "Temperature", "°C"),
            S("/intelcpu/0/load/0", "CPU Total", "Intel Core i9-13980HX", "Cpu", "Load", "%"),
            S("/intelcpu/0/power/0", "CPU Package", "Intel Core i9-13980HX", "Cpu", "Power", "W"),
            S("/intelcpu/0/clock/1", "P-Core #1", "Intel Core i9-13980HX", "Cpu", "Clock", "MHz"),
            S("/gpu-nvidia/0/temperature/0", "GPU Core", "NVIDIA GeForce RTX 4080 Laptop GPU", "GpuNvidia", "Temperature", "°C"),
            S("/gpu-nvidia/0/load/0", "GPU Core", "NVIDIA GeForce RTX 4080 Laptop GPU", "GpuNvidia", "Load", "%"),
            S("/gpu-nvidia/0/clock/0", "GPU Core", "NVIDIA GeForce RTX 4080 Laptop GPU", "GpuNvidia", "Clock", "MHz"),
            S("/gpu-nvidia/0/power/0", "GPU Package", "NVIDIA GeForce RTX 4080 Laptop GPU", "GpuNvidia", "Power", "W"),
            S("/ram/load/0", "Memory", "Generic Memory", "Memory", "Load", "%"),
            S("/nvme/0/temperature/0", "Composite", "Samsung SSD 990 PRO 2TB", "Storage", "Temperature", "°C"),
            S("/lpc/nct6798d/0/fan/0", "CPU Fan", "Nuvoton NCT6798D", "SuperIO", "Fan", "RPM"),
        };

        static SensorInfo S(string id, string name, string hw, string hwType, string type, string unit)
        {
            return new SensorInfo { Id = id, Name = name, Hardware = hw, HardwareType = hwType, Type = type, Unit = unit };
        }

        // Why the pictures may not be taken, or null: METRICLENS_DATA must name a folder that does not exist yet or is
        // empty, so the demo never writes into (or moves) a real data folder.
        // Writes error.txt into the pictures folder (the CI prints it). Never throws.
        public static void WriteError(string outDir, string text)
        {
            try { Directory.CreateDirectory(outDir); File.AppendAllText(Path.Combine(outDir, "error.txt"), text + Environment.NewLine); } catch { }
        }

        public static string Refuse()
        {
            string env = Environment.GetEnvironmentVariable("METRICLENS_DATA");
            if (string.IsNullOrWhiteSpace(env)) return Arg + " needs METRICLENS_DATA set to an empty folder of its own.";
            try
            {
                string full = Path.GetFullPath(env);
                if (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any()) return Arg + ": " + full + " is not empty.";
                if (File.Exists(full)) return Arg + ": " + full + " is a file.";
            }
            catch (Exception ex) { return Arg + ": " + ex.Message; }
            return null;
        }

        // The demo recordings, written before the window opens (so every page finds them at its start). Returns the Cinebench
        // runs (the newer two first, then the older outlier).
        public static List<string> Prepare() { return MakeDemo(); }

        public static async void Run(MainWindow w, string outDir, List<string> files)
        {
            try
            {
                Directory.CreateDirectory(outDir);
                await Task.Delay(2500);
                Shot(w, outDir, "0-start");
                // The rest of the home page (recent results), scrolled down.
                var homeScroll = FindVisual<System.Windows.Controls.ScrollViewer>(FindVisual<HomePage>(w));
                if (homeScroll != null)
                {
                    homeScroll.ScrollToEnd();
                    await Task.Delay(500);
                    Shot(w, outDir, "0-home-end");
                    homeScroll.ScrollToHome();
                    await WideShot(w, outDir, "0-home-wide");
                    // For the README: Home as it looks once the setup is done, without the list of things still missing.
                    var checklist = FindVisual<ChecklistCard>(w);
                    if (checklist != null)
                    {
                        w.Workspace.S.ChecklistHidden = true;
                        checklist.Visibility = Visibility.Collapsed;
                        await WideShot(w, outDir, "readme-home");
                        w.Workspace.S.ChecklistHidden = false;
                        checklist.Visibility = Visibility.Visible;
                    }
                }
                w.ShowPage("Recordings");
                await Task.Delay(1500);
                Shot(w, outDir, "1-recordings");
                await WideShot(w, outDir, "readme-recordings");
                var rec = Find<RecordingsPage>(w);
                if (rec != null)
                {
                    rec.ShowForShot(3, 2);
                    await Task.Delay(800);
                    Shot(w, outDir, "1b-recordings-all-chosen");
                    rec.ShowForShot(1, 0);
                    await Task.Delay(500);
                    Shot(w, outDir, "1c-recordings-sessions");
                    rec.ShowForShot(2, 0);
                    await Task.Delay(500);
                    Shot(w, outDir, "1d-recordings-kept");
                    rec.ShowForShot(0, 0);
                    rec.SearchForShot("#fans");
                    await Task.Delay(900);
                    Shot(w, outDir, "1e-recordings-search");
                    rec.SearchForShot("");
                    await Task.Delay(600);
                }

                // The notes editor of the newest run.
                var notes = NotesWindow.ForShot(w, w.Workspace, files[0], "Cinebench R23  ·  today", null);
                notes.Show();
                await Task.Delay(1000);
                Shot(notes, outDir, "1f-notes-editor");
                notes.Close();

                // History of the Cinebench runs (three, with scores and labels).
                w.ShowPage("History");
                await Task.Delay(1500);
                var histPage = Find<HistoryPage>(w);
                if (histPage != null) { histPage.Choose("Cinebench R23"); await Task.Delay(1500); }
                Shot(w, outDir, "1g-history");
                await WideShot(w, outDir, "readme-history");

                // A custom sensor (Compare, Custom sensors), computed for the runs opened below.
                w.Workspace.S.CustomSensors.Add(new CustomSensorDef { Name = "CPU + GPU power", Unit = "W", Expression = "{/intelcpu/0/power/0} + {/gpu-nvidia/0/power/0}" });
                foreach (var f in files.Take(2)) w.Workspace.OpenFile(f);
                for (int i = 0; i < 100 && w.Workspace.Runs.Count < 2; i++) await Task.Delay(100);
                await Task.Delay(1500);
                // The values table is a drawer under the graphs, closed by default: the graphs get the whole width.
                w.ShowTable(false);
                w.Workspace.Pin(300);
                await Task.Delay(800);
                Shot(w, outDir, "2-compare-side-by-side");
                await WideShot(w, outDir, "2-compare-wide");

                // Replay at 20x for a moment (the cursor moves on its own).
                var extras = w.Extras;
                if (extras != null)
                {
                    extras.Replay.SetSpeed(20);
                    extras.Replay.Start();
                    await Task.Delay(1500);
                    Shot(w, outDir, "2b-compare-replay");
                    extras.Replay.Stop();
                    w.Workspace.Pin(300);
                }

                // Combine runs: the three Cinebench captures (one with a low clock: an outlier), then the average in Compare.
                var combine = CombineWindow.ShowFor(w, null, files.Take(3).ToList());
                for (int i = 0; i < 100 && !combine.Ready; i++) await Task.Delay(100);
                await Task.Delay(500);
                Shot(combine, outDir, "8-combine-runs");
                if (!combine.Ready) WriteError(outDir, "Combine runs: no average was made (see 8-combine-runs.png).");
                combine.OpenForShot();
                combine.Close();
                await Task.Delay(1500);
                Shot(w, outDir, "8b-compare-average");
                var avgRun = w.Workspace.Runs.FirstOrDefault(r => r.Synthetic);
                if (avgRun != null) w.Workspace.RemoveRun(avgRun);

                // Report of the compared runs.
                var report = new ReportWindow(w) { ShowActivated = false };
                report.Show();
                await Task.Delay(1500);
                Shot(report, outDir, "9-report");
                report.Close();

                // Side by side with the cursor pinned in the middle: every graph shows its values there, each column its run's.
                // Scrolled down to the graphs, so the picture shows the columns and their values boxes.
                w.Workspace.Pin((w.Workspace.XMin + w.Workspace.XMax) / 2);
                var graphs = FindVisual<ChartsPanel>(w);
                System.Windows.Controls.ScrollViewer graphsScroll = null;
                if (graphs != null && graphs.Children.Count > 1)
                {
                    DependencyObject up = graphs;
                    while (up != null && !(up is System.Windows.Controls.ScrollViewer)) up = VisualTreeHelper.GetParent(up);
                    graphsScroll = up as System.Windows.Controls.ScrollViewer;
                    var firstGraph = graphs.Children[1] as FrameworkElement;
                    if (graphsScroll != null && firstGraph != null)
                        graphsScroll.ScrollToVerticalOffset(graphsScroll.VerticalOffset + firstGraph.TranslatePoint(new Point(0, 0), graphsScroll).Y - 8);
                }
                await Task.Delay(1200);
                Shot(w, outDir, "2c-compare-cursor-every-graph");
                // For the README: the CPU's graphs of both runs on a large window, scrolled there once it is laid out large. The
                // older run is A, as Compare with previous run opens them; the two change back after.
                w.Workspace.Choose(0, files[1], false);
                await Task.Delay(800);
                await WideShot(w, outDir, "readme-compare-graphs", () => ScrollToHeading(w, "CPU  ·  Temperatures (°C)"));
                w.Workspace.Choose(0, files[0], false);
                await Task.Delay(800);
                // The smallest window: nothing may be cut off.
                w.Width = w.MinWidth;
                w.Height = w.MinHeight;
                await Task.Delay(700);
                Shot(w, outDir, "11-small-compare");
                foreach (var small in new[] { "Home", "Recordings", "Limits", "Recorded sensors", "Alerts", "Storage" })
                    await Page(w, outDir, small, "11-small-" + small.ToLowerInvariant().Replace(' ', '-'), 500);
                w.Width = 1440;
                w.Height = 900;
                w.ShowPage("Compare");
                await Task.Delay(700);
                // The Table button opens the drawer under the graphs; its Visible range table across the window's width.
                w.ShowTable(true);
                await Task.Delay(800);
                var drawerRange = Layout(w.ComparePage, "Visible range");
                if (drawerRange != null) drawerRange.IsChecked = true;
                await Task.Delay(1000);
                Shot(w, outDir, "2d-compare-table-drawer");
                w.Workspace.Unpin();
                w.ShowTable(false);
                if (graphsScroll != null) graphsScroll.ScrollToHome();

                // Through the toolbar's own button (not the menu's Overlay item), so the picture shows it chosen.
                var layout = Layout(w.ComparePage, "Overlay");
                if (layout != null) layout.IsChecked = true; else { w.Workspace.S.Stacked = false; w.Workspace.FireRebuild(); }
                await Task.Delay(1200);
                Shot(w, outDir, "3-compare-overlay");
                // The Visible range table (P1, P99, time above) in the drawer under the graphs.
                w.ShowTable(true);
                await Task.Delay(600);
                var rangeMode = Layout(w.ComparePage, "Visible range");
                if (rangeMode != null)
                {
                    rangeMode.IsChecked = true;
                    await Task.Delay(1000);
                    Shot(w, outDir, "3b-compare-range-table");
                    var cursorMode = Layout(w.ComparePage, "At the cursor");
                    if (cursorMode != null) cursorMode.IsChecked = true;
                }
                w.ShowTable(false);
                var hist = Layout(w.ComparePage, "Histogram");
                if (hist != null)
                {
                    hist.IsChecked = true;
                    await Task.Delay(600);
                    Shot(w, outDir, "3c-compare-frames-histogram");
                    var pct = Layout(w.ComparePage, "Percentiles");
                    if (pct != null) pct.IsChecked = true;
                }
                var back = Layout(w.ComparePage, "Side by side");
                if (back != null) back.IsChecked = true;
                w.Workspace.S.Stacked = true;

                // Two Time Spy runs: the tests found in them and compared, then lined up at the CPU test. One is opened first
                // (the other side asks for a run), the second one through the picker's own way.
                foreach (var r in w.Workspace.Runs.ToList()) w.Workspace.RemoveRun(r);
                w.Workspace.OpenFile(files[3]);
                for (int i = 0; i < 100 && w.Workspace.Runs.Count < 1; i++) await Task.Delay(100);
                await Task.Delay(1000);
                Shot(w, outDir, "12-compare-one-run");
                var pickList = await RunPicker.ForShot(w.Workspace, 1);
                var pickHost = new Window { Owner = w, Content = pickList, SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None, ShowActivated = false, Background = Ui.Page };
                Ui.SetFont(pickHost);
                pickHost.Show();
                await Task.Delay(500);
                Shot(pickHost, outDir, "12b-compare-run-picker");
                pickHost.Close();
                w.Workspace.Choose(1, files[4], false);
                for (int i = 0; i < 100 && w.Workspace.Runs.Count < 2; i++) await Task.Delay(100);
                await Task.Delay(1500);
                var summaryButton = Layout(w.ComparePage, "Summary");
                var manualButton = Layout(w.ComparePage, "Graphs");
                if (summaryButton == null || manualButton == null) WriteError(outDir, "Compare has no Graphs and Summary buttons.");
                else summaryButton.IsChecked = true;
                await Task.Delay(800);
                Shot(w, outDir, "12h-compare-summary");
                await WideShot(w, outDir, "12c-compare-tests-wide");
                var tests = FindVisual<SegmentsPanel>(w);
                if (tests == null || tests.Table() == null || tests.Table().Rows.Count != 6) WriteError(outDir, "Test by test: the two Time Spy runs do not have three tests each.");
                else
                {
                    if (graphsScroll != null) { graphsScroll.ScrollToVerticalOffset(graphsScroll.VerticalOffset + tests.TranslatePoint(new Point(0, 0), graphsScroll).Y - 8); await Task.Delay(500); }
                    Shot(w, outDir, "12d-compare-tests");
                    w.Width = w.MinWidth;
                    await Task.Delay(700);
                    if (graphsScroll != null) { graphsScroll.ScrollToVerticalOffset(graphsScroll.VerticalOffset + tests.TranslatePoint(new Point(0, 0), graphsScroll).Y - 8); await Task.Delay(500); }
                    Shot(w, outDir, "12e-compare-tests-small");
                    w.Width = 1440;
                    if (graphs.IsVisible || !tests.IsVisible || w.Workspace.Runs[1].Offset == 0) WriteError(outDir, "Summary does not show the summary alone, with the runs lined up.");
                    var testReport = new ReportWindow(w) { ShowActivated = false };
                    testReport.Show();
                    await Task.Delay(1200);
                    Shot(testReport, outDir, "12g-report-tests");
                    testReport.Close();
                    // The CPU test of both runs, each run's third part: a click goes to the graphs by itself.
                    w.Workspace.ShowPart(w.Workspace.Runs.Select(r => r.Parts[2]).ToList());
                    await Task.Delay(1000);
                    Shot(w, outDir, "12f-compare-lined-up-at-cpu-test");
                    if (!graphs.IsVisible || tests.IsVisible || manualButton.IsChecked != true || graphsScroll != null && graphsScroll.VerticalOffset < 100) WriteError(outDir, "A test picked in the summary is not shown on the graphs.");
                    summaryButton.IsChecked = true;
                    await Task.Delay(500);
                    manualButton.IsChecked = true;
                    await Task.Delay(1000);
                    if (graphsScroll != null) graphsScroll.ScrollToHome();
                    await Task.Delay(300);
                    Shot(w, outDir, "12i-compare-manual");
                    if (w.Workspace.Runs[1].Offset != 0) WriteError(outDir, "Comparing manually still lines the runs up.");
                    // The other side's run picked for this side: the two change places.
                    w.Workspace.Choose(0, files[4], false);
                    if (w.Workspace.Runs[0].Rec.Path != files[4] || w.Workspace.Runs[1].Rec.Path != files[3]) WriteError(outDir, "Choosing run B for side A did not swap them.");
                }
                if (graphsScroll != null) graphsScroll.ScrollToHome();

                // Many runs: 24 runs of one benchmark, sorted by the frame rate, three of them opened with their graphs. Then a
                // choice of runs of different benchmarks. The two runs open before come back after.
                var many = await Task.Run(() => MakeMany());
                w.ShowPage("Many runs");
                await Task.Delay(500);
                var manyPage = FindVisual<ManyRunsPage>(w);
                for (int i = 0; i < 150 && (manyPage.Data == null || manyPage.Data.Runs.Count != many.Count); i++) await Task.Delay(100);
                if (manyPage.Data == null || manyPage.Data.Runs.Count != many.Count || manyPage.Data.Mixed) WriteError(outDir, "Many runs does not show the 24 runs of the benchmark with most runs.");
                else
                {
                    await Task.Delay(500);
                    Shot(w, outDir, "13-compare-many-runs");
                    manyPage.ForShot(ManyRuns.Fps, true, 3);
                    await WideShot(w, outDir, "13b-compare-many-runs-wide");
                    manyPage.OpenForShot();
                    for (int i = 0; i < 100 && w.Workspace.Runs.Count < 3; i++) await Task.Delay(100);
                    await Task.Delay(1000);
                    if (w.Workspace.Runs.Count != 3 || w.CurrentPage != "Compare") WriteError(outDir, "The three ticked runs did not open on Compare.");
                    Shot(w, outDir, "13c-compare-many-runs-opened");
                }
                manyPage.Choose(files.Take(5).ToList());
                w.ShowPage("Many runs");
                for (int i = 0; i < 100 && (manyPage.Data == null || manyPage.Data.Runs.Count != 5); i++) await Task.Delay(100);
                await Task.Delay(500);
                Shot(w, outDir, "13d-compare-many-runs-chosen");
                if (manyPage.Data == null || !manyPage.Data.Mixed) WriteError(outDir, "Many runs does not show the five chosen runs.");
                w.ShowPage("Compare");
                foreach (var r in w.Workspace.Runs.ToList()) w.Workspace.RemoveRun(r);
                foreach (var f in new[] { files[4], files[3] }) w.Workspace.OpenFile(f);
                for (int i = 0; i < 100 && w.Workspace.Runs.Count < 2; i++) await Task.Delay(100);
                await Task.Delay(800);
                foreach (var f in many) foreach (var part in new[] { f, FrameLog.PathFor(f), RunMeta.PathFor(f) }) File.Delete(part);

                // The empty Compare page offers the comparison just closed.
                foreach (var r in w.Workspace.Runs.ToList()) w.Workspace.RemoveRun(r);
                await Task.Delay(800);
                Shot(w, outDir, "3b-compare-reopen");
                w.Workspace.Say(LastCompare.Reopen(w.Workspace));
                for (int i = 0; i < 100 && w.Workspace.Runs.Count < 2; i++) await Task.Delay(100);
                await Task.Delay(800);

                w.ShowPage("Shown sensors");
                await Task.Delay(1000);
                Shot(w, outDir, "4-compare-shown-sensors");
                await Page(w, outDir, "Custom sensors", "4b-compare-custom-sensors");
                await Page(w, outDir, "Limits", "4c-compare-limits");

                await Page(w, outDir, "Collector", "5-collector-status", 1500);
                await Page(w, outDir, "Recorded sensors", "5b-collector-sensors");
                await Page(w, outDir, "Captures", "5c-collector-captures");
                OpenFoldOut(w, "When a game starts and ends");
                OpenFoldOut(w, "Games found by their load");
                await Task.Delay(300);
                ScrollToHeading(w, "Game captures");
                await Task.Delay(300);
                Shot(w, outDir, "5c-collector-captures-games");
                ScrollToHeading(w, "Frame times");
                await Task.Delay(300);
                Shot(w, outDir, "5c-collector-captures-end");
                await Page(w, outDir, "Alerts", "5d-collector-alerts");
                await Page(w, outDir, "Storage", "5e-collector-storage");
                await Page(w, outDir, "App", "5f-settings-app");
                await Page(w, outDir, "Overlay", "5g-settings-overlay");
                await Page(w, outDir, "Updates", "5h-settings-updates");
                await Page(w, outDir, "Problems", "5i-settings-problems");

                // The bar of changes not saved yet: another interval and no game captures, given up again after the picture.
                w.ShowPage("Recorded sensors");
                var detailed = Layout(w, "Detailed · every 0.5 s");
                if (detailed != null) detailed.IsChecked = true;
                await Task.Delay(1000);
                Shot(w, outDir, "5j-changes-bar");
                if (w.UnsavedSettings() == null) WriteError(outDir, "The changes bar saw no change.");
                w.DiscardSettings();
                await Task.Delay(300);
                if (w.UnsavedSettings() != null) WriteError(outDir, "Discard left changes: " + string.Join("; ", w.SettingsPages.Changes()));

                // The search's results (a pop-up is a window of its own, so its content is put into one that can be drawn).
                var found = w.SearchForShot("temperature");
                if (found != null)
                {
                    var host = new Window { Owner = w, Content = found, SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None, ShowActivated = false, Background = Ui.Page, Width = 460 };
                    Ui.SetFont(host);
                    host.Show();
                    await Task.Delay(400);
                    Shot(host, outDir, "5k-search");
                    host.Close();
                }
                w.ResetSearchForShot();

                var tray = TrayPanel.ForShot(w);
                tray.Show();
                await Task.Delay(1500);
                Shot(tray, outDir, "5l-tray-panel");
                tray.Close();

                w.ShowPage("Stress test");
                await Task.Delay(1000);
                var stress = Find<StressPage>(w);
                if (stress != null) stress.ShowForShot();
                await Task.Delay(300);
                Shot(w, outDir, "8-stress-test");

                var keys = Shortcuts.ForShot(w);
                keys.Show();
                await Task.Delay(800);
                Shot(keys, outDir, "5d-shortcuts");
                keys.Close();
                var setup = new SetupWindow(w) { ShowActivated = false };
                setup.Show();
                await Task.Delay(1500);
                Shot(setup, outDir, "6-setup");
                setup.Close();

                // The light theme (Settings, App): the window is made again in the light colours with the same runs,
                // then made again in the dark ones for the rest.
                w.Workspace.S.Theme = Theme.Light;
                w.Workspace.S.Save();
                App.Restyle("Home");
                w = App.Shell;
                await Task.Delay(2500);
                Shot(w, outDir, "10-light-home");
                w.ShowPage("Compare");
                await Task.Delay(2000);
                Shot(w, outDir, "10b-light-compare");
                w.ShowPage("Recordings");
                await Task.Delay(1500);
                Shot(w, outDir, "10c-light-recordings");
                await Page(w, outDir, "App", "10d-light-settings-app");
                await Page(w, outDir, "Captures", "10e-light-collector-captures");
                w.Workspace.S.Theme = Theme.Dark;
                w.Workspace.S.Save();
                App.Restyle("Home");
                w = App.Shell;
                await Task.Delay(1500);

                await ManyCores(w, outDir);

                // Home before anything was recorded: no collector, no captures, no sensor list.
                Json.Write(Paths.State, new CollectorState { Running = false, Updated = DateTime.Now.AddDays(-2) });
                File.Delete(Paths.Catalog);
                Directory.Move(Paths.CapturesIn(Paths.Root), Paths.CapturesIn(Paths.Root) + "-hidden");
                w.ShowPage("Home");
                await Task.Delay(2000);
                Shot(w, outDir, "7-home-empty");
                // Compare's two pages without anything to show.
                foreach (var r in w.Workspace.Runs.ToList()) w.Workspace.RemoveRun(r);
                await Page(w, outDir, "Compare", "7b-compare-empty");
                await Page(w, outDir, "Many runs", "7c-many-runs-empty", 1500);
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(Path.Combine(outDir, "error.txt"), ex.ToString()); } catch { }
            }
            finally { Application.Current.Shutdown(); }
        }

        // Two runs of a CPU with 24 cores, every core shown: a picture of its graphs, and how long a frame takes there while
        // the cursor moves, the page scrolls and the graphs are drawn again (a "Timing:" line each in the log). The build
        // machine has no graphics card, so only the difference between two builds says something.
        static async Task ManyCores(MainWindow w, string dir)
        {
            var files = await Task.Run(() => new[] { MakeCores(1), MakeCores(2) });
            foreach (var r in w.Workspace.Runs.ToList()) w.Workspace.RemoveRun(r);
            w.ShowPage("Compare");
            foreach (var f in files) w.Workspace.OpenFile(f);
            for (int i = 0; i < 100 && w.Workspace.Runs.Count < 2; i++) await Task.Delay(100);
            w.Workspace.SelectOnly(w.Workspace.AllSeries().Select(s => s.Id).ToList());
            await Task.Delay(1000);
            ScrollToHeading(w, "CPU  ·  Clocks (MHz)");
            await Task.Delay(500);
            var graphs = FindVisual<ChartsPanel>(w);
            DependencyObject up = graphs;
            while (up != null && !(up is System.Windows.Controls.ScrollViewer)) up = VisualTreeHelper.GetParent(up);
            var scroll = up as System.Windows.Controls.ScrollViewer;
            if (scroll == null || w.Workspace.Groups.Count == 0) { WriteError(dir, "Many cores: no graphs."); return; }
            var ws = w.Workspace;
            double top = scroll.VerticalOffset, span = ws.XMax - ws.XMin;
            await Frames("cursor moving over the graphs of 24 cores", n => ws.SetCursor(ws.XMin + span * (0.2 + 0.6 * (n % 97) / 97.0)));
            await Frames("scrolling the graphs of 24 cores", n => scroll.ScrollToVerticalOffset(top + n % 40 * 3));
            scroll.ScrollToVerticalOffset(top);
            await Frames("drawing the graphs of 24 cores again", n => ws.FireRedraw());
            ws.Pin(ws.XMin + span / 2);
            await Task.Delay(500);
            Shot(w, dir, "14-compare-many-cores");
            ws.Unpin();
            // The same runs with the recommended sensors: no line per core, and the own choice (every core) comes back.
            int every = ws.Selected.Count;
            ws.ShowRecommended();
            if (ws.Groups.Count == 0 || ws.Groups.Any(g => g.Series.Any(s => s.Type != "Fan" && s.Name.Contains("#")))) WriteError(dir, "Recommended shows single cores, or nothing.");
            w.ShowPage("Shown sensors");
            await Task.Delay(800);
            Shot(w, dir, "14c-shown-sensors-recommended");
            ws.ShowOwn();
            if (ws.Selected.Count != every) WriteError(dir, "The own choice of sensors did not come back: " + ws.Selected.Count + " of " + every + ".");
            await Task.Delay(500);
            Shot(w, dir, "14d-shown-sensors-own");
            ws.ShowRecommended();
            w.ShowPage("Compare");
            await Task.Delay(800);
            Shot(w, dir, "14e-compare-recommended");
            // The Clear button, pressed while another file is still being read: nothing may be left or come after.
            ws.RemoveRun(ws.Runs[1]);
            ws.OpenFile(files[1]);
            ws.ClearRuns();
            await Task.Delay(1000);
            if (ws.Runs.Count > 0 || ws.Room != Workspace.MaxRuns) WriteError(dir, "Clear left a run on Compare.");
            Shot(w, dir, "14b-compare-cleared");
            foreach (var f in files) File.Delete(f);
        }

        // Does step(n) once per frame for two seconds and logs the time a frame took.
        static async Task Frames(string what, Action<int> step)
        {
            int n = 0;
            var done = new TaskCompletionSource<bool>();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            EventHandler next = (s, a) => { if (watch.ElapsedMilliseconds < 2000) step(n++); else done.TrySetResult(true); };
            CompositionTarget.Rendering += next;
            await done.Task;
            CompositionTarget.Rendering -= next;
            Log.Info("Timing: " + what + ": " + (watch.Elapsed.TotalMilliseconds / Math.Max(1, n)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms a frame");
            await Task.Delay(300);
        }

        // Half an hour with a clock, a temperature and a load for each of 24 cores.
        static string MakeCores(int seed)
        {
            var cols = new List<SeriesInfo>();
            for (int c = 1; c <= 24; c++)
            {
                cols.Add(S("/intelcpu/0/clock/" + c, "Core #" + c, "Intel Core i9-13980HX", "Cpu", "Clock", "MHz").ToSeries());
                cols.Add(S("/intelcpu/0/temperature/" + c, "Core #" + c, "Intel Core i9-13980HX", "Cpu", "Temperature", "°C").ToSeries());
                cols.Add(S("/intelcpu/0/load/" + c, "Core #" + c, "Intel Core i9-13980HX", "Cpu", "Load", "%").ToSeries());
            }
            // The whole CPU's values, in the same order of types: what Recommended shows instead of the cores.
            cols.Add(S(SensorHub.ClockAvgId, "Core clock (average)", "Intel Core i9-13980HX", "Cpu", "Clock", "MHz").ToSeries());
            cols.Add(S("/intelcpu/0/temperature/0", "CPU Package", "Intel Core i9-13980HX", "Cpu", "Temperature", "°C").ToSeries());
            cols.Add(S("/intelcpu/0/load/0", "CPU Total", "Intel Core i9-13980HX", "Cpu", "Load", "%").ToSeries());
            string dir = Paths.CapturesIn(Paths.Root);
            Directory.CreateDirectory(dir);
            var start = DateTime.Today.AddDays(-50 - seed);
            string path = Path.Combine(dir, start.ToString("yyyy-MM-dd HH-mm-ss") + " Cores.csv");
            var rnd = new Random(seed);
            using (var rec = new RecordingWriter(path, "capture", cols, new[] { new KeyValuePair<string, string>("interval_ms", "1000") }, 0))
            {
                var row = new float[cols.Count];
                for (int t = 0; t < 1800; t++)
                {
                    for (int c = 0; c < row.Length; c++)
                        row[c] = (float)(c % 3 == 0 ? 800 + rnd.NextDouble() * 4600 : c % 3 == 1 ? 45 + c / 6.0 + rnd.NextDouble() * 25 : rnd.NextDouble() * 100);
                    rec.Write(start.AddSeconds(t), row);
                }
                rec.Close("clean");
            }
            return path;
        }

        static async Task Page(MainWindow w, string dir, string page, string name, int wait = 700)
        {
            w.ShowPage(page);
            await Task.Delay(wait);
            Shot(w, dir, name);
        }

        // The toolbar's layout choice with this text.
        static System.Windows.Controls.RadioButton Layout(DependencyObject d, string text)
        {
            if (d == null) return null;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                var rb = c as System.Windows.Controls.RadioButton;
                if (rb != null && text.Equals(rb.Content as string)) return rb;
                var hit = Layout(c, text);
                if (hit != null) return hit;
            }
            return null;
        }

        // Scrolls the shown settings page so the heading with this (English) text is at the top: two pictures of one
        // section show its different parts.
        // Opens the fold-out with this header.
        static void OpenFoldOut(DependencyObject root, string header)
        {
            DependencyObject up = FindText(root, header);
            while (up != null && !(up is System.Windows.Controls.Expander)) up = VisualTreeHelper.GetParent(up);
            if (up != null) ((System.Windows.Controls.Expander)up).IsExpanded = true;
        }

        static void ScrollToHeading(DependencyObject root, string text)
        {
            var heading = FindText(root, text);
            if (heading == null) return;
            DependencyObject up = heading;
            while (up != null && !(up is System.Windows.Controls.ScrollViewer)) up = VisualTreeHelper.GetParent(up);
            var scroll = up as System.Windows.Controls.ScrollViewer;
            if (scroll == null) { heading.BringIntoView(); return; }
            scroll.UpdateLayout();
            scroll.ScrollToVerticalOffset(Math.Max(0, scroll.VerticalOffset + heading.TranslatePoint(new Point(0, 0), scroll).Y - 8));
        }

        static FrameworkElement FindText(DependencyObject d, string text)
        {
            if (d == null) return null;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                var tb = c as System.Windows.Controls.TextBlock;
                if (tb != null && tb.IsVisible && text.Equals(tb.Text)) return tb;
                var hit = FindText(c, text);
                if (hit != null) return hit;
            }
            return null;
        }

        // The first element of this type in the visual tree below d.
        static T FindVisual<T>(DependencyObject d) where T : DependencyObject
        {
            if (d == null) return null;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                var hit = c as T ?? FindVisual<T>(c);
                if (hit != null) return hit;
            }
            return null;
        }

        // The first element of a type in the window (pages are made by MainWindow and not handed out).
        static T Find<T>(DependencyObject d) where T : DependencyObject
        {
            if (d is T found) return found;
            foreach (var c in LogicalTreeHelper.GetChildren(d))
            {
                var dc = c as DependencyObject;
                var hit = dc != null ? Find<T>(dc) : null;
                if (hit != null) return hit;
            }
            return null;
        }

        static void Shot(Window w, string dir, string name)
        {
            var v = w.Content as FrameworkElement;
            if (v == null) return;
            v.UpdateLayout();
            int width = (int)Math.Ceiling(v.ActualWidth), height = (int)Math.Ceiling(v.ActualHeight);
            if (width <= 0 || height <= 0) return;
            var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            // The window's own background first: parts of the content are see-through.
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) dc.DrawRectangle(w.Background ?? Brushes.Black, null, new Rect(0, 0, width, height));
            rtb.Render(dv);
            rtb.Render(v);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(Path.Combine(dir, name + ".png"))) enc.Save(fs);
        }

        // The page as on a large window: the build's screen is small and Windows does not let the window get larger than it,
        // so the content is laid out by hand and put back afterwards.
        static async Task WideShot(Window w, string dir, string name, Action ready = null)
        {
            var v = w.Content as FrameworkElement;
            if (v == null) return;
            // A negative margin, not a width: content wider than its place would be clipped to it.
            var margin = v.Margin;
            v.Margin = new Thickness(margin.Left, margin.Top, margin.Right - Math.Max(0, 1600 - v.ActualWidth), margin.Bottom - Math.Max(0, 960 - v.ActualHeight));
            await Task.Delay(800);
            if (ready != null) { ready(); await Task.Delay(500); }
            Shot(w, dir, name);
            v.Margin = margin;
            await Task.Delay(300);
        }

        // Two captures of the same benchmark (the second cooler, after a fan profile change), an older one of another
        // benchmark and a two-hour session; a sensor list and a collector that seems to run. Returns the Cinebench captures, newest first.
        static List<string> MakeDemo()
        {
            var day = DateTime.Today.AddHours(20);
            string caps = Paths.CapturesIn(Paths.Root), sessions = Paths.SessionsIn(Paths.Root);
            var cols = Sensors.Select(x => x.ToSeries()).ToList();
            string b = Capture(caps, day.AddMinutes(-1440 * 2), "Cinebench R23", "Cinebench", cols, 0, 0, 60);
            string a = Capture(caps, day.AddMinutes(-30), "Cinebench R23", "Cinebench", cols, -6, 250, 68);
            string ts = Capture(caps, day.AddMinutes(-1440 * 3), "3DMark Time Spy", "3DMarkTimeSpy", cols, 2, 0);
            // Two Time Spy runs with their tests (graphics 1, graphics 2, CPU): the newer one cooler and a little faster, on a
            // slower disk, so its tests start later.
            string spyOld = Capture(caps, day.AddMinutes(-1440 * 6), "3DMark", "3DMarkTimeSpy", cols, 0, 0, 100, new[] { 'L', 14, 'G', 62, 'L', 11, 'g', 64, 'L', 9, 'C', 32, 'L', 5 });
            string spyNew = Capture(caps, day.AddMinutes(-1440 * 5), "3DMark", "3DMarkTimeSpy", cols, -5, 80, 104, new[] { 'L', 23, 'G', 62, 'L', 17, 'g', 64, 'L', 13, 'C', 32, 'L', 5 });
            RunMeta.Save(spyOld, new RunMeta { Label = "Stock curve", Score = 18234, ScoreUnit = "points", ScoreSource = "3dmark" });
            RunMeta.Save(spyNew, new RunMeta { Label = "GPU undervolt", Score = 18790, ScoreUnit = "points", ScoreSource = "3dmark" });
            // A third, older Cinebench run with a low clock (an outlier when the three are combined).
            string c = Capture(caps, day.AddMinutes(-1440 * 4), "Cinebench R23", "Cinebench", cols, 3, -700);
            // Notes, tags and scores (RunMeta side files) for the result cards, the Compare header and History.
            RunMeta.Save(a, new RunMeta { Label = "Fans turbo", Tags = new List<string> { "repaste" }, Note = "Fan profile Turbo after a repaste. Side panel off, room 22 °C.", Score = 28512, ScoreUnit = "pts", ScoreSource = "manual" });
            RunMeta.Save(b, new RunMeta { Label = "New paste", Score = 27980, ScoreUnit = "pts", ScoreSource = "manual" });
            RunMeta.Save(c, new RunMeta { Label = "Stock", Tags = new List<string> { "old paste" }, Score = 26410, ScoreUnit = "pts", ScoreSource = "manual" });
            RunMeta.Save(ts, new RunMeta { Score = 18234, ScoreUnit = "points", ScoreSource = "3dmark" });
            string session = Session(sessions, day.AddHours(-3), cols);
            // The catalog also has the memory's size sensors (not recorded), as LibreHardwareMonitor lists them.
            var catalog = Sensors.Select(x => { var c = S(x.Id, x.Name, x.Hardware, x.HardwareType, x.Type, x.Unit); c.Value = Idle(x, new Random(1)); return c; }).ToList();
            catalog.Add(new SensorInfo { Id = "/ram/data/0", Name = "Memory Used", Hardware = "Total Memory", HardwareType = "Memory", Type = "Data", Unit = "GB", Value = 12.4 });
            catalog.Add(new SensorInfo { Id = "/ram/data/1", Name = "Memory Available", Hardware = "Total Memory", HardwareType = "Memory", Type = "Data", Unit = "GB", Value = 19.3 });
            Json.Write(Paths.Catalog, new SensorCatalog { Updated = DateTime.Now, Sensors = catalog });
            var found = new FoundGames();
            found.Add(new FoundGame { Name = "Factorio", Process = "factorio", Path = @"D:\Hry\Factorio\bin\x64\factorio.exe", Found = DateTime.Now });
            found.Add(new FoundGame { Name = "OpenTTD", Process = "openttd", Path = @"D:\Hry\OpenTTD\openttd.exe", Found = DateTime.Now });
            found.Save();
            Json.Write(Paths.State, new CollectorState
            {
                Running = true, Pid = Environment.ProcessId, Version = "0.0.2", AsService = true, Started = DateTime.Now.AddHours(-3), Updated = DateTime.Now.AddHours(1),
                IntervalMs = 1000, Columns = Sensors.Length, SessionPath = session, RecordingsBase = Paths.Root
            });
            return new List<string> { a, b, c, spyOld, spyNew };
        }

        // 24 short runs of one benchmark with different settings, for Many runs. Deleted again after its pictures.
        static List<string> MakeMany()
        {
            var cols = Sensors.Select(x => x.ToSeries()).ToList();
            var names = new[] { "Stock", "CO -10", "CO -20", "CO -30", "GPU -50 mV", "GPU -75 mV", "GPU -100 mV", "Fans turbo" };
            var list = new List<string>();
            for (int i = 0; i < 24; i++)
            {
                double gain = i % 8 * 0.6 + i / 8 * 1.5 + i * 7 % 5 * 0.3;
                string f = Capture(Paths.CapturesIn(Paths.Root), DateTime.Today.AddDays(-40 + i).AddHours(19), "3DMark Speed Way", "3DMarkSpeedWay", cols, -gain, gain * 12, 80 + gain, new[] { 'L', 8, 'G', 40, 'L', 4 });
                RunMeta.Save(f, new RunMeta { Label = names[i % 8] + (i < 8 ? "" : i < 16 ? ", new paste" : ", new driver"), Score = Math.Round(5900 + gain * 45), ScoreUnit = "points", ScoreSource = "3dmark" });
                list.Add(f);
            }
            return list;
        }

        static float Idle(SensorInfo s, Random r)
        {
            switch (s.Type)
            {
                case "Temperature": return (float)(s.Id.Contains("nvme") ? 38 : s.Id.Contains("gpu") ? 44 : 47) + (float)r.NextDouble();
                case "Load": return s.Id.Contains("ram") ? 38 : (float)(2 + r.NextDouble() * 3);
                case "Power": return s.Id.Contains("gpu") ? 9 : 7 + (float)r.NextDouble();
                case "Clock": return s.Id.Contains("gpu") ? 210 : 1200 + (float)r.NextDouble() * 300;
                case "Fan": return 1450;
            }
            return 0;
        }

        // pre-roll 60 s idle, benchmark 600 s, post-roll 60 s, one sample a second.
        static string Capture(string dir, DateTime start, string bench, string process, IList<SeriesInfo> cols, double tempShift, double clockShift, double fps = 0, int[] plan = null)
        {
            // plan: the parts of a 3DMark run as pairs of what and seconds: L loading, G and g the two graphics tests, C the
            // CPU test. Without one: ten minutes of CPU load.
            int end = 660;
            var parts = new List<char>();
            if (plan != null)
            {
                for (int i = 0; i + 1 < plan.Length; i += 2) parts.AddRange(Enumerable.Repeat((char)plan[i], plan[i + 1]));
                end = 60 + parts.Count;
            }
            var sensorCols = cols;
            if (fps > 0) cols = cols.Concat(FrameSeries.All()).ToList();
            var frameTimes = new List<float>();
            var fr = new Random(7 + (int)fps);
            // The frames file is opened before the recording, which would otherwise make the folder.
            Directory.CreateDirectory(dir);
            FrameLogWriter frames = fps > 0 ? new FrameLogWriter(FrameLog.PathFor(Path.Combine(dir, start.ToString("yyyy-MM-dd HH-mm-ss") + " " + bench + ".csv")), 0) : null;
            string path = Path.Combine(dir, start.ToString("yyyy-MM-dd HH-mm-ss") + " " + bench + ".csv");
            var meta = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("benchmark", bench), new KeyValuePair<string, string>("process", process),
                new KeyValuePair<string, string>("interval_ms", "1000"), new KeyValuePair<string, string>("pre_roll_s", "60"), new KeyValuePair<string, string>("post_roll_s", "60")
            };
            // RogControl's settings (RogControlState): the older Cinebench run at the stock curve, the newer one undervolted.
            meta.Add(new KeyValuePair<string, string>("rog.profile", tempShift < 0 ? "Silent" : "Performance"));
            meta.Add(new KeyValuePair<string, string>("rog.powerMode", tempShift < 0 ? "Silent" : "Turbo"));
            meta.Add(new KeyValuePair<string, string>("rog.curveOptimizer", tempShift < 0 ? "-20" : "0"));
            var r = new Random(bench.Length * 7 + (int)tempShift);
            using (var w = new RecordingWriter(path, "capture", cols, meta, 0))
            {
                var row = new float[cols.Count];
                for (int t = 0; t < end + 60; t++)
                {
                    if (t == 60) w.Event(start.AddSeconds(t), "start: " + bench + " (" + process + ")");
                    if (t == end) w.Event(start.AddSeconds(t), "end: " + bench);
                    // The undervolted run: corrected hardware errors and an alert, drawn red and orange.
                    if (tempShift < 0 && (t == 320 || t == 470)) w.Event(start.AddSeconds(t), "whea: 19 Corrected hardware error, Processor Core");
                    if (tempShift > 0 && t == 200) w.Event(start.AddSeconds(t), "alert: CPU temperature above 95 °C for 10 s (97.4 °C)");
                    bool run = t >= 60 && t < end;
                    char part = run && plan != null ? parts[t - 60] : ' ';
                    bool gpuTest = part == 'G' || part == 'g';
                    double inRun = run ? t - 60 : 0, after = t >= end ? t - end : 0;
                    // Turbo for 56 s, then the long-term power limit; heat follows with a lag; cooling after the end.
                    double cpuPower = run ? (inRun < 56 ? 157 : 115) : 8;
                    double heat = run ? 1 - Math.Exp(-inRun / 35.0) : 0;
                    double cool = t >= end ? Math.Exp(-after / 12.0) : 1;
                    double cpuTemp = run ? 48 + (inRun < 56 ? 50 * heat : 42 + 6 * Math.Exp(-(inRun - 56) / 20.0)) : (t >= end ? 48 + 42 * cool : 47);
                    cpuTemp += tempShift * (run ? 1 : 0.2);
                    double gpuLoad = run ? 18 : 1;
                    double gpuTemp = 45 + (run ? 9 * heat : 0) + tempShift * 0.3, target = fps;
                    if (part != ' ')
                    {
                        cpuPower = part == 'C' ? 142 : gpuTest ? 58 : 46;
                        cpuTemp = (part == 'C' ? 86 : gpuTest ? 68 : 60) + tempShift * 0.4;
                        gpuLoad = gpuTest ? 97 : part == 'C' ? 21 : 12;
                        gpuTemp = (gpuTest ? 71 : 56) + tempShift;
                        target = part == 'G' ? fps * 1.08 : part == 'g' ? fps * 0.93 : part == 'C' ? 41 : 60;
                    }
                    for (int c = 0; c < sensorCols.Count; c++)
                    {
                        var s = Sensors[c];
                        double n = r.NextDouble() - 0.5, v;
                        switch (s.Id)
                        {
                            case "/intelcpu/0/temperature/0": v = cpuTemp + n * 1.5; break;
                            case "/intelcpu/0/temperature/1": v = cpuTemp - 2 + n * 2.5; break;
                            case "/intelcpu/0/temperature/2": v = cpuTemp - 3.5 + n * 2.5; break;
                            case "/intelcpu/0/load/0": v = gpuTest ? 24 + n * 8 : part == 'L' ? 31 + n * 14 : run ? 99 + n : 3 + n * 2; break;
                            case "/intelcpu/0/power/0": v = cpuPower + n * 4; break;
                            case "/intelcpu/0/clock/1": v = (run ? (inRun < 56 ? 4900 : 4300) + clockShift : 1400) + n * 120; break;
                            case "/gpu-nvidia/0/temperature/0": v = gpuTemp + n; break;
                            case "/gpu-nvidia/0/load/0": v = gpuLoad + n * 3; break;
                            case "/gpu-nvidia/0/clock/0": v = gpuTest ? 2520 + clockShift + n * 40 : run ? 1200 + n * 60 : 210; break;
                            case "/gpu-nvidia/0/power/0": v = gpuTest ? 285 + tempShift * 3 + n * 30 : run ? (plan != null ? 48 : 22) + n * 2 : 9 + n; break;
                            case "/ram/load/0": v = (run ? 46 : 38) + n; break;
                            case "/nvme/0/temperature/0": v = 38 + (run ? 3 * heat : 0) + n * 0.4; break;
                            case "/lpc/nct6798d/0/fan/0": v = run ? 1450 + 3100 * heat + tempShift * -60 : (t >= end ? 1450 + 3100 * cool : 1450); break;
                            default: v = 0; break;
                        }
                        row[c] = (float)v;
                    }
                    if (frames != null)
                    {
                        // Frames of this second: around the target rate, with a few hitches while the run heats up.
                        int n = 0;
                        double sum = 0, max = 0, lat = 0;
                        for (double ms = 0; ms < 1000;)
                        {
                            double ft = 1000.0 / target * (0.9 + 0.2 * fr.NextDouble());
                            if (fr.NextDouble() < 0.004) ft *= 3.5;
                            frames.Add(t + ms / 1000.0, ft, ft * 1.6, ft * 2.4);
                            frameTimes.Add((float)ft);
                            ms += ft; sum += ft; n++; lat += ft * 1.6;
                            if (ft > max) max = ft;
                        }
                        int c0 = sensorCols.Count;
                        row[c0] = (float)(1000.0 * n / sum);
                        row[c0 + 1] = (float)(sum / n);
                        row[c0 + 2] = (float)max;
                        row[c0 + 3] = (float)(lat / n);
                        row[c0 + 4] = (float)(lat / n * 1.5);
                    }
                    w.Write(start.AddSeconds(t), row);
                }
                if (frames != null)
                {
                    frames.Dispose();
                    var st = FrameStats.Of(frameTimes);
                    foreach (var kv in FrameCapture.SummaryMeta(st, 1.6 * st.AvgMs, 2.4 * st.AvgMs)) w.Meta(kv.Key, kv.Value);
                }
            }
            File.SetLastWriteTime(path, start.AddSeconds(end + 60));
            return path;
        }

        static string Session(string dir, DateTime start, IList<SeriesInfo> cols)
        {
            string path = Path.Combine(dir, start.ToString("yyyy-MM-dd HH-mm-ss") + ".csv");
            var r = new Random(5);
            using (var w = new RecordingWriter(path, "session", cols, new[] { new KeyValuePair<string, string>("interval_ms", "1000") }, 0))
            {
                var row = new float[cols.Count];
                for (int t = 0; t < 7200; t += 2)
                {
                    // Office work with a game between 40 and 80 minutes.
                    bool game = t > 2400 && t < 4800;
                    for (int c = 0; c < cols.Count; c++)
                    {
                        var s = Sensors[c];
                        double n = r.NextDouble() - 0.5;
                        float v = Idle(s, r);
                        if (game)
                        {
                            if (s.Type == "Temperature" && !s.Id.Contains("nvme")) v += s.Id.Contains("gpu") ? 30 : 22;
                            if (s.Type == "Load") v = s.Id.Contains("gpu") ? 92 : s.Id.Contains("ram") ? 61 : 35;
                            if (s.Type == "Power") v = s.Id.Contains("gpu") ? 140 : 45;
                            if (s.Type == "Clock") v = s.Id.Contains("gpu") ? 2250 : 4400;
                            if (s.Type == "Fan") v = 3900;
                        }
                        row[c] = v + (float)(n * 2);
                    }
                    w.Write(start.AddSeconds(t), row);
                }
                w.Close("clean");
            }
            return path;
        }
    }
}
