using Wilco.Connecteur.Ssh;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class BoundedLinesTests
{
    private static async Task<List<string>> ReadAsync(string text, int maxLine)
    {
        var lines = new List<string>();
        await BoundedLines.ReadAsync(new StringReader(text), maxLine, line =>
        {
            lines.Add(line);
            return Task.CompletedTask;
        }, CancellationToken.None);
        return lines;
    }

    /// <summary>Stream like that of SSH.NET: each Read waits for its chunk (20 ms), then the end.</summary>
    private sealed class WaitingStream(params string[] chunks) : Stream
    {
        private int _Next;
        public bool ReadOnPool { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadOnPool |= Thread.CurrentThread.IsThreadPoolThread;
            Thread.Sleep(20);
            if (_Next >= chunks.Length)
                return 0;
            var bytes = System.Text.Encoding.UTF8.GetBytes(chunks[_Next++]);
            bytes.CopyTo(buffer, offset);
            return bytes.Length;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("ReadAsync_WhenCancelled_ShouldStop", () => { ReadAsync_WhenCancelled_ShouldStop(); return Task.CompletedTask; }),
            ("ReadAsync_WhenBlankLinesAndNoFinalNewline_ShouldKeepBlankLinesAndTheLastLine", ReadAsync_WhenBlankLinesAndNoFinalNewline_ShouldKeepBlankLinesAndTheLastLine),
            ("ReadAsync_WhenTextEndsWithNewline_ShouldNotAddAnEmptyLine", ReadAsync_WhenTextEndsWithNewline_ShouldNotAddAnEmptyLine),
            ("ReadAsync_WhenEachLineIsShortButTheTotalIsLong_ShouldNotFail", ReadAsync_WhenEachLineIsShortButTheTotalIsLong_ShouldNotFail),
            ("ReadBlockingAsync_WhenReadsWaitForData_ShouldNeverHoldAPoolThread", ReadBlockingAsync_WhenReadsWaitForData_ShouldNeverHoldAPoolThread));

        // SSH.NET's Read waits for the data; run on a pool thread, it took two of them per command ("API pause").
        async Task ReadBlockingAsync_WhenReadsWaitForData_ShouldNeverHoldAPoolThread()
        {
            using var stream = new WaitingStream("a\r\nb\n", "c");
            var lines = new List<string>();

            await BoundedLines.ReadBlockingAsync(stream, 100, line =>
            {
                lines.Add(line);
                return Task.CompletedTask;
            }, CancellationToken.None);

            using var endless = new WaitingStream(new string('x', 300));
            Assert.Multiple(() =>
            {
                Assert.That(lines, Is.EqualTo(new[] { "a", "b", "c" }));
                Assert.That(stream.ReadOnPool, Is.False, "lecture bloquante sur un fil du pool");
                Assert.That(async () => await BoundedLines.ReadBlockingAsync(endless, 100, _ => Task.CompletedTask, CancellationToken.None),
                    Throws.InstanceOf<InvalidDataException>());
            });
        }

        void ReadAsync_WhenCancelled_ShouldStop()
        {
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();

            Assert.That(async () => await BoundedLines.ReadAsync(new StringReader("a\nb"), 100, _ => Task.CompletedTask, cancelled.Token),
                Throws.InstanceOf<OperationCanceledException>());
        }

        async Task ReadAsync_WhenBlankLinesAndNoFinalNewline_ShouldKeepBlankLinesAndTheLastLine()
        {
            var lines = await ReadAsync("a\n\nb\nc", 100);

            Assert.That(lines, Is.EqualTo(new[] { "a", "", "b", "c" }));
        }

        async Task ReadAsync_WhenTextEndsWithNewline_ShouldNotAddAnEmptyLine()
        {
            var lines = await ReadAsync("a\nb\n", 100);

            Assert.That(lines, Is.EqualTo(new[] { "a", "b" }));
        }

        async Task ReadAsync_WhenEachLineIsShortButTheTotalIsLong_ShouldNotFail()
        {
            var lines = await ReadAsync(string.Join('\n', Enumerable.Repeat(new string('x', 50), 1000)), 100);

            Assert.That(lines, Has.Count.EqualTo(1000));
        }
    }
}
