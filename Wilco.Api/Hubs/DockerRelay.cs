using Wilco.Connecteur.Ssh;
using Wilco.Api.Services.Connexion;
using System.Buffers;
using System.Globalization;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using Entities.Constants;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Renci.SshNet.Common;

namespace Wilco.Api.Hubs;

/// <summary>
///     WebSocket of the live logs and of the Docker terminal: the UI connects to it with the session opened by POST …/docker/…/logs or
///     …/terminal (rights checked, terminal audited). To the browser: the output, as UTF-8 bytes (binary frames: a character split between two reads stays readable); from the browser: "i" followed by the keystrokes,
///     "r" followed by "columns x rows" on resize. Closed with a message at the maximum console duration, as soon as a
///     rights recheck fails (like the console), if the host refuses, if
///     the SSH connection drops, or if a message from the browser exceeds "Docker: input size".
/// </summary>
internal static class DockerRelay
{
    public const string Path = "/api/docker/ws/{sessionId}";

    public static void MapDockerRelay(this WebApplication app) =>
        app.Map(Path, HandleAsync).RequireRelayAuthorization(UserRoles.DockerSession);

    private static async Task HandleAsync(HttpContext http, string sessionId, IDockerService docker, ICurrentUserAccessor users, ISettingsService settings,
        IAccessResolver access, IInventoryService inventory, TimeProvider time, ILoggerFactory loggers, IExternalPresence presence)
    {
        var logger = loggers.CreateLogger(typeof(DockerRelay));
        if (!http.WebSockets.IsWebSocketRequest || docker is not DockerService service)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var user = users.Current;
        if (service.TakeSession(sessionId, user.Id) is not { } session)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        using var socket = await http.WebSockets.AcceptWebSocketAsync();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        // WebSocket reads and sends: stopped only after the close frame (cancelled, they would cut it dead, without the reason).
        using var receiving = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        var max = TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(SecuritySettings.ConsoleMaxSessionMinutes)));
        stop.CancelAfter(max);
        var maxMessage = (int)Math.Clamp(settings.GetInteger(DockerSettings.MessageKilobytes) * 1024, 1024, int.MaxValue / 4);
        var refused = new StrongBox<string?>();
        var gate = new SemaphoreSlim(1, 1);
        async Task SendAsync(ReadOnlyMemory<byte> data)
        {
            await gate.WaitAsync(stop.Token);
            try
            {
                await socket.SendAsync(data, WebSocketMessageType.Binary, true, receiving.Token);
            }
            finally
            {
                gate.Release();
            }
        }

        string? reason = null;
        var listen = new StrongBox<Task>(Task.CompletedTask);
        logger.LogInformation("Docker {Verb} ouvert : {Target} sur {Vm} par {User}", session.Command.Verb, session.Command.Name, session.VmName, user.Email);

        // Rights rechecked as for the console (function that opened the session on this VM, active account, registered datacenter): a removal
        // closes the terminal or the logs at the next recheck, with its reason.
        var inputs = http.Items[WilcoClaimsTransformation.AccessInputsItem] as AccessInputs;
        using var watch = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var watchdog = ConsoleWatchdog.WatchAsync(token => ConsoleRelay.CheckAsync(inputs, session.DatacenterId, session.VmId, access, inventory, logger, token, presence: presence,
                function: session.Function),
            max, TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(SecuritySettings.ConsoleRightsCheckSeconds))), time, watch.Token);
        var guard = GuardAsync();
        async Task GuardAsync()
        {
            if (await watchdog is { } revoked)
            {
                refused.Value ??= revoked;
                await stop.CancelAsync();
            }
        }

        try
        {
            if (session.Command.Verb == DockerVerb.Terminal)
                reason = await TerminalAsync(service, session, socket, SendAsync, stop, maxMessage, refused, listen, receiving.Token);
            else
            {
                listen.Value = ListenAsync(socket, _ => Task.CompletedTask, stop, maxMessage, refused, receiving.Token);
                reason = await service.StreamLogsAsync(session, lines => SendAsync(Encoding.UTF8.GetBytes(string.Join("\r\n", lines) + "\r\n")), stop.Token);
            }

            reason ??= refused.Value;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            reason = refused.Value ?? (http.RequestAborted.IsCancellationRequested || socket.State != WebSocketState.Open
                ? null
                : ConsoleSessionRules.CloseReason(max, max, null));
        }
        catch (Exception ex) when (ex is ApiException or WebSocketException)
        {
            reason = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SshException or NodeShellUnreachableException)
        {
            // SSH connection dropped after opening: the browser sees it, the session closes cleanly.
            logger.LogWarning("Docker {Verb} : connexion perdue avec {Vm} ({Message})", session.Command.Verb, session.VmName, ex.Message);
            reason = Messages.Docker_SessionLost;
        }

        // Output stopped, close frame (with the reason) sent, and only then the browser read stopped.
        await stop.CancelAsync();
        await guard;
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try
            {
                await socket.CloseOutputAsync(reason is null ? WebSocketCloseStatus.NormalClosure : WebSocketCloseStatus.PolicyViolation,
                    Fit(reason), http.RequestAborted);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException)
            {
                // Browser already gone.
            }
        }

        await receiving.CancelAsync();
        await Quietly(listen.Value!);

        logger.LogInformation("Docker {Verb} fermé : {Target} sur {Vm} par {User} ({Reason})", session.Command.Verb, session.Command.Name, session.VmName, user.Email,
            reason ?? "fin");
    }

    /// <summary>Terminal: pseudo-terminal output to the browser, keystrokes and size to the pseudo-terminal; over when either one closes.</summary>
    private static async Task<string?> TerminalAsync(DockerService service, DockerSession session, WebSocket socket, Func<ReadOnlyMemory<byte>, Task> send,
        CancellationTokenSource stop, int maxMessage, StrongBox<string?> refused, StrongBox<Task> listen, CancellationToken receive)
    {
        await using var terminal = await service.OpenTerminalAsync(session, 120, 32, stop.Token);
        listen.Value = ListenAsync(socket, async message =>
        {
            if (message.StartsWith('i'))
                await terminal.WriteAsync(Encoding.UTF8.GetBytes(message[1..]), stop.Token);
            else if (message.StartsWith('r') && message[1..].Split('x') is [var c, var r]
                                             && int.TryParse(c, NumberStyles.None, CultureInfo.InvariantCulture, out var columns)
                                             && int.TryParse(r, NumberStyles.None, CultureInfo.InvariantCulture, out var rows))
                terminal.Resize(columns, rows);
        }, stop, maxMessage, refused, receive);

        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var read = await terminal.ReadAsync(buffer.AsMemory(), stop.Token);
                if (read == 0)
                    break;
                await send(buffer.AsMemory(0, read));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            await stop.CancelAsync();
        }

        return null;
    }

    /// <summary>
    ///     Text messages from the browser until it closes; closing stops the session. A message longer than
    ///     <paramref name="maxBytes" /> (never finished, or a huge paste) is not kept: the session closes with its reason.
    /// </summary>
    private static async Task ListenAsync(WebSocket socket, Func<string, Task> onMessage, CancellationTokenSource stop, int maxBytes, StrongBox<string?> refused,
        CancellationToken receive)
    {
        var buffer = new byte[8 * 1024];
        using var message = new MemoryStream();
        try
        {
            while (!stop.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                var result = await socket.ReceiveAsync(buffer.AsMemory(), receive);
                if (result.MessageType == WebSocketMessageType.Close || stop.IsCancellationRequested)
                    break;
                if (message.Length + result.Count > maxBytes)
                {
                    refused.Value = Messages.Docker_MessageTooLong;
                    break;
                }

                // Bytes kept until the end of the message: a character split between two frames stays whole.
                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                    continue;
                await onMessage(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length));
                message.SetLength(0);
            }
        }
        finally
        {
            await stop.CancelAsync();
        }
    }

    /// <summary>Close reason under the protocol limit (123 UTF-8 bytes).</summary>
    internal static string? Fit(string? reason) => WebSocketRelay.Fit(reason);

    private static async Task Quietly(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException or SshException)
        {
            // Fin de session.
        }
    }
}
