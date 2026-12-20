using System;
using System.Diagnostics.Eventing.Reader;
using MetricLens;
using MetricLens.Collector;

namespace MetricLens.CollectorHost
{
    // WHEA-Logger events from the Windows System log. New ones arrive through an EventLogWatcher on a thread pool thread,
    // enabled first; then the events already in the log after the last one the collector wrote (`after`, from state.json:
    // a fatal error is logged at the boot after the crash, often before the service starts) are read once, at most
    // MaxBacklog of the last day, on a worker (Task.Run): Start returns at once and never holds up the collector's tick.
    // After the System log was cleared its record ids start again at 1: the newest is below the mark, and the events
    // after the mark's time are read instead (WheaMark). An event logged while both run can come twice; WheaInbox drops the second by its RecordId. Nothing here runs
    // on the collector's poll: events go into the engine's WheaInbox.
    public sealed class EventLogWheaSource : IWheaSource
    {
        const int MaxBacklog = 50;
        const string Query = "*[System[Provider[@Name='" + Whea.Provider + "']]]";
        EventLogWatcher _watcher;
        Action<WheaEvent> _found;
        volatile bool _closed;

        public void Start(WheaMark after, Action<WheaEvent> found)
        {
            after = after ?? new WheaMark();
            _found = found;
            _watcher = new EventLogWatcher(new EventLogQuery("System", PathType.LogName, Query));
            _watcher.EventRecordWritten += OnEvent;
            _watcher.Enabled = true;
            if (after.RecordId > 0) System.Threading.Tasks.Task.Run(() => ReadBacklog(after));
        }

        void ReadBacklog(WheaMark after)
        {
            try
            {
                // Newest first, so a flood of old events costs at most MaxBacklog reads.
                string q = "*[System[Provider[@Name='" + Whea.Provider + "'] and TimeCreated[timediff(@SystemTime) <= 86400000]]]";
                using (var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, q) { ReverseDirection = true }))
                {
                    var found = new System.Collections.Generic.List<WheaEvent>();
                    bool? restarted = null;
                    for (int n = 0; n < MaxBacklog; n++)
                    {
                        using (var r = reader.ReadEvent())
                        {
                            if (r == null || !r.RecordId.HasValue) break;
                            if (restarted == null)
                            {
                                restarted = after.LogRestarted(r.RecordId.Value);
                                if (restarted == true) Log.Info("The System event log was cleared since the last run; reading the hardware errors logged after " + after.TimeUtc.ToString("u", System.Globalization.CultureInfo.InvariantCulture) + ".");
                            }
                            var e = ToEvent(r);
                            if (!after.InBacklog(e, restarted == true)) break;
                            found.Add(e);
                        }
                    }
                    found.Reverse();
                    foreach (var e in found) { if (_closed) break; _found(e); }
                }
            }
            catch (Exception ex) { Log.Warn("Earlier hardware errors not read from the event log: " + ex.Message); }
        }

        void OnEvent(object sender, EventRecordWrittenEventArgs a)
        {
            if (_closed) return;
            if (a.EventRecord == null)
            {
                if (a.EventException != null) Log.Warn("Event log watch: " + a.EventException.Message);
                return;
            }
            try
            {
                using (var r = a.EventRecord) _found(ToEvent(r));
            }
            catch (Exception ex) { Log.Warn("A hardware error event could not be read: " + ex.Message); }
        }

        static WheaEvent ToEvent(EventRecord r)
        {
            string msg = "";
            try { msg = r.FormatDescription() ?? ""; } catch { }
            if (msg.Length > Whea.MaxMessage) msg = msg.Substring(0, Whea.MaxMessage);
            return new WheaEvent
            {
                Id = r.Id,
                RecordId = r.RecordId ?? 0,
                Time = r.TimeCreated ?? DateTime.Now,
                Message = msg
            };
        }

        public void Dispose()
        {
            _closed = true;
            var w = _watcher;
            _watcher = null;
            if (w != null)
            {
                try { w.Enabled = false; } catch { }
                w.Dispose();
            }
        }
    }
}
