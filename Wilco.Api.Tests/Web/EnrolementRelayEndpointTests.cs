extern alias WilcoWeb;

using System.Text;
using Relay = WilcoWeb::Wilco.Services.EnrolementRelayEndpoint;

namespace Wilco.Api.Tests.Web;

/// <summary>Anonymous enrolment relay: a chunked body that is too long is refused without being read in full.</summary>
[TestFixture]
public sealed class EnrolementRelayEndpointTests
{
    [Test]
    public async Task LireBorneAsync_WhenChunkedBodyExceedsLimit_ShouldReturnNullWithoutReadingAll()
    {
        var flux = new FluxSansFin(1000);

        var corps = await Relay.LireBorneAsync(flux, 16 * 1024, CancellationToken.None);

        Assert.That(corps, Is.Null);
        Assert.That(flux.Lus, Is.LessThanOrEqualTo(16 * 1024 + 1));
    }

    [Test]
    public async Task LireBorneAsync_WhenBodyFitsLimit_ShouldReturnText()
    {
        using var flux = new MemoryStream(Encoding.UTF8.GetBytes("{\"jeton\":\"é\"}"));

        var corps = await Relay.LireBorneAsync(flux, 16 * 1024, CancellationToken.None);

        Assert.That(corps, Is.EqualTo("{\"jeton\":\"é\"}"));
    }

    [Test]
    public async Task LireBorneAsync_WhenBodyIsExactlyAtLimit_ShouldReturnText()
    {
        using var flux = new MemoryStream(new byte[16 * 1024]);

        var corps = await Relay.LireBorneAsync(flux, 16 * 1024, CancellationToken.None);

        Assert.That(corps, Has.Length.EqualTo(16 * 1024));
    }

    /// <summary>Endless stream delivered in chunks, which counts the bytes read.</summary>
    private sealed class FluxSansFin(int morceau) : Stream
    {
        public long Lus { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => Lus; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = Math.Min(count, morceau);
            Array.Fill(buffer, (byte)'a', offset, n);
            Lus += n;
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
