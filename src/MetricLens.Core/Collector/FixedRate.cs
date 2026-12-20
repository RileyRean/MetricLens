using System;

namespace MetricLens.Collector
{
    // The collector's poll schedule on a monotonic clock (milliseconds, Environment.TickCount64 in the service): the next
    // poll is due one interval after the last one was due, not after it finished. A wall clock would not do: a clock set
    // back by D would make the wait interval + D (a day with no recording after a day's step). The wait is always between
    // 0 and one interval; a poll that ran late moves the schedule instead of polling several times to catch up.
    public sealed class FixedRate
    {
        long _due;

        public FixedRate(long nowMs) { _due = nowMs; }

        // The milliseconds to wait for the next poll, after one that started at its due time ended at nowMs.
        public int NextWait(long nowMs, int intervalMs)
        {
            if (intervalMs < 1) intervalMs = 1;
            _due += intervalMs;
            long wait = _due - nowMs;
            if (wait < 0) { _due = nowMs; wait = 0; }
            else if (wait > intervalMs) { _due = nowMs + intervalMs; wait = intervalMs; }
            return (int)wait;
        }
    }
}
