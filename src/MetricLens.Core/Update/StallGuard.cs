using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MetricLens
{
    // Reads a download so that it cannot hang: HttpClient's own timeout ends once the headers are there, so a connection that
    // goes silent in the middle of the file would wait forever. A slow download may take as long as it needs.
    public static class StallGuard
    {
        public static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

        // The bytes read (0 at the end), or an IOException when nothing arrives within limit.
        public static async Task<int> ReadAsync(Stream source, byte[] buffer, TimeSpan limit)
        {
            using (var stop = new CancellationTokenSource(limit))
            {
                try { return await source.ReadAsync(buffer.AsMemory(), stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw new IOException("the server sent nothing for " + limit.TotalSeconds.ToString("0") + " s"); }
            }
        }

        public static async Task CopyAsync(Stream source, Stream target, TimeSpan limit)
        {
            var buffer = new byte[81920];
            int n;
            while ((n = await ReadAsync(source, buffer, limit).ConfigureAwait(false)) > 0)
                await target.WriteAsync(buffer.AsMemory(0, n)).ConfigureAwait(false);
        }
    }
}
