using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace MetricLens.Collector
{
    // One event of the WHEA-Logger provider in the Windows System log (a corrected or fatal hardware error: CPU cache,
    // memory, PCI Express). RecordId is the event log's own number, so the next start of the collector can go on after
    // the last one it saw.
    public sealed class WheaEvent
    {
        public int Id;
        public long RecordId;
        public DateTime Time;
        // The event's own text (FormatDescription), already cut to Whea.MaxMessage.
        public string Message = "";
    }

    // Where WHEA events come from: the System event log on Windows (MetricLens.Collector's EventLogWheaSource), a fake in
    // the tests. Start calls found on any thread, for new events and for those in the log after `after` (WheaMark.HasBacklog;
    // else only new events), until it is disposed, possibly twice for one event (WheaInbox drops repeats). It
    // must return at once: the backlog is read on a worker.
    public interface IWheaSource : IDisposable
    {
        void Start(WheaMark after, Action<WheaEvent> found);
    }

    // The last WHEA event the collector wrote (state.json), so the next start goes on after it. Record ids start again at
    // 1 when the System log is cleared: then the newest record id is below the mark, and the time tells what is new.
    public sealed class WheaMark
    {
        public long RecordId;
        // TimeCreated of that event in UTC (DateTime.MinValue when unknown: state files of older collectors do not have it).
        // With RecordId 0 (no event written yet): when the last run was last alive, so the first hardware error of a PC is
        // found too when it crashed the PC.
        public DateTime TimeUtc;

        public WheaMark() { }
        public WheaMark(long recordId, DateTime timeUtc) { RecordId = recordId; TimeUtc = timeUtc; }

        static DateTime Utc(DateTime t) { return t.Kind == DateTimeKind.Utc ? t : t.ToUniversalTime(); }

        // Moves the mark to an event the collector wrote. A smaller record id moves it only when the log started again:
        // the event is newer than the mark (an older one is from the backlog, read on its own worker, arriving late).
        public bool Advance(WheaEvent e)
        {
            if (e == null || e.RecordId <= 0) return false;
            bool restarted = e.RecordId < RecordId && (TimeUtc == DateTime.MinValue || Utc(e.Time) > TimeUtc);
            if (e.RecordId <= RecordId && !restarted) return false;
            RecordId = e.RecordId;
            TimeUtc = Utc(e.Time);
            return true;
        }

        // Whether the events already in the log are worth reading (not at the very first start).
        public bool HasBacklog { get { return RecordId > 0 || TimeUtc != DateTime.MinValue; } }

        // Whether the log started again since the mark: its newest record id is below it.
        public bool LogRestarted(long newestRecordId) { return RecordId > 0 && newestRecordId > 0 && newestRecordId < RecordId; }

        // Whether an event in the log (read newest first) is still one to report at the start; the first false ends the
        // backlog. restarted: LogRestarted for the newest event (then every event after the mark's time, all of them when
        // that time is unknown).
        public bool InBacklog(WheaEvent e, bool restarted)
        {
            if (e == null || e.RecordId <= 0) return false;
            if (RecordId <= 0) return TimeUtc != DateTime.MinValue && Utc(e.Time) > TimeUtc;
            if (!restarted) return e.RecordId > RecordId;
            return TimeUtc == DateTime.MinValue || Utc(e.Time) > TimeUtc;
        }
    }

    public static class Whea
    {
        public const string Provider = "Microsoft-Windows-WHEA-Logger";
        // Longest event text kept from the log, and the longest "whea: ..." line written.
        public const int MaxMessage = 2000, MaxText = 160;

        // What the WHEA-Logger event ids mean, as far as they are documented and seen in the field; the event's own
        // "Component:" line adds what failed. Anything else from the provider is still written, as "hardware error".
        public static string Describe(int id)
        {
            switch (id)
            {
                case 17: return "Corrected hardware error";
                case 18: return "Fatal hardware error";
                case 19: return "Corrected hardware error";
                case 20: return "Fatal hardware error";
                case 41: return "Hardware error";
                case 46: return "Hardware error";
                case 47: return "Corrected hardware error";
                default: return "Hardware error";
            }
        }

        // "whea: 19 Corrected hardware error, Processor Core (logged 07:41)": the id, the meaning, the component from the
        // event's text when it names one, and the time it was logged when that was more than a minute ago (events found
        // at the start). One line, at most MaxText characters.
        public static string Format(WheaEvent e, DateTime now)
        {
            if (e == null) return "whea: hardware error";
            string text = "whea: " + e.Id.ToString(CultureInfo.InvariantCulture) + " " + Describe(e.Id);
            string comp = Component(e.Message);
            if (comp.Length > 0) text += ", " + comp;
            if (e.Time != default(DateTime) && Math.Abs((now - e.Time).TotalSeconds) > 60)
                text += " (logged " + e.Time.ToString(e.Time.Date == now.Date ? "HH:mm" : "d MMM HH:mm", CultureInfo.InvariantCulture) + ")";
            text = OneLine(text);
            return text.Length > MaxText ? text.Substring(0, MaxText).TrimEnd() : text;
        }

        // The value of the "Component:" line of a WHEA event's text ("Component: Processor Core"), at most 60 characters.
        public static string Component(string message)
        {
            string m = message ?? "";
            if (m.Length > MaxMessage) m = m.Substring(0, MaxMessage);
            int at = m.IndexOf("Component:", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return "";
            int from = at + "Component:".Length;
            int end = m.IndexOfAny(new[] { '\r', '\n' }, from);
            string v = OneLine(end < 0 ? m.Substring(from) : m.Substring(from, end - from)).Trim();
            return v.Length > 60 ? v.Substring(0, 60).TrimEnd() : v;
        }

        static string OneLine(string s)
        {
            var c = (s ?? "").ToCharArray();
            for (int i = 0; i < c.Length; i++) if (c[i] < 0x20 || c[i] == 0x7F) c[i] = ' ';
            return new string(c);
        }
    }

    // Events from the WHEA source's threads to the engine's: a bounded queue (a storm of corrected errors cannot fill the
    // memory), with a count of the events that did not fit. An event with a RecordId already added (the source's watcher
    // and its backlog read can both see one logged at the start) is dropped without a count; the last SeenCapacity ids are
    // remembered.
    public sealed class WheaInbox
    {
        public const int Capacity = 200, SeenCapacity = 4096;
        readonly ConcurrentQueue<WheaEvent> _q = new ConcurrentQueue<WheaEvent>();
        readonly HashSet<long> _seen = new HashSet<long>();
        readonly Queue<long> _seenOrder = new Queue<long>();
        int _count, _dropped;

        // False when the RecordId was added before.
        bool FirstTime(long recordId)
        {
            if (recordId <= 0) return true;
            lock (_seen)
            {
                if (!_seen.Add(recordId)) return false;
                _seenOrder.Enqueue(recordId);
                if (_seenOrder.Count > SeenCapacity) _seen.Remove(_seenOrder.Dequeue());
                return true;
            }
        }

        public void Add(WheaEvent e)
        {
            if (e == null || !FirstTime(e.RecordId)) return;
            if (Interlocked.Increment(ref _count) > Capacity)
            {
                Interlocked.Decrement(ref _count);
                Interlocked.Increment(ref _dropped);
                return;
            }
            _q.Enqueue(e);
        }

        public bool IsEmpty { get { return _q.IsEmpty && Volatile.Read(ref _dropped) == 0; } }

        public bool TryTake(out WheaEvent e)
        {
            if (!_q.TryDequeue(out e)) return false;
            Interlocked.Decrement(ref _count);
            return true;
        }

        // The number of events dropped since the last call.
        public int TakeDropped() { return Interlocked.Exchange(ref _dropped, 0); }
    }
}
