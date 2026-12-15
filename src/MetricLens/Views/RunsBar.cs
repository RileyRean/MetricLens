using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // Top of the Compare page: one line per compared run with its letter, name, what time 0 is (the anchor) and a fine
    // shift in seconds, and a button to remove it.
    public sealed class RunsBar : StackPanel
    {
        readonly Workspace _ws;
        // The line under each live run's name, whose length grows while the collector writes.
        readonly List<Tuple<Run, System.Windows.Documents.Run>> _liveInfo = new List<Tuple<Run, System.Windows.Documents.Run>>();

        public RunsBar(Workspace ws)
        {
            _ws = ws;
            Margin = new Thickness(14, 12, 14, 0);
            ws.Rebuild += Fill;
            ws.Redraw += () => { foreach (var x in _liveInfo) { string t = Info(x.Item1); if (x.Item2.Text != t) x.Item2.Text = t; } };
            Fill();
        }

        static string Info(Run r)
        {
            bool crashed = r.Rec.HasEnd && r.Rec.EndNote.StartsWith("unexpected", StringComparison.OrdinalIgnoreCase);
            return "   " + r.Rec.Format + " · " + Ui.Dur(r.Rec.Duration) + (r.Live ? " · live" : "") + (crashed ? " · ended unexpectedly" : "");
        }

        void Fill()
        {
            Children.Clear();
            _liveInfo.Clear();
            if (_ws.Runs.Count == 0) { Visibility = Visibility.Collapsed; return; }
            Visibility = Visibility.Visible;
            var list = new StackPanel();
            foreach (var r in _ws.Runs) list.Children.Add(Row(r));
            Children.Add(Ui.Card(list, 0));
        }

        UIElement Row(Run r)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var close = Ui.Tool("", null, "Remove run " + r.Letter + " from the comparison");
            close.Click += (s, a) => _ws.RemoveRun(r);
            DockPanel.SetDock(close, Dock.Right);
            row.Children.Add(close);

            // Anchor: which moment of this run is time 0.
            var anchor = new ComboBox { MinWidth = 190, MaxWidth = 260, ToolTip = "The moment of this run that is time 0. Pick the same event in every run to line them up." };
            anchor.Items.Add(new ComboBoxItem { Content = "Start of the recording", Tag = null });
            int sel = 0;
            foreach (var m in r.Rec.Markers)
            {
                string label = Ui.Dur(m.T) + "  " + m.Text;
                anchor.Items.Add(new ComboBoxItem { Content = label, Tag = m, ToolTip = label });
                if (r.Anchor == m.T && r.AnchorText == m.Text) sel = anchor.Items.Count - 1;
            }
            anchor.SelectedIndex = sel;
            anchor.SelectionChanged += (s, a) =>
            {
                var it = anchor.SelectedItem as ComboBoxItem;
                _ws.SetAnchor(r, it != null ? it.Tag as Marker : null);
            };

            // Offset: fine shift in seconds.
            var off = Ui.Number(52);
            off.Text = r.Offset.ToString("0.#", CultureInfo.CurrentCulture);
            off.ToolTip = "Moves this run in time (seconds; + = later). Enter applies.";
            var minus = Ui.Tool("", null, "1 second earlier");
            var plus = Ui.Tool("", null, "1 second later");
            // Only finite shifts up to MaxOffset: NaN, infinity or huge numbers would blank the graphs and break the time axis.
            Action<double> set = v =>
            {
                if (!_ws.SetOffset(r, v)) _ws.Say("The shift must be a number of seconds from -" + Workspace.MaxOffset.ToString("0", CultureInfo.CurrentCulture) + " to " + Workspace.MaxOffset.ToString("0", CultureInfo.CurrentCulture) + ".");
                off.Text = r.Offset.ToString("0.#", CultureInfo.CurrentCulture);
            };
            minus.Click += (s, a) => set(r.Offset - 1);
            plus.Click += (s, a) => set(r.Offset + 1);
            off.KeyDown += (s, a) =>
            {
                if (a.Key != Key.Enter) return;
                double v;
                if (double.TryParse(off.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out v) || double.TryParse(off.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) set(v);
                else set(double.NaN);
            };
            var controls = new StackPanel { Orientation = Orientation.Horizontal };
            controls.Children.Add(new TextBlock { Text = "0 =", Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 6, 0) });
            controls.Children.Add(anchor);
            controls.Children.Add(new TextBlock { Text = "Shift", Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 6, 0) });
            controls.Children.Add(off);
            controls.Children.Add(new TextBlock { Text = "s", Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            controls.Children.Add(minus);
            controls.Children.Add(plus);
            DockPanel.SetDock(controls, Dock.Right);
            row.Children.Add(controls);

            bool crashed = r.Rec.HasEnd && r.Rec.EndNote.StartsWith("unexpected", StringComparison.OrdinalIgnoreCase);
            var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = r.Rec.Path };
            name.Inlines.Add(new System.Windows.Documents.Run(r.Letter + "   ") { FontWeight = FontWeights.Bold });
            name.Inlines.Add(new System.Windows.Documents.Run(r.Rec.Title) { FontWeight = FontWeights.SemiBold });
            var info = new System.Windows.Documents.Run(Info(r)) { Foreground = crashed ? Ui.Warn : Ui.Muted, FontSize = 11 };
            name.Inlines.Add(info);
            if (r.Live) _liveInfo.Add(Tuple.Create(r, info));
            row.Children.Add(name);
            return row;
        }
    }
}
