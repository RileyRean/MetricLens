using System;
using System.IO;
using System.Linq;
using System.Text;
using MetricLens.Data;
using Xunit;

namespace MetricLens.Tests
{
    // What the contents of a file can make the reader allocate: long lines, wide headers, the first guess at the list sizes,
    // and times that do not fit a date.
    public class ReaderLimitsTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "metriclens-limits-" + Guid.NewGuid().ToString("N"));

        public ReaderLimitsTests() { Directory.CreateDirectory(_dir); }
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        static void Junk(Stream s, int bytes)
        {
            var block = new byte[1 << 16];
            for (int i = 0; i < block.Length; i++) block[i] = (byte)'x';
            while (bytes > 0) { int n = Math.Min(bytes, block.Length); s.Write(block, 0, n); bytes -= n; }
        }

        [Fact]
        public void TenMegabyteLineIsDroppedAndTheOtherRowsLoad()
        {
            string p = Path.Combine(_dir, "long.csv");
            using (var fs = File.Create(p))
            {
                var head = Encoding.ASCII.GetBytes("seconds,GPU temp (°C)\n0,40\n1,41\n");
                fs.Write(head, 0, head.Length);
                Junk(fs, 10 << 20);
                var tail = Encoding.ASCII.GetBytes("\n2,42\n3,43\n");
                fs.Write(tail, 0, tail.Length);
            }
            var r = new RecordingReader(p);
            r.ReadMore(true);
            Assert.Equal(4, r.Rec.Count);
            Assert.Equal(new[] { 40f, 41f, 42f, 43f }, r.Rec.Series[0].Values.ToArray());
            Assert.True(r.BufferBytes <= RecordingReader.MaxLineBytes, r.BufferBytes.ToString());
        }

        [Fact]
        public void LongLineWithoutLineBreakAtTheEndIsDropped()
        {
            string p = Path.Combine(_dir, "longend.csv");
            using (var fs = File.Create(p))
            {
                var head = Encoding.ASCII.GetBytes("seconds,GPU temp (°C)\n0,40\n1,41\n");
                fs.Write(head, 0, head.Length);
                Junk(fs, 10 << 20);
            }
            var r = new RecordingReader(p);
            r.ReadMore(true);
            Assert.Equal(2, r.Rec.Count);
            Assert.True(r.BufferBytes <= RecordingReader.MaxLineBytes);
            // The file grows: the rest of the long line is dropped too, the rows after it are read.
            File.AppendAllText(p, "yyy\n2,42\n");
            r.ReadMore(true);
            Assert.Equal(3, r.Rec.Count);
            Assert.Equal(42f, r.Rec.Series[0].Values[2]);
        }

        [Fact]
        public void HeaderWithTooManyColumnsIsRefused()
        {
            string p = Path.Combine(_dir, "wide.csv");
            var sb = new StringBuilder("seconds");
            for (int i = 0; i < 5000; i++) sb.Append(",c").Append(i);
            sb.Append("\n0,1\n");
            File.WriteAllText(p, sb.ToString());
            var e = Assert.Throws<InvalidDataException>(() => RecordingReader.Load(p));
            Assert.Contains("4096", e.Message);

            // A huge header of empty columns is refused before it is split.
            string q = Path.Combine(_dir, "wider.csv");
            File.WriteAllText(q, "seconds" + new string(',', 1 << 20) + "\n0,1\n");
            Assert.Throws<InvalidDataException>(() => RecordingReader.Load(q));

            // 4096 columns are fine.
            string ok = Path.Combine(_dir, "ok.csv");
            sb.Clear().Append("seconds");
            for (int i = 1; i < RecordingReader.MaxColumns; i++) sb.Append(",c").Append(i);
            sb.Append("\n0,1\n1,2\n");
            File.WriteAllText(ok, sb.ToString());
            Assert.Equal(2, RecordingReader.Load(ok).Count);
        }

        [Fact]
        public void ReserveCapacityIsBounded()
        {
            // An honest file: the estimate.
            Assert.InRange(RecordingReader.ReserveCapacity(1000, 100_000, 900_000, 10), 10_000, 10_300);
            // Tiny rows, then a lot of anything: at most eight times the rows read (plus 4096).
            Assert.Equal(1000 * 8 + 4096, RecordingReader.ReserveCapacity(1000, 8_000, 10_000_000_000, 1));
            // Many series: the lists together stay within the budget.
            int cap = RecordingReader.ReserveCapacity(1000, 1_000_000, 100_000_000_000, 4000);
            Assert.True(cap > 1000 && (long)cap * (8 + 4 * 4000) <= RecordingReader.ReserveBudgetBytes, cap.ToString());
            // Nothing more to read, or nothing read: no room made.
            Assert.Equal(500, RecordingReader.ReserveCapacity(500, 1000, 0, 2));
            Assert.Equal(0, RecordingReader.ReserveCapacity(0, 0, 1000, 2));
        }

        [Fact]
        public void TinyRowsThenJunkDoNotOverReserve()
        {
            string p = Path.Combine(_dir, "junk.csv");
            int rows;
            using (var fs = File.Create(p))
            {
                var sb = new StringBuilder("seconds,a (W)\n");
                for (rows = 0; sb.Length < 3 << 20; rows++) sb.Append(rows).Append(",1\n");
                var b = Encoding.ASCII.GetBytes(sb.ToString());
                fs.Write(b, 0, b.Length);
                // 40 MB of junk in long lines (bad rows, quick to refuse).
                var line = Encoding.ASCII.GetBytes(new string('x', 100_000) + "\n");
                for (int i = 0; i < 400; i++) fs.Write(line, 0, line.Length);
            }
            var r = new RecordingReader(p);
            r.ReadMore(true);
            Assert.Equal(rows, r.Rec.Count);
            // The first block (1 MB) had a few hundred thousand rows; the estimate for 40 MB more would be millions.
            Assert.True(r.Rec.T.Capacity <= r.Rec.Count * 8 + 4096, r.Rec.T.Capacity + " for " + r.Rec.Count);
        }

        [Fact]
        public void SecondsThatDoNotFitADateAreBadRows()
        {
            string p = Path.Combine(_dir, "huge.csv");
            File.WriteAllText(p, "seconds,a (W)\n0,1\n1e300,2\n-1e300,3\nNaN,4\n1e12,5\n2,6\n");
            var r = RecordingReader.Load(p);
            Assert.Equal(2, r.Count);
            Assert.Equal(new[] { 1f, 6f }, r.Series[0].Values.ToArray());
        }
    }
}
