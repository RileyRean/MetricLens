using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MetricLens.Rtss
{
    // The memory MetricLens writes its overlay text into: RivaTuner Statistics Server's shared memory
    // "RTSSSharedMemoryV2" in the viewer (RtssMapping), a byte array in the tests. Every access is bounds-checked by
    // the implementation (an out-of-range offset throws), so a header that lies about its sizes cannot make a write
    // land outside the mapping.
    public interface IRtssMemory
    {
        long Capacity { get; }
        uint ReadUInt32(long offset);
        void WriteUInt32(long offset, uint value);
        byte ReadByte(long offset);
        void Write(long offset, byte[] data, int count);
        void Clear(long offset, int count);
        // RTSS 2.14+: bit 0 of dwBusy is a lock between writers (InterlockedBitTestAndSet in RTSS's SDK sample).
        bool TryLock(long offset);
        void Unlock(long offset);
    }

    // The layout of RTSS's shared memory, as documented in RTSS's SDK (RTSSSharedMemory.h, RTSS_SHARED_MEMORY):
    //   DWORD dwSignature ('RTSS'), dwVersion (0x0002xxxx), dwAppEntrySize, dwAppArrOffset, dwAppArrSize,
    //         dwOSDEntrySize, dwOSDArrOffset, dwOSDArrSize, dwOSDFrame; LONG dwBusy (2.14 and newer)
    //   OSD entry: char szOSD[256], char szOSDOwner[256], char szOSDEx[4096] (2.7 and newer), BYTE buffer[...] (2.12+)
    // Slot 0 is RTSS's own. A client claims a free slot by writing its owner name, writes its text into szOSDEx (szOSD
    // before 2.7) and raises dwOSDFrame; it clears its slot when it is done. MetricLens only opens a mapping RTSS made
    // (never creates one), reads the header once per write into locals, checks it, and computes every offset from them.
    public sealed class RtssOsd
    {
        public const uint Signature = 0x52545353; // 'RTSS' as a C multi-character constant
        public const uint MinVersion = 0x00020000, BusyVersion = 0x0002000E, ExVersion = 0x00020007;
        public const string Owner = "MetricLens";
        public const int OsdLength = 256, OwnerLength = 256, OsdExLength = 4096;
        public const long HeaderSize = 36, BusyOffset = 36;
        // Sanity limits: RTSS has 8 OSD slots; the entry is a few hundred KB at most.
        public const uint MaxSlots = 256, MaxEntrySize = 1024 * 1024;

        public struct Header
        {
            public uint Signature, Version, EntrySize, ArrOffset, ArrSize, Frame;
        }

        public static Header ReadHeader(IRtssMemory m)
        {
            return new Header
            {
                Signature = m.ReadUInt32(0),
                Version = m.ReadUInt32(4),
                EntrySize = m.ReadUInt32(20),
                ArrOffset = m.ReadUInt32(24),
                ArrSize = m.ReadUInt32(28),
                Frame = m.ReadUInt32(32),
            };
        }

        // Null when the header can be written to, else why not.
        public static string Check(Header h, long capacity)
        {
            if (capacity < HeaderSize + 4) return "the shared memory is too small";
            if (h.Signature != Signature) return "not RTSS's shared memory (signature)";
            if (h.Version < MinVersion || h.Version >= 0x00030000) return "unknown RTSS shared memory version " + h.Version.ToString("X8", CultureInfo.InvariantCulture);
            uint need = h.Version >= ExVersion ? (uint)(OsdLength + OwnerLength + OsdExLength) : (uint)(OsdLength + OwnerLength);
            if (h.EntrySize < need || h.EntrySize > MaxEntrySize) return "unexpected OSD entry size " + h.EntrySize;
            if (h.ArrSize < 2 || h.ArrSize > MaxSlots) return "unexpected number of OSD slots " + h.ArrSize;
            long header = h.Version >= BusyVersion ? BusyOffset + 4 : HeaderSize;
            if (h.ArrOffset < header) return "the OSD slots overlap the header";
            long end = (long)h.ArrOffset + (long)h.ArrSize * h.EntrySize;
            if (end > capacity) return "the OSD slots reach past the end of the shared memory";
            return null;
        }

        static long Entry(Header h, uint i) { return (long)h.ArrOffset + (long)i * h.EntrySize; }

        static bool IsOwner(IRtssMemory m, long entry, byte[] owner)
        {
            long o = entry + OsdLength;
            for (int i = 0; i < owner.Length; i++) if (m.ReadByte(o + i) != owner[i]) return false;
            return m.ReadByte(o + owner.Length) == 0;
        }

        static readonly byte[] OwnerBytes = Encoding.ASCII.GetBytes(Owner);

        // Writes the text into MetricLens's slot (claimed when there is none yet). Null when written, else why not.
        public static string Update(IRtssMemory m, string text)
        {
            var h = ReadHeader(m);
            string why = Check(h, m.Capacity);
            if (why != null) return why;
            bool locked = h.Version >= BusyVersion;
            if (locked && !Lock(m)) return "RTSS is busy";
            try
            {
                // Pass 0: our slot; pass 1: a free slot (empty owner). Slot 0 is RTSS's.
                long slot = -1;
                for (int pass = 0; pass < 2 && slot < 0; pass++)
                    for (uint i = 1; i < h.ArrSize; i++)
                    {
                        long e = Entry(h, i);
                        if (pass == 0 ? IsOwner(m, e, OwnerBytes) : m.ReadByte(e + OsdLength) == 0)
                        {
                            slot = e;
                            if (pass == 1)
                            {
                                m.Clear(e, OsdLength + OwnerLength);
                                m.Write(e + OsdLength, OwnerBytes, OwnerBytes.Length);
                            }
                            break;
                        }
                    }
                if (slot < 0) return "every RTSS overlay slot is taken";
                bool ex = h.Version >= ExVersion;
                int max = (ex ? OsdExLength : OsdLength) - 1;
                var bytes = Encode(text, max);
                long at = slot + (ex ? OsdLength + OwnerLength : 0);
                m.Write(at, bytes, bytes.Length);
                m.Clear(at + bytes.Length, (ex ? OsdExLength : OsdLength) - bytes.Length);
                // Older RTSS shows szOSD: keep it to the first line there.
                if (ex) m.Clear(slot, OsdLength);
                m.WriteUInt32(32, unchecked(h.Frame + 1));
                return null;
            }
            finally { if (locked) m.Unlock(BusyOffset); }
        }

        // Clears MetricLens's slot (on exit, or when the overlay is switched off). Null when done or there was none.
        public static string Release(IRtssMemory m)
        {
            var h = ReadHeader(m);
            string why = Check(h, m.Capacity);
            if (why != null) return why;
            bool locked = h.Version >= BusyVersion;
            if (locked && !Lock(m)) return "RTSS is busy";
            try
            {
                for (uint i = 1; i < h.ArrSize; i++)
                {
                    long e = Entry(h, i);
                    if (!IsOwner(m, e, OwnerBytes)) continue;
                    m.Clear(e, (int)h.EntrySize);
                    m.WriteUInt32(32, unchecked(m.ReadUInt32(32) + 1));
                }
                return null;
            }
            finally { if (locked) m.Unlock(BusyOffset); }
        }

        static bool Lock(IRtssMemory m)
        {
            for (int i = 0; i < 200; i++)
            {
                if (m.TryLock(BusyOffset)) return true;
                System.Threading.Thread.Sleep(1);
            }
            return false;
        }

        // The text as RTSS reads it (the ANSI code page): printable ASCII and line breaks; ° as 0xB0 (Windows-1252);
        // '<' and '>' (RTSS's formatting tags) and everything else become spaces or '?'. At most max bytes.
        public static byte[] Encode(string text, int max)
        {
            var b = new List<byte>(Math.Min(max, (text ?? "").Length));
            foreach (char c in text ?? "")
            {
                if (b.Count >= max) break;
                if (c == '\n') b.Add((byte)'\n');
                else if (c == '\r') continue;
                else if (c == '<' || c == '>' || c == '\t') b.Add((byte)' ');
                else if (c >= 0x20 && c < 0x7F) b.Add((byte)c);
                else if (c == '°') b.Add(0xB0);
                else b.Add((byte)'?');
            }
            return b.ToArray();
        }
    }

    // A byte array as RTSS memory (tests).
    public sealed class RtssBuffer : IRtssMemory
    {
        public readonly byte[] Bytes;
        public RtssBuffer(int size) { Bytes = new byte[size]; }
        public long Capacity { get { return Bytes.Length; } }

        void Range(long offset, long count)
        {
            if (offset < 0 || count < 0 || offset + count > Bytes.Length) throw new ArgumentOutOfRangeException(nameof(offset));
        }

        public uint ReadUInt32(long offset) { Range(offset, 4); return BitConverter.ToUInt32(Bytes, (int)offset); }
        public void WriteUInt32(long offset, uint value) { Range(offset, 4); BitConverter.GetBytes(value).CopyTo(Bytes, (int)offset); }
        public byte ReadByte(long offset) { Range(offset, 1); return Bytes[offset]; }
        public void Write(long offset, byte[] data, int count) { Range(offset, count); Array.Copy(data, 0, Bytes, offset, count); }
        public void Clear(long offset, int count) { Range(offset, count); Array.Clear(Bytes, (int)offset, count); }
        public bool TryLock(long offset)
        {
            uint v = ReadUInt32(offset);
            if ((v & 1) != 0) return false;
            WriteUInt32(offset, v | 1);
            return true;
        }
        public void Unlock(long offset) { WriteUInt32(offset, ReadUInt32(offset) & ~1u); }

        // A header like RTSS 2.14 writes it, with slots of the full entry size (tests).
        public static RtssBuffer Fake(uint version = 0x0002000E, uint slots = 8, uint entrySize = 512 + 4096 + 1024, uint arrOffset = 64)
        {
            var b = new RtssBuffer((int)(arrOffset + slots * entrySize));
            b.WriteUInt32(0, RtssOsd.Signature);
            b.WriteUInt32(4, version);
            b.WriteUInt32(20, entrySize);
            b.WriteUInt32(24, arrOffset);
            b.WriteUInt32(28, slots);
            return b;
        }
    }

    // What the overlay shows: a few live values on one or two lines ("CPU 72°C 88 W  GPU 65°C 220 W  144 FPS").
    public static class RtssText
    {
        public const string CpuTemp = "cpu.temp", CpuPower = "cpu.power", GpuTemp = "gpu.temp", GpuPower = "gpu.power", Fps = "fps", CpuLoad = "cpu.load", GpuLoad = "gpu.load";
        public static readonly string[] All = { CpuTemp, CpuPower, CpuLoad, GpuTemp, GpuPower, GpuLoad, Fps };
        public static readonly string[] Default = { CpuTemp, CpuPower, GpuTemp, GpuPower, Fps };

        public static string Label(string key)
        {
            switch (key)
            {
                case CpuTemp: return "CPU temperature";
                case CpuPower: return "CPU power";
                case CpuLoad: return "CPU load";
                case GpuTemp: return "GPU temperature";
                case GpuPower: return "GPU power";
                case GpuLoad: return "GPU load";
                case Fps: return "Frame rate (during a capture with frame times)";
                default: return key;
            }
        }

        // values: key -> number (NaN or missing: left out). Only the keys in show, in the order CPU, GPU, FPS.
        public static string Format(IDictionary<string, double> values, ICollection<string> show)
        {
            Func<string, double> v = k => values != null && show.Contains(k) && values.ContainsKey(k) ? values[k] : double.NaN;
            var sb = new StringBuilder();
            Part(sb, "CPU", v(CpuTemp), v(CpuPower), v(CpuLoad));
            Part(sb, "GPU", v(GpuTemp), v(GpuPower), v(GpuLoad));
            double fps = v(Fps);
            if (!double.IsNaN(fps)) { if (sb.Length > 0) sb.Append("  "); sb.Append(fps.ToString("0", CultureInfo.InvariantCulture)).Append(" FPS"); }
            return sb.Length > 0 ? "MetricLens  " + sb : "";
        }

        static void Part(StringBuilder sb, string name, double temp, double power, double load)
        {
            if (double.IsNaN(temp) && double.IsNaN(power) && double.IsNaN(load)) return;
            if (sb.Length > 0) sb.Append("  ");
            sb.Append(name);
            if (!double.IsNaN(temp)) sb.Append(' ').Append(temp.ToString("0", CultureInfo.InvariantCulture)).Append("°C");
            if (!double.IsNaN(power)) sb.Append(' ').Append(power.ToString("0", CultureInfo.InvariantCulture)).Append(" W");
            if (!double.IsNaN(load)) sb.Append(' ').Append(load.ToString("0", CultureInfo.InvariantCulture)).Append('%');
        }
    }
}
