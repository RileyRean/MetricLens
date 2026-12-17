using System;
using System.IO;

namespace MetricLens.Data
{
    // Splits a byte stream into lines without ever holding more than MaxLine bytes of one line: a line longer than that is
    // skipped whole (counted in TooLong), so a stream that never sends a line break cannot grow memory. Lines are handed out
    // as spans of one reused buffer, without the line break ("\n" or "\r\n"). Used for PresentMon's CSV output and the
    // frames side file, both of which come from another program or a file a user could have edited.
    public sealed class LineSplitter
    {
        public readonly int MaxLine;
        readonly byte[] _line;
        int _len;
        bool _skipping;
        public long TooLong;

        public LineSplitter(int maxLine)
        {
            MaxLine = Math.Max(16, maxLine);
            _line = new byte[MaxLine];
        }

        public delegate void LineHandler(ReadOnlySpan<byte> line);

        // Feeds bytes; calls onLine for every complete line. A part line stays until the rest arrives.
        public void Feed(ReadOnlySpan<byte> data, LineHandler onLine)
        {
            while (data.Length > 0)
            {
                int nl = data.IndexOf((byte)'\n');
                var part = nl < 0 ? data : data.Slice(0, nl);
                if (!_skipping)
                {
                    if (_len + part.Length > MaxLine) { _skipping = true; _len = 0; TooLong++; }
                    else { part.CopyTo(new Span<byte>(_line, _len, part.Length)); _len += part.Length; }
                }
                if (nl < 0) return;
                if (!_skipping)
                {
                    int n = _len;
                    if (n > 0 && _line[n - 1] == '\r') n--;
                    onLine(new ReadOnlySpan<byte>(_line, 0, n));
                }
                _skipping = false;
                _len = 0;
                data = data.Slice(nl + 1);
            }
        }

        // Whether a part line (no line break yet) is waiting: a file that ends here was cut by a crash.
        public bool HasPart { get { return _len > 0 || _skipping; } }

        // Reads a whole stream, at most maxBytes of it.
        public void ReadAll(Stream s, long maxBytes, LineHandler onLine)
        {
            var buf = new byte[64 * 1024];
            long total = 0;
            int r;
            while (total < maxBytes && (r = s.Read(buf, 0, (int)Math.Min(buf.Length, maxBytes - total))) > 0)
            {
                total += r;
                Feed(new ReadOnlySpan<byte>(buf, 0, r), onLine);
            }
        }
    }
}
