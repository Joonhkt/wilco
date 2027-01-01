using System.Net.WebSockets;
using Wilco.Contrats;

namespace Wilco.Connecteur.Tunnel;

/// <summary>
///     Frames of the tunnel over a binary WebSocket (core ↔ connector): one frame per message, bounded size, serialized sends. A malformed
///     or oversized frame closes the link (the peer is no longer reliable). Shared by the core and the connector host.
/// </summary>
public sealed class LienTrames(WebSocket socket, int tailleMax = Trame.TailleMaxDefaut) : IAsyncDisposable
{
    private readonly SemaphoreSlim _Envoi = new(1, 1);
    private int _TailleMax = tailleMax;

    /// <summary>Maximum size of a frame on this link (header included).</summary>
    public int TailleMax => Volatile.Read(ref _TailleMax);

    /// <summary>Size agreed with the peer after opening (size announced in the <see cref="Bonjour" />).</summary>
    public void Convenir(int taille)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(taille, 1024);
        Volatile.Write(ref _TailleMax, taille);
    }

    /// <summary>True as long as the WebSocket is open.</summary>
    public bool Ouvert => socket.State == WebSocketState.Open;

    /// <summary>Sends a frame (one at a time).</summary>
    public async Task EnvoyerAsync(Trame trame, CancellationToken ct)
    {
        var octets = CodecTrames.Ecrire(trame, TailleMax);
        await _Envoi.WaitAsync(ct);
        try
        {
            await socket.SendAsync(octets, WebSocketMessageType.Binary, endOfMessage: true, ct);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw Silence(ex);
        }
        finally
        {
            _Envoi.Release();
        }
    }

    /// <summary>Next frame; null when the peer closes. Invalid frame: link closed, <see cref="InvalidDataException" />.</summary>
    public async Task<Trame?> RecevoirAsync(CancellationToken ct)
    {
        var tampon = new byte[Math.Min(TailleMax, 64 * 1024)];
        using var message = new MemoryStream();
        while (true)
        {
            WebSocketReceiveResult recu;
            try
            {
                recu = await socket.ReceiveAsync(tampon, ct);
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                throw Silence(ex);
            }

            if (recu.MessageType == WebSocketMessageType.Close)
                return null;
            if (recu.MessageType != WebSocketMessageType.Binary || message.Length + recu.Count > TailleMax)
                return await Rejeter("Trame refusée (type ou taille).", ct);
            message.Write(tampon, 0, recu.Count);
            if (recu.EndOfMessage)
                break;
        }

        return CodecTrames.Lire(message.GetBuffer().AsSpan(0, (int)message.Length), TailleMax) ?? await Rejeter("Trame mal formée.", ct);
    }

    /// <summary>Cleanly closes the link with a message (readable by the peer).</summary>
    public async Task FermerAsync(WebSocketCloseStatus statut, string message, CancellationToken ct)
    {
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try
            {
                await socket.CloseOutputAsync(statut, message, ct);
            }
            catch (WebSocketException)
            {
                // Peer already gone.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await FermerAsync(WebSocketCloseStatus.NormalClosure, "Fin", CancellationToken.None);
        socket.Dispose();
        _Envoi.Dispose();
    }

    // Peer silent beyond the ping timeout: .NET aborts the socket and says "canceled", as if the caller had stopped. It is a cut.
    private static WebSocketException Silence(OperationCanceledException cause) =>
        new(WebSocketError.ConnectionClosedPrematurely, "Liaison coupée : plus de réponse de l'autre côté", cause);

    private async Task<Trame?> Rejeter(string raison, CancellationToken ct)
    {
        await FermerAsync(WebSocketCloseStatus.InvalidPayloadData, raison, ct);
        throw new InvalidDataException(raison);
    }
}
