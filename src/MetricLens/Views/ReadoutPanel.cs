using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // The table beside the graphs: one row per shown series, one column per run.
    //   At the cursor: each run's value at the same moment, and for runs B-D the difference to run A.
    //   Visible range: each run's average, minimum and maximum over the time span shown, and the average's difference to A.
    // Pointing at a row highlights that series in the graphs.
    public sealed class ReadoutPanel : StackPanel
    {
        readonly Workspace _ws;
        readonly TextBlock _head = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _sub = new TextBlock { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8) };
        readonly RadioButton _atCursor = new RadioButton { Content = "At the cursor", GroupName = "readout" };
        readonly RadioButton _range = new RadioButton { Content = "Visible range", GroupName = "readout" };
        readonly Grid _grid = new Grid();
        // [row][run] cells, and the series of each row.
        readonly List<TextBlock[]> _cells = new List<TextBlock[]>();
        readonly List<SeriesInfo> _rows = new List<SeriesInfo>();
        readonly List<Group> _rowGroups = new List<Group>();
        // The runs and groups the table was built for: a redraw for others builds it again instead of reading past its columns.
        List<Run> _builtRuns = new List<Run>();
        List<Group> _builtGroups = new List<Group>();

        public ReadoutPanel(Workspace ws)
        {
            _ws = ws;
            Margin = new Thickness(0, 12, 14, 12);
            var card = new StackPanel();
            card.Children.Add(_head);
            card.Children.Add(_sub);
            card.Children.Add(Ui.Row(null, _atCursor, _range));
            card.Children.Add(_grid);
            Children.Add(Ui.Card(card));
            _atCursor.IsChecked = !ws.S.StatsMode;
            _range.IsChecked = ws.S.StatsMode;
            _atCursor.Checked += (s, a) => { ws.S.StatsMode = false; ws.S.Save(); Update(); };
            _range.Checked += (s, a) => { ws.S.StatsMode = true; ws.S.Save(); Update(); };
            ws.Rebuild += Build;
            ws.Redraw += Update;
            Build();
        }

        void Build()
        {
            _builtRuns = _ws.Runs.ToList();
            _builtGroups = _ws.Groups;
            _grid.Children.Clear();
            _grid.RowDefinitions.Clear();
            _grid.ColumnDefinitions.Clear();
            _cells.Clear();
            _rows.Clear();
            _rowGroups.Clear();
            int runs = _ws.Runs.Count;
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 120 });
            for (int i = 0; i < runs; i++) _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 70 });

            int row = 0;
            AddRow();
            for (int i = 0; i < runs; i++)
                Put(new TextBlock { Text = _ws.Runs[i].Letter, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10, 0, 0, 4) }, row, i + 1);
            row++;
            foreach (var g in _ws.Groups)
            {
                AddRow();
                Put(new TextBlock { Text = g.Title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2) }, row, 0, runs + 1);
                row++;
                foreach (var s in g.Series)
                {
                    AddRow();
                    var name = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, ToolTip = s.FullName + (s.Unit.Length > 0 ? " [" + s.Unit + "]" : "") + "\n" + s.Id };
                    name.Children.Add(new Rectangle { Width = 10, Height = 10, RadiusX = 2, RadiusY = 2, Fill = _ws.ColorOf(s.Id), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
                    name.Children.Add(new TextBlock { Text = s.Name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 190, VerticalAlignment = VerticalAlignment.Center });
                    string id = s.Id;
                    name.MouseEnter += (a, b) => _ws.SetHighlight(id);
                    name.MouseLeave += (a, b) => _ws.SetHighlight(null);
                    Put(name, row, 0);
                    var cells = new TextBlock[runs];
                    for (int i = 0; i < runs; i++)
                    {
                        cells[i] = new TextBlock { TextAlignment = TextAlignment.Right, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10, 1, 0, 1) };
                        Put(cells[i], row, i + 1);
                    }
                    _cells.Add(cells);
                    _rows.Add(s);
                    _rowGroups.Add(g);
                    row++;
                }
            }
            Update();
        }

        void AddRow() { _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); }

        void Put(UIElement e, int row, int col, int span = 1)
        {
            Grid.SetRow(e, row);
            Grid.SetColumn(e, col);
            if (span > 1) Grid.SetColumnSpan(e, span);
            _grid.Children.Add(e);
        }

        void Update()
        {
            if (!_builtRuns.SequenceEqual(_ws.Runs) || !ReferenceEquals(_builtGroups, _ws.Groups)) { Build(); return; }
            var runs = _ws.Runs;
            if (runs.Count == 0) { _head.Text = "Values"; _sub.Text = "Open a recording to see its values here."; return; }
            if (_ws.S.StatsMode) UpdateStats(); else UpdateCursor();
        }

        void UpdateCursor()
        {
            var runs = _ws.Runs;
            var cur = _ws.Cursor;
            if (!cur.HasValue)
            {
                _head.Text = "At the cursor";
                _sub.Text = "Point at a graph to see every run's values at that moment. Click to pin the cursor; arrow keys move it, Esc or a right click frees it.";
                foreach (var cells in _cells) foreach (var c in cells) c.Inlines.Clear();
                return;
            }
            double t = cur.Value;
            _head.Text = (_ws.Pinned ? "Pinned at " : "At ") + Ui.Dur(t, true);
            _sub.Text = string.Join("\n", runs.Select(r => r.Letter + ": " + Clock(r, t)));
            for (int k = 0; k < _rows.Count; k++)
            {
                var s = _rows[k];
                double a = double.NaN;
                for (int i = 0; i < runs.Count; i++)
                {
                    int idx;
                    double v = Workspace.ValueAt(runs[i], s, t, out idx);
                    if (i == 0) a = v;
                    Fill(_cells[k][i], v, s.Unit, i > 0 ? v - a : double.NaN, false);
                }
            }
        }

        static string Clock(Run r, double viewT)
        {
            double recT = r.ToRec(viewT);
            if (recT < 0 || recT > r.Rec.Duration) return "outside this run";
            return r.Rec.Start.Year > 2000 ? r.Rec.TimeAt(recT).ToString("HH:mm:ss.f") + " (" + Ui.Dur(recT) + " into the file)" : Ui.Dur(recT, true) + " into the file";
        }

        void UpdateStats()
        {
            var runs = _ws.Runs;
            _head.Text = "Visible range: " + Ui.Dur(_ws.XMin) + " to " + Ui.Dur(_ws.XMax);
            _sub.Text = "Average, then minimum – maximum of each run over the time shown. B, C and D show their average's difference to A. Drag over a graph to choose a range.";
            for (int k = 0; k < _rows.Count; k++)
            {
                var s = _rows[k];
                double a = double.NaN;
                for (int i = 0; i < runs.Count; i++)
                {
                    var r = runs[i];
                    var st = SeriesStats.Of(r.Rec, r.Rec.Get(s.Id), r.ToRec(_ws.XMin), r.ToRec(_ws.XMax));
                    if (i == 0) a = st.Avg;
                    var c = _cells[k][i];
                    c.Inlines.Clear();
                    if (!st.Ok) { c.Inlines.Add(new System.Windows.Documents.Run("–") { Foreground = Ui.Muted }); continue; }
                    c.Inlines.Add(new System.Windows.Documents.Run(Ui.Num(st.Avg) + U(s.Unit)));
                    if (i > 0 && !double.IsNaN(a)) c.Inlines.Add(new System.Windows.Documents.Run("  " + Delta(st.Avg - a, a)) { Foreground = Ui.Muted });
                    c.Inlines.Add(new System.Windows.Documents.LineBreak());
                    c.Inlines.Add(new System.Windows.Documents.Run(Ui.Num(st.Min) + " – " + Ui.Num(st.Max)) { Foreground = Ui.Muted, FontSize = 11 });
                }
            }
        }

        static string U(string unit) { return unit.Length == 0 ? "" : unit == "%" ? " %" : " " + unit; }

        static string Delta(double d, double baseValue)
        {
            if (double.IsNaN(d)) return "";
            string s = (d > 0 ? "+" : d < 0 ? "−" : "±") + Ui.Num(Math.Abs(d));
            if (!double.IsNaN(baseValue) && Math.Abs(baseValue) > 1e-9) s += " (" + (d >= 0 ? "+" : "−") + Math.Abs(d / baseValue * 100).ToString("0.#") + "%)";
            return s;
        }

        static void Fill(TextBlock c, double v, string unit, double delta, bool small)
        {
            c.Inlines.Clear();
            if (double.IsNaN(v)) { c.Inlines.Add(new System.Windows.Documents.Run("–") { Foreground = Ui.Muted }); return; }
            c.Inlines.Add(new System.Windows.Documents.Run(Ui.Num(v) + U(unit)));
            if (!double.IsNaN(delta))
            {
                c.Inlines.Add(new System.Windows.Documents.LineBreak());
                c.Inlines.Add(new System.Windows.Documents.Run((delta > 0 ? "+" : delta < 0 ? "−" : "±") + Ui.Num(Math.Abs(delta)) + " vs A") { Foreground = Ui.Muted, FontSize = 11 });
            }
        }
    }
}
