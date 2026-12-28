using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace MetricLens.Collector
{
    // What one process used between two readings, in percent: of the whole processor, and of the GPU engine it kept busiest.
    // NaN where Windows
    // does not tell.
    public struct ProcUse
    {
        public float Cpu, Gpu;
    }

    // How much every process uses the processor and draws on the GPU, for GameWatcher. The method is RogControl's
    // (StandbyCore/BusyPrograms.cs): the GPU use comes from the counters behind the Task Manager (pdh.dll, "GPU Engine"), the
    // processor time from Windows with the least access. Read about every 10 seconds on a worker, because the counters can take
    // a moment and the collector's poll must not wait for them. Each step may fail; it is then logged once.
    public static class ProcessUsage
    {
        const uint QueryLimited = 0x1000, FormatDouble = 0x200, NoCap100 = 0x8000, MoreData = 0x800007D2;
        // A little under 10 seconds, because the scans are not exact.
        static readonly TimeSpan Every = TimeSpan.FromSeconds(9.5), GpuAgain = TimeSpan.FromMinutes(5);
        // A longer time between two readings (the PC slept, game captures were off) is a new start. The interval can be 60 s.
        static readonly TimeSpan Longest = TimeSpan.FromSeconds(150);

        // PDH_FMT_COUNTERVALUE_ITEM_W with a double.
        [StructLayout(LayoutKind.Sequential)]
        struct CounterItem { public IntPtr Name; public uint Status; public double Value; }

        struct Times { public long Created, Cpu; }

        static readonly Stopwatch Clock = Stopwatch.StartNew();
        static int _working;
        // The last reading: replaced, never changed.
        static volatile Dictionary<int, ProcUse> _latest;
        static long _latestAt;

        // Only the worker that set _working touches these.
        static Dictionary<int, Times> _seen = new Dictionary<int, Times>();
        static TimeSpan? _lastRead, _gpuFailed;
        static IntPtr _query, _counter;
        static int _gpuFails;
        static readonly HashSet<string> Logged = new HashSet<string>();

        // The last reading by process id, or null when there is none that is recent. Starts the next one when it is due.
        public static Dictionary<int, ProcUse> Latest(IList<int> pids)
        {
            if (Interlocked.CompareExchange(ref _working, 1, 0) == 0)
            {
                if (_lastRead.HasValue && Clock.Elapsed - _lastRead.Value < Every) Volatile.Write(ref _working, 0);
                else
                {
                    var ids = new List<int>(pids);
                    Task.Run(() =>
                    {
                        try { Read(ids); }
                        catch (Exception ex) { Problem("read", ex.Message); }
                        finally { Volatile.Write(ref _working, 0); }
                    });
                }
            }
            var latest = _latest;
            return latest != null && Clock.Elapsed.Ticks - Interlocked.Read(ref _latestAt) < Longest.Ticks ? latest : null;
        }

        static void Problem(string step, string text)
        {
            if (Logged.Add(step)) Log.Warn("Use of the programs (" + step + "): " + text);
        }

        internal static void Read(IList<int> pids)
        {
            var at = Clock.Elapsed;
            var span = _lastRead.HasValue ? at - _lastRead.Value : TimeSpan.Zero;
            _lastRead = at;
            var gpu = Gpu(at);
            var seen = new Dictionary<int, Times>();
            var uses = new Dictionary<int, ProcUse>();
            foreach (int pid in pids)
            {
                Times now, old;
                double g = double.NaN, c = double.NaN;
                bool read = ReadTimes(pid, out now);
                bool had = _seen.TryGetValue(pid, out old);
                if (read) seen[pid] = now;
                if (span <= TimeSpan.Zero || span > Longest) continue;
                // The same id can belong to a new program: the time it started tells.
                if (read && (!had || old.Created != now.Created)) continue;
                if (read) c = 100.0 * (now.Cpu - old.Cpu) / span.Ticks / Environment.ProcessorCount;
                if (gpu != null && !gpu.TryGetValue(pid, out g)) g = 0;
                if (read || gpu != null) uses[pid] = new ProcUse { Cpu = (float)c, Gpu = (float)g };
            }
            _seen = seen;
            if (uses.Count == 0) return;
            Interlocked.Exchange(ref _latestAt, at.Ticks);
            _latest = uses;
        }

        static bool ReadTimes(int pid, out Times t)
        {
            t = new Times();
            IntPtr h = OpenProcess(QueryLimited, false, (uint)pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                long created, exit, kernel, user;
                if (!GetProcessTimes(h, out created, out exit, out kernel, out user)) return false;
                t.Created = created;
                t.Cpu = kernel + user;
                return true;
            }
            finally { CloseHandle(h); }
        }

        // Percent of the busiest drawing engine per process since the last call; null when Windows does not tell.
        static Dictionary<int, double> Gpu(TimeSpan at)
        {
            if (_gpuFailed.HasValue && at - _gpuFailed.Value < GpuAgain) return null;
            _gpuFailed = null;
            try
            {
                bool first = _query == IntPtr.Zero;
                if (first)
                {
                    Check(PdhOpenQueryW(null, IntPtr.Zero, out _query));
                    Check(PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _counter));
                }
                Check(PdhCollectQueryData(_query));
                // The use is the difference between two readings.
                if (first) return null;
                var found = new Dictionary<int, double>();
                uint size = 0, count;
                uint status = PdhGetFormattedCounterArrayW(_counter, FormatDouble | NoCap100, ref size, out count, IntPtr.Zero);
                if (status != MoreData) { Check(status); _gpuFails = 0; return found; }
                IntPtr items = Marshal.AllocHGlobal((int)size);
                try
                {
                    Check(PdhGetFormattedCounterArrayW(_counter, FormatDouble | NoCap100, ref size, out count, items));
                    _gpuFails = 0;
                    int one = Marshal.SizeOf<CounterItem>();
                    for (int i = 0; i < count; i++)
                    {
                        var item = Marshal.PtrToStructure<CounterItem>(items + i * one);
                        // 0 and 1 are the two states of a valid value.
                        if (item.Status > 1) continue;
                        int pid = EnginePid(Marshal.PtrToStringUni(item.Name));
                        double old;
                        if (pid != 0 && (!found.TryGetValue(pid, out old) || item.Value > old)) found[pid] = item.Value;
                    }
                }
                finally { Marshal.FreeHGlobal(items); }
                return found;
            }
            catch (Exception ex)
            {
                // Tried again at the next reading; after three failures in a row only every few minutes.
                if (_query != IntPtr.Zero) PdhCloseQuery(_query);
                _query = _counter = IntPtr.Zero;
                if (++_gpuFails >= 3) _gpuFailed = at;
                Problem("GPU", ex.Message);
                return null;
            }
        }

        static void Check(uint status) { if (status != 0) throw new InvalidOperationException("pdh 0x" + status.ToString("X8")); }

        // The process id in the name of a GPU engine, "pid_1234_luid_0x00000000_0x0000C85A_phys_0_eng_0_engtype_3D", or 0 when
        // the engine does not count: only drawing does, not video, copies or computing (renderers, AI programs).
        public static int EnginePid(string engine)
        {
            const string start = "pid_", type = "engtype_";
            if (engine == null || !engine.StartsWith(start, StringComparison.Ordinal)) return 0;
            int end = engine.IndexOf('_', start.Length), pid;
            int at = end < 0 ? -1 : engine.IndexOf(type, end, StringComparison.OrdinalIgnoreCase);
            if (at < 0 || !int.TryParse(engine.Substring(start.Length, end - start.Length), out pid)) return 0;
            string kind = engine.Substring(at + type.Length);
            return kind.StartsWith("3D", StringComparison.OrdinalIgnoreCase) || kind.StartsWith("Graphics", StringComparison.OrdinalIgnoreCase) ? pid : 0;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetProcessTimes(IntPtr h, out long created, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint PdhOpenQueryW(string source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr items);
        [DllImport("pdh.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint PdhCloseQuery(IntPtr query);
    }
}
