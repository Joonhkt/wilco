using System.Net.WebSockets;
using Entities.Services;

namespace Wilco.Connecteur.Flux;

/// <summary>Screen or terminal opened under a signature: at its end, the session to Proxmox is cut and the other side receives the reason.</summary>
internal sealed class SocketSigne : WebSocket
{
    private readonly WebSocket _Session;
    private readonly ITimer _Minuterie;
    private volatile bool _Echue;
    private volatile bool _FinVue;

    public SocketSigne(WebSocket session, DateTimeOffset fin, TimeProvider temps)
    {
        _Session = session;
        var reste = fin - temps.GetUtcNow();
        _Minuterie = temps.CreateTimer(_ => Couper(), null, reste > TimeSpan.Zero ? reste : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    // Open until the end has been read: the reader gets its reason.
    // The session is read first: the end is written before the session is cut.
    public override WebSocketState State
    {
        get
        {
            var session = _Session.State;
            return _FinVue ? WebSocketState.Closed : _Echue ? WebSocketState.Open : session;
        }
    }

    public override WebSocketCloseStatus? CloseStatus => _FinVue ? WebSocketCloseStatus.PolicyViolation : _Session.CloseStatus;
    public override string? CloseStatusDescription => _FinVue ? WebSocketRelay.SignatureEndedReason : _Session.CloseStatusDescription;
    public override string? SubProtocol => _Session.SubProtocol;

    public override async ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (!_Echue)
        {
            try
            {
                var recu = await _Session.ReceiveAsync(buffer, cancellationToken);
                if (!_Echue)
                    return recu;
            }
            catch (Exception ex) when (_Echue && ex is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException)
            {
                // Cut by the end of the signature.
            }
        }

        _FinVue = true;
        return new ValueWebSocketReceiveResult(0, WebSocketMessageType.Close, true);
    }

    public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
    {
        var recu = await ReceiveAsync((Memory<byte>)buffer, cancellationToken);
        return new WebSocketReceiveResult(recu.Count, recu.MessageType, recu.EndOfMessage, CloseStatus, CloseStatusDescription);
    }

    public override ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) =>
        _Echue ? throw new WebSocketException(WebSocketError.InvalidState) : _Session.SendAsync(buffer, messageType, endOfMessage, cancellationToken);

    public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) =>
        SendAsync((ReadOnlyMemory<byte>)buffer, messageType, endOfMessage, cancellationToken).AsTask();

    public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) =>
        _Echue ? Task.CompletedTask : _Session.CloseAsync(closeStatus, statusDescription, cancellationToken);

    public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) =>
        _Echue ? Task.CompletedTask : _Session.CloseOutputAsync(closeStatus, statusDescription, cancellationToken);

    public override void Abort() => _Session.Abort();

    public override void Dispose()
    {
        _Minuterie.Dispose();
        _Session.Dispose();
    }

    private void Couper()
    {
        _Echue = true;
        _Session.Abort();
    }
}
