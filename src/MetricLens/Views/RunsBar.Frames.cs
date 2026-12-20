using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // The frame rate rows of the compare header: average FPS, 1% low, 0.1% low, display latency and input latency of each run, from the
    // summary lines the collector writes when a capture with frame times ends ("# frames.avg_fps,..."), with the
    // difference to the first run. Shown only when a run has them. See FrameStats for the definitions. The frame times
    // panel (FramesPanel) shows these same summary values when a run has them.
    public sealed partial class RunsBar
    {
        // Made at each use: the labels follow the language.
        static string[][] FrameRows
        {
            get
            {
                return new[]
                {
            // meta key, label, tooltip, unit, Fmt type
            new[] { "frames.avg_fps", Loc.T("Avg FPS"), Loc.T("Average frame rate over the capture: frames divided by time (PresentMon)."), "FPS", "FrameRate" },
            new[] { "frames.low1", Loc.T("1% low"), Loc.T("1% low: the slowest 1% of the frames, their frame times averaged and turned into FPS (as CapFrameX counts it)."), "FPS", "FrameRate" },
            new[] { "frames.low01", Loc.T("0.1% low"), Loc.T("0.1% low: the slowest 0.1% of the frames, averaged and turned into FPS."), "FPS", "FrameRate" },
            new[] { "frames.latency_avg_ms", Loc.T("Latency"), Loc.T("Average display latency: from the start of a frame's work on the CPU until it is on the screen (PresentMon's DisplayLatency)."), "ms", "FrameTime" },
            new[] { "frames.input_latency_avg_ms", Loc.T("Input latency"), Loc.T("Average input latency: from the first keyboard or mouse input that went into a frame until that frame is on the screen (PresentMon's AllInputToPhotonLatency). Only frames that had input count."), "ms", "FrameTime" },
                };
            }
        }

        static double FrameValue(Run r, string key)
        {
            string v;
            double d;
            return r.Rec.Meta.TryGetValue(key, out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d) && !double.IsInfinity(d) ? d : double.NaN;
        }

        void AddFrameRows(Grid g, Func<int> next)
        {
            var first = _ws.Runs[0];
            foreach (var row in FrameRows)
            {
                string key = row[0];
                if (!_ws.Runs.Any(r => !double.IsNaN(FrameValue(r, key)))) continue;
                int y = next();
                Put(g, RowLabel(row[1], row[2]), y, 0);
                double a = FrameValue(first, key);
                for (int i = 0; i < _ws.Runs.Count; i++)
                {
                    var r = _ws.Runs[i];
                    double v = FrameValue(r, key);
                    var value = new TextBlock { Foreground = Ui.Text, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 8, 0) };
                    value.Inlines.Add(new System.Windows.Documents.Run(double.IsNaN(v) ? "–" : Fmt.Value(v, row[4])) { FontSize = 15, FontWeight = FontWeights.SemiBold });
                    if (!double.IsNaN(v)) value.Inlines.Add(new System.Windows.Documents.Run(" " + row[3]) { FontSize = 11.5, Foreground = Ui.Muted });
                    Fmt.Tabular(value);
                    var sub = Fmt.Tabular(new TextBlock { Foreground = Ui.Muted, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2) });
                    string tip = Loc.F("{0}, run {1}: ", row[1], r.Letter) + (double.IsNaN(v) ? Loc.T("no frame times in this run") : Fmt.Value(v, row[4]) + " " + row[3]);
                    if (r != first && !double.IsNaN(v) && !double.IsNaN(a))
                    {
                        double d = v - a;
                        string pct = Math.Abs(d) >= Math.Abs(a) * 0.0005 ? Fmt.Percent(d, a) : "";
                        sub.Text = Fmt.Delta(d, row[4]) + (pct.Length > 0 ? "  " + pct : "");
                        tip += Loc.F("\nRun {0}: {1} {2} ({3}).", first.Letter, Fmt.Value(a, row[4]), row[3], sub.Text.Trim());
                    }
                    var box = new WrapPanel { ToolTip = tip };
                    box.Children.Add(value);
                    box.Children.Add(sub);
                    Put(g, box, y, i + 1).Margin = Pad(1, 1);
                }
            }
        }
    }
}
