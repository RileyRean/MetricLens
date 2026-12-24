using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MetricLens.Collector;
using MetricLens.Data;
using Microsoft.Win32;

namespace MetricLens.Viewer
{
    // First start (and whenever something MetricLens needs is missing): installs the PawnIO driver and the collector
    // service, so recording starts with every start of Windows without anything else to do, and asks where to keep the
    // recordings and how long. Shown again from Settings ("Run setup").
    public sealed class SetupWindow : Window
    {
        readonly MainWindow _main;
        readonly CollectorSettings _s = CollectorSettings.Load();
        readonly CheckBox _pawn = Ui.Check(Loc.T("Install the PawnIO driver (CPU temperatures, clocks and power)"));
        readonly CheckBox _service = Ui.Check(Loc.T("Record automatically from every start of Windows (install the collector service)"));
        readonly TextBlock _pawnState = Ui.Status();
        readonly TextBlock _serviceState = Ui.Status();
        DrivePicker _drive;
        bool _running;
        readonly TextBlock _folderState = Ui.Status();
        readonly CheckBox _moveOld = Ui.Check(Loc.T("Move the recordings that are already there to this folder"));
        readonly TextBox _sessionDays = Ui.Number(), _captureDays = Ui.Number();
        readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        readonly Button _go = Ui.Primary(Ui.Button(Loc.T("Set up")));
        readonly Button _later = Ui.Button(Loc.T("Not now"));

        public SetupWindow(MainWindow main)
        {
            _main = main;
            Owner = main;
            Title = Loc.T("Set up MetricLens");
            Width = 720;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = Ui.Page;

            bool pawn = PawnIo.IsInstalled();
            string svc = ServiceControl.State();
            bool installed = svc != "not installed" && svc != "unknown";
            _pawn.IsChecked = !pawn;
            _pawn.IsEnabled = !pawn;
            _pawnState.Text = pawn ? Loc.T("Installed.") : Loc.T("Not installed: without it the CPU's temperatures, clocks and power cannot be read. GPU, load and battery sensors work without it. RogControl uses the same driver.");
            _pawnState.Foreground = pawn ? Ui.Good : Ui.Warn;
            _service.IsChecked = !installed;
            _service.IsEnabled = !installed;
            _serviceState.Text = installed ? Loc.F("Installed ({0}).", svc) : Loc.T("Not installed: nothing is recorded unless MetricLens's collector runs. It starts with Windows, before anyone signs in, and uses little CPU time.");
            _serviceState.Foreground = installed ? Ui.Good : Ui.Warn;

            // Under their tick boxes' texts.
            _pawnState.Margin = _serviceState.Margin = new Thickness(26, 0, 0, 4);

            _drive = new DrivePicker(_s.RecordingsFolder);
            _drive.Changed += () => CheckFolder();
            _moveOld.IsChecked = true;
            // While the setup installs and moves, the window stays open (it reports when it is done).
            Closing += (s, a) => { if (_running) a.Cancel = true; };
            _sessionDays.Text = _s.KeepSessionsDays.ToString(CultureInfo.InvariantCulture);
            _captureDays.Text = _s.KeepCapturesDays.ToString(CultureInfo.InvariantCulture);

            var page = new StackPanel { Margin = new Thickness(18, 14, 18, 6) };
            page.Children.Add(new TextBlock { Text = Loc.T("Record your PC from every start, compare any two moments"), FontSize = 17, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            page.Children.Add(Ui.Note(Loc.T("MetricLens keeps a log of your sensors from every start of Windows, saves each benchmark run with the minute before and after, and lets you open any of them later to compare. Setting it up takes a minute.")));
            page.Children.Add(Ui.Card(Ui.Stack(Ui.Title(Loc.T("1. What MetricLens needs")), _pawn, _pawnState, _service, _serviceState)));
            page.Children.Add(Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("2. Where to keep the recordings")),
                Ui.Note(Loc.T("The standard folder, or a MetricLens folder at the top of another drive, which MetricLens creates locked so only administrators can change it. Each day of recording takes tens of megabytes (Recorded sensors shows an estimate for your sensors).")),
                Ui.Row(null, _drive),
                _folderState,
                _moveOld)));
            page.Children.Add(Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("3. How long to keep them")),
                Ui.Row(Loc.T("Delete everyday recordings after"), _sessionDays, new TextBlock { Text = Loc.T("days"), VerticalAlignment = VerticalAlignment.Center }),
                Ui.Row(Loc.T("Delete benchmark captures after"), _captureDays, new TextBlock { Text = Loc.T("days (0 = never)"), VerticalAlignment = VerticalAlignment.Center }),
                Ui.Note(Loc.T("Recordings you keep (right-click a recording, Keep) are never deleted: name them, for example 'Before repaste', to compare over months.")))));

            _go.Click += async (s, a) => await Run();
            _later.Click += (s, a) =>
            {
                _main.Workspace.S.SetupDismissed = true;
                _main.Workspace.S.Save();
                Close();
            };
            var bar = new DockPanel { Margin = new Thickness(18, 4, 18, 14) };
            var buttons = Ui.Buttons(_go, _later);
            buttons.Margin = new Thickness(0);
            DockPanel.SetDock(buttons, Dock.Right);
            bar.Children.Add(buttons);
            bar.Children.Add(_status);
            var body = new DockPanel();
            DockPanel.SetDock(bar, Dock.Bottom);
            body.Children.Add(bar);
            body.Children.Add(page);
            Content = Chrome.Frame(this, Loc.T("Set up MetricLens"), null, false, body);
            CheckFolder();
        }

        // Whether MetricLens should show this window at start: on the first start, and later while something it needs is
        // missing, until the user said "Not now".
        public static bool Needed(ViewerSettings v)
        {
            if (v.SetupDismissed) return false;
            if (!v.SetupDone) return true;
            string svc = ServiceControl.State();
            return !PawnIo.IsInstalled() || svc == "not installed";
        }

        bool CheckFolder()
        {
            string value = _drive.Value;
            string target = value.Length == 0 ? Paths.Root : value;
            string why = "";
            bool ok = value.Length == 0 || CollectorSettings.CheckRecordingsFolder(value, out why);
            _folderState.Text = ok ? Loc.F("Recordings will be kept in {0}.", target) : why;
            _folderState.Foreground = ok ? Ui.Muted : Ui.Bad;
            bool changed = !Paths.SameFolder(target, Paths.RecordingsBase(_s));
            _moveOld.Visibility = ok && changed ? Visibility.Visible : Visibility.Collapsed;
            _go.IsEnabled = ok;
            return ok;
        }

        async Task Run()
        {
            if (!CheckFolder()) return;
            int sessions, captures;
            if (!int.TryParse(_sessionDays.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out sessions) || sessions < 1 || sessions > 3650) { _status.Text = Loc.T("Everyday recordings: 1 to 3650 days."); return; }
            if (!int.TryParse(_captureDays.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out captures) || captures < 0 || captures > 3650) { _status.Text = Loc.T("Captures: 0 to 3650 days."); return; }
            _go.IsEnabled = false;
            _later.IsEnabled = false;
            _running = true;
            // Quit from the tray and a new look wait: closing now would cut a move of recordings short.
            _main.Workspace.BeginBusy(Loc.T("the setup"));
            _status.ClearValue(TextBlock.ForegroundProperty);
            try
            {
                string folder = _drive.Value;
                string oldBase = Paths.RecordingsBase(_s);
                string newBase = folder.Length == 0 ? Paths.Root : folder;
                bool changed = !Paths.SameFolder(oldBase, newBase);
                // The new folder is created locked and checked before anything is saved or moved into it.
                if (changed && folder.Length > 0)
                {
                    _status.Text = Loc.F("Preparing {0}…", newBase);
                    string why = await Task.Run(() => RecordingsFolder.Prepare(newBase));
                    if (why != null) { _status.Text = why; _go.IsEnabled = _later.IsEnabled = true; return; }
                }
                // Settings first: the service reads them when it starts.
                _s.RecordingsFolder = folder;
                // Remember the old folder (newest last), so recordings that stay there are still listed.
                if (changed && !Paths.SameFolder(oldBase, Paths.Root))
                {
                    _s.OldRecordingsFolders.RemoveAll(x => Paths.SameFolder(x, newBase) || Paths.SameFolder(x, oldBase));
                    _s.OldRecordingsFolders.Add(oldBase);
                }
                _s.KeepSessionsDays = sessions;
                _s.KeepCapturesDays = captures;
                _s.Save();
                // Moving deletes the originals: only from a folder no user can change (see SettingsPage.Save).
                bool safeToMove = Paths.SameFolder(oldBase, Paths.Root) || RecordingsFolder.Check(oldBase) == null;
                if (changed && _moveOld.IsChecked == true && Directory.Exists(oldBase) && safeToMove)
                {
                    _status.Text = Loc.F("Moving the recordings to {0}…", newBase);
                    var st = CollectorState.Load();
                    var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (st != null && st.IsAlive()) { skip.Add(st.SessionPath ?? ""); skip.Add(st.CapturePath ?? ""); }
                    var pairs = new List<KeyValuePair<string, string>>();
                    var moved = await Task.Run(() => { string e; int n = Library.MoveAll(oldBase, newBase, skip, out e, pairs); return Tuple.Create(n, e); });
                    foreach (var kv in pairs) _main.Workspace.Moved(kv.Key, kv.Value);
                    _status.Text = Loc.F("Moved {0} recordings.{1}", moved.Item1, (string.IsNullOrEmpty(moved.Item2) ? "" : " " + moved.Item2));
                }

                // What did not work: the window stays open with it, and the setup counts as done only without it.
                var failed = new List<string>();
                if (_pawn.IsChecked == true && _pawn.IsEnabled)
                {
                    _status.Text = Loc.T("Installing PawnIO with winget… (this can take a minute)");
                    string msg = "";
                    bool ok = await Task.Run(() => PawnIo.Install(out msg));
                    _status.Text = msg;
                    if (ok)
                    {
                        // Done: a second "Set up" after another step failed does not install it again.
                        _pawn.IsEnabled = false;
                        _pawnState.Text = Loc.T("Installed.");
                        _pawnState.Foreground = Ui.Good;
                    }
                    else
                    {
                        failed.Add(Loc.F("PawnIO: {0}", msg));
                        MessageBox.Show(this, msg, Loc.T("PawnIO driver"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
                if (_service.IsChecked == true && _service.IsEnabled)
                {
                    // The service runs as SYSTEM: it is installed only from a program folder only administrators can change.
                    string problem = await Task.Run(() => ServiceControl.FolderProblem());
                    if (problem != null)
                    {
                        MessageBox.Show(this, ServiceControl.FolderAdvice(problem), Loc.T("Collector service"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        _status.Text = Loc.F("The service was not installed. Install MetricLens with MetricLens-Setup.exe, which puts it into {0}, and run this setup again (Collector, Run setup).", ServiceControl.SafePlace);
                        _go.IsEnabled = _later.IsEnabled = true;
                        _running = false;
                        return;
                    }
                    _status.Text = Loc.T("Installing the collector service…");
                    // A service created by an earlier attempt that did not start is started, not created again.
                    // A service of this copy is started; one that runs another copy (an older one, perhaps from a folder that
                    // was not safe) is installed again from here.
                    string r = await Task.Run(() => ServiceControl.InstallOrStart());
                    string after = await Task.Run(() => ServiceControl.State());
                    // Install and Start report in words: success is their "starting" text or a service that runs.
                    bool ok = after == "running" || after == "starting" || r == Loc.T("The collector is starting.");
                    _status.Text = r;
                    if (after != "not installed" && after != "unknown")
                    {
                        _serviceState.Text = Loc.F("Installed ({0}).", after);
                        _serviceState.Foreground = ok ? Ui.Good : Ui.Warn;
                    }
                    if (ok) _service.IsEnabled = false;
                    else failed.Add(Loc.F("Collector service: {0}", r));
                }
                if (failed.Count > 0)
                {
                    _status.Text = Loc.F("{0}\nFix this and press Set up again, or Not now.", string.Join("\n", failed));
                    _status.Foreground = Ui.Bad;
                    _go.IsEnabled = _later.IsEnabled = true;
                    return;
                }
                _main.Workspace.S.SetupDone = true;
                _main.Workspace.S.SetupDismissed = false;
                _main.Workspace.S.Save();
                _main.Workspace.Say(Loc.T("MetricLens is set up. Recording starts with every start of Windows; benchmarks are captured on their own."));
                _running = false;
                Close();
            }
            catch (Exception ex)
            {
                Log.Error("Setup failed: " + ex);
                _status.Text = Loc.F("Setup failed: {0}", ex.Message);
                _go.IsEnabled = _later.IsEnabled = true;
            }
            finally { _running = false; _main.Workspace.EndBusy(); }
        }
    }
}
