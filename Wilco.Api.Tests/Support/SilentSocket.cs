using System.Net.WebSockets;

namespace Wilco.Api.Tests.Support;

/// <summary>Session that says nothing; aborted, it wakes its reader up.</summary>
internal sealed class SilentSocket : WebSocket
{
    private readonly TaskCompletionSource _Aborted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WebSocketState _State = WebSocketState.Open;

    public override WebSocketCloseStatus? CloseStatus => null;
    public override string? CloseStatusDescription => null;
    public override WebSocketState State => _State;
    public override string? SubProtocol => null;

    public override void Abort()
    {
        _State = WebSocketState.Aborted;
        _Aborted.TrySetResult();
    }

    public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;

    public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;

    public override void Dispose()
    {
    }

    public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
    {
        await _Aborted.Task.WaitAsync(cancellationToken);
        throw new WebSocketException("coupé");
    }

    public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
