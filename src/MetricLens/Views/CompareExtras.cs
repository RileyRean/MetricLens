using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace MetricLens.Viewer
{
    // Compare's toolbar additions: Combine… (open group: average the open runs), play/pause and the replay speed (layout
    // and zoom group), and Report… (export group).
    public sealed class CompareExtras
    {
        public const string GlyphCombine = "\uE71D", GlyphPlay = "\uE768", GlyphPause = "\uE769", GlyphReport = "\uE9F9";

        public readonly Button Combine;
        public readonly Button Play;
        public readonly Border Speed;
        public readonly Button Report;
        public readonly Replay Replay;

        readonly MainWindow _w;

        public CompareExtras(MainWindow w)
        {
            _w = w;
            var ws = w.Workspace;
            Replay = new Replay(ws);
            Combine = Ui.Tool(GlyphCombine, Loc.T("Combine"), Loc.T("Average the open runs of the same benchmark into one run (aligned at the benchmark start), with outliers and stability. To choose from all recordings: select them on the Recordings page, right-click, Combine runs…"));
            Combine.Click += (s, a) => CombineOpen();
            Play = Ui.Tool(GlyphPlay, null, PlayTip());
            Play.Click += (s, a) => Replay.Toggle();
            var options = Replay.Speeds.Select(x =>
            {
                var rb = new RadioButton { Content = x + "×", ToolTip = Loc.F("Replay at {0} times real time", x), IsChecked = x == Replay.Speed };
                int speed = x;
                rb.Checked += (s, a) => Replay.SetSpeed(speed);
                return rb;
            }).ToArray();
            Speed = Ui.Segmented("replay-speed", options);
            Speed.Margin = new Thickness(4, 0, 0, 0);
            Replay.Changed += () =>
            {
                Ui.SetTool(Play, Replay.Playing ? GlyphPause : GlyphPlay, null);
                Play.ToolTip = Replay.Playing ? Loc.T("Pause the replay (Esc or a right click on a graph stops it too).") : PlayTip();
                for (int i = 0; i < options.Length; i++) if (Replay.Speeds[i] == Replay.Speed && options[i].IsChecked != true) options[i].IsChecked = true;
            };
            Report = Ui.Tool(GlyphReport, Loc.T("Report…"), Loc.T("A side-by-side summary of the open runs and chosen sensors, saved as a PNG picture or a self-contained HTML file."));
            Report.Click += (s, a) => OpenReport();
        }

        static string PlayTip() { return Loc.T("Replay: the cursor moves through the runs at the chosen speed (Esc stops)."); }

        void CombineOpen()
        {
            var ws = _w.Workspace;
            var runs = ws.Runs.Where(r => !r.Live && !r.Synthetic).Select(r => r.Rec).ToList();
            if (runs.Count < 2)
            {
                ws.Say(Loc.T("Combine needs two or more finished runs open (live runs and averages do not count). To choose from all recordings: select them on the Recordings page, right-click, Combine runs…"));
                return;
            }
            CombineWindow.ShowFor(_w, runs, null);
        }

        void OpenReport()
        {
            if (_w.Workspace.Runs.Count == 0) { _w.Workspace.Say(Loc.T("Open the runs for the report first.")); return; }
            new ReportWindow(_w).Show();
        }
    }
}
