using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Threading;
using MetricLens.Collector;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // "Reopen last comparison": the runs of the Compare page (paths) and how each is lined up (its time-0 event and its
    // shift) are kept in ViewerSettings.LastCompare whenever they change, and opened again from Home or the empty Compare
    // page. Live runs are not kept (they are the collector's current file).
    public static class LastCompare
    {
        static Workspace _ws;
        static string _sig = "";
        // Runs being opened again, by path, with the alignment to give them once they are open.
        static readonly Dictionary<string, ViewerSettings.LastRun> Pending = new Dictionary<string, ViewerSettings.LastRun>(StringComparer.OrdinalIgnoreCase);
        static DateTime _pendingSince;

        public static event Action Changed;

        public static void Attach(Workspace ws)
        {
            _ws = ws;
            _sig = Signature(ws.S.LastCompare);
            ws.Rebuild += () => { ApplyPending(); Remember(); };
            // A shift changes only with a redraw; the check is a few strings for at most four runs.
            ws.Redraw += Remember;
        }

        static string Signature(IEnumerable<ViewerSettings.LastRun> runs)
        {
            return string.Join("\n", runs.Select(r => r.Path + "|" + r.AnchorText + "|" + r.AnchorT.ToString("R") + "|" + r.Offset.ToString("R") + "|" + r.ByHand));
        }

        static void Remember()
        {
            if (_ws == null || Pending.Count > 0) return;
            var list = _ws.Runs.Where(r => !r.Live && !string.IsNullOrEmpty(r.Rec.Path)).Select(r => new ViewerSettings.LastRun
            {
                Path = r.Rec.Path,
                AnchorText = r.AnchorAtStart ? "" : r.AnchorText,
                AnchorT = r.Anchor,
                Offset = r.Offset,
                ByHand = r.AlignedByHand
            }).ToList();
            // Closing every run keeps the last comparison to reopen.
            if (list.Count == 0) return;
            // So does closing them one by one: the last run left of a comparison is not a new one.
            if (list.Count == 1 && _ws.S.LastCompare != null && _ws.S.LastCompare.Count > 1
                && _ws.S.LastCompare.Any(r => string.Equals(r.Path, list[0].Path, StringComparison.OrdinalIgnoreCase))) return;
            string sig = Signature(list);
            if (sig == _sig) return;
            _sig = sig;
            _ws.S.LastCompare = list;
            _ws.S.Save();
            var h = Changed;
            if (h != null) h();
        }

        // Whether there is a last comparison to offer (its paths are checked when it is opened).
        public static bool Available(Workspace ws)
        {
            return ws != null && ws.S.LastCompare != null && ws.S.LastCompare.Count > 0;
        }

        // "Time Spy, Time Spy (2 runs)": for the button's tooltip.
        public static string Describe(Workspace ws)
        {
            if (!Available(ws)) return "";
            return string.Join("\n", ws.S.LastCompare.Select(r => Path.GetFileNameWithoutExtension(r.Path)));
        }

        // Opens the runs of the last comparison (the ones still on disk) in place of what is open now, then lines them up.
        // Returns a message for the status bar.
        public static string Reopen(Workspace ws)
        {
            if (!Available(ws)) return Loc.T("There is no earlier comparison to open.");
            var runs = ws.S.LastCompare.Where(r => File.Exists(r.Path)).Take(Workspace.MaxRuns).ToList();
            if (runs.Count == 0) return Loc.T("The recordings of the last comparison are no longer there.");
            // Already open as they were: nothing to do.
            if (ws.Runs.Count == runs.Count && runs.All(r => ws.RunOf(r.Path) != null)) return Loc.T("The last comparison is open.");
            // Pending first: removing the open runs must not save them as the last comparison.
            Pending.Clear();
            _pendingSince = DateTime.UtcNow;
            foreach (var r in runs) Pending[Path.GetFullPath(r.Path)] = r;
            foreach (var r in ws.Runs.ToList()) ws.RemoveRun(r);
            var st = CollectorState.Load();
            foreach (var r in runs) ws.OpenFile(r.Path, Workspace.BeingWritten(st, r.Path));
            int gone = ws.S.LastCompare.Count - runs.Count;
            return (runs.Count == 1 ? Loc.T("Opening the last comparison (1 run)") : Loc.F("Opening the last comparison ({0} runs)", runs.Count)) + (gone > 0 ? Loc.F("; {0} recording(s) no longer exist.", gone) : ".");
        }

        // A run of the comparison being reopened is open: give it its time-0 event and shift.
        static void ApplyPending()
        {
            if (Pending.Count == 0 || _ws == null) return;
            // Files that failed to open would keep the list from being saved again.
            if ((DateTime.UtcNow - _pendingSince).TotalSeconds > 60) { Pending.Clear(); return; }
            foreach (var run in _ws.Runs.ToList())
            {
                string full;
                try { full = Path.GetFullPath(run.Rec.Path); } catch { continue; }
                ViewerSettings.LastRun want;
                if (!Pending.TryGetValue(full, out want)) continue;
                Pending.Remove(full);
                // Lined up by itself then: opening it did that again.
                if (want.ByHand == false) continue;
                Marker m = null;
                if (want.AnchorText.Length > 0)
                    m = run.Rec.Markers.FirstOrDefault(x => x.Text == want.AnchorText && Math.Abs(x.T - want.AnchorT) < 0.01)
                        ?? run.Rec.Markers.FirstOrDefault(x => x.Text == want.AnchorText);
                // Each of these fires a rebuild, which comes back here with this run no longer pending.
                if (want.AnchorText.Length > 0 && m != null) _ws.SetAnchor(run, m);
                else if (want.AnchorText.Length == 0) _ws.SetAnchor(run, null);
                _ws.SetOffset(run, want.Offset);
            }
        }
    }
}
