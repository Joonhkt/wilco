namespace Wilco.Api.Services;

/// <summary>
///     Body of a long upload: the rights of the sender are judged again before its last piece is passed on. Refused: the upload is cut there, and
///     Proxmox keeps nothing of an incomplete file.
/// </summary>
internal sealed class RecheckedUploadStream(Stream inner, long length, Func<CancellationToken, Task<bool>> allowed) : Stream
{
    private long _Read;
    private bool _Checked;

    /// <summary>The upload was cut because the rights are gone (the HTTP client only reports a broken body).</summary>
    public bool Refused { get; private set; }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => length;

    public override long Position
    {
        get => _Read;
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await inner.ReadAsync(buffer, cancellationToken);
        _Read += read;
        if (_Checked || _Read < length)
            return read;
        if (!await allowed(cancellationToken))
        {
            Refused = true;
            throw new IOException("Upload refused: rights taken away.");
        }

        _Checked = true;
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
