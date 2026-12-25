using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using MetricLens.Collector;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // One recording in the comparison. All runs share one time axis in "view seconds": a run's view time 0 is its anchor
    // (the start of the file, or an event such as "start: 3DMark"), moved by Offset seconds. So two runs of the same
    // benchmark line up at the benchmark start even when they were recorded days apart.
    public sealed class Run
    {
        public Recording Rec;
        public RecordingReader Reader;
        public bool Live;
        public int Slot;
        public double Anchor;
        public string AnchorText = Loc.T("Start of the recording");
        // Lined up at the start of the recording (no event): compare this, never AnchorText (shown text, rule 15).
        public bool AnchorAtStart = true;
        public double Offset;
        // The user (or a comparison opened again) chose the anchor or the shift: runs are not lined up automatically then.
        public bool AlignedByHand;
        // Live runs: the markers shown in the runs bar and the graphs' top bar, and failed reads in a row.
        public int MarkersSeen;
        public int ReadErrors;
        // Custom sensors computed for this run (Compare, Custom sensors); a live run computes its new samples each second.
        public CustomSeriesSet Custom;
        // A run made in memory (an aggregate of runs), with no file until it is saved.
        public bool Synthetic;

        public string Letter { get { return ((char)('A' + Slot)).ToString(); } }
        public double ToView(double recT) { return recT - Anchor + Offset; }
        public double ToRec(double viewT) { return viewT + Anchor - Offset; }
        public double ViewStart { get { return ToView(0); } }
        public double ViewEnd { get { return ToView(Rec.Duration); } }

        // Line style that tells the runs apart in the overlay layout (colour stays the series' colour).
        public static readonly double[][] Dashes = { null, new double[] { 4, 2 }, new double[] { 1, 1.6 }, new double[] { 5, 2, 1, 2 } };
        public double[] Dash { get { return Dashes[Slot % Dashes.Length]; } }

        // The run's headline numbers (RunSummary) for the compare header: computed once, again only when the data or the
        // markers changed, and for a live run at most every 5 seconds (not at every redraw).
        RunSummary _summary;
        int _summaryCount = -1, _summaryMarkers = -1;
        DateTime _summaryAt;

        public RunSummary Summary
        {
            get
            {
                bool stale = _summary == null || _summaryCount != Rec.Count || _summaryMarkers != Rec.Markers.Count;
                if (stale && (_summary == null || !Live || (DateTime.UtcNow - _summaryAt).TotalSeconds >= 5))
                {
                    _summary = RunSummary.Of(Rec);
                    _summaryCount = Rec.Count;
                    _summaryMarkers = Rec.Markers.Count;
                    _summaryAt = DateTime.UtcNow;
                }
                return _summary;
            }
        }

        // The run's notes (label, note, tags, score) from its side file, read with the recording off the UI thread and again
        // through Workspace.MetaChanged. Never null.
        public RunMeta Meta = new RunMeta();

        // The short name next to the letter (RunLabel: the notes' label, else a kept recording's name), "" for none.
        public string Label { get { return RunLabel.Of(Meta, Rec.Path); } }
        // "A" or "A · CO -20".
        public string Heading { get { return RunLabel.WithLetter(Letter, Label); } }
        // The same, with the label cut for tight places (tooltip columns, legends).
        public string ShortHeading { get { return RunLabel.WithLetter(Letter, RunLabel.Short(Label, 16)); } }

        // Time at a limit, the limit bands, energy and heat soak (RunAnalysis): worked out with the summary, again when the
        // data, the markers or the limit settings changed, for a live run at most every 5 seconds.
        RunAnalysis _analysis;
        RunSummary _analysisOf;
        string _analysisKey;
        DateTime _analysisAt;

        public RunAnalysis Analysis(LimitSettings limits)
        {
            var sum = Summary;
            string key = limits != null ? limits.Key : "";
            bool stale = _analysis == null || !ReferenceEquals(_analysisOf, sum) || _analysisKey != key;
            bool settings = _analysis != null && _analysisKey != key;
            if (stale && (_analysis == null || settings || !Live || (DateTime.UtcNow - _analysisAt).TotalSeconds >= 5))
            {
                _analysis = RunAnalysis.Of(Rec, sum, limits);
                _analysisOf = sum;
                _analysisKey = key;
                _analysisAt = DateTime.UtcNow;
            }
            return _analysis;
        }

        // The tests inside the benchmark (Segments), found once; a live run has none until it is opened again.
        List<Segment> _parts;
        public List<Segment> Parts
        {
            get { return Live ? new List<Segment>() : _parts ?? (_parts = Segments.Find(Rec)); }
        }

        public void SetAnchor(Marker m)
        {
            Anchor = m != null ? m.T : 0;
            AnchorText = m != null ? m.Text : Loc.T("Start of the recording");
            AnchorAtStart = m == null;
        }

        // Captures line up at their first benchmark start; sessions at their start.
        public void DefaultAnchor()
        {
            var start = Rec.Kind == "capture" || Rec.Kind == Aggregate.Kind || Rec.Format == "RogControl" ? Rec.Markers.FirstOrDefault(m => m.Kind == MarkerKind.Start) : null;
            SetAnchor(start);
        }
    }

    // One graph: the sensors of one kind of hardware (CPU, one GPU, memory, drives, network, ...) with one type and unit,
    // so a graph never mixes CPU threads with GPU engines and drive activity, and never has two y axes.
    public sealed class Group
    {
        public string Key = "";
        public string Title = "";
        public string Category = "";
        public string Hardware = "";
        public string Type = "";
        public string Unit = "";
        public readonly List<SeriesInfo> Series = new List<SeriesInfo>();
        // Short names inside this graph: the hardware is in the title, so only the sensor's name, with the hardware added
        // only where the graph holds several devices (drives, network adapters), and a number where names repeat.
        public readonly Dictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string Label(SeriesInfo s)
        {
            string l;
            return Labels.TryGetValue(s.Id, out l) ? l : s.Name;
        }

        static string KeyOf(SeriesInfo s, out string category, out string hardware)
        {
            category = Units.Category(s);
            // Every GPU gets its own graphs (an integrated and a dedicated GPU are not one device).
            hardware = category == Units.Gpu ? s.Hardware : "";
            return category + "|" + hardware + "|" + s.Type + "|" + s.Unit;
        }

        // Sorts series into graphs: CPU first, then each GPU, memory, drives, network, ...; within one, by type.
        public static List<Group> Build(IEnumerable<SeriesInfo> series)
        {
            var map = new Dictionary<string, Group>();
            foreach (var s in series)
            {
                string cat, hw;
                string key = KeyOf(s, out cat, out hw);
                Group g;
                if (!map.TryGetValue(key, out g))
                {
                    string prefix = cat == Units.Gpu && hw.Length > 0 ? hw : cat == Units.Other ? "" : cat;
                    map[key] = g = new Group
                    {
                        Key = key, Category = cat, Hardware = hw, Type = s.Type, Unit = s.Unit,
                        Title = (prefix.Length > 0 ? prefix + "  ·  " : "") + Units.GroupTitle(s.Type, s.Unit)
                    };
                }
                g.Series.Add(s);
            }
            var list = map.Values.OrderBy(g => Units.CategoryRank(g.Category)).ThenBy(g => g.Hardware).ThenBy(g => Units.Rank(g.Type)).ThenBy(g => g.Title).ToList();
            foreach (var g in list)
            {
                bool devices = g.Series.Select(x => x.Hardware).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
                var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var s in g.Series)
                {
                    string label = devices && s.Hardware.Length > 0 ? s.Hardware + " · " + s.Name : s.Name;
                    int n;
                    seen[label] = n = (seen.TryGetValue(label, out n) ? n : 0) + 1;
                    g.Labels[s.Id] = n > 1 ? label + " (" + n + ")" : label;
                }
            }
            return list;
        }
    }

    // Everything the charts, the readout and the side panels share: runs, the shown series, the time window and the cursor.
    public sealed class Workspace
    {
        public const int MaxRuns = 4;

        public readonly ViewerSettings S = ViewerSettings.Load();
        public readonly List<Run> Runs = new List<Run>();
        // The ids of the series shown now: the recommended ones of the open runs, or the user's own choice.
        public readonly HashSet<string> Selected;
        public List<Group> Groups = new List<Group>();

        // The time window (view seconds).
        public double XMin = 0, XMax = 60;
        // The cursor: where the pointer is, or where it was pinned with a click.
        public double? Cursor;
        public bool Pinned;
        // A range being selected with the mouse (drag), drawn on every chart.
        public double? SelA, SelB;
        // The series under the pointer in the readout: drawn on top, the others faded.
        public string Highlight;
        public bool Follow = true;
        // Lines switched off by a click on their legend entry (still listed, not drawn; for this session only).
        public readonly HashSet<string> Hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public bool Visible(SeriesInfo s) { return !Hidden.Contains(s.Id); }
        // Changes whenever Hidden changes, so the charts know their lines and y scale are out of date.
        public int HiddenVersion;

        // Only the graphs and their legends change: the table, the runs bar and the sensor list stay as they are.
        public event Action LegendChanged;

        public void ToggleHidden(string id)
        {
            if (!Hidden.Remove(id)) Hidden.Add(id);
            HiddenVersion++;
            var h = LegendChanged;
            if (h != null) h();
            FireRedraw();
        }

        // ---------- quick time ranges ----------

        // From the earliest benchmark start to the latest benchmark end of the runs (view time), with a little room.
        public bool BenchmarkSpan(out double a, out double b)
        {
            a = double.MaxValue; b = double.MinValue;
            foreach (var r in Runs)
            {
                var start = r.Rec.Markers.FirstOrDefault(m => m.Kind == MarkerKind.Start);
                if (start == null) continue;
                var end = r.Rec.Markers.LastOrDefault(m => m.Kind == MarkerKind.End && m.T >= start.T);
                a = Math.Min(a, r.ToView(start.T));
                b = Math.Max(b, r.ToView(end != null ? end.T : r.Rec.Duration));
            }
            if (a == double.MaxValue) return false;
            double pad = Math.Max(5, (b - a) * 0.04);
            a -= pad; b += pad;
            return true;
        }

        public void ShowBenchmark()
        {
            double a, b;
            if (BenchmarkSpan(out a, out b)) { ZoomTo(a, b); Follow = false; }
            else Say(Loc.T("None of the open runs has a benchmark start marker."));
        }

        // The last minutes of the data (and keep following it when it is live).
        public void ShowLast(double seconds)
        {
            double lo, hi;
            DataRange(out lo, out hi);
            XMin = Math.Max(lo, hi - seconds);
            XMax = hi;
            Follow = true;
            FireRedraw();
        }

        // Runs or series changed: charts and tables are built again.
        public event Action Rebuild;
        // The window or the data changed: everything is drawn again.
        public event Action Redraw;
        // Only the cursor, the pin or the dragged range changed: the charts draw just their cursor layer.
        public event Action CursorChanged;
        // ShowPart put a test on the graphs (Compare scrolls to them).
        public event Action PartShown;
        public event Action<string> Message;

        readonly DispatcherTimer _live = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

        public Workspace()
        {
            Selected = new HashSet<string>(ShowsRecommended ? new List<string>() : S.Selected, StringComparer.OrdinalIgnoreCase);
            _live.Tick += (s, a) => LiveTick();
            _live.Start();
        }

        bool _windowHidden;

        // The main window was hidden (in the tray) or shown again. While hidden, live runs are not read every second (the
        // window may stay in the tray for days); when shown, the timer starts again and the runs catch up at once. The
        // catch-up reads what was written meanwhile on the UI thread, like every live read (the lists must not change
        // while a chart draws them); a live run is a session file, which the collector closes after a day at most.
        public void SetWindowHidden(bool hidden)
        {
            if (hidden == _windowHidden) return;
            _windowHidden = hidden;
            if (hidden || _closed) { _live.Stop(); return; }
            _live.Start();
            LiveTick();
        }

        bool _closed;
        public bool Closed { get { return _closed; } }

        // The window of this workspace is gone (closed, or made again for a new look): the live timer stops for good. A
        // running DispatcherTimer is kept by the dispatcher, and through its Tick by this workspace and every page that
        // listens to it, so an old window would otherwise stay in memory (and keep reading live files) until MetricLens quits.
        public void Close()
        {
            _closed = true;
            _live.Stop();
        }

        public void Say(string m) { var h = Message; if (h != null) h(m); }

        // ---------- runs ----------

        // Files still being read, with the place (A to D) kept for each: they count against the four runs and cannot be
        // opened twice, and the runs stand in the order they were asked for, not in the order their files were read.
        readonly Dictionary<string, int> _opening = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // The first place no run has and no opening file keeps (only while Room is above 0).
        int FreeSlot() { return Enumerable.Range(0, MaxRuns).First(i => Runs.All(r => r.Slot != i) && !_opening.ContainsValue(i)); }

        // Room for more runs, counting the files that are still being read.
        public int Room { get { return MaxRuns - Runs.Count - _opening.Count; } }

        public bool CanAdd(out string why)
        {
            why = Room <= 0 ? Loc.F("Up to {0} runs can be compared. Remove one first (× next to it).", MaxRuns) : "";
            return why.Length == 0;
        }

        public bool IsOpen(string path)
        {
            string full = Path.GetFullPath(path);
            return _opening.ContainsKey(full) || RunOf(path) != null;
        }

        static bool SamePath(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        }

        // The open run of a file, or null.
        public Run RunOf(string path) { return Runs.FirstOrDefault(r => SamePath(r.Rec.Path, path)); }

        // A recording was moved (kept, renamed, put back): its open run follows it, so it is not opened twice and a
        // delete of the new file finds it.
        public void Moved(string oldPath, string newPath)
        {
            var r = RunOf(oldPath);
            if (r == null || string.IsNullOrEmpty(newPath) || SamePath(oldPath, newPath)) return;
            if (r.Reader != null) r.Reader.MovedTo(newPath); else r.Rec.Path = newPath;
            FireRebuild();
        }

        // Whether the collector is writing this file now (its session or its capture): such a file opens live.
        public static bool BeingWritten(CollectorState st, string path)
        {
            return st != null && st.IsAlive() && (SamePath(st.SessionPath, path) || SamePath(st.CapturePath, path));
        }

        // Work that must not be cut off by closing the window (moving recordings): the window stays open until it ends.
        public string Busy { get; private set; }
        int _busy;
        public void BeginBusy(string what) { _busy++; Busy = what; }
        public void EndBusy()
        {
            if (--_busy > 0) return;
            _busy = 0;
            Busy = null;
            var h = Idle;
            if (h != null) h();
        }

        // The busy work ended (the window closes then if that was asked for meanwhile).
        public event Action Idle;

        // The file each side was last asked to show (Choose): when two are picked for one side in a row, the last one stays.
        readonly Dictionary<int, string> _chosen = new Dictionary<int, string>();

        // The picker on top of a side of Compare: shows this recording on that side (0 = A) in place of the one there. A run
        // that is open on another side changes places with it.
        public void Choose(int slot, string path, bool live)
        {
            var here = Runs.FirstOrDefault(r => r.Slot == slot);
            var open = RunOf(path);
            if (open != null)
            {
                _chosen.Remove(slot);
                if (open == here) return;
                if (here != null) here.Slot = open.Slot;
                open.Slot = slot;
                Runs.Sort((a, b) => a.Slot.CompareTo(b.Slot));
                AlignParts();
                FireRebuild();
                return;
            }
            if (IsOpen(path)) { Say(Loc.F("{0} is already open.", Path.GetFileName(path))); return; }
            Open(path, live, slot);
        }

        public void OpenFile(string path, bool live = false)
        {
            string why;
            if (IsOpen(path)) { Say(Loc.F("{0} is already open.", Path.GetFileName(path))); return; }
            if (!CanAdd(out why)) { Say(why); return; }
            Open(path, live, null);
        }

        // side: the side to put it on, in place of the run there; null for the first free one.
        async void Open(string path, bool live, int? side)
        {
            string full = Path.GetFullPath(path);
            int round = _openRound;
            int slot = side ?? FreeSlot();
            if (side.HasValue) _chosen[slot] = full;
            _opening[full] = slot;
            Say(Loc.F("Opening {0}…", Path.GetFileName(path)));
            try
            {
                var reader = new RecordingReader(path);
                var read = System.Diagnostics.Stopwatch.StartNew();
                // The run notes (label) and custom sensors come with the recording, on the same worker.
                RunMeta meta = null;
                var defs = S.CustomSensors.ToList();
                CustomSeriesSet custom = null;
                await Task.Run(() =>
                {
                    reader.ReadMore(!live);
                    meta = RunMeta.Load(path);
                    custom = CustomSensors.Apply(reader.Rec, defs);
                });
                read.Stop();
                if (round != _openRound) return;
                if (reader.Rec.Count == 0 && !live) throw new InvalidDataException(Loc.T("No samples with a time this program understands."));
                _opening.Remove(full);
                if (side.HasValue)
                {
                    string last;
                    // Another recording was picked for this side meanwhile.
                    if (!_chosen.TryGetValue(slot, out last) || last != full) return;
                    _chosen.Remove(slot);
                    Runs.RemoveAll(r => r.Slot == slot);
                }
                // A run was picked for this side while the file was read: the next free one.
                else if (Runs.Any(r => r.Slot == slot) && Room > 0) slot = FreeSlot();
                var shown = System.Diagnostics.Stopwatch.StartNew();
                bool added = AddRun(reader.Rec, live ? reader : null, live, custom, false, meta, slot);
                long built = shown.ElapsedMilliseconds;
                string what = Loc.F("{0} ({1} samples x {2} series)", Path.GetFileName(path), reader.Rec.Count, reader.Rec.Series.Count);
                // Loaded runs after the layout and drawing of the graphs.
                // The application's dispatcher, not Dispatcher.CurrentDispatcher: after an await that one belongs to whatever
                // thread the code continues on.
                _ = System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() => Log.Info("Timing: opened " + what + ": read in " + read.ElapsedMilliseconds
                    + " ms on a worker, graphs and tables built in " + built + " ms, drawn after " + shown.ElapsedMilliseconds + " ms")), DispatcherPriority.Loaded);
                if (added) Say(Describe(reader.Rec));
                else Say(Loc.F("{0} was not added: {1} runs are open already.", Path.GetFileName(path), MaxRuns));
            }
            catch (Exception ex)
            {
                Log.Warn("Open " + path + ": " + ex);
                if (round != _openRound) return;
                Say(Loc.F("Could not open {0}: {1}", Path.GetFileName(path), ex.Message));
            }
            finally { if (round == _openRound) _opening.Remove(full); }
        }

        static string Describe(Recording r)
        {
            return Loc.F("Opened {0} ({1}, {2} samples, {3}, {4} series", r.Title, r.Format, r.Count, Ui.Dur(r.Duration), r.Series.Count)
                + (r.Markers.Count > 0 ? Loc.F(", {0} events", r.Markers.Count) : "") + ")."
                + (r.HasEnd && r.EndNote.StartsWith("unexpected", StringComparison.OrdinalIgnoreCase) ? Loc.T(" It ended unexpectedly (crash or power loss).") : "");
        }

        // A recording made in memory (an aggregate of runs) as a run of its own. False when four runs are open.
        public bool AddRecording(Recording rec)
        {
            if (rec == null || Room <= 0) return false;
            return AddRun(rec, null, false, CustomSensors.Apply(rec, S.CustomSensors), true, null, FreeSlot());
        }

        bool AddRun(Recording rec, RecordingReader reader, bool live, CustomSeriesSet custom, bool synthetic, RunMeta meta, int slot)
        {
            if (Runs.Count >= MaxRuns) return false;
            var run = new Run { Rec = rec, Reader = reader, Live = live, Slot = slot, MarkersSeen = rec.Markers.Count, Custom = custom, Synthetic = synthetic, Meta = meta ?? new RunMeta() };
            run.DefaultAnchor();
            Runs.Add(run);
            Runs.Sort((a, b) => a.Slot.CompareTo(b.Slot));
            AlignParts();
            if (ShowsRecommended) SelectRecommended();
            // With an own choice that has none of its series, the recording would be empty: it adds its recommended ones.
            else if (!run.Rec.Series.Any(x => Selected.Contains(x.Info.Id))) { AddRecommended(run); SaveSelection(); }
            BuildGroups();
            // Only set the window here: the rebuild below draws once the tables and charts know about the new run.
            // (Drawing first made the values table look for a column the new run did not have yet.)
            FitWindow();
            if (live) FollowEnd();
            FireRebuild();
            return true;
        }

        public void RemoveRun(Run r)
        {
            Runs.Remove(r);
            if (ShowsRecommended) SelectRecommended();
            AlignParts();
            BuildGroups();
            // Nothing left to point at: a pinned cursor would keep the next run's charts from following the mouse.
            if (Runs.Count == 0) { Cursor = null; Pinned = false; SelA = SelB = null; Highlight = null; }
            FireRebuild();
        }

        // Compare's Clear button: every run is taken off, and files still being read are not added. The recordings stay, and
        // LastCompare keeps the runs for "Reopen last comparison".
        public void ClearRuns()
        {
            _openRound++;
            _opening.Clear();
            _chosen.Clear();
            Runs.Clear();
            if (ShowsRecommended) SelectRecommended();
            BuildGroups();
            Cursor = null; Pinned = false; SelA = SelB = null; Highlight = null;
            FireRebuild();
            Say(Loc.T("Compare is empty again. The recordings themselves are still there."));
        }

        // Goes up with ClearRuns: a file whose reading began in an earlier round is dropped when it is read.
        int _openRound;

        public void SetAnchor(Run r, Marker m)
        {
            double keep = Cursor.HasValue ? r.ToRec(Cursor.Value) : double.NaN;
            r.SetAnchor(m);
            // A shift worked out for the anchor before makes no sense for this one.
            if (!r.AlignedByHand) r.Offset = 0;
            r.AlignedByHand = true;
            if (Runs.Count == 1 && !double.IsNaN(keep)) Cursor = r.ToView(keep);
            FitWindow();
            FireRebuild();
        }

        // The largest shift of a run, in seconds (about 11 days): larger values only break the time axis.
        public const double MaxOffset = 1e6;

        public bool SetOffset(Run r, double offset)
        {
            if (double.IsNaN(offset) || double.IsInfinity(offset) || Math.Abs(offset) > MaxOffset) return false;
            r.Offset = offset;
            r.AlignedByHand = true;
            FireRedraw();
            return true;
        }

        // Runs of the same benchmark start their first test at the same moment: a benchmark needs a different time to load
        // it on every run, so lining up at its start alone leaves the graphs a few seconds apart. Runs the user lined up
        // stay as they are. Comparing manually, nothing is shifted: every run starts at its own time 0.
        void AlignParts()
        {
            if (Runs.Count == 0) return;
            var first = Runs[0];
            if (!first.AlignedByHand) first.Offset = 0;
            foreach (var r in Runs.Skip(1).Where(r => !r.AlignedByHand))
            {
                r.Offset = 0;
                if (!S.CompareSummary || first.Parts.Count == 0 || r.Parts.Count == 0 || !Segments.SameTest(first.Rec, r.Rec)) continue;
                var map = Segments.Match(first.Parts, r.Parts);
                int i = Array.FindIndex(map, x => x >= 0);
                if (i >= 0) r.Offset = PartOffset(first, first.Parts[i], r, r.Parts[map[i]]);
            }
        }

        // The choice on Compare's toolbar, manual or summary, remembered.
        public void SetCompareSummary(bool summary)
        {
            if (S.CompareSummary == summary) return;
            S.CompareSummary = summary;
            S.Save();
            // "The runs are lined up at its start" (ShowPart) is no longer true.
            Say("");
            var before = Runs.Select(r => r.Offset).ToList();
            AlignParts();
            // The zoom stays unless the runs moved.
            if (!before.SequenceEqual(Runs.Select(r => r.Offset))) FitWindow();
            FireRebuild();
        }

        // The shift of r with which its part starts when the first run's part does.
        static double PartOffset(Run first, Segment a, Run r, Segment b)
        {
            return Math.Round(first.ToView(a.From) - (b.From - r.Anchor), 1);
        }

        // A test picked in the summary: the graphs with every run lined up at its start, zoomed to it. One part per
        // run of Runs, null for a run without it. The shift is not the user's own: going back to Summary undoes it.
        public void ShowPart(IList<Segment> parts)
        {
            if (Runs.Count == 0 || parts.Count != Runs.Count || parts[0] == null) return;
            S.CompareSummary = false;
            S.Save();
            double a = Runs[0].ToView(parts[0].From), b = a + parts[0].Seconds;
            for (int i = 1; i < Runs.Count; i++)
            {
                if (parts[i] == null) continue;
                Runs[i].Offset = PartOffset(Runs[0], parts[0], Runs[i], parts[i]);
                Runs[i].AlignedByHand = false;
                b = Math.Max(b, a + parts[i].Seconds);
            }
            double pad = Math.Max(2, (b - a) * 0.05);
            SetWindow(a - pad, b + pad);
            FireRebuild();
            var h = PartShown;
            if (h != null) h();
            Say(Runs.Count > 1 ? Loc.F("{0}: the runs are lined up at its start.", parts[0].Name) : parts[0].Name);
        }

        // ---------- run notes and analysis ----------

        // The run notes of a recording changed (saved by the notes editor, or the side file followed a move): its open run,
        // if any, reads them again off the UI thread and every place that shows its label is built again. Call it on the
        // UI thread after RunMeta.Save; a path that is not open is ignored.
        public async void MetaChanged(string path)
        {
            var r = RunOf(path);
            if (r == null) return;
            string p = r.Rec.Path;
            RunMeta meta;
            try { meta = await Task.Run(() => RunMeta.Load(p)); }
            catch (Exception ex) { Log.Warn("Run notes of " + p + ": " + ex.Message); return; }
            if (!Runs.Contains(r)) return;
            r.Meta = meta ?? new RunMeta();
            FireRebuild();
        }

        // Time at a limit, limit bands, energy and heat soak of a run with the user's limit settings (cached per run).
        public RunAnalysis AnalysisOf(Run r) { return r.Analysis(S.Limits); }

        // The limit settings changed (Compare, Limits): saved, and the bands and results are worked out again.
        public void SetLimits(LimitSettings limits)
        {
            S.Limits = (limits ?? new LimitSettings()).Clean();
            S.Save();
            FireRebuild();
        }

        // The "Above" value of the range table for a unit, NaN when none is set.
        public double AboveFor(string unit)
        {
            double v;
            return S.Above.TryGetValue(unit ?? "", out v) ? v : double.NaN;
        }

        // Sets (or with NaN clears) the "Above" value of a unit; the table works its numbers out again.
        public void SetAbove(string unit, double value)
        {
            unit = unit ?? "";
            if (double.IsNaN(value) || double.IsInfinity(value)) S.Above.Remove(unit); else S.Above[unit] = value;
            S.Save();
            FireRedraw();
        }

        // ---------- series ----------

        // Every sensor of the open runs, once. Filter layers of network adapters (Npcap, WFP, QoS, Wi-Fi Direct), which
        // older recordings still hold, are left out: they only repeat the real adapter.
        public IEnumerable<SeriesInfo> AllSeries()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in Runs)
                foreach (var s in r.Rec.Series)
                {
                    if (Units.IsFilterAdapter(s.Info.Hardware) && Units.Category(s.Info) == Units.Network) continue;
                    if (seen.Add(s.Info.Id)) yield return s.Info;
                }
        }

        // Whether the graphs show the recommended sensors or the user's own choice (S.Selected).
        public bool ShowsRecommended { get { return S.ShowRecommended == true; } }

        public void SetSelected(IEnumerable<string> ids, bool on)
        {
            StartOwnChoice();
            foreach (var id in ids) { if (on) Selected.Add(id); else Selected.Remove(id); }
            SelectionChanged();
        }

        public void SelectOnly(IEnumerable<string> ids)
        {
            StartOwnChoice();
            foreach (var s in AllSeries()) Selected.Remove(s.Id);
            foreach (var id in ids) Selected.Add(id);
            SelectionChanged();
        }

        // The recommended sensors of the open runs. The user's own choice stays in the settings for ShowOwn.
        public void ShowRecommended()
        {
            S.ShowRecommended = true;
            SelectRecommended();
            SelectionChanged();
        }

        // The user's own choice again. Where it has none of the open sensors, it starts from the recommended ones.
        public void ShowOwn()
        {
            if (!ShowsRecommended) return;
            S.ShowRecommended = false;
            Selected.Clear();
            foreach (var id in S.Selected) Selected.Add(id);
            if (Runs.Count > 0 && !AllSeries().Any(s => Selected.Contains(s.Id))) AddRecommended();
            SelectionChanged();
        }

        // A tick while the recommended sensors are shown: the own choice becomes what is shown now, and keeps its sensors
        // that no open run has.
        void StartOwnChoice()
        {
            if (!ShowsRecommended) return;
            S.ShowRecommended = false;
            var open = new HashSet<string>(AllSeries().Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
            foreach (var id in S.Selected) if (!open.Contains(id)) Selected.Add(id);
        }

        void SelectionChanged()
        {
            SaveSelection();
            BuildGroups();
            FireRebuild();
        }

        void SelectRecommended()
        {
            Selected.Clear();
            AddRecommended();
        }

        void AddRecommended()
        {
            foreach (var r in Runs) AddRecommended(r);
        }

        void AddRecommended(Run r)
        {
            foreach (var s in Recommended.Pick(r.Rec.Series.Select(x => x.Info))) Selected.Add(s.Id);
        }

        void SaveSelection()
        {
            if (!ShowsRecommended) S.Selected = Selected.ToList();
            S.Save();
        }

        // One chart per type and unit, in a fixed order, with colours that stay with their series.
        void BuildGroups()
        {
            Groups = Group.Build(AllSeries().Where(s => Selected.Contains(s.Id)));
            bool changed = false;
            foreach (var g in Groups)
            {
                var used = new HashSet<int>();
                var later = new List<SeriesInfo>();
                foreach (var s in g.Series)
                {
                    int slot;
                    if (S.Colors.TryGetValue(s.Id, out slot) && slot >= 0 && slot < Ui.Slots.Length && used.Add(slot)) continue;
                    later.Add(s);
                }
                foreach (var s in later)
                {
                    int free = Enumerable.Range(0, Ui.Slots.Length).FirstOrDefault(i => !used.Contains(i), -1);
                    if (free >= 0) used.Add(free);
                    int old;
                    if (!S.Colors.TryGetValue(s.Id, out old) || old != free) { S.Colors[s.Id] = free; changed = true; }
                }
            }
            if (changed) S.Save();
        }

        public System.Windows.Media.Brush ColorOf(string id)
        {
            int slot;
            return S.Colors.TryGetValue(id, out slot) && slot >= 0 && slot < Ui.Slots.Length ? Ui.Slots[slot] : Ui.Extra;
        }

        // ---------- time window and cursor ----------

        public void DataRange(out double lo, out double hi)
        {
            lo = double.MaxValue; hi = double.MinValue;
            foreach (var r in Runs)
            {
                if (r.Rec.Count == 0) continue;
                lo = Math.Min(lo, r.ViewStart);
                hi = Math.Max(hi, r.ViewEnd);
            }
            if (lo == double.MaxValue) { lo = 0; hi = 60; }
            if (hi - lo < 1) hi = lo + 1;
        }

        public void Fit()
        {
            FitWindow();
            FireRedraw();
        }

        void FitWindow()
        {
            double lo, hi;
            DataRange(out lo, out hi);
            XMin = lo; XMax = hi;
            Follow = true;
        }

        public void ZoomTo(double a, double b)
        {
            SetWindow(a, b);
            FireRedraw();
        }

        void SetWindow(double a, double b)
        {
            if (b < a) { var t = a; a = b; b = t; }
            if (b - a < 2) { double c = (a + b) / 2; a = c - 1; b = c + 1; }
            XMin = a; XMax = b;
            Follow = false;
        }

        // Zooms by factor around center. cursor, when given, says where the (unpinned) cursor is once the window
        // changed, so the wheel draws once instead of once for the zoom and once for the cursor.
        public void Zoom(double center, double factor, Func<double> cursor = null)
        {
            double lo, hi;
            DataRange(out lo, out hi);
            double a = center - (center - XMin) * factor, b = center + (XMax - center) * factor;
            double span = hi - lo;
            if (b - a > span * 1.5) { a = lo - span * 0.25; b = hi + span * 0.25; }
            SetWindow(a, b);
            if (XMax >= hi) Follow = true;
            if (cursor != null && !Pinned) Cursor = cursor();
            FireRedraw();
        }

        public void Pan(double seconds)
        {
            MoveWindow(seconds);
            FireRedraw();
        }

        void MoveWindow(double seconds)
        {
            XMin += seconds; XMax += seconds;
            double lo, hi;
            DataRange(out lo, out hi);
            Follow = XMax >= hi;
        }

        public void SetCursor(double? t)
        {
            if (Pinned || Cursor == t) return;
            Cursor = t;
            FireCursor();
        }

        public void Pin(double t)
        {
            Pinned = true;
            Cursor = t;
            FireCursor();
        }

        public void Unpin()
        {
            Pinned = false;
            Cursor = null;
            FireCursor();
        }

        // Moves a pinned cursor by one sample of the first run (arrow keys).
        public void Step(int dir)
        {
            if (!Cursor.HasValue || Runs.Count == 0) return;
            var r = Runs[0];
            double step = r.Rec.TypicalStep();
            Cursor = Cursor.Value + dir * step;
            Pinned = true;
            if (Cursor < XMin || Cursor > XMax) { MoveWindow(dir * (XMax - XMin) / 4); FireRedraw(); }
            else FireCursor();
        }

        public void SetHighlight(string id)
        {
            if (Highlight == id) return;
            Highlight = id;
            FireRedraw();
        }

        // Replay (Compare's play button): the pinned cursor moves to t. Only the cursor layer and the values table redraw,
        // unless the cursor left the window: then the window moves on so the cursor is near its left edge (one full redraw).
        public void ReplayTo(double t)
        {
            Cursor = t;
            Pinned = true;
            double span = XMax - XMin;
            if (t < XMin || t > XMax)
            {
                XMin = t - span * 0.05;
                XMax = XMin + span;
                double lo, hi;
                DataRange(out lo, out hi);
                Follow = XMax >= hi;
                FireRedraw();
            }
            else FireCursor();
        }

        // The custom sensor definitions changed (Settings): every open run computes them again, and new ones are shown.
        public void RefreshCustom(IEnumerable<string> show = null)
        {
            foreach (var r in Runs)
            {
                if (r.Custom != null) r.Custom.Remove();
                r.Custom = CustomSensors.Apply(r.Rec, S.CustomSensors);
            }
            if (ShowsRecommended) SelectRecommended();
            else if (show != null) foreach (var id in show) Selected.Add(id);
            SaveSelection();
            BuildGroups();
            HiddenVersion++;
            FireRebuild();
        }

        // Value of a series of a run at a view time, NaN when there is no sample near it.
        public static double ValueAt(Run r, SeriesInfo s, double viewT, out int index)
        {
            index = -1;
            var data = r.Rec.Get(s.Id);
            if (data == null) return double.NaN;
            double t = r.ToRec(viewT);
            int i = r.Rec.Nearest(t);
            if (i < 0 || Math.Abs(r.Rec.T[i] - t) > r.Rec.TypicalStep() * 3) return double.NaN;
            index = i;
            return i < data.Values.Count ? data.Values[i] : double.NaN;
        }

        // ---------- live ----------

        void FollowEnd()
        {
            double lo, hi;
            DataRange(out lo, out hi);
            double span = Math.Min(Math.Max(60, XMax - XMin), 600);
            XMax = hi; XMin = hi - span;
        }

        // Failed reads in a row after which a live run stops following its file (it was deleted or cannot be read).
        const int MaxReadErrors = 5;

        // Reads the lines the collector added since the last second. Only a few lines, so it runs on the UI thread,
        // which also keeps the lists from changing while a chart draws them.
        void LiveTick()
        {
            var live = Runs.Where(r => r.Live && r.Reader != null).ToList();
            if (live.Count == 0) return;
            try
            {
                double lo, oldEnd;
                DataRange(out lo, out oldEnd);
                bool atEnd = Follow || XMax >= oldEnd - 0.5;
                bool changed = false, rebuild = false;
                foreach (var r in live)
                {
                    try
                    {
                        if (r.Reader.ReadMore()) changed = true;
                        r.ReadErrors = 0;
                        if (r.Custom != null) r.Custom.Extend();
                    }
                    // Any failure counts (not only IO): a file that always throws must not be retried and logged
                    // every second for as long as the window is open.
                    catch (Exception ex)
                    {
                        if (++r.ReadErrors == 1) Log.Warn("Live update of " + r.Rec.Path + ": " + ex.Message);
                        if (r.ReadErrors < MaxReadErrors) continue;
                        r.Live = false;
                        rebuild = true;
                        Log.Warn("Stopped following " + r.Rec.Path + " after " + MaxReadErrors + " failed reads.");
                        Say(Loc.F("Run {0} is no longer live: its file cannot be read ({1}).", r.Letter, ex.Message));
                        continue;
                    }
                    // The collector closed the file (a new session started, or it stopped): no longer live.
                    if (r.Rec.HasEnd) { r.Live = false; changed = rebuild = true; }
                    // New events (a benchmark started or ended): the runs bar lists them as anchors, and the
                    // Benchmark range may now exist.
                    if (r.Rec.Markers.Count != r.MarkersSeen) { r.MarkersSeen = r.Rec.Markers.Count; rebuild = true; }
                }
                if (rebuild && !changed) { FireRebuild(); return; }
                if (!changed) return;
                if (atEnd)
                {
                    double hi;
                    DataRange(out lo, out hi);
                    double span = XMax - XMin;
                    XMax = hi; XMin = hi - span;
                    Follow = true;
                }
                if (rebuild) FireRebuild(); else FireRedraw();
            }
            catch (Exception ex) { Log.Warn("Live update: " + ex.Message); }
        }

        // The collector's current session, followed as it grows.
        public void OpenLive()
        {
            var st = CollectorState.Load();
            if (st == null || !st.IsAlive() || string.IsNullOrEmpty(st.SessionPath) || !File.Exists(st.SessionPath))
            {
                Say(Loc.T("The collector is not running. Open 'Settings' to install or start it."));
                return;
            }
            OpenFile(st.SessionPath, true);
        }

        public void FireRebuild() { var h = Rebuild; if (h != null) h(); FireRedraw(); }
        public void FireRedraw() { var h = Redraw; if (h != null) h(); }
        public void FireCursor() { var h = CursorChanged; if (h != null) h(); }
    }
}
