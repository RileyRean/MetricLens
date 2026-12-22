using System;
using System.Collections.Generic;
using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using MetricLens.Collector;
using MetricLens.Data;
using MetricLens.Rtss;

namespace MetricLens.Viewer
{
    // Shows a few live values in games through RivaTuner Statistics Server's overlay (Settings, In-game overlay). The viewer
    // does it, not the collector: the service runs in session 0 and cannot reach RTSS, which runs in the user's session.
    // About once a second, on a worker: read the collector's state and the end of its session file (and of the capture,
    // for the frame rate), format the chosen values and write them into MetricLens's OSD slot of RTSS's shared memory
    // (RtssOsd: the existing mapping only, and only RTSS's own (RtssMapping.Open); header and committed pages checked
    // before every write). The slot is released when the overlay is
    // switched off and when MetricLens exits.
    public sealed class RtssOverlay : IDisposable
    {
        public const string MappingName = "RTSSSharedMemoryV2";
        public static RtssOverlay Current;

        readonly ViewerSettings _s;
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly object _lock = new object();
        bool _busy, _claimed;
        RecordingReader _session, _capture;
        string _sessionPath = "", _capturePath = "";
        RtssMapping _map;
        public string Status { get; private set; } = "Off.";
        public event Action Changed;

        public RtssOverlay(ViewerSettings s)
        {
            _s = s;
            _timer.Tick += (a, b) => Tick();
            _timer.Start();
        }

        // The overlay shows MetricLens's line now (for the status colour).
        public bool Showing { get; private set; }

        async void Tick()
        {
            if (_busy) return;
            _busy = true;
            try
            {
                bool on = _s.RtssOverlay;
                var show = new HashSet<string>(_s.RtssValues ?? new List<string>());
                string status = await Task.Run(() => on ? Write(show) : Off());
                if (status != Status) { Status = status; Showing = on && _claimed; Changed?.Invoke(); }
            }
            catch (Exception ex) { Status = Loc.F("Overlay error: {0}", ex.Message); }
            finally { _busy = false; }
        }

        string Off()
        {
            lock (_lock)
            {
                if (_claimed) Release();
                _session = _capture = null;
                _sessionPath = _capturePath = "";
                return Loc.T("Off.");
            }
        }

        string Write(HashSet<string> show)
        {
            lock (_lock)
            {
                var values = Read();
                string text = RtssText.Format(values, show);
                if (_map == null)
                {
                    // Only RTSS's own shared memory: a program of the user could make one of that name first.
                    string untrusted;
                    _map = RtssMapping.Open(MappingName, out untrusted);
                    if (untrusted != null) return Loc.F("Off: {0}", untrusted);
                    if (_map == null) return Loc.T("RivaTuner Statistics Server is not running (its shared memory is not there). Start RTSS; MetricLens writes to it once it is.");
                }
                string why = _map.Uncommitted();
                if (why == null)
                {
                    try { why = RtssOsd.Update(_map, text); }
                    catch (Exception ex) { why = ex.Message; }
                }
                if (why != null)
                {
                    // RTSS may have been closed and started again: open it afresh next time.
                    _map.Dispose();
                    _map = null;
                    _claimed = false;
                    return Loc.F("Not shown: {0}.", why);
                }
                _claimed = true;
                return text.Length > 0 ? Loc.F("Showing: {0}", text.Replace("MetricLens  ", "")) : Loc.T("Showing (no values yet: the collector is not recording).");
            }
        }

        // The newest values of the collector's session (and the frame rate of a capture with frame times).
        Dictionary<string, double> Read()
        {
            var v = new Dictionary<string, double>();
            var st = CollectorState.Load();
            if (st == null || !st.IsAlive()) return v;
            string sp = st.SessionPath ?? "";
            if (sp != _sessionPath) { _sessionPath = sp; _session = sp.Length > 0 ? new RecordingReader(sp) { TailBytes = 256 * 1024, KeepLast = 30 } : null; }
            string cp = st.CapturePath ?? "";
            if (cp != _capturePath) { _capturePath = cp; _capture = cp.Length > 0 ? new RecordingReader(cp) { TailBytes = 64 * 1024, KeepLast = 10 } : null; }
            try
            {
                if (_session != null)
                {
                    _session.ReadMore();
                    var rec = _session.Rec;
                    foreach (var h in RunSummary.Series(rec, true, 30))
                    {
                        double x = RunSummary.Last(rec, h.SeriesId, 5);
                        if (!double.IsNaN(x)) v[h.Key] = x;
                    }
                }
                if (_capture != null)
                {
                    _capture.ReadMore();
                    double fps = RunSummary.Last(_capture.Rec, FrameSeries.Fps, 3);
                    if (!double.IsNaN(fps)) v[RtssText.Fps] = fps;
                }
            }
            catch { }  // a file gone or locked for a moment: the next second tries again
            return v;
        }

        void Release()
        {
            try
            {
                string untrusted;
                var m = _map ?? RtssMapping.Open(MappingName, out untrusted);
                if (m != null) { if (m.Uncommitted() == null) RtssOsd.Release(m); m.Dispose(); }
            }
            catch (Exception ex) { Log.Warn("RTSS overlay slot not released: " + ex.Message); }
            _map = null;
            _claimed = false;
        }

        public void Dispose()
        {
            _timer.Stop();
            lock (_lock) { if (_claimed) Release(); else if (_map != null) { _map.Dispose(); _map = null; } }
        }
    }

    // RTSS's shared memory, opened (never created) for reading and writing. Every read and write goes through the view
    // accessor, which refuses offsets outside the mapping; only the busy lock uses the address itself, after the same
    // check.
    public sealed class RtssMapping : IRtssMemory, IDisposable
    {
        readonly MemoryMappedFile _file;
        readonly MemoryMappedViewAccessor _view;

        RtssMapping(MemoryMappedFile f, MemoryMappedViewAccessor v) { _file = f; _view = v; }

        // Null when RTSS is not running, or (with why) when the mapping is not RTSS's own: it is opened only while an
        // RTSS.exe runs from a folder only administrators can change (WinAcl.WhoMayChange), or when Administrators or
        // SYSTEM own the mapping (RTSS runs elevated); any other owner means a program of the user may have made it.
        public static RtssMapping Open(string name, out string why)
        {
            why = null;
            MemoryMappedFile f = null;
            try
            {
                f = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.ReadWrite);
                why = Untrusted(f);
                if (why != null) { f.Dispose(); return null; }
                var v = f.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
                return new RtssMapping(f, v);
            }
            catch (System.IO.FileNotFoundException) { f?.Dispose(); return null; }
            catch (Exception ex) { f?.Dispose(); Log.Warn("RTSS shared memory not opened: " + ex.Message); return null; }
        }

        // Why the mapping may not be RTSS's, or null.
        static string Untrusted(MemoryMappedFile f)
        {
            string rtss = RtssProcess(out string folderWhy);
            if (rtss == null) return Loc.T("the shared memory is there, but RTSS.exe is not running (another program may have made it).");
            if (folderWhy == null) return null;
            try
            {
                IntPtr owner, group, dacl, sacl, sd;
                uint err = GetSecurityInfo(f.SafeMemoryMappedFileHandle, KernelObject, OwnerInfo, out owner, out group, out dacl, out sacl, out sd);
                if (err != 0) return Loc.F("the owner of RTSS's shared memory could not be read (Windows error {0}).", err);
                try
                {
                    var sid = new System.Security.Principal.SecurityIdentifier(owner);
                    if (WinAcl.Trusted(sid)) return null;
                    return Loc.F("RTSS's shared memory belongs to {0} and {1} is in a folder others may change ({2}). Install RTSS in Program Files.", WinAcl.Name(sid), rtss, folderWhy);
                }
                finally { LocalFree(sd); }
            }
            catch (Exception ex) { return Loc.F("RTSS's shared memory could not be checked ({0}).", ex.Message); }
        }

        // WinAcl.WhoMayChange per RTSS folder, kept 10 minutes (it walks the whole folder).
        static readonly Dictionary<string, Tuple<string, DateTime>> Folders = new Dictionary<string, Tuple<string, DateTime>>(StringComparer.OrdinalIgnoreCase);

        // The path of a running RTSS.exe (one whose folder passes WhoMayChange first), or null; folderWhy: null when that
        // folder passes, else why not.
        static string RtssProcess(out string folderWhy)
        {
            folderWhy = Loc.T("no RTSS.exe found");
            string found = null;
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("RTSS"))
            {
                try
                {
                    string exe = p.MainModule?.FileName;
                    if (string.IsNullOrEmpty(exe)) continue;
                    string dir = System.IO.Path.GetDirectoryName(exe);
                    string why;
                    lock (Folders)
                    {
                        Tuple<string, DateTime> t;
                        if (Folders.TryGetValue(dir, out t) && (DateTime.UtcNow - t.Item2).TotalMinutes < 10) why = t.Item1;
                        else
                        {
                            try { why = WinAcl.WhoMayChange(dir); } catch (Exception ex) { why = Loc.F("not checked: {0}", ex.Message); }
                            Folders[dir] = Tuple.Create(why, DateTime.UtcNow);
                        }
                    }
                    found = exe;
                    folderWhy = why;
                    if (why == null) return exe;
                }
                catch { }
                finally { p.Dispose(); }
            }
            return found;
        }

        // Null when every page of the view is committed memory; otherwise why not. A mapping made with SEC_RESERVE has
        // pages that are only reserved, and touching them would crash the viewer: checked before every write.
        public string Uncommitted()
        {
            try
            {
                long start = (long)_view.SafeMemoryMappedViewHandle.DangerousGetHandle() + _view.PointerOffset;
                long end = start + _view.Capacity;
                long at = start;
                int size = Marshal.SizeOf<MemoryInfo>();
                while (at < end)
                {
                    MemoryInfo mi;
                    if (VirtualQuery((IntPtr)at, out mi, (IntPtr)size) == IntPtr.Zero) return Loc.T("RTSS's shared memory could not be checked");
                    if (mi.State != MemCommit) return Loc.T("RTSS's shared memory is not all usable (reserved pages)");
                    long next = (long)mi.BaseAddress + (long)mi.RegionSize;
                    if (next <= at) return Loc.T("RTSS's shared memory could not be checked");
                    at = next;
                }
                return null;
            }
            catch (Exception ex) { return Loc.F("RTSS's shared memory could not be checked ({0})", ex.Message); }
        }

        const uint MemCommit = 0x1000, OwnerInfo = 1;
        const int KernelObject = 6;

        [StructLayout(LayoutKind.Sequential)]
        struct MemoryInfo
        {
            public IntPtr BaseAddress, AllocationBase;
            public uint AllocationProtect;
            public UIntPtr RegionSize;
            public uint State, Protect, Type;
        }

        [DllImport("kernel32.dll")]
        static extern IntPtr VirtualQuery(IntPtr address, out MemoryInfo info, IntPtr length);

        [DllImport("advapi32.dll")]
        static extern uint GetSecurityInfo(SafeHandle h, int type, uint info, out IntPtr owner, out IntPtr group, out IntPtr dacl, out IntPtr sacl, out IntPtr sd);

        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr p);

        public long Capacity { get { return _view.Capacity; } }
        public uint ReadUInt32(long offset) { return _view.ReadUInt32(offset); }
        public void WriteUInt32(long offset, uint value) { _view.Write(offset, value); }
        public byte ReadByte(long offset) { return _view.ReadByte(offset); }
        public void Write(long offset, byte[] data, int count) { _view.WriteArray(offset, data, 0, count); }
        public void Clear(long offset, int count)
        {
            var zero = new byte[Math.Min(count, 64 * 1024)];
            while (count > 0) { int n = Math.Min(count, zero.Length); _view.WriteArray(offset, zero, 0, n); offset += n; count -= n; }
        }

        // InterlockedBitTestAndSet(&dwBusy, 0) of RTSS's sample.
        public bool TryLock(long offset) { return (Interlocked.Or(ref Busy(offset), 1) & 1) == 0; }
        public void Unlock(long offset) { Interlocked.And(ref Busy(offset), ~1); }

        ref int Busy(long offset)
        {
            if (offset < 0 || offset % 4 != 0 || offset + 4 > _view.Capacity) throw new ArgumentOutOfRangeException(nameof(offset));
            IntPtr at = _view.SafeMemoryMappedViewHandle.DangerousGetHandle() + (nint)(_view.PointerOffset + offset);
            return ref Unsafe.As<byte, int>(ref Unsafe.AddByteOffset(ref Unsafe.NullRef<byte>(), at));
        }

        public void Dispose()
        {
            try { _view.Dispose(); } catch { }
            try { _file.Dispose(); } catch { }
        }
    }
}
