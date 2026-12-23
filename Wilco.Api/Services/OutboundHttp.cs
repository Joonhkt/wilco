using Entities.Resources;
using Entities.Settings;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Outgoing HTTP clients to a service entered by a user (connectors, Teams, Odoo, firewall, UniFi, reverse proxy): the
///     response buffered in memory is bounded (<see cref="SecuritySettings.OutboundResponseMaxMegabytes" />), otherwise a service (or an
///     intermediary over http) that answers without end would fill the API memory.
/// </summary>
internal static class OutboundHttp
{
    /// <summary>Cap on the response read, read again at each client creation (a change on the Settings page applies right away).</summary>
    public static void Bound(IServiceProvider services, HttpClient client) =>
        client.MaxResponseContentBufferSize = MaxBytes(services.GetRequiredService<ISettingsService>());

    /// <summary>Plafond en octets.</summary>
    public static long MaxBytes(ISettingsService settings) =>
        Math.Clamp(settings.GetInteger(SecuritySettings.OutboundResponseMaxMegabytes), 1, 1024) * 1024L * 1024L;

    /// <summary>
    ///     Response read as a stream (<see cref="HttpCompletionOption.ResponseHeadersRead" />, which
    ///     <see cref="HttpClient.MaxResponseContentBufferSize" />
    ///     does not bound): same cap; beyond it (announced or read), <see cref="InvalidOperationException" />.
    /// </summary>
    public static async Task<Stream> ReadBoundedAsync(HttpContent content, long max, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Headers.ContentLength > max)
            throw new InvalidOperationException(F(Messages.Outbound_Response_TooLarge, content.Headers.ContentLength, max));
        return new BoundedStream(await content.ReadAsStreamAsync(ct), max);
    }

    /// <summary>Read stream that refuses to go beyond <c>max</c> bytes.</summary>
    private sealed class BoundedStream(Stream inner, long max) : Stream
    {
        private long _Read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _Read;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int Count(int read)
        {
            _Read += read;
            return _Read > max ? throw new InvalidOperationException(F(Messages.Outbound_Response_OverLimit, max)) : read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            await base.DisposeAsync();
        }
    }
}
