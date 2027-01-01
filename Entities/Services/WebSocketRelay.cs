using System.Buffers;
using System.Net.WebSockets;
using System.Text;

namespace Entities.Services;

/// <summary>
///     Relay between two WebSockets (VNC console: browser ↔ UI ↔ API ↔ Proxmox). Each message is copied as is
///     (type, end of message), both ways; closing one side closes the other.
/// </summary>
public static class WebSocketRelay
{
    private const int BufferSize = 64 * 1024;

    /// <summary>Maximum length (UTF-8 bytes) of the reason of a WebSocket close frame.</summary>
    internal const int MaxCloseDescriptionBytes = 123;

    /// <param name="left">Client side (browser, UI).</param>
    /// <param name="right">Server side (API, Proxmox).</param>
    /// <param name="ct">End of the request.</param>
    /// <param name="stop">
    ///     Stop requested by the caller (maximum duration reached, rights withdrawn): the message obtained closes <paramref name="left" /> with
    ///     "policy violation" (it shows on the browser side) and <paramref name="right" /> normally. Null: no stop.
    /// </param>
    public static async Task RunAsync(WebSocket left, WebSocket right, CancellationToken ct, Task<string?>? stop = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var toRight = PumpAsync(left, right, linked.Token);
        var toLeft = PumpAsync(right, left, linked.Token);
        // The first direction that stops (close, error) stops the other.
        var pumps = Task.WhenAny(toRight, toLeft);
        if (stop is not null && await Task.WhenAny(pumps, stop) == stop && await stop is { } reason)
        {
            // Close frames sent before cancelling the pending reads (a cancelled read cuts the WebSocket off abruptly).
            await CloseAsync(left, WebSocketCloseStatus.PolicyViolation, reason);
            await CloseAsync(right, WebSocketCloseStatus.NormalClosure, null);
        }
        else
            await pumps;

        await linked.CancelAsync();
        await Task.WhenAll(Quietly(toRight), Quietly(toLeft));
    }

    /// <summary>Reason sent when one side drops: a code, never a text (the screen translates it, <see cref="ReasonText" />).</summary>
    public const string InterruptedReason = "interrupted";

    /// <summary>Reason sent when the passkey signature that opened the screen or the terminal ends: a code too.</summary>
    public const string SignatureEndedReason = "signature-ended";

    /// <summary>Text, in the person's language, of a close reason received from the relay; another reason (maximum duration, rights withdrawn) is kept as is.</summary>
    public static string ReasonText(string? reason) => reason switch
    {
        InterruptedReason => Localization.Text.T("Connexion interrompue"),
        SignatureEndedReason => Localization.Text.T("Durée signée écoulée : rouvrez pour signer à nouveau"),
        _ => reason ?? ""
    };

    /// <summary>Close reason brought back to the protocol limit (123 UTF-8 bytes), without cutting a character.</summary>
    public static string? Fit(string? description)
    {
        if (description is null || Encoding.UTF8.GetByteCount(description) <= MaxCloseDescriptionBytes)
            return description;
        // "…" counts as 3 bytes.
        var length = description.Length;
        while (length > 0 && Encoding.UTF8.GetByteCount(description.AsSpan(0, length)) > MaxCloseDescriptionBytes - 3)
            length--;
        if (length > 0 && char.IsHighSurrogate(description[length - 1]))
            length--;
        return string.Concat(description.AsSpan(0, length), "…");
    }

    private static async Task PumpAsync(WebSocket source, WebSocket target, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            while (!ct.IsCancellationRequested && source.State == WebSocketState.Open)
            {
                var result = await source.ReceiveAsync(buffer.AsMemory(), ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await CloseAsync(target, source.CloseStatus ?? WebSocketCloseStatus.NormalClosure, source.CloseStatusDescription);
                    return;
                }

                if (target.State != WebSocketState.Open)
                    return;
                await target.SendAsync(buffer.AsMemory(0, result.Count), result.MessageType, result.EndOfMessage, ct);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException)
        {
            // A code, not a text: the screen itself says, in the person's language, that the connection is lost.
            await CloseAsync(target, WebSocketCloseStatus.EndpointUnavailable, InterruptedReason);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task CloseAsync(WebSocket socket, WebSocketCloseStatus status, string? description)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
            return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await socket.CloseOutputAsync(status, Fit(description), timeout.Token);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or InvalidOperationException)
        {
            // Already cut off on the other side (or close already in progress): nothing to do.
        }
    }

    private static async Task Quietly(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException)
        {
            // End of the relay.
        }
    }
}
