using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MetricLens.Collector;
using MetricLens.Tools;
using Microsoft.Win32;

namespace MetricLens.Viewer
{
    // Stress test: runs y-cruncher's stress test or Cinebench's multi-core test for 5 to 60 minutes and records it as a
    // manual capture named after the test ("Stress y-cruncher 10 min"), so it shows up with the benchmark results.
    // The viewer runs as administrator, so what it starts runs elevated: y-cruncher only as the pinned download in the
    // admin-only tools folder (every pinned file checked and held open without write sharing while it runs), Cinebench
    // only from a folder only administrators can change (WinAcl.WhoMayChange, as for the collector service). Started by
    // full path, never through the shell, inside a job object, and its whole process tree is ended when the time is up,
    // on Stop, and when MetricLens quits.
    public sealed class StressPage : Page
    {
        readonly Workspace _ws;
        readonly RadioButton _yc = new RadioButton { Content = Loc.T("y-cruncher"), ToolTip = Loc.T("y-cruncher's component stress test: CPU and memory under all its algorithms. Downloaded once, pinned like PresentMon.") };
        readonly RadioButton _cb = new RadioButton { Content = Loc.T("Cinebench"), ToolTip = Loc.T("Cinebench's multi-core test, repeated. Use your own installed Cinebench (from Maxon).") };
        readonly RadioButton[] _len;
        readonly TextBlock _ycState = Ui.Status(), _cbState = Ui.Status(), _run = new TextBlock { FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0) };
        readonly TextBlock _runNote = Ui.Status();
        readonly Button _getYc = Ui.Button(Loc.T("Get y-cruncher")), _pickCb = Ui.Button(Loc.T("Choose Cinebench.exe…"));
        readonly Button _start = Ui.Primary(Ui.Button(Loc.T("Start"))), _stop = Ui.Button(Loc.T("Stop"));
        readonly StackPanel _ycBox, _cbBox;
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

        // The running test.
        Process _proc;
        ProcessJob _job;
        readonly List<ToolFile> _held = new List<ToolFile>();
        string _tool = "", _exe = "";
        List<string> _args;
        DateTime _started;
        int _minutes, _restarts;
        bool _starting;

        public StressPage(Workspace ws) : base(null)
        {
            _ws = ws;
            var s = ws.S;
            int[] mins = StressTest.Minutes;
            _len = new RadioButton[mins.Length];
            for (int i = 0; i < mins.Length; i++)
            {
                int m = mins[i];
                _len[i] = new RadioButton { Content = Loc.F("{0} min", m), IsChecked = s.StressMinutes == m };
                _len[i].Checked += (a, b) => { s.StressMinutes = m; s.Save(); };
            }
            if (!StressTest.ValidMinutes(s.StressMinutes)) _len[1].IsChecked = true;
            (s.StressTool == StressTest.Cinebench ? _cb : _yc).IsChecked = true;
            _yc.Checked += (a, b) => { s.StressTool = StressTest.YCruncher; s.Save(); ShowTool(); };
            _cb.Checked += (a, b) => { s.StressTool = StressTest.Cinebench; s.Save(); ShowTool(); };

            _getYc.ToolTip = Loc.F("Downloads y-cruncher {0} (Alexander J. Yee; free for non-commercial use) from its GitHub release into {1}, checks the zip and every program in it against the SHA-256 built into MetricLens, and only then puts it in place.", PinnedTool.YCruncher.Version, PinnedTool.YCruncher.Dir);
            _getYc.Click += async (a, b) =>
            {
                _getYc.IsEnabled = false;
                string why = await ToolDownload.GetAsync(PinnedTool.YCruncher, m => { _ycState.Text = m; _ycState.Foreground = Ui.Muted; });
                _getYc.IsEnabled = true;
                if (why != null) MessageBox.Show(Window.GetWindow(this), why, Loc.T("y-cruncher"), MessageBoxButton.OK, MessageBoxImage.Warning);
                await CheckTools();
            };
            _pickCb.Click += async (a, b) =>
            {
                var dlg = new OpenFileDialog { Filter = Loc.T("Cinebench|Cinebench*.exe"), Title = Loc.T("Choose Cinebench.exe") };
                if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
                s.CinebenchPath = dlg.FileName;
                s.Save();
                await CheckTools();
            };
            _start.Click += (a, b) => Start();
            _stop.Click += (a, b) => Stop(Loc.K("stopped"));
            _ycBox = Ui.Stack(_ycState, Ui.Buttons(_getYc));
            _cbBox = Ui.Stack(_cbState, Ui.Buttons(_pickCb));
            var card = Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("Program")),
                Ui.Row(null, Ui.Segmented("stresstool", _yc, _cb)),
                _ycBox,
                _cbBox,
                Ui.Section(Loc.T("Length")),
                Ui.Segmented("stresslen", _len),
                Ui.Buttons(_start, _stop),
                _run,
                _runNote));
            card.HorizontalAlignment = HorizontalAlignment.Left;
            card.MaxWidth = 760;
            var note = Ui.Note(Loc.T("The CPU runs at full power for the whole time: watch the temperatures on Home, and press Stop if something looks wrong. The test program opens its own window; closing it ends the test too. The result is in Results, named after the test."));
            Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = Ui.Stack(card, note) });
            _timer.Tick += (a, b) => Tick();
            ShowTool();
            ShowRun();
            IsVisibleChanged += async (a, b) => { if (IsVisible) await CheckTools(); };
            // Quitting MetricLens ends the test (the job object would end it anyway) and the capture.
            if (Application.Current != null) Application.Current.Exit += OnExit;
        }

        void OnExit(object sender, ExitEventArgs e) { StopForQuit(); }

        // Before the window is made again for a new look (never while a test runs): the application must not keep this page,
        // and with it the old window and its runs, in memory.
        internal void Retire() { if (Application.Current != null) Application.Current.Exit -= OnExit; }

        // From the program's start until its end is handled (Stop), also in the moment between two Cinebench starts.
        internal bool Running { get { return _busy; } }

        // MetricLens quits: ends the test and its capture.
        internal void StopForQuit() { Stop(Loc.K("MetricLens closed")); }

        void ShowTool()
        {
            bool yc = _yc.IsChecked == true;
            _ycBox.Visibility = yc ? Visibility.Visible : Visibility.Collapsed;
            _cbBox.Visibility = yc ? Visibility.Collapsed : Visibility.Visible;
        }

        bool _checking;

        // Both tools' state, read and checked on a worker (hashes and permissions).
        async Task CheckTools()
        {
            if (_checking || Running) return;
            _checking = true;
            try
            {
                string path = _ws.S.CinebenchPath ?? "";
                bool ready = false, missing = false;
                var r = await Task.Run(() => Tuple.Create(ToolDownload.Describe(PinnedTool.YCruncher, out ready, out missing), CinebenchProblem(path)));
                _ycState.Text = Loc.F("y-cruncher: {0}.", r.Item1);
                _ycState.Foreground = ready ? Ui.Good : missing ? Ui.Muted : Ui.Warn;
                _getYc.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
                _cbState.Text = path.Length == 0 ? Loc.T("Choose your Cinebench.exe (Cinebench R23 or 2024, installed from Maxon).") : r.Item2 == null ? Loc.F("Cinebench: {0}", path) : r.Item2;
                _cbState.Foreground = path.Length == 0 ? Ui.Muted : r.Item2 == null ? Ui.Good : Ui.Warn;
            }
            finally { _checking = false; }
        }

        // Null when this Cinebench may be started by the elevated viewer: the path checks, then its folder (everything in
        // it, and the folders above it) may be changed only by Administrators, SYSTEM and TrustedInstaller.
        static string CinebenchProblem(string path)
        {
            if (string.IsNullOrEmpty(path)) return Loc.T("Choose Cinebench.exe first.");
            string why = StressTest.CinebenchPathProblem(path);
            if (why != null) return why;
            try
            {
                string folder = Path.GetDirectoryName(path);
                string who = WinAcl.WhoMayChange(folder);
                if (who != null)
                    return Loc.F("Not started from {0}: MetricLens runs as administrator, so it starts programs only from a folder only administrators can change ({1}). Install Cinebench into Program Files (or copy its folder to {2}) and choose it there.", folder, who, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Cinebench"));
                return null;
            }
            catch (Exception ex) { return Loc.F("The folder of {0} could not be checked: {1}", path, ex.Message); }
        }

        async void Start()
        {
            if (Running || _starting) return;
            var st = CollectorState.Load();
            if (st == null || !st.IsAlive()) { Say(Loc.T("The collector is not running: start it (Record in the left menu), so the test is recorded.")); return; }
            if (st.CaptureName.Length > 0) { Say(Loc.F("A capture runs already ({0}). Stop it first.", st.CaptureName)); return; }
            bool yc = _yc.IsChecked == true;
            int minutes = _ws.S.StressMinutes;
            if (!StressTest.ValidMinutes(minutes)) minutes = 10;
            _starting = true;
            _start.IsEnabled = false;
            bool capture = false;
            try
            {
                string cbPath = _ws.S.CinebenchPath ?? "";
                var held = new List<ToolFile>();
                string why = await Task.Run(() => yc ? PinnedTool.YCruncher.VerifyAndHold(held) : CinebenchProblem(cbPath));
                if (why != null)
                {
                    foreach (var h in held) h.Dispose();
                    Say(yc && !Directory.Exists(PinnedTool.YCruncher.Dir) ? Loc.T("Get y-cruncher first.") : why);
                    return;
                }
                _held.AddRange(held);
                _tool = yc ? StressTest.YCruncher : StressTest.Cinebench;
                _exe = yc ? PinnedTool.YCruncher.ExePath : cbPath;
                _args = yc ? StressTest.YCruncherArguments(minutes) : StressTest.CinebenchArguments(minutes);
                _minutes = minutes;
                _restarts = 0;
                string name = StressTest.CaptureName(_tool, minutes);
                CollectorCommand.Send(CollectorCommand.CaptureStart, name);
                capture = true;
                _started = DateTime.UtcNow;
                _job = ProcessJob.Create();
                why = Launch();
                if (why != null)
                {
                    CollectorCommand.Send(CollectorCommand.CaptureStop, "");
                    Cleanup();
                    Say(why);
                    return;
                }
                // Busy while it runs: a new look (theme or language) makes the main window again, which would lose this
                // page and with it the test; the rebuild waits, and closing asks to wait until the test ends.
                _ws.BeginBusy(Loc.T("the stress test"));
                _busy = true;
                Log.Info("Stress test started: " + name + " (" + _exe + ")");
                Say(Loc.F("Stress test running: {0}. The collector records it as a capture.", name));
                _timer.Start();
            }
            catch (Exception ex)
            {
                // The capture was asked for already: without a test it would run until somebody stops it.
                if (capture) { try { CollectorCommand.Send(CollectorCommand.CaptureStop, ""); } catch (Exception stop) { Log.Warn("Capture stop not sent: " + stop.Message); } }
                Cleanup();
                Say(Loc.F("The stress test could not be started: {0}", ex.Message));
            }
            finally
            {
                _starting = false;
                ShowRun();
            }
        }

        // Starts the program by its full path, without the shell, in the job object. Null when it runs.
        string Launch()
        {
            try
            {
                var psi = new ProcessStartInfo(_exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(_exe) };
                foreach (var a in _args) psi.ArgumentList.Add(a);
                var p = Process.Start(psi);
                if (p == null) return Loc.F("{0} did not start.", _tool);
                if (_job != null) _job.Add(p);
                _proc = p;
                return null;
            }
            catch (Exception ex) { return Loc.F("{0} could not be started: {1}", _tool, ex.Message); }
        }

        void Tick()
        {
            if (!_busy) { _timer.Stop(); return; }
            double left = _minutes * 60 - (DateTime.UtcNow - _started).TotalSeconds;
            bool exited;
            try { exited = _proc == null || _proc.HasExited; } catch { exited = true; }
            if (left <= 0) { Stop(Loc.K("finished")); return; }
            if (exited)
            {
                // Cinebench ends after its minimum time or a closed window; y-cruncher when its time limit is reached.
                // Cinebench is started again while time is left (at most a few times: a closed window means stop).
                if (_tool == StressTest.Cinebench && _restarts < 3 && left > 30)
                {
                    if (_proc != null) { try { _proc.Dispose(); } catch { } }
                    _proc = null;
                    _restarts++;
                    string why = Launch();
                    if (why == null) { ShowRun(); return; }
                    Log.Warn(why);
                }
                Stop(Loc.F("{0} ended", _tool));
                return;
            }
            ShowRun();
        }

        // Ends the program's whole process tree and the capture. Also without a program (Cinebench did not start again):
        // the capture and "busy" must end all the same.
        void Stop(string why)
        {
            if (!_busy) return;
            _timer.Stop();
            try { if (_proc != null && !_proc.HasExited) _proc.Kill(true); } catch (Exception ex) { Log.Warn("Stress test not ended: " + ex.Message); }
            try { CollectorCommand.Send(CollectorCommand.CaptureStop, ""); } catch (Exception ex) { Log.Warn("Capture stop not sent: " + ex.Message); }
            double ran = (DateTime.UtcNow - _started).TotalSeconds;
            Log.Info("Stress test ended (" + why + ") after " + Ui.Dur(ran));
            Cleanup();
            Say(Loc.F("Stress test {0} after {1} (m:ss). The capture is on Home and in Recordings.", Loc.Of(why), Ui.Dur(ran)));
            ShowRun();
        }

        void Cleanup()
        {
            if (_proc != null) { try { _proc.Dispose(); } catch { } _proc = null; }
            // Closing the job ends anything of the test that is still running.
            if (_job != null) { _job.Dispose(); _job = null; }
            foreach (var h in _held) h.Dispose();
            _held.Clear();
            if (_busy) { _busy = false; _ws.EndBusy(); }
        }

        bool _busy;

        void ShowRun()
        {
            bool running = Running;
            _start.IsEnabled = !running && !_starting;
            ShowButtons(running);
            _yc.IsEnabled = _cb.IsEnabled = !running;
            foreach (var l in _len) l.IsEnabled = !running;
            if (!running) { _run.Text = ""; _runNote.Text = Loc.T("Start records a manual capture while the test runs; the collector must be running."); return; }
            double ran = (DateTime.UtcNow - _started).TotalSeconds;
            _run.Text = Loc.F("Running {0}: {1} of {2}", _tool, Ui.Dur(ran), Ui.Dur(_minutes * 60));
            _runNote.Text = Loc.F("Recording the capture '{0}'.", StressTest.CaptureName(_tool, _minutes)) + (_restarts > 0 ? Loc.F(" Started again {0}×.", _restarts) : "");
        }

        // Only the button that can be used now; the keyboard focus moves with it.
        void ShowButtons(bool running)
        {
            Button show = running ? _stop : _start, hide = running ? _start : _stop;
            bool focus = hide.IsKeyboardFocused;
            show.Visibility = Visibility.Visible;
            if (focus) show.Focus();
            hide.Visibility = Visibility.Collapsed;
        }

        void Say(string m)
        {
            _ws.Say(m);
            _runNote.Text = m;
        }

        // For the UI pictures: the page as it looks while a test runs.
        internal void ShowForShot()
        {
            _ycState.Text = Loc.F("y-cruncher: ready (y-cruncher {0}, checked against its pinned SHA-256).", PinnedTool.YCruncher.Version);
            _ycState.Foreground = Ui.Good;
            _getYc.Visibility = Visibility.Collapsed;
            ShowButtons(true);
            _run.Text = Loc.T("Running y-cruncher: 3:12 of 10:00");
            _runNote.Text = Loc.F("Recording the capture '{0}'.", StressTest.CaptureName(StressTest.YCruncher, 10));
        }
    }
}
