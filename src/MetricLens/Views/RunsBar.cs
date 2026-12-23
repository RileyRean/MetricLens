using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // Top of the Compare page, like a benchmark's result comparison: one column per run (its letter, name, date and
    // benchmark length), its headline numbers over the benchmark (RunSummary: averages, with the peak for the first run
    // and the difference to the first run for the others), and how it is lined up (the event that is time 0, a fine
    // shift in seconds) with a button to remove it. Labels sit once in a column on the left, so the numbers of all runs
    // line up in rows and fit next to each other even in a narrow window.
    public sealed partial class RunsBar : StackPanel
    {
        // Rows shown until "more" is opened, so the graphs do not move far down.
        const int ShownRows = 4;
        // Widths of a run column: from WideColumn the shift has its word, below TightColumn it goes under the event.
        const double WideColumn = 250, TightColumn = 170, LabelColumn = 70;
        static readonly string[] Cpu = { "cpu.temp", "cpu.power", "cpu.clock" }, Gpu = { "gpu.temp", "gpu.power", "gpu.clock" };

        readonly Workspace _ws;
        // "more" opened (this session only), and how narrow the run columns are.
        bool _allRows, _narrow, _tight;
        List<string> _keys = new List<string>();
        // The summaries the numbers show now, the number cells and the date lines (a live run's length grows).
        readonly Dictionary<Run, RunSummary> _shown = new Dictionary<Run, RunSummary>();
        readonly List<Cell> _cells = new List<Cell>();
        readonly List<Tuple<Run, System.Windows.Documents.Run>> _meta = new List<Tuple<Run, System.Windows.Documents.Run>>();

        sealed class Cell
        {
            public Run Run;
            public string Key;
            public FrameworkElement Box;
            public System.Windows.Documents.Run Value, Unit;
            public TextBlock Sub;
        }

        public RunsBar(Workspace ws)
        {
            _ws = ws;
            Margin = new Thickness(28, 12, 14, 0);
            ws.Rebuild += Fill;
            ws.Redraw += Refresh;
            // Notes saved here or on another page: the header shows them at once.
            RunMetaCache.Changed += path => { if (_ws.Runs.Any(r => string.Equals(r.Rec.Path, path, StringComparison.OrdinalIgnoreCase))) Fill(); };
            SizeChanged += (s, a) => { if (a.WidthChanged && _ws.Runs.Count > 0 && (Narrow() != _narrow || (Column() < TightColumn) != _tight)) Fill(); };
            Fill();
        }

        // Two sides at least: with one run open, the other side offers a list to choose the run to compare it with.
        int Sides { get { return Math.Max(2, _ws.Runs.Count); } }

        // The free side with one run open: A when only B is left.
        int FreeSide { get { return _ws.Runs.Count != 1 ? -1 : _ws.Runs[0].Slot == 0 ? 1 : 0; } }

        // The column of the i-th run.
        int Col(int i) { return i + (FreeSide == 0 ? 2 : 1); }

        // The width of one run's column (an estimate before the first layout).
        double Column()
        {
            double w = ActualWidth > 0 ? ActualWidth : 480;
            return (w - 32 - LabelColumn) / Sides;
        }

        bool Narrow() { return Column() < WideColumn; }

        // The headline rows: temperature, power and clock of the device that worked harder in the first run (by its
        // power), then the other's; only those some run has.
        List<string> Keys()
        {
            var first = _ws.Runs[0].Summary;
            var cp = first.Get("cpu.power");
            var gp = first.Get("gpu.power");
            bool gpuFirst = gp != null && (cp == null || gp.Stats.Avg > cp.Stats.Avg);
            var order = gpuFirst ? Gpu.Concat(Cpu) : Cpu.Concat(Gpu);
            return order.Where(k => _ws.Runs.Any(r => r.Summary.Get(k) != null)).ToList();
        }

        void Fill()
        {
            Children.Clear();
            _cells.Clear();
            _analysisCells.Clear();
            _meta.Clear();
            _shown.Clear();
            if (_ws.Runs.Count == 0) { Visibility = Visibility.Collapsed; return; }
            Visibility = Visibility.Visible;
            _narrow = Narrow();
            _tight = Column() < TightColumn;
            _keys = Keys();
            foreach (var r in _ws.Runs) _shown[r] = r.Summary;

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = LabelColumn - 8 });
            for (int i = 0; i < Sides; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int row = 0;
            Func<int> next = () => { g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); return row++; };

            // Who: letter, line style (overlay), name, date and length; then the user's label, tags and note.
            int who = next(), when = next(), notes = next();
            LoadMetas();
            bool bench = _ws.Runs.Any(r => r.Summary.HasBenchmark);
            var cards = new List<FrameworkElement>();
            Put(g, new TextBlock
            {
                Text = Loc.T("Average"), Foreground = Ui.Muted, FontSize = 13, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4),
                ToolTip = (bench ? Loc.T("Averages over the benchmark: from") : Loc.T("Averages over the whole recording (no run has benchmark markers). With markers: from"))
                    + Loc.F(" the benchmark's start marker to its end marker, the whole recording when a run has none.\nThe line below it: the peak for run {0}, the difference to run {0} for the others.", _ws.Runs[0].Letter)
            }, who, 0, 2);
            for (int i = 0; i < _ws.Runs.Count; i++)
            {
                var r = _ws.Runs[i];
                cards.Add(Put(g, RunCard(), 0, Col(i)));
                Put(g, Identity(r), who, Col(i)).Margin = new Thickness(16, 6, 2, 0);
                Put(g, Meta(r), when, Col(i)).Margin = Pad(0, 4);
                Put(g, NotesLine(r), notes, Col(i)).Margin = Pad(0, 4);
            }

            // The benchmark's score (when a run has one) with score per watt; the others' difference to the first run.
            if (_ws.Runs.Any(r => ScoreOf(r) != null))
            {
                int y = next();
                Put(g, RowLabel(Loc.T("Score"), Loc.F("The benchmark's own result (typed in Notes and score, or imported from 3DMark's result file or PresentMon). The small line: score per watt (over the average CPU + GPU power during the benchmark), or the difference to run {0}.", _ws.Runs[0].Letter)), y, 0);
                for (int i = 0; i < _ws.Runs.Count; i++) Put(g, ScoreCell(_ws.Runs[i]), y, Col(i)).Margin = Pad(1, 3);
            }
            AddExtras(g, next);

            // The numbers.
            int shown = _allRows ? _keys.Count : Math.Min(ShownRows, _keys.Count);
            for (int k = 0; k < shown; k++)
            {
                string key = _keys[k];
                int y = next();
                var label = Put(g, new TextBlock { Foreground = Ui.Muted, FontSize = 14, VerticalAlignment = VerticalAlignment.Center }, y, 0) as TextBlock;
                var h = _ws.Runs.Select(r => r.Summary.Get(key)).First(x => x != null);
                label.Text = h.Short;
                label.ToolTip = bench ? Loc.F("{0}: average over the benchmark", h.Label) : Loc.F("{0}: average over the recording", h.Label);
                for (int i = 0; i < _ws.Runs.Count; i++)
                {
                    var c = NumberCell(_ws.Runs[i], key);
                    Put(g, c.Box, y, Col(i)).Margin = Pad(1, 1);
                    _cells.Add(c);
                }
            }
            if (_keys.Count > ShownRows)
            {
                int y = next();
                var more = new Button
                {
                    Content = _allRows ? Loc.T("Fewer  ▴") : Loc.F("+{0} more  ▾", (_keys.Count - ShownRows)),
                    Style = (Style)Application.Current.FindResource("Tool"), Foreground = Ui.Muted, FontSize = 13,
                    HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(0, 0, 6, 0), Margin = new Thickness(-1, 0, 0, 0),
                    ToolTip = _allRows ? Loc.F("Show only the first {0} numbers", ShownRows) : Loc.F("Show {0}", string.Join(", ", _keys.Skip(ShownRows).Select(x => _ws.Runs.Select(r => r.Summary.Get(x)).First(h => h != null).Short)))
                };
                more.Click += (s, a) => { _allRows = !_allRows; Fill(); };
                Put(g, more, y, 0);
            }

            // Time at a limit, energy and heat soak over the benchmark (RunAnalysis).
            AnalysisRow(g, next(), Loc.T("At limit"), "limit",
                Loc.T("Time at a thermal, power or current limit during the benchmark, and why. From limit flags where the recording has them (HWiNFO logs), and from CPU and GPU temperatures at or above the thresholds in Compare, Limits. The graphs shade these stretches (red: thermal, amber: power, current or other)."));
            AnalysisRow(g, next(), Loc.T("Energy"), "energy",
                Loc.T("Energy used during the benchmark: CPU package power and GPU power added up over time (gaps in the data are left out)."));
            AnalysisRow(g, next(), Loc.T("Heat soak"), "soak",
                Loc.T("How clock, power and temperature of the busier device changed from the first minute of the benchmark to the last (a third of it each for runs under three minutes). Falling clocks with rising temperatures mean the cooling could not keep up."));
            // Frame rate rows (captures with frame times; RunsBar.Frames.cs).
            AddFrameRows(g, next);

            // Lining up: the event that is time 0 and a fine shift. It moves the graphs, so it goes with them.
            bool graphs = !_ws.S.CompareSummary;
            int align = graphs ? next() : -1;
            if (graphs) Put(g, RowLabel(Loc.T("Aligned at"), Loc.T("The moment of each run that is time 0 on the graphs, and a shift in seconds (+ = later). Pick the same event in every run to line them up.")), align, 0).Margin = new Thickness(0, 2, 0, 6);
            for (int i = 0; graphs && i < _ws.Runs.Count; i++)
            {
                var r = _ws.Runs[i];
                var right = new StackPanel { Orientation = Orientation.Horizontal };
                if (_tight)
                {
                    // Three or four runs in a narrow window: the shift below the event.
                    right.Margin = new Thickness(0, 4, 0, 0);
                    right.Children.Add(ShiftBox(r));
                    Put(g, Ui.Stack(AnchorBox(r), right), align, Col(i)).Margin = new Thickness(16, 2, 4, 6);
                    continue;
                }
                var line = new DockPanel();
                if (!_narrow) right.Children.Add(new TextBlock { Text = Loc.T("Shift"), Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0) });
                right.Children.Add(ShiftBox(r));
                DockPanel.SetDock(right, Dock.Right);
                line.Children.Add(right);
                line.Children.Add(AnchorBox(r));
                Put(g, line, align, Col(i)).Margin = new Thickness(16, 2, 4, 6);
            }
            if (FreeSide >= 0)
            {
                int side = FreeSide == 0 ? 1 : 2;
                cards.Add(Put(g, RunCard(), 0, side));
                var free = ChooseSide(FreeSide);
                Put(g, free, 0, side, row).Margin = new Thickness(16, 6, 8, 6);
            }
            foreach (var c in cards) Grid.SetRowSpan(c, row);
            UpdateNumbers();
            var card = Ui.Card(g, 0);
            card.ContextMenu = ExportMenu();
            Children.Add(card);
        }

        // Rows only some recordings have: hardware errors and alerts (red and orange, as on the graphs), and the RogControl
        // settings a capture was made with.
        void AddExtras(Grid g, Func<int> next)
        {
            if (_ws.Runs.Any(r => r.Summary.HardwareErrors > 0 || r.Summary.Alerts > 0))
            {
                int y = next();
                Put(g, RowLabel(Loc.T("Errors"), Loc.T("Hardware errors (WHEA-Logger events in the Windows System log) and alerts during the whole recording. They are marked on the graphs: red for hardware errors, orange for alerts.")), y, 0);
                for (int i = 0; i < _ws.Runs.Count; i++)
                {
                    var sum = _ws.Runs[i].Summary;
                    var t = new TextBlock { FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
                    if (sum.HardwareErrors > 0) t.Inlines.Add(new System.Windows.Documents.Run(RunSummary.ErrorsText(sum.HardwareErrors)) { Foreground = Ui.Bad, FontWeight = FontWeights.SemiBold });
                    if (sum.Alerts > 0)
                    {
                        if (t.Inlines.Count > 0) t.Inlines.Add(new System.Windows.Documents.Run("  ·  ") { Foreground = Ui.Muted });
                        t.Inlines.Add(new System.Windows.Documents.Run(sum.Alerts == 1 ? Loc.T("1 alert") : Loc.F("{0} alerts", sum.Alerts)) { Foreground = Ui.Warn });
                    }
                    if (t.Inlines.Count == 0) t.Inlines.Add(new System.Windows.Documents.Run(Loc.T("none")) { Foreground = Ui.Muted });
                    t.ToolTip = string.Join("\n", _ws.Runs[i].Rec.Markers.Where(m => m.Kind == MarkerKind.Whea || m.Kind == MarkerKind.Alert).Take(12).Select(m => Ui.Dur(m.T) + "  " + m.Text));
                    if (string.IsNullOrEmpty((string)t.ToolTip)) t.ToolTip = null;
                    Put(g, t, y, Col(i)).Margin = Pad(2, 2);
                }
            }
            if (_ws.Runs.Any(r => r.Summary.RogControl.Count > 0))
            {
                int y = next();
                Put(g, RowLabel("RogControl", Loc.T("RogControl's settings when the capture started (its profile, power and fan modes, GPU mode, curve optimizer), from the file RogControl publishes.")), y, 0);
                for (int i = 0; i < _ws.Runs.Count; i++)
                {
                    var rog = _ws.Runs[i].Summary.RogControl;
                    var t = new TextBlock { FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Foreground = rog.Count > 0 ? Ui.Text : Ui.Muted };
                    t.Text = rog.Count > 0 ? string.Join("  ·  ", rog.Select(kv => kv.Key + " " + kv.Value)) : "–";
                    if (rog.Count > 0) t.ToolTip = string.Join("\n", rog.Select(kv => kv.Key + ": " + kv.Value));
                    Put(g, t, y, Col(i)).Margin = Pad(2, 2);
                }
            }
        }

        // The notes of the open runs come from RunMetaCache: read on a worker the first time, then the header is built again.
        bool _metaLoading;

        async void LoadMetas()
        {
            var missing = _ws.Runs.Where(r => RunMetaCache.Get(r.Rec.Path) == null && !string.IsNullOrEmpty(r.Rec.Path)).Select(r => r.Rec.Path).ToList();
            if (missing.Count == 0 || _metaLoading) return;
            _metaLoading = true;
            try { await System.Threading.Tasks.Task.Run(() => { foreach (var p in missing) RunMetaCache.Load(p); }); }
            catch { }
            finally { _metaLoading = false; }
            Fill();
        }

        static RunMeta MetaOf(Run r) { return RunMetaCache.Get(r.Rec.Path); }

        static RunMeta ScoreOf(Run r)
        {
            var m = MetaOf(r);
            return m != null && m.Score.HasValue ? m : null;
        }

        // Label, tags and note of a run, or a hint: a click opens the notes editor.
        FrameworkElement NotesLine(Run r)
        {
            var m = MetaOf(r);
            string text = RunSearch.Summary(m, 60);
            var t = new TextBlock
            {
                Text = text.Length > 0 ? text : Loc.T("+ Notes and score"),
                Foreground = text.Length > 0 ? Ui.Text : Ui.Muted, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis,
                Cursor = Cursors.Hand, Background = Brushes.Transparent,
                ToolTip = Loc.F("{0}Click to edit run {1}'s label, tags, note and score.", (m != null && m.Note.Length > 0 ? m.Note + "\n\n" : ""), r.Letter)
            };
            t.MouseLeftButtonUp += (s, a) => EditNotes(r);
            return t;
        }

        void EditNotes(Run r)
        {
            if (r.Live) { _ws.Say(Loc.T("Add notes once the recording has ended.")); return; }
            NotesWindow.Edit(Window.GetWindow(this), _ws, r.Rec.Path, Loc.F("Run {0}  ·  {1}", r.Letter, RunName(r)), r.Summary);
        }

        FrameworkElement ScoreCell(Run r)
        {
            var m = ScoreOf(r);
            var box = new WrapPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand };
            box.MouseLeftButtonUp += (s, a) => EditNotes(r);
            if (m == null)
            {
                box.Children.Add(new TextBlock { Text = "–", Foreground = Ui.Muted, FontSize = 17 });
                box.ToolTip = Loc.F("No score for run {0}. Click to add one.", r.Letter);
                return box;
            }
            var value = new TextBlock { Foreground = Ui.Text, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 8, 0) };
            value.Inlines.Add(new System.Windows.Documents.Run(Scores.Format(m.Score.Value)) { FontSize = 20, FontWeight = FontWeights.SemiBold });
            if (m.ScoreUnit.Length > 0) value.Inlines.Add(new System.Windows.Documents.Run(" " + m.ScoreUnit) { FontSize = 13, Foreground = Ui.Muted });
            box.Children.Add(Fmt.Tabular(value));
            double pw = Scores.PerWatt(m.Score, r.Summary);
            var first = _ws.Runs[0];
            var fm = first != r ? ScoreOf(first) : null;
            string sub = !double.IsNaN(pw) ? Scores.Format(pw) + " " + Scores.PerWattUnit(m.ScoreUnit) : "";
            if (fm != null && fm.Score.Value != 0 && string.Equals(fm.ScoreUnit, m.ScoreUnit, StringComparison.OrdinalIgnoreCase))
                sub += (sub.Length > 0 ? "  ·  " : "") + Fmt.Percent(m.Score.Value - fm.Score.Value, fm.Score.Value);
            if (sub.Length > 0) box.Children.Add(Fmt.Tabular(new TextBlock { Text = sub, Foreground = Ui.Muted, FontSize = 13, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) }));
            box.ToolTip = Loc.F("Score of run {0}", r.Letter) + (m.ScoreSource.Length > 0 && m.ScoreSource != "manual" ? Loc.F(" (imported: {0})", m.ScoreSource) : "")
                + (double.IsNaN(pw) ? "" : Loc.F("\nPer watt: over {0} W average CPU + GPU power during the benchmark.", Ui.Num(Scores.AveragePower(r.Summary)))) + Loc.T("\nClick to edit.");
            return box;
        }

        static Thickness Pad(double top, double bottom) { return new Thickness(16, top, 8, bottom); }

        // ---------- time at limit, energy, heat soak ----------

        readonly List<Tuple<Run, string, TextBlock>> _analysisCells = new List<Tuple<Run, string, TextBlock>>();

        void AnalysisRow(Grid g, int y, string label, string kind, string tip)
        {
            Put(g, RowLabel(label, tip), y, 0);
            for (int i = 0; i < _ws.Runs.Count; i++)
            {
                var t = Fmt.Tabular(new TextBlock { Foreground = Ui.Text, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                Put(g, t, y, Col(i)).Margin = Pad(1, 1);
                _analysisCells.Add(Tuple.Create(_ws.Runs[i], kind, t));
            }
        }

        void UpdateAnalysis()
        {
            foreach (var c in _analysisCells)
            {
                var a = _ws.AnalysisOf(c.Item1);
                string text, tip;
                switch (c.Item2)
                {
                    case "limit":
                        text = a.LimitText();
                        tip = text.Length == 0 ? Loc.F("Run {0} has neither limit flags nor CPU or GPU temperatures.", c.Item1.Letter)
                            : Loc.F("Looked at: {0}", string.Join(", ", a.Limits.Sources.Take(8))) + (a.Limits.Sources.Count > 8 ? Loc.F(" and {0} more", (a.Limits.Sources.Count - 8)) : "")
                            + "\n" + LimitDetail(a);
                        break;
                    case "energy":
                        text = a.EnergyText();
                        tip = text.Length == 0 ? Loc.F("Run {0} has no CPU or GPU power sensor.", c.Item1.Letter) : a.Summary.HasBenchmark ? Loc.F("Over the benchmark ({0}).", Ui.Dur(a.Summary.Seconds)) : Loc.F("Over the whole recording ({0}).", Ui.Dur(a.Summary.Seconds));
                        break;
                    default:
                        text = a.SoakText();
                        tip = text.Length == 0 ? Loc.T("Too short, or no clock, power or temperature sensor.") : SoakDetail(a);
                        break;
                }
                c.Item3.Text = text.Length > 0 ? text : "–";
                c.Item3.ToolTip = tip;
            }
        }

        static string LimitDetail(RunAnalysis a)
        {
            var parts = a.Limits.ByReason(a.Summary.From, a.Summary.To);
            if (parts.Count == 0) return a.Summary.HasBenchmark ? Loc.T("No limit was hit during the benchmark.") : Loc.T("No limit was hit during the recording.");
            return string.Join("\n", parts.Select(p => MetricLens.Data.Limits.Word(p.Key) + ": " + ResultFormat.Duration(p.Value)))
                + "\n" + (a.Summary.HasBenchmark ? Loc.F("of {0} of benchmark", ResultFormat.Duration(a.Summary.Seconds)) : Loc.F("of {0} recorded", ResultFormat.Duration(a.Summary.Seconds)));
        }

        static string SoakDetail(RunAnalysis a)
        {
            return Loc.F("First {0} against the last {0}:", ResultFormat.Duration(a.Soak.Part)) + "\n"
                + string.Join("\n", a.Soak.Items.Select(i => i.Key + ": " + Fmt.Value(i.First, i.Type) + " → " + Fmt.Value(i.Last, i.Type) + " " + i.Unit
                    + " (" + ResultFormat.Signed(i.Delta, ResultFormat.Decimals(i.Type) < 0 ? 1 : ResultFormat.Decimals(i.Type), i.Unit) + ")"));
        }

        // ---------- copy and export ----------

        // The result columns as a table (one column per run), for the clipboard and CSV.
        public ResultTable ResultsTable()
        {
            var cols = _ws.Runs.Select(r => new RunColumn
            {
                Letter = r.Letter, Label = r.Label, Name = RunName(r), Start = r.Rec.Start, Analysis = _ws.AnalysisOf(r),
                Score = r.Meta.Score.HasValue ? Ui.Num(r.Meta.Score.Value) + (r.Meta.ScoreUnit.Length > 0 ? " " + r.Meta.ScoreUnit : "") : ""
            }).ToList();
            var t = ResultTable.Results(cols);
            t.Title = Loc.T("MetricLens results");
            return t;
        }

        ContextMenu ExportMenu()
        {
            var m = new ContextMenu();
            Action<string, Action> add = (text, act) => { var it = new MenuItem { Header = text }; it.Click += (s, a) => act(); m.Items.Add(it); };
            add(Loc.T("Copy results as text"), () => Export.Copy(_ws, ResultsTable(), false));
            add(Loc.T("Copy results as Markdown"), () => Export.Copy(_ws, ResultsTable(), true));
            add(Loc.T("Save results as CSV…"), () => Export.SaveCsv(_ws, ResultsTable(), "MetricLens results"));
            return m;
        }

        static FrameworkElement Put(Grid g, FrameworkElement e, int row, int col, int rowSpan = 1)
        {
            Grid.SetRow(e, row);
            Grid.SetColumn(e, col);
            Grid.SetRowSpan(e, rowSpan);
            g.Children.Add(e);
            return e;
        }

        // The backdrop of a run's column: the tile look of the kit, so each run reads as one result.
        static FrameworkElement RunCard()
        {
            return new Border
            {
                Background = Ui.Br("#1D2024"), BorderBrush = Ui.Br("#434953"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Margin = new Thickness(8, 0, 0, 0)
            };
        }

        static TextBlock RowLabel(string text, string tip)
        {
            return new TextBlock { Text = text, Foreground = Ui.Muted, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };
        }

        static string RunName(Run r)
        {
            var s = r.Summary;
            if (s.Benchmark.Length > 0) return s.Benchmark;
            return r.Rec.Benchmark.Length > 0 ? r.Rec.Benchmark : r.Rec.Title;
        }

        // The free side next to a single run: what to do with it, and the list.
        FrameworkElement ChooseSide(int slot)
        {
            string letter = ((char)('A' + slot)).ToString();
            var badge = Ui.RunBadge(letter);
            badge.HorizontalAlignment = HorizontalAlignment.Left;
            var pick = Ui.Primary(Ui.Button(Loc.F("Choose run {0}  ▾", letter), Loc.F("Choose the recording to show on side {0}", letter)));
            pick.HorizontalAlignment = HorizontalAlignment.Left;
            pick.Margin = new Thickness(0, 8, 0, 4);
            pick.Click += (s, a) => RunPicker.Open(_ws, slot, pick);
            return Ui.Stack(badge, pick, Ui.Note(Loc.T("Pick a second run to see both side by side.")));
        }

        // Letter, name (a click opens the list of recordings for this side) and a button that removes the run.
        FrameworkElement Identity(Run r)
        {
            var line = new DockPanel();
            var badge = Ui.RunBadge(r.Letter);
            badge.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(badge, Dock.Left);
            line.Children.Add(badge);
            var remove = Ui.Tool("\uE711", null, Loc.F("Remove run {0} from the comparison", r.Letter));
            remove.Padding = new Thickness(6, 3, 6, 3);
            remove.Foreground = Ui.Muted;
            remove.Click += (s, a) => _ws.RemoveRun(r);
            DockPanel.SetDock(remove, Dock.Right);
            line.Children.Add(remove);
            // The run's label (its notes, or the name it was kept under) first, then what ran.
            var name = new TextBlock
            {
                FontSize = 16, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            };
            string label = r.Label;
            if (label.Length > 0 && label != RunName(r))
            {
                name.Inlines.Add(new System.Windows.Documents.Run(label));
                name.Inlines.Add(new System.Windows.Documents.Run("  ·  " + RunName(r)) { Foreground = Ui.Muted, FontWeight = FontWeights.Normal, FontSize = 14 });
            }
            else name.Text = RunName(r);
            var inside = new DockPanel();
            var arrow = new TextBlock { Text = "▾", Foreground = Ui.Muted, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(arrow, Dock.Right);
            inside.Children.Add(arrow);
            inside.Children.Add(name);
            var pick = new Button
            {
                Content = inside, Style = (Style)Application.Current.FindResource("Tool"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(-6, 0, 4, 0),
                ToolTip = Loc.F("Choose which recording is on side {0}, or swap it with another side", r.Letter) + "\n\n" + (r.Label.Length > 0 ? r.Label + "\n" : "") + r.Rec.Title + "\n" + r.Rec.Path
            };
            System.Windows.Automation.AutomationProperties.SetName(pick, Loc.F("Run {0}: {1}. Choose another recording", r.Letter, RunName(r)));
            pick.Click += (s, a) => RunPicker.Open(_ws, r.Slot, pick);
            line.Children.Add(pick);
            return line;
        }

        // Line style in the overlay, date and length of the benchmark.
        FrameworkElement Meta(Run r)
        {
            var line = new DockPanel();
            if (!_ws.S.Stacked && _ws.Runs.Count > 1)
            {
                var dash = new Line
                {
                    X1 = 0, X2 = 22, Y1 = 1.5, Y2 = 1.5, Stroke = Ui.Text, StrokeThickness = 2, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = Loc.F("Run {0}'s line style in the graphs", r.Letter)
                };
                if (r.Dash != null) dash.StrokeDashArray = new DoubleCollection(r.Dash);
                DockPanel.SetDock(dash, Dock.Left);
                line.Children.Add(dash);
            }
            var t = new TextBlock { Foreground = Ui.Muted, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            line.Children.Add(t);
            var main = new System.Windows.Documents.Run(MetaText(r));
            t.Inlines.Add(main);
            if (r.Rec.HasEnd && r.Rec.EndNote.StartsWith("unexpected", StringComparison.OrdinalIgnoreCase))
                t.Inlines.Add(new System.Windows.Documents.Run(Loc.T(" · ended unexpectedly")) { Foreground = Ui.Warn });
            Fmt.Tabular(t);
            var sum = r.Summary;
            t.ToolTip = (r.Rec.Start.Year > 2000 ? Loc.F("Recorded {0}", r.Rec.Start.ToString("f", CultureInfo.CurrentCulture)) + "\n" : "")
                + (sum.HasBenchmark ? Loc.F("Benchmark {0} (m:ss) of {1} recorded", Ui.Dur(sum.Seconds), Ui.Dur(r.Rec.Duration)) : Loc.F("{0} (m:ss) recorded, no benchmark markers", Ui.Dur(r.Rec.Duration)))
                + "\n" + r.Rec.Format + " " + r.Rec.Kind + (r.Live ? Loc.T(", live") : "");
            if (r.Live) _meta.Add(Tuple.Create(r, main));
            return line;
        }

        static string MetaText(Run r)
        {
            var s = r.Summary;
            var d = r.Rec.Start;
            string date = d.Year > 2000 ? d.ToString(d.Year == DateTime.Now.Year ? "d MMM HH:mm" : "d MMM yyyy HH:mm", CultureInfo.CurrentCulture) + " · " : "";
            return date + Length(s.HasBenchmark ? s.Seconds : r.Rec.Duration) + (r.Live ? Loc.T(" · live") : "");
        }

        // "45 s", "10 min", "1 h 05 min": a length that cannot be read as a time of day next to the date.
        static string Length(double sec)
        {
            if (double.IsNaN(sec) || sec < 0) return "";
            if (sec < 90) return Math.Round(sec).ToString("0", CultureInfo.CurrentCulture) + " s";
            double min = Math.Round(sec / 60);
            return min < 60 ? min.ToString("0", CultureInfo.CurrentCulture) + " min" : Loc.F("{0} h {1} min", Math.Floor(min / 60).ToString("0", CultureInfo.CurrentCulture), (min % 60).ToString("00", CultureInfo.CurrentCulture));
        }

        Cell NumberCell(Run r, string key)
        {
            var c = new Cell { Run = r, Key = key };
            var value = new TextBlock { Foreground = Ui.Text, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 8, 0) };
            c.Value = new System.Windows.Documents.Run { FontSize = 17, FontWeight = FontWeights.SemiBold };
            c.Unit = new System.Windows.Documents.Run { FontSize = 13, Foreground = Ui.Muted };
            value.Inlines.Add(c.Value);
            value.Inlines.Add(c.Unit);
            Fmt.Tabular(value);
            c.Sub = Fmt.Tabular(new TextBlock { Foreground = Ui.Muted, FontSize = 13, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2) });
            var box = new WrapPanel { Background = Brushes.Transparent };
            box.Children.Add(value);
            box.Children.Add(c.Sub);
            c.Box = box;
            return c;
        }

        // Writes the numbers of every cell from the runs' summaries (after a fill, or when a live run's changed).
        void UpdateNumbers()
        {
            if (_ws.Runs.Count == 0) return;
            UpdateAnalysis();
            var first = _ws.Runs[0];
            foreach (var c in _cells)
            {
                var s = c.Run.Summary;
                var h = s.Get(c.Key);
                var b = c.Run != first ? first.Summary.Get(c.Key) : null;
                if (h == null)
                {
                    c.Value.Text = "–";
                    c.Unit.Text = "";
                    c.Sub.Text = "";
                    c.Box.ToolTip = Loc.F("Run {0} has no such sensor.", c.Run.Letter);
                    continue;
                }
                c.Value.Text = Fmt.Avg(h);
                c.Unit.Text = h.Unit.Length > 0 ? " " + h.Unit : "";
                string unit = h.Unit.Length > 0 ? " " + h.Unit : "";
                string span = s.HasBenchmark ? Loc.F("the benchmark ({0})", Ui.Dur(s.Seconds)) : Loc.F("the whole recording ({0})", Ui.Dur(s.Seconds));
                var data = c.Run.Rec.Get(h.SeriesId);
                string tip = h.Label + (data != null ? " (" + data.Info.Name + ")" : "") + Loc.F(", run {0}", c.Run.Letter) + "\n"
                    + Loc.F("Average {0}, lowest {1}, peak {2} over {3}", Fmt.Value(h.Stats.Avg, h.Type) + unit, Fmt.Value(h.Stats.Min, h.Type) + unit, Fmt.Value(h.Stats.Max, h.Type) + unit, span);
                if (b != null)
                {
                    double d = h.Stats.Avg - b.Stats.Avg;
                    // No "−0%" for a difference too small to show as a percentage.
                    string pct = Math.Abs(d) >= Math.Abs(b.Stats.Avg) * 0.0005 ? Fmt.Percent(d, b.Stats.Avg) : "";
                    c.Sub.Text = Fmt.Delta(d, h.Type) + (pct.Length > 0 ? "  " + pct : "");
                    tip += Loc.F("\nRun {0}: {1}{2} ({3}{4}). Neither direction is better by itself.", first.Letter, Fmt.Value(b.Stats.Avg, b.Type), unit, Fmt.Delta(d, h.Type), (pct.Length > 0 ? ", " + pct : ""));
                }
                else c.Sub.Text = Fmt.Peak(h);
                c.Box.ToolTip = tip;
            }
        }

        // On every redraw: a live run's length, and its numbers once its summary was worked out again (at most every
        // few seconds, see Run.Summary).
        void Refresh()
        {
            if (_ws.Runs.Count == 0 || _shown.Count == 0) return;
            foreach (var x in _meta) { string t = MetaText(x.Item1); if (x.Item2.Text != t) x.Item2.Text = t; }
            bool changed = false, extras = false;
            foreach (var r in _ws.Runs)
            {
                RunSummary was;
                if (!_shown.TryGetValue(r, out was)) return;
                var now = r.Summary;
                if (!ReferenceEquals(was, now))
                {
                    // New errors in a live run add or change a row: built again.
                    if (was.HardwareErrors != now.HardwareErrors || was.Alerts != now.Alerts) extras = true;
                    _shown[r] = now;
                    changed = true;
                }
            }
            if (!changed) return;
            if (extras || !Keys().SequenceEqual(_keys)) Fill();
            else UpdateNumbers();
        }

        // Which moment of the run is time 0.
        ComboBox AnchorBox(Run r)
        {
            var anchor = new ComboBox
            {
                MinWidth = 130, MaxWidth = 260, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0),
                ToolTip = Loc.F("Time 0 of run {0}: {1}. Pick the same event in every run to line them up.", r.Letter, r.AnchorText)
            };
            // Items with a template that cuts a long name with "…" (the plain text of a ComboBoxItem would be clipped).
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Label"));
            text.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("Tip"));
            text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            anchor.ItemTemplate = new DataTemplate { VisualTree = text };
            var items = new List<AnchorItem> { new AnchorItem { Label = Loc.T("Recording start"), Tip = Loc.T("0:00, the first sample") } };
            bool oneBenchmark = r.Rec.Markers.Count(m => m.Kind == MarkerKind.Start) == 1;
            int sel = 0;
            foreach (var m in r.Rec.Markers)
            {
                items.Add(new AnchorItem { Marker = m, Label = AnchorLabel(m, oneBenchmark), Tip = Loc.F("{0} into the recording: {1}", Ui.Dur(m.T), m.Text) });
                if (r.Anchor == m.T && r.AnchorText == m.Text) sel = items.Count - 1;
            }
            anchor.ItemsSource = items;
            anchor.SelectedIndex = sel;
            anchor.SelectionChanged += (s, a) =>
            {
                var it = anchor.SelectedItem as AnchorItem;
                _ws.SetAnchor(r, it != null ? it.Marker : null);
            };
            return anchor;
        }

        public sealed class AnchorItem
        {
            public Marker Marker;
            public string Label { get; set; }
            public string Tip { get; set; }
        }

        // Short enough for a narrow column: "Benchmark start" in a capture, "Cinebench R23 start" in a session with
        // several benchmarks, a note's text.
        static string AnchorLabel(Marker m, bool oneBenchmark)
        {
            if (m.Kind != MarkerKind.Start && m.Kind != MarkerKind.End) return m.Text;
            bool start = m.Kind == MarkerKind.Start;
            if (oneBenchmark) return start ? Loc.T("Benchmark start") : Loc.T("Benchmark end");
            string name = m.Text.Substring(m.Text.IndexOf(':') + 1).Trim();
            int p = name.LastIndexOf(" (", StringComparison.Ordinal);
            if (p > 0 && name.EndsWith(")", StringComparison.Ordinal)) name = name.Substring(0, p);
            if (name.Length == 0) return start ? Loc.T("Benchmark start") : Loc.T("Benchmark end");
            return start ? Loc.F("{0} start", name) : Loc.F("{0} end", name);
        }

        // A fine shift in seconds: Enter or leaving the box applies, the arrow keys move by a second.
        FrameworkElement ShiftBox(Run r)
        {
            var off = Ui.Number(48);
            off.Margin = new Thickness(0, 2, 4, 2);
            off.Text = r.Offset.ToString("0.###", CultureInfo.CurrentCulture);
            off.ToolTip = Loc.F("Moves run {0} in time, in seconds (+ = later). Enter applies; the arrow keys move it by a second.", r.Letter);
            // Only finite shifts up to MaxOffset: NaN, infinity or huge numbers would blank the graphs and break the time axis.
            Action<double> set = v =>
            {
                if (v != r.Offset && !_ws.SetOffset(r, v))
                    _ws.Say(Loc.F("The shift must be a number of seconds from -{0} to {1}.", Workspace.MaxOffset.ToString("0", CultureInfo.CurrentCulture), Workspace.MaxOffset.ToString("0", CultureInfo.CurrentCulture)));
                off.Text = r.Offset.ToString("0.###", CultureInfo.CurrentCulture);
            };
            bool typed = false;
            Action apply = () =>
            {
                double v;
                if (double.TryParse(off.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out v) || double.TryParse(off.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) set(v);
                else set(double.NaN);
            };
            // Enter applies only what was typed: an untouched box must not set the shown (rounded) text back as the shift.
            off.KeyDown += (s, a) => { if (a.Key == Key.Enter && typed) { typed = false; apply(); } };
            off.PreviewKeyDown += (s, a) =>
            {
                if (a.Key != Key.Up && a.Key != Key.Down) return;
                a.Handled = true;
                set(r.Offset + (a.Key == Key.Up ? 1 : -1));
            };
            // Leaving the box applies what was typed, but not when the box goes away because the header is built again
            // (a live run's numbers changed): a half-typed number is not applied behind the user's back.
            off.TextChanged += (s, a) => { if (off.IsKeyboardFocusWithin) typed = true; };
            off.LostKeyboardFocus += (s, a) => { if (typed && off.IsVisible) { typed = false; apply(); } };
            var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            p.Children.Add(off);
            p.Children.Add(new TextBlock { Text = "s", Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            return p;
        }
    }
}
