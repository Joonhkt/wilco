using System.Net.WebSockets;
using Entities.Services;
using Wilco.Contrats;

namespace Wilco.Connecteur.Flux;

/// <summary>Read-only access to the bytes of a channel until it closes (file upload on the connector side, download on the core side). Dispose
/// = close the channel.</summary>
public sealed class CanalLectureStream(CanalFlux canal) : Stream
{
    private SegmentFlux _Courant;
    private int _Position;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (_Position >= _Courant.Octets.Length)
        {
            if (await canal.RecevoirAsync(cancellationToken) is not { } suivant)
            {
                // Closing with a message: a cut or an error from the other end, not an end of file.
                return string.IsNullOrEmpty(canal.MessageFermeture) ? 0 : throw new IOException(canal.MessageFermeture);
            }

            _Courant = suivant;
            _Position = 0;
        }

        var n = Math.Min(buffer.Length, _Courant.Octets.Length - _Position);
        _Courant.Octets.Slice(_Position, n).CopyTo(buffer);
        _Position += n;
        return n;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override async ValueTask DisposeAsync()
    {
        await canal.DisposeAsync();
        await base.DisposeAsync();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            canal.DisposeAsync().AsTask().GetAwaiter().GetResult();
        base.Dispose(disposing);
    }
}

/// <summary>Write-only towards a channel, in chunks (file upload on the core side). <see cref="TerminerAsync" /> states the normal end;
/// disposing without having stated it = interrupted upload.</summary>
public sealed class CanalEcritureStream(CanalFlux canal) : Stream
{
    private bool _Termine;

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (buffer.Length > 0)
        {
            var morceau = buffer[..Math.Min(buffer.Length, CanalFlux.TailleSegment)];
            await canal.EnvoyerAsync(morceau, false, false, cancellationToken);
            buffer = buffer[morceau.Length..];
        }
    }

    /// <summary>Normal end of the upload: closes the channel without a message.</summary>
    public async Task TerminerAsync()
    {
        _Termine = true;
        await canal.FermerAsync("");
    }

    public override void Flush()
    {
    }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    public override async ValueTask DisposeAsync()
    {
        if (!_Termine)
            await canal.FermerAsync("Envoi interrompu");
        await base.DisposeAsync();
    }
}

/// <summary>
///     WebSocket as seen by the core for a console, shell or terminal stream: each message goes in <see cref="TypeTrame.Donnees" /> frames
///     on a channel, and the connector copies it onto the real upstream socket (<see cref="PompeFlux" />). The core relays talk to this
///     <see cref="WebSocket" /> as to a Proxmox socket opened directly.
/// </summary>
public sealed class WebSocketCanal(CanalFlux canal) : WebSocket
{
    private SegmentFlux _Courant;
    private int _Position;
    private bool _FermeVu;
    private bool _FermeLocal;
    private WebSocketCloseStatus? _Statut;
    private string? _Description;

    public override WebSocketCloseStatus? CloseStatus => _Statut;
    public override string? CloseStatusDescription => _Description;
    public override string? SubProtocol => "binary";

    public override WebSocketState State =>
        _FermeLocal && _FermeVu ? WebSocketState.Closed
        : _FermeLocal ? WebSocketState.CloseSent
        : _FermeVu ? WebSocketState.CloseReceived
        : WebSocketState.Open;

    public override async Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) =>
        await SendAsync((ReadOnlyMemory<byte>)buffer, messageType, endOfMessage, cancellationToken);

    public override async ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
    {
        if (messageType == WebSocketMessageType.Close)
            throw new ArgumentException("Utiliser CloseAsync.", nameof(messageType));
        var texte = messageType == WebSocketMessageType.Text;
        try
        {
            if (buffer.Length == 0)
                await canal.EnvoyerAsync(buffer, texte, endOfMessage, cancellationToken);
            while (buffer.Length > 0)
            {
                var morceau = buffer[..Math.Min(buffer.Length, CanalFlux.TailleSegment)];
                buffer = buffer[morceau.Length..];
                await canal.EnvoyerAsync(morceau, texte, endOfMessage && buffer.Length == 0, cancellationToken);
            }
        }
        catch (IOException ex)
        {
            throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely, ex.Message);
        }
    }

    public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
    {
        var resultat = await ReceiveAsync((Memory<byte>)buffer, cancellationToken);
        return new WebSocketReceiveResult(resultat.Count, resultat.MessageType, resultat.EndOfMessage, _Statut, _Description);
    }

    public override async ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        while (_Position >= _Courant.Octets.Length)
        {
            var suivant = await canal.RecevoirAsync(cancellationToken);
            if (suivant is null)
            {
                // Closed by the peer or by the cut: a close frame, with the message.
                _FermeVu = true;
                _Statut = string.IsNullOrEmpty(canal.MessageFermeture) ? WebSocketCloseStatus.NormalClosure : WebSocketCloseStatus.EndpointUnavailable;
                _Description = canal.MessageFermeture;
                return new ValueWebSocketReceiveResult(0, WebSocketMessageType.Close, true);
            }

            _Courant = suivant.Value;
            _Position = 0;
            if (_Courant.Octets.Length == 0)
                return new ValueWebSocketReceiveResult(0, _Courant.Texte ? WebSocketMessageType.Text : WebSocketMessageType.Binary, _Courant.Fin);
        }

        var n = Math.Min(buffer.Length, _Courant.Octets.Length - _Position);
        _Courant.Octets.Slice(_Position, n).CopyTo(buffer);
        _Position += n;
        return new ValueWebSocketReceiveResult(n, _Courant.Texte ? WebSocketMessageType.Text : WebSocketMessageType.Binary,
            _Position >= _Courant.Octets.Length && _Courant.Fin);
    }

    public override async Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
    {
        _FermeLocal = true;
        await canal.FermerAsync(statusDescription ?? "", cancellationToken);
    }

    public override async Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) =>
        await CloseAsync(closeStatus, statusDescription, cancellationToken);

    public override void Abort()
    {
        _FermeLocal = true;
        canal.FermerAsync("Abandonné").GetAwaiter().GetResult();
    }

    public override void Dispose()
    {
        _FermeLocal = true;
        canal.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

/// <summary>
///     On the connector side: copies an open stream to a channel and back, until one of the two ends closes. No interpretation:
///     the connector neither reads nor modifies the bytes of a console.
/// </summary>
public static class PompeFlux
{
    /// <summary>Pumps an upstream socket (Proxmox) to a channel and back; closes the other end when one end closes.</summary>
    public static async Task PomperAsync(WebSocket amont, CanalFlux canal, CancellationToken cancellationToken)
    {
        using var arret = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, canal.Fermeture);
        var message = "";
        var versCanal = AmontVersCanalAsync(amont, canal, arret.Token);
        var versAmont = CanalVersAmontAsync(canal, amont, arret.Token);
        try
        {
            await Task.WhenAny(versCanal, versAmont);
        }
        finally
        {
            await arret.CancelAsync();
        }

        try
        {
            await Task.WhenAll(versCanal, versAmont);
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
        {
            message = ex is OperationCanceledException ? "" : ex.Message;
        }

        // A reason of ours goes back to the person; what Proxmox says when it closes does not.
        if (amont.CloseStatusDescription == WebSocketRelay.SignatureEndedReason)
            message = WebSocketRelay.SignatureEndedReason;
        await canal.FermerAsync(message, CancellationToken.None);
        if (amont.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try
            {
                await amont.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, canal.MessageFermeture, CancellationToken.None);
            }
            catch (WebSocketException)
            {
                // Already cut.
            }
        }
    }

    private static async Task AmontVersCanalAsync(WebSocket amont, CanalFlux canal, CancellationToken cancellationToken)
    {
        var tampon = new byte[CanalFlux.TailleSegment];
        while (amont.State == WebSocketState.Open)
        {
            var recu = await amont.ReceiveAsync(tampon.AsMemory(), cancellationToken);
            if (recu.MessageType == WebSocketMessageType.Close)
                return;
            await canal.EnvoyerAsync(tampon.AsMemory(0, recu.Count), recu.MessageType == WebSocketMessageType.Text, recu.EndOfMessage, cancellationToken);
        }
    }

    private static async Task CanalVersAmontAsync(CanalFlux canal, WebSocket amont, CancellationToken cancellationToken)
    {
        while (await canal.RecevoirAsync(cancellationToken) is { } segment)
        {
            await amont.SendAsync(segment.Octets, segment.Texte ? WebSocketMessageType.Text : WebSocketMessageType.Binary, segment.Fin, cancellationToken);
        }
    }

    /// <summary>Copies a read stream (download) to a channel, then closes the channel (normal end); interrupted if the core closes the
    /// channel.</summary>
    public static async Task PomperAsync(Stream source, CanalFlux canal, CancellationToken cancellationToken)
    {
        using var arret = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, canal.Fermeture);
        try
        {
            var tampon = new byte[CanalFlux.TailleSegment];
            int lu;
            while ((lu = await source.ReadAsync(tampon.AsMemory(), arret.Token)) > 0)
                await canal.EnvoyerAsync(tampon.AsMemory(0, lu), false, false, arret.Token);
            await canal.FermerAsync("", CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
            await canal.FermerAsync(ex is OperationCanceledException ? "Téléchargement interrompu" : ex.Message, CancellationToken.None);
        }
    }
}
