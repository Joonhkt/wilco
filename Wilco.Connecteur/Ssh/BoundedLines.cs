using System.Text;
using System.Threading.Channels;

namespace Wilco.Connecteur.Ssh;

/// <summary>
///     Lines of a stream without ever keeping more than <c>maxLine</c> characters for a line: an endless line (hostile output or binary
///     file) throws <see cref="InvalidDataException" /> instead of filling memory. End of line: \n, with a final \r removed.
/// </summary>
internal static class BoundedLines
{
    public static async Task ReadAsync(TextReader reader, int maxLine, Func<string, Task> onLine, CancellationToken ct)
    {
        var buffer = new char[4096];
        var line = new StringBuilder();
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            var start = 0;
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] != '\n')
                    continue;
                line.Append(buffer, start, i - start);
                Check(line, maxLine);
                await onLine(Trim(line));
                line.Clear();
                start = i + 1;
            }

            line.Append(buffer, start, read - start);
            Check(line, maxLine);
        }

        if (line.Length > 0)
            await onLine(Trim(line));
    }

    /// <summary>
    ///     Lines of an SSH.NET output without ever holding a pool thread. Its stream (PipeStream)
    ///     only has a Read that waits for data; Stream.ReadAsync ran it on a pool thread, held for the whole command (two per command, 16 VMs
    ///     read at once by the Logs: no free thread left on 2 cores). Read here on a thread of its own; lines go through a bounded queue
    ///     (the command waits for the caller to keep up, as before). A line that is too long throws <see cref="InvalidDataException" /> here too.
    /// </summary>
    public static async Task ReadBlockingAsync(Stream stream, int maxLine, Func<string, Task> onLine, CancellationToken ct)
    {
        var lines = Channel.CreateBounded<string>(new BoundedChannelOptions(256) { SingleReader = true, SingleWriter = true });
        using var done = new CancellationTokenSource();
        var token = done.Token;
        var thread = new Thread(() =>
        {
            try
            {
                using var reader = new StreamReader(new InlineReads(stream), Encoding.UTF8);
                // Everything ends on this thread: the stream read synchronously, the queue awaited by blocking this thread only.
                ReadAsync(reader, maxLine, line => lines.Writer.WriteAsync(line, token).AsTask(), token).GetAwaiter().GetResult();
                lines.Writer.TryComplete();
            }
            catch (Exception ex)
            {
                lines.Writer.TryComplete(ex);
            }
        }) { IsBackground = true, Name = "wilco-ssh-sortie" };
        thread.Start();
        try
        {
            await foreach (var line in lines.Reader.ReadAllAsync(ct))
                await onLine(line);
        }
        finally
        {
            // Caller gone (canceled, failed): the thread stops writing; it ends with the command (stream closed).
            await done.CancelAsync();
        }
    }

    /// <summary>Stream whose asynchronous reads are done on the calling thread (the dedicated thread of <see cref="ReadBlockingAsync" />).</summary>
    private sealed class InlineReads(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override int Read(Span<byte> buffer) => inner.Read(buffer);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.FromResult(inner.Read(buffer, offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(inner.Read(buffer.Span));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private static void Check(StringBuilder line, int maxLine)
    {
        if (line.Length > maxLine)
            throw new InvalidDataException($"ligne de plus de {maxLine} caractères");
    }

    private static string Trim(StringBuilder line) => line.Length > 0 && line[^1] == '\r' ? line.ToString(0, line.Length - 1) : line.ToString();
}

/// <summary>Cap of a read output (Docker, node command) (setting in MB): in characters.</summary>
internal static class DockerOutputLimit
{
    public static int Characters(long megabytes) => (int)Math.Min(int.MaxValue / 2, Math.Max(1L, megabytes) * 1024L * 1024L);
}
