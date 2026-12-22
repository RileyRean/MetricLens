using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // The values table in the drawer under the graphs (Compare's Table button). Pointing at a sensor's row highlights it in the graphs.
    //   At the cursor: one line per sensor; a column per run with its value at the same moment, then a column per run B-D
    //   with its difference to A (▲ higher, ▼ lower).
    //   Visible range: per sensor a row per run with Min, Avg and Max over the time shown (zoom with the mouse wheel over a
    //   graph), and a "B vs A" row with the differences (the average also in percent).
    public sealed class ReadoutPanel : StackPanel
    {
        sealed class CursorRow
        {
            public SeriesInfo S;
            public Group G;
            public TextBlock[] Values;
            public TextBlock[] Deltas;
        }

        sealed class RangeRow
        {
            public SeriesInfo S;
            public Group G;
            public int Run;
            // -1: the run's own values; otherwise the run these are compared with (A = 0).
            public int VersusA;
            public TextBlock Min, Avg, Max, P1, P99, Above;
        }

        static Brush HoverBack, Line;
        static ReadoutPanel() { Theme.Use(() => { HoverBack = Ui.Br("#434953"); Line = Ui.Br("#434953"); }); }

        readonly Workspace _ws;
        readonly TextBlock _head = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _sub = new TextBlock { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8) };
        readonly RadioButton _atCursor = new RadioButton { Content = Loc.T("At the cursor") };
        readonly RadioButton _range = new RadioButton { Content = Loc.T("Visible range") };
        readonly Grid _cursorGrid = new Grid();
        readonly Grid _rangeGrid = new Grid();
        readonly List<CursorRow> _cursorRows = new List<CursorRow>();
        readonly List<RangeRow> _rangeRows = new List<RangeRow>();
        // The runs and groups the tables were built for: a redraw for others builds them again instead of reading past their columns.
        List<Run> _builtRuns = new List<Run>();
        List<Group> _builtGroups = new List<Group>();
        // The range statistics are worked out again only when the window, a run's alignment or its data change.
        string _rangeKey = "";

        public ReadoutPanel(Workspace ws)
        {
            _ws = ws;
            Margin = new Thickness(12, 8, 12, 10);
            // The drawer spans the window: past this width the numbers would drift far from the sensor names.
            MaxWidth = 1100;
            HorizontalAlignment = HorizontalAlignment.Left;
            var card = new StackPanel();
            var mode = Ui.Segmented("readout", _atCursor, _range);
            mode.Margin = new Thickness(0, 2, 0, 8);
            card.Children.Add(mode);
            card.Children.Add(_head);
            card.Children.Add(_sub);
            card.Children.Add(_cursorGrid);
            card.Children.Add(_rangeGrid);
            var box = Ui.Card(card);
            box.ContextMenu = ExportMenu();
            Children.Add(box);
            _atCursor.IsChecked = !ws.S.StatsMode;
            _range.IsChecked = ws.S.StatsMode;
            _atCursor.Checked += (s, a) => { ws.S.StatsMode = false; ws.S.Save(); Update(); };
            _range.Checked += (s, a) => { ws.S.StatsMode = true; ws.S.Save(); _rangeKey = ""; Update(); };
            ws.Rebuild += Build;
            ws.Redraw += Update;
            ws.CursorChanged += Update;
            // While the drawer is closed nothing is built or filled; opening it catches up. RangeTable (Copy, export)
            // works either way.
            IsVisibleChanged += (s, a) => { if (IsVisible && _stale) Build(); };
            Build();
        }

        bool _stale = true;

        // ---------- building ----------

        void Build()
        {
            if (!IsVisible) { _stale = true; return; }
            _stale = false;
            _builtRuns = _ws.Runs.ToList();
            _builtGroups = _ws.Groups;
            _rangeKey = "";
            BuildCursor();
            BuildRange();
            Update();
        }

        static void Clear(Grid g)
        {
            g.Children.Clear();
            g.RowDefinitions.Clear();
            g.ColumnDefinitions.Clear();
        }

        static int AddRow(Grid g)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            return g.RowDefinitions.Count - 1;
        }

        static T Put<T>(Grid g, T e, int row, int col, int span = 1) where T : UIElement
        {
            Grid.SetRow(e, row);
            Grid.SetColumn(e, col);
            if (span > 1) Grid.SetColumnSpan(e, span);
            g.Children.Add(e);
            return e;
        }

        static TextBlock Cell(bool muted = false, bool bold = false)
        {
            return Fmt.Tabular(new TextBlock
            {
                TextAlignment = TextAlignment.Right,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(12, 2, 0, 2),
                Foreground = muted ? Ui.Muted : Ui.Text,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                IsHitTestVisible = false
            });
        }

        static TextBlock Head(string text)
        {
            var t = Cell(true);
            t.Text = text;
            t.FontSize = 13;
            return t;
        }

        // A row background under the whole line: pointing at it highlights the sensor in the graphs.
        void HoverBand(Grid g, int row, int span, string id)
        {
            var band = new Border { Background = Brushes.Transparent, CornerRadius = new CornerRadius(3) };
            band.MouseEnter += (s, a) => { band.Background = HoverBack; _ws.SetHighlight(id); };
            band.MouseLeave += (s, a) => { band.Background = Brushes.Transparent; _ws.SetHighlight(null); };
            Put(g, band, row, 0, span);
        }

        UIElement SensorLabel(SeriesInfo s, string label, double maxWidth)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, IsHitTestVisible = false, Margin = new Thickness(2, 2, 0, 2) };
            p.Children.Add(new Rectangle { Width = 10, Height = 10, RadiusX = 2, RadiusY = 2, Fill = _ws.ColorOf(s.Id), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            p.Children.Add(new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = maxWidth, VerticalAlignment = VerticalAlignment.Center });
            return p;
        }

        static TextBlock GroupTitle(string text)
        {
            return new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2), IsHitTestVisible = false };
        }

        void Separator(Grid g, int span)
        {
            int r = AddRow(g);
            Put(g, new Rectangle { Height = 1, Fill = Line, Margin = new Thickness(0, 4, 0, 0) }, r, 0, span);
        }

        // Columns: sensor | A | B | C | D | B−A | C−A | D−A
        void BuildCursor()
        {
            var g = _cursorGrid;
            Clear(g);
            _cursorRows.Clear();
            int n = _ws.Runs.Count;
            int cols = 1 + n + Math.Max(0, n - 1);
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 110 });
            for (int i = 1; i < cols; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 46 });
            if (n == 0) return;

            int head = AddRow(g);
            for (int i = 0; i < n; i++)
            {
                var h = Head(_ws.Runs[i].Letter);
                h.FontWeight = FontWeights.Bold;
                h.Foreground = Ui.Text;
                if (_ws.Runs[i].Label.Length > 0) { h.ToolTip = Loc.F("Run {0}", _ws.Runs[i].Heading); h.IsHitTestVisible = true; }
                Put(g, h, head, 1 + i);
            }
            for (int i = 1; i < n; i++) Put(g, Head(_ws.Runs[i].Letter + "−" + _ws.Runs[0].Letter), head, n + i);

            foreach (var grp in _ws.Groups)
            {
                int gr = AddRow(g);
                Put(g, GroupTitle(grp.Title), gr, 0, cols);
                foreach (var s in grp.Series)
                {
                    int r = AddRow(g);
                    HoverBand(g, r, cols, s.Id);
                    Put(g, SensorLabel(s, grp.Label(s), 170), r, 0);
                    var row = new CursorRow { S = s, G = grp, Values = new TextBlock[n], Deltas = new TextBlock[Math.Max(0, n - 1)] };
                    for (int i = 0; i < n; i++) row.Values[i] = Put(g, Cell(), r, 1 + i);
                    for (int i = 1; i < n; i++) row.Deltas[i - 1] = Put(g, Cell(true), r, n + i);
                    _cursorRows.Add(row);
                }
            }
        }

        // Columns: label | Min | P1 | Avg | P99 | Max | Above. Per sensor: its name, a row per run, and a "B vs A" row per
        // other run. Under each graph's title: the value of its "Above" column (per unit, kept in the viewer settings).
        const int RangeCols = 7;

        void BuildRange()
        {
            var g = _rangeGrid;
            Clear(g);
            _rangeRows.Clear();
            int n = _ws.Runs.Count;
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 90 });
            for (int i = 1; i < RangeCols; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = i == 6 ? 46 : 40 });
            if (n == 0) return;

            foreach (var grp in _ws.Groups)
            {
                int gr = AddRow(g);
                Put(g, GroupTitle(grp.Title), gr, 0);
                for (int i = 0; i < HeadKeys.Length; i++)
                {
                    var h = Head(HeadText(HeadKeys[i]));
                    h.VerticalAlignment = VerticalAlignment.Bottom;
                    h.IsHitTestVisible = true;
                    h.ToolTip = HeadTip(HeadKeys[i]);
                    Put(g, h, gr, 1 + i);
                }
                Put(g, AboveBox(grp), AddRow(g), 0, RangeCols);
                bool first = true;
                foreach (var s in grp.Series)
                {
                    if (!first) Separator(g, RangeCols);
                    first = false;
                    int nameRow = AddRow(g);
                    int last = nameRow + n + Math.Max(0, n - 1);
                    // One hover band over the name and all of the sensor's rows.
                    var band = new Border { Background = Brushes.Transparent, CornerRadius = new CornerRadius(3) };
                    string id = s.Id;
                    band.MouseEnter += (a, b) => { band.Background = HoverBack; _ws.SetHighlight(id); };
                    band.MouseLeave += (a, b) => { band.Background = Brushes.Transparent; _ws.SetHighlight(null); };
                    Grid.SetRowSpan(band, last - nameRow + 1);
                    Put(g, band, nameRow, 0, RangeCols);
                    Put(g, SensorLabel(s, grp.Label(s), 230), nameRow, 0, RangeCols);
                    for (int i = 0; i < n; i++)
                    {
                        int r = AddRow(g);
                        var label = new TextBlock { Text = _ws.Runs[i].ShortHeading, FontWeight = FontWeights.Bold, Margin = new Thickness(18, 1, 0, 1), IsHitTestVisible = false, TextTrimming = TextTrimming.CharacterEllipsis };
                        Put(g, label, r, 0);
                        _rangeRows.Add(NewRangeRow(g, r, s, grp, i, -1, false));
                    }
                    for (int i = 1; i < n; i++)
                    {
                        int r = AddRow(g);
                        var label = new TextBlock { Text = Loc.F("{0} vs {1}", _ws.Runs[i].Letter, _ws.Runs[0].Letter), Foreground = Ui.Muted, Margin = new Thickness(18, 1, 0, 1), IsHitTestVisible = false };
                        Put(g, label, r, 0);
                        _rangeRows.Add(NewRangeRow(g, r, s, grp, i, 0, true));
                    }
                }
            }
        }

        // The range columns by key (never by the shown, translated text).
        static readonly string[] HeadKeys = { "Min", "P1", "Avg", "P99", "Max", "Above" };

        static string HeadText(string key)
        {
            switch (key)
            {
                case "Min": return Loc.T("Min");
                case "Avg": return Loc.T("Avg");
                case "Max": return Loc.T("Max");
                case "Above": return Loc.T("Above");
                default: return key;
            }
        }

        static string HeadTip(string key)
        {
            switch (key)
            {
                case "P1": return Loc.T("1st percentile: 1 % of the samples in the visible range are lower (the low end without single dips).");
                case "P99": return Loc.T("99th percentile: 1 % of the samples are higher (the peak without single spikes).");
                case "Above": return Loc.T("Time (m:ss) above the value set under the graph's title, in the visible range.");
                default: return Loc.F("{0} over the visible range", HeadText(key));
            }
        }

        RangeRow NewRangeRow(Grid g, int r, SeriesInfo s, Group grp, int run, int versus, bool muted)
        {
            return new RangeRow
            {
                S = s, G = grp, Run = run, VersusA = versus,
                Min = Put(g, Cell(muted), r, 1), P1 = Put(g, Cell(muted), r, 2), Avg = Put(g, Cell(muted), r, 3),
                P99 = Put(g, Cell(muted), r, 4), Max = Put(g, Cell(muted), r, 5), Above = Put(g, Cell(muted), r, 6)
            };
        }

        // "Time above [95] °C": the value of the Above column for this graph's unit (every graph with that unit shares it).
        // Enter or leaving the box applies; an empty box switches the column off for the unit.
        UIElement AboveBox(Group grp)
        {
            string unit = grp.Unit ?? "";
            var box = Ui.Number(48);
            box.Margin = new Thickness(0, 0, 4, 0);
            box.Padding = new Thickness(2, 0, 2, 0);
            box.FontSize = 13;
            double now = _ws.AboveFor(unit);
            box.Text = double.IsNaN(now) ? "" : now.ToString("0.###", CultureInfo.CurrentCulture);
            box.ToolTip = Loc.F("The Above column shows the time over this value in the visible range. Empty: no Above column for {0}.", unit.Length > 0 ? unit : Loc.T("these values"));
            Action apply = () =>
            {
                string t = box.Text.Trim();
                double v;
                if (t.Length == 0) v = double.NaN;
                else if (!double.TryParse(t, NumberStyles.Float, CultureInfo.CurrentCulture, out v) && !double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                {
                    _ws.Say(Loc.F("'{0}' is not a number.", t));
                    double old = _ws.AboveFor(unit);
                    box.Text = double.IsNaN(old) ? "" : old.ToString("0.###", CultureInfo.CurrentCulture);
                    return;
                }
                double was = _ws.AboveFor(unit);
                if (was.Equals(v)) return;
                _ws.SetAbove(unit, v);
            };
            box.KeyDown += (s, a) => { if (a.Key == System.Windows.Input.Key.Enter) apply(); };
            box.LostKeyboardFocus += (s, a) => apply();
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 4) };
            row.Children.Add(new TextBlock { Text = Loc.T("Time above"), Foreground = Ui.Muted, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            row.Children.Add(box);
            row.Children.Add(new TextBlock { Text = unit, Foreground = Ui.Muted, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            return row;
        }

        // ---------- filling ----------

        void Update()
        {
            if (!IsVisible) { _stale = true; return; }
            if (_stale) { Build(); return; }
            if (!_builtRuns.SequenceEqual(_ws.Runs) || !ReferenceEquals(_builtGroups, _ws.Groups)) { Build(); return; }
            bool range = _ws.S.StatsMode;
            _cursorGrid.Visibility = range ? Visibility.Collapsed : Visibility.Visible;
            _rangeGrid.Visibility = range ? Visibility.Visible : Visibility.Collapsed;
            if (_ws.Runs.Count == 0)
            {
                _head.Text = range ? Loc.T("Visible range") : Loc.T("At the cursor");
                _sub.Text = Loc.T("Open a recording to see its values here.");
                return;
            }
            if (range) UpdateRange(); else UpdateCursor();
        }

        void UpdateCursor()
        {
            var runs = _ws.Runs;
            var cur = _ws.Cursor;
            if (!cur.HasValue)
            {
                _head.Text = Loc.T("At the cursor");
                _sub.Text = Loc.T("Point at a graph: every run's values at that moment show here and next to the cursor. Click pins the cursor, the arrow keys move it, Esc or a right click frees it.");
                foreach (var row in _cursorRows)
                {
                    foreach (var c in row.Values) c.Text = "";
                    foreach (var c in row.Deltas) c.Text = "";
                }
                return;
            }
            double t = cur.Value;
            _head.Text = _ws.Pinned ? Loc.F("Pinned at {0}", Ui.Dur(t, true)) : Loc.F("At {0}", Ui.Dur(t, true));
            _sub.Text = string.Join("\n", runs.Select(r => r.ShortHeading + "  " + Clock(r, t)));
            foreach (var row in _cursorRows)
            {
                double a = double.NaN;
                for (int i = 0; i < runs.Count; i++)
                {
                    int idx;
                    double v = Workspace.ValueAt(runs[i], row.S, t, out idx);
                    if (i == 0) a = v;
                    row.Values[i].Text = Fmt.Value(v, row.G.Type);
                    if (i > 0) row.Deltas[i - 1].Text = Fmt.Delta(v - a, row.G.Type);
                }
            }
        }

        static string Clock(Run r, double viewT)
        {
            double recT = r.ToRec(viewT);
            if (recT < 0 || recT > r.Rec.Duration) return Loc.T("outside this run");
            return r.Rec.Start.Year > 2000 ? Loc.F("{0}  ({1} into the file)", r.Rec.TimeAt(recT).ToString("HH:mm:ss.f", CultureInfo.CurrentCulture), Ui.Dur(recT)) : Loc.F("{0} into the file", Ui.Dur(recT, true));
        }

        void UpdateRange()
        {
            _head.Text = Loc.F("Visible range  {0} to {1}  ({2})", Ui.Dur(_ws.XMin), Ui.Dur(_ws.XMax), Ui.Dur(_ws.XMax - _ws.XMin));
            _sub.Text = Loc.T("Scroll the mouse wheel over a graph to zoom in or out at the pointer; the table follows the time shown. Drag over a graph to zoom to a range, double-click to show everything. Right-click to copy the table.");
            string key = RangeKey();
            if (key == _rangeKey) return;
            var stats = Stats();
            _rangeKey = key;

            foreach (var row in _rangeRows)
            {
                var st = stats[row.S.Id];
                string type = row.G.Type;
                var me = st[row.Run];
                if (row.VersusA < 0)
                {
                    row.Min.Text = me.Ok ? Fmt.Value(me.Basic.Min, type) : "–";
                    row.Avg.Text = me.Ok ? Fmt.Value(me.Basic.Avg, type) : "–";
                    row.Max.Text = me.Ok ? Fmt.Value(me.Basic.Max, type) : "–";
                    row.P1.Text = me.Ok ? Fmt.Value(me.P1, type) : "–";
                    row.P99.Text = me.Ok ? Fmt.Value(me.P99, type) : "–";
                    row.Above.Text = double.IsNaN(me.Above) ? "" : Ui.Dur(me.Above);
                    continue;
                }
                var a = st[row.VersusA];
                bool both = me.Ok && a.Ok;
                row.Min.Text = both ? Fmt.Delta(me.Basic.Min - a.Basic.Min, type) : "";
                row.Max.Text = both ? Fmt.Delta(me.Basic.Max - a.Basic.Max, type) : "";
                row.P1.Text = both ? Fmt.Delta(me.P1 - a.P1, type) : "";
                row.P99.Text = both ? Fmt.Delta(me.P99 - a.P99, type) : "";
                string pct = both ? Fmt.Percent(me.Basic.Avg - a.Basic.Avg, a.Basic.Avg) : "";
                // No percentage when the averages are equal at the shown precision (Fmt.Delta's "= 0", which is not translated).
                string avgDelta = both ? Fmt.Delta(me.Basic.Avg - a.Basic.Avg, type) : "";
                bool equal = avgDelta == "= 0";
                row.Avg.Text = both ? avgDelta + (pct.Length > 0 && !equal ? "  " + pct : "") : "";
                double d = me.Above - a.Above;
                row.Above.Text = double.IsNaN(d) ? "" : Math.Abs(d) < 0.5 ? "= 0" : (d > 0 ? "▲ " : "▼ ") + Ui.Dur(Math.Abs(d));
            }
        }

        // What the range statistics depend on: the window, each run's alignment and length, and the Above values.
        string RangeKey()
        {
            return _ws.XMin.ToString("R") + "|" + _ws.XMax.ToString("R") + "|" + string.Join("|", _ws.Runs.Select(r => r.Anchor.ToString("R") + "," + r.Offset.ToString("R") + "," + r.Rec.Count))
                + "|" + string.Join(";", _ws.S.Above.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value.ToString("R")));
        }

        // Each shown sensor's statistics per run over the visible range, kept until the key changes (one value buffer for
        // the percentiles, reused).
        readonly RangeStatsCalculator _calc = new RangeStatsCalculator();
        Dictionary<string, RangeStats[]> _stats = new Dictionary<string, RangeStats[]>();
        string _statsKey = "";

        Dictionary<string, RangeStats[]> Stats()
        {
            string key = RangeKey();
            if (key == _statsKey && ReferenceEquals(_statsGroups, _ws.Groups)) return _stats;
            var runs = _ws.Runs;
            var stats = new Dictionary<string, RangeStats[]>();
            foreach (var grp in _ws.Groups)
            {
                double above = _ws.AboveFor(grp.Unit);
                foreach (var s in grp.Series)
                {
                    if (stats.ContainsKey(s.Id)) continue;
                    stats[s.Id] = runs.Select(r => _calc.Of(r.Rec, r.Rec.Get(s.Id), r.ToRec(_ws.XMin), r.ToRec(_ws.XMax), above)).ToArray();
                }
            }
            _stats = stats;
            _statsKey = key;
            _statsGroups = _ws.Groups;
            return stats;
        }

        List<Group> _statsGroups;

        // ---------- copy and export ----------

        // The visible range table: a row per sensor and run with Min, P1, Avg, P99, Max and the time above.
        public ResultTable RangeTable()
        {
            var t = new ResultTable(Loc.T("Graph"), Loc.T("Sensor"), Loc.T("Run"), Loc.T("Min"), "P1", Loc.T("Avg"), "P99", Loc.T("Max"), Loc.T("Above (m:ss)"));
            t.Title = Loc.F("Visible range {0} to {1}", Ui.Dur(_ws.XMin), Ui.Dur(_ws.XMax));
            if (_ws.Runs.Count == 0) return t;
            var stats = Stats();
            foreach (var grp in _ws.Groups)
                foreach (var s in grp.Series)
                {
                    RangeStats[] st;
                    if (!stats.TryGetValue(s.Id, out st)) continue;
                    for (int i = 0; i < _ws.Runs.Count; i++)
                    {
                        var me = st[i];
                        if (!me.Ok) continue;
                        t.Add(grp.Title, grp.Label(s), _ws.Runs[i].Heading,
                            Fmt.Value(me.Basic.Min, grp.Type), Fmt.Value(me.P1, grp.Type), Fmt.Value(me.Basic.Avg, grp.Type),
                            Fmt.Value(me.P99, grp.Type), Fmt.Value(me.Basic.Max, grp.Type),
                            double.IsNaN(me.Above) ? "" : Ui.Dur(me.Above) + " > " + Ui.Num(_ws.AboveFor(grp.Unit)) + " " + grp.Unit);
                    }
                }
            return t;
        }

        ContextMenu ExportMenu()
        {
            var m = new ContextMenu();
            Action<string, Action> add = (text, act) => { var it = new MenuItem { Header = text }; it.Click += (s, a) => act(); m.Items.Add(it); };
            add(Loc.T("Copy the range table as text"), () => Export.Copy(_ws, RangeTable(), false));
            add(Loc.T("Copy the range table as Markdown"), () => Export.Copy(_ws, RangeTable(), true));
            add(Loc.T("Save the range table as CSV…"), () => Export.SaveCsv(_ws, RangeTable(), "MetricLens range"));
            return m;
        }
    }
}
