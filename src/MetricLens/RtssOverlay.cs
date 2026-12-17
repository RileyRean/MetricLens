using System;
using System.Collections.Generic;
using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using MetricLens.Collector;
using MetricLens.Data;
using MetricLens.Rtss;

namespace MetricLens.Viewer
{
    // Shows a few live values in games through RivaTuner Statistics Server's overlay (Settings, Overlay). The viewer
    // does it, not the collector: the service runs in session 0 and cannot reach RTSS, which runs in the user's session.
    // About once a second, on a worker: read the collector's state and the end of its session file (and of the capture,
    // for the frame rate), format the chosen values and write them into MetricLens's OSD slot of RTSS's shared memory
    // (RtssOsd: the existing mapping only, header checked before every write). The slot is released when the overlay is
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

        async void Tick()
        {
            if (_busy) return;
            _busy = true;
            try
            {
                bool on = _s.RtssOverlay;
                var show = new HashSet<string>(_s.RtssValues ?? new List<string>());
                string status = await Task.Run(() => on ? Write(show) : Off());
                if (status != Status) { Status = status; Changed?.Invoke(); }
            }
            catch (Exception ex) { Status = "Overlay error: " + ex.Message; }
            finally { _busy = false; }
        }

        string Off()
        {
            lock (_lock)
            {
                if (_claimed) Release();
                _session = _capture = null;
                _sessionPath = _capturePath = "";
                return "Off.";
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
                    _map = RtssMapping.Open(MappingName);
                    if (_map == null) return "RivaTuner Statistics Server is not running (its shared memory is not there). Start RTSS; MetricLens writes to it once it is.";
                }
                string why;
                try { why = RtssOsd.Update(_map, text.Length > 0 ? text : "MetricLens"); }
                catch (Exception ex) { why = ex.Message; }
                if (why != null)
                {
                    // RTSS may have been closed and started again: open it afresh next time.
                    _map.Dispose();
                    _map = null;
                    _claimed = false;
                    return "Not shown: " + why + ".";
                }
                _claimed = true;
                return text.Length > 0 ? "Showing: " + text.Replace("MetricLens  ", "") : "Showing (no values yet: the collector is not recording).";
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
                var m = _map ?? RtssMapping.Open(MappingName);
                if (m != null) { RtssOsd.Release(m); m.Dispose(); }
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

        // Null when RTSS is not running.
        public static RtssMapping Open(string name)
        {
            MemoryMappedFile f = null;
            try
            {
                f = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.ReadWrite);
                var v = f.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
                return new RtssMapping(f, v);
            }
            catch (System.IO.FileNotFoundException) { f?.Dispose(); return null; }
            catch (Exception ex) { f?.Dispose(); Log.Warn("RTSS shared memory not opened: " + ex.Message); return null; }
        }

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
