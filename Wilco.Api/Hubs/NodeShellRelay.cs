using Wilco.Contrats;
using Wilco.Api.Services.Connexion;
using System.Globalization;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Text;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Services.Consoles;
using Wilco.Connecteur.Ssh;
using static Entities.Localization.Text;

namespace Wilco.Api.Hubs;

/// <summary>
///     WebSocket relay of a node shell: the UI connects to it with the session opened by POST …/nodes/{node}/shell,
///     the API opens Proxmox's vncwebsocket (datacenter token and TLS, single-use termproxy ticket passed through the veto),
///     authenticates, then translates in both directions (<see cref="NodeShellProtocol" />). Closed with its reason at the maximum duration of a
///     console, as soon as a rights recheck fails ("Node maintenance" on the datacenter), or if an input exceeds
///     "Node shell: input size". The closing is audited under the number of the opening.
/// </summary>
internal static class NodeShellRelay
{
    public const string Path = "/api/node-shell/ws/{sessionId}";

    /// <summary>Terminal keep-alive, like the Proxmox UI (xterm.js): a "2" every 30 s.</summary>
    private static readonly TimeSpan _PingInterval = TimeSpan.FromSeconds(30);

    public static void MapNodeShellRelay(this WebApplication app) =>
        app.Map(Path, HandleAsync).RequireRelayAuthorization(UserRoles.NodeShell);

    private static async Task HandleAsync(HttpContext http, string sessionId, INodeShellService shells, IInventoryService inventory,
        IProxmoxClientFactory clients, ICurrentUserAccessor users, IAccessResolver access, IAuditService audit,
        ISettingsService settings, TimeProvider time, ILoggerFactory loggers, IExternalPresence presence, IArmingService arming)
    {
        var logger = loggers.CreateLogger(typeof(NodeShellRelay));
        if (!http.WebSockets.IsWebSocketRequest)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var user = users.Current;
        if (await shells.TakeAsync(sessionId, user.Id) is not { } session)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        // Everything that follows taking the session is under this try: an exception or a cancellation (datacenter not found, browser
        // gone) closes the SSH terminal and gives back its slot.
        try
        {
            var datacenter = await inventory.GetDatacenterAsync(session.DatacenterId, http.RequestAborted);
            var opened = time.GetUtcNow();
            Task CloseAuditAsync(string? reason, bool success) => audit.LogAsync(user, AuditActions.NodeShell, AuditEntityTypes.Node, session.Node, new AuditContext
            {
                EntityName = session.Node, Datacenter = datacenter, Success = success, Duration = time.GetUtcNow() - opened,
                OperationNumber = session.OperationNumber,
                Detail = AuditDetail.Of(nameof(Messages.NodeShell_Audit_Closed), session.Node, (object?)reason ?? AuditDetail.Of(nameof(Messages.NodeShell_EndOfSession)))
            });

            var inputs = http.Items[WilcoClaimsTransformation.AccessInputsItem] as AccessInputs;
            var maxMessage = (int)Math.Clamp(settings.GetInteger(SecuritySettings.ShellMessageKilobytes) * 1024, 1024, int.MaxValue / 4);
            Task<string?> WatchAsync(CancellationToken token) => ConsoleWatchdog.WatchAsync(t => CheckAsync(inputs, session.DatacenterId, access, inventory, logger, t, presence,
                dc => arming.IsArmed(user.ArmingId, dc)),
                TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(SecuritySettings.ConsoleMaxSessionMinutes))),
                TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(SecuritySettings.ConsoleRightsCheckSeconds))), time, token);

            // Shell through the maintenance key: the SSH pseudo-terminal opened by the connector, relayed as is; neither keystrokes nor output
            // are written to a log.
            if (session.Terminal is { } terminal)
            {
                using var browser = await http.WebSockets.AcceptWebSocketAsync();
                logger.LogInformation("Shell ouvert (ssh) : {Node} sur {Datacenter} par {User}", session.Node, datacenter.Name, user.Email);
                var idleMinutes = Math.Max(1, settings.GetInteger(SecuritySettings.ShellIdleMinutes));
                var (sshReason, sshSuccess) = await RunPtyAsync(browser, terminal, maxMessage, TimeSpan.FromMinutes(idleMinutes),
                    F(Messages.NodeShell_Idle, idleMinutes), WatchAsync, time, http.RequestAborted);
                logger.LogInformation("Shell fermé (ssh) : {Node} sur {Datacenter} par {User} ({Reason})", session.Node, datacenter.Name, user.Email,
                    sshReason ?? "fin de session");
                await CloseAuditAsync(sshReason, sshSuccess);
                return;
            }

            WebSocket upstream;
            try
            {
                // The zone's connector opens the socket to the same entry node as the requests (and so as the termproxy).
                upstream = await clients.OpenSessionSocketAsync(datacenter, user, NatureFlux.Shell, TerminalTarget(session), http.RequestAborted);
            }
            catch (Exception ex) when (ex is WebSocketException or HttpRequestException or AuthenticationException or InvalidOperationException)
            {
                logger.LogWarning("Shell de {Node} sur {Datacenter} : connexion Proxmox impossible ({Message})", session.Node, datacenter.Name, ex.Message);
                await CloseAuditAsync(F(Messages.NodeShell_ConnectFailed, session.Node, ex.Message), false);
                http.Response.StatusCode = StatusCodes.Status502BadGateway;
                return;
            }

            using (upstream)
            {
                using var downstream = await http.WebSockets.AcceptWebSocketAsync();
                logger.LogInformation("Shell ouvert : {Node} sur {Datacenter} par {User}", session.Node, datacenter.Name, user.Email);
                var (reason, success) = await RunAsync(downstream, upstream, session.ProxmoxUser, session.Ticket,
                    F(Messages.NodeShell_AuthRefused, session.Node), Messages.NodeShell_RightsRevoked, new NodeShellStartDetector(), maxMessage,
                    WatchAsync, time, http.RequestAborted);
                logger.LogInformation("Shell fermé : {Node} sur {Datacenter} par {User} ({Reason})", session.Node, datacenter.Name, user.Email,
                    reason ?? "fin de session");
                // Refusal from Proxmox (authentication): failure in the log; a normal end or the browser leaving: success.
                await CloseAuditAsync(reason, success);
            }
        }
        finally
        {
            await shells.ReleaseAsync(session);
        }
    }

    /// <summary>
    ///     Session: authentication with Proxmox, then terminal output to the browser, inputs and size to Proxmox, keep-alive.
    ///     Returns the reason for closing (null when one of the two sides closed by itself) and whether the session held:
    ///     false when Proxmox refuses the authentication; the browser leaving is not a refusal. Its login screen (account other than
    ///     root@pam) is a shell like any other: one logs in there. Also the relay of the terminal of a VM or a container
    ///     (<c>Hubs/ConsoleRelay</c>): <c>rightsRevokedText</c> replaces the console's text when the recheck removes the right (null:
    ///     the console's one), and <c>start</c> is waiting for a prompt for a node shell, already decided
    ///     (<see cref="NodeShellStartDetector.Started" />) for a guest.
    /// </summary>
    internal static async Task<(string? Reason, bool Success)> RunAsync(WebSocket browser, WebSocket proxmox, string proxmoxUser, string ticket,
        string authRefusedText, string? rightsRevokedText, NodeShellStartDetector start, int maxMessage, Func<CancellationToken, Task<string?>> watch,
        TimeProvider time, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Reads and sends to the browser: stopped only after the close frame (cancelled, they would cut it dead, without the reason).
        using var receiving = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var gate = new SemaphoreSlim(1, 1);
        async Task ToProxmoxAsync(string text)
        {
            await gate.WaitAsync(stop.Token);
            try
            {
                await proxmox.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Binary, true, stop.Token);
            }
            finally
            {
                gate.Release();
            }
        }

        string? reason = null;
        var success = true;
        var ended = false;
        var buffer = new byte[16 * 1024];
        using var held = new MemoryStream();
        try
        {
            await ToProxmoxAsync(TermProxyProtocol.Auth(proxmoxUser, ticket));
            var first = await proxmox.ReceiveAsync(buffer.AsMemory(), stop.Token);
            var skip = first.MessageType == WebSocketMessageType.Close ? -1 : NodeShellProtocol.AuthenticatedSkip(buffer.AsSpan(0, first.Count));
            if (skip < 0)
                (reason, success) = (authRefusedText, false);
            else if (first.Count > skip)
            {
                // Start held until a recognized prompt (shell or login screen), then shown.
                held.Write(buffer, skip, first.Count - skip);
                start.Feed(buffer.AsSpan(skip, first.Count - skip));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Browser gone during authentication: an abandonment, not a refusal from Proxmox.
            ended = true;
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException)
        {
            (reason, success) = (authRefusedText, false);
        }

        if (ended)
        {
            await receiving.CancelAsync();
        }
        else if (reason is null)
        {
            var output = OutputAsync(proxmox, browser, buffer, start, held, stop.Token, receiving.Token);
            var input = InputAsync(browser, async text =>
            {
                start.Typed();
                await ToProxmoxAsync(text);
            }, maxMessage, receiving.Token);
            var ping = PingAsync(ToProxmoxAsync, time, stop.Token);
            var watchdog = watch(stop.Token);
            var done = await Task.WhenAny(output, input, watchdog);
            reason = done == watchdog ? await watchdog : done == input ? await Quietly(input)
                : proxmox.CloseStatusDescription == WebSocketRelay.SignatureEndedReason ? WebSocketRelay.SignatureEndedReason : null;
            await stop.CancelAsync();
            await Quietly(output);
            await Quietly(ping);
            await Quietly(watchdog);
            if (reason == Messages.N3_Console_RightsRevoked && rightsRevokedText is not null)
                reason = rightsRevokedText;
            await CloseAsync(browser, reason);
            await receiving.CancelAsync();
            await Quietly(input);
        }
        else
        {
            await CloseAsync(browser, reason);
            await receiving.CancelAsync();
        }

        await CloseAsync(proxmox, null);
        return (reason, success);
    }

    /// <summary>
    ///     Session through the maintenance key: pseudo-terminal output to the browser, keystrokes and size to it
    ///     (<see cref="NodeShellProtocol.ToPty" />), closed after <paramref name="idle" /> without input, on the rights recheck or at
    ///     the maximum duration (<paramref name="watch" />), or if an input exceeds <paramref name="maxMessage" />. Returns the reason (null: normal
    ///     end, shell finished or browser gone); an opened session has always held (success).
    /// </summary>
    internal static async Task<(string? Reason, bool Success)> RunPtyAsync(WebSocket browser, INodePty pty, int maxMessage, TimeSpan idle, string idleText,
        Func<CancellationToken, Task<string?>> watch, TimeProvider time, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var receiving = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var lastInput = time.GetUtcNow().Ticks;

        async Task OutputAsync()
        {
            var buffer = new byte[16 * 1024];
            while (true)
            {
                var count = await pty.ReadAsync(buffer.AsMemory(), stop.Token);
                if (count == 0 || browser.State != WebSocketState.Open)
                    return;
                await browser.SendAsync(buffer.AsMemory(0, count), WebSocketMessageType.Binary, true, receiving.Token);
            }
        }

        async Task<string?> IdleAsync()
        {
            var step = TimeSpan.FromTicks(Math.Max(TimeSpan.TicksPerSecond, Math.Min(idle.Ticks, _PingInterval.Ticks)));
            while (true)
            {
                await Task.Delay(step, time, stop.Token);
                if (time.GetUtcNow().Ticks - Interlocked.Read(ref lastInput) >= idle.Ticks)
                    return idleText;
            }
        }

        var output = OutputAsync();
        var input = InputAsync(browser, async text =>
        {
            if (NodeShellProtocol.ToPty(text) is not { } message)
                return;
            Interlocked.Exchange(ref lastInput, time.GetUtcNow().Ticks);
            if (message.Input is { } keys)
                await pty.WriteAsync(Encoding.UTF8.GetBytes(keys), stop.Token);
            else
                pty.Resize(message.Columns, message.Rows);
        }, maxMessage, receiving.Token, translate: false);
        var quiet = IdleAsync();
        var watchdog = watch(stop.Token);
        var done = await Task.WhenAny(output, input, quiet, watchdog);
        var reason = done == watchdog ? await watchdog : done == quiet ? await Quietly(quiet) : done == input ? await Quietly(input) : null;
        await stop.CancelAsync();
        await Quietly(output);
        await Quietly(quiet);
        await Quietly(watchdog);
        if (reason == Messages.N3_Console_RightsRevoked)
            reason = Messages.NodeShell_RightsRevoked;
        await CloseAsync(browser, reason);
        await receiving.CancelAsync();
        await Quietly(input);
        return (reason, true);
    }

    /// <summary>
    ///     Terminal output to the browser, as is, until Proxmox closes. The start is held (<paramref name="held" />)
    ///     until <paramref name="start" /> has decided, then sent: shell or Proxmox login screen (one logs in there).
    /// </summary>
    private static async Task OutputAsync(WebSocket proxmox, WebSocket browser, byte[] buffer, NodeShellStartDetector start, MemoryStream held,
        CancellationToken read, CancellationToken send)
    {
        // Closed by Proxmox before any prompt (an error message, then the end): what was received is shown anyway.
        while (start.State == NodeShellStart.Pending && proxmox.State == WebSocketState.Open)
        {
            var result = await proxmox.ReceiveAsync(buffer.AsMemory(), read);
            if (result.MessageType == WebSocketMessageType.Close)
                break;
            held.Write(buffer, 0, result.Count);
            start.Feed(buffer.AsSpan(0, result.Count));
        }

        if (held.Length > 0 && browser.State == WebSocketState.Open)
            await browser.SendAsync(held.GetBuffer().AsMemory(0, (int)held.Length), WebSocketMessageType.Binary, true, send);

        while (proxmox.State == WebSocketState.Open)
        {
            var result = await proxmox.ReceiveAsync(buffer.AsMemory(), read);
            if (result.MessageType == WebSocketMessageType.Close || browser.State != WebSocketState.Open)
                return;
            await browser.SendAsync(buffer.AsMemory(0, result.Count), WebSocketMessageType.Binary, result.EndOfMessage, send);
        }
    }

    /// <summary>
    ///     Messages from the browser until it closes, translated for termproxy. A message longer than <paramref name="maxBytes" /> is not
    ///     kept: the session closes, with its reason (returned).
    /// </summary>
    private static async Task<string?> InputAsync(WebSocket browser, Func<string, Task> send, int maxBytes, CancellationToken ct, bool translate = true)
    {
        var buffer = new byte[8 * 1024];
        using var message = new MemoryStream();
        while (browser.State == WebSocketState.Open)
        {
            var result = await browser.ReceiveAsync(buffer.AsMemory(), ct);
            if (result.MessageType == WebSocketMessageType.Close)
                return null;
            if (message.Length + result.Count > maxBytes)
                return Messages.NodeShell_MessageTooLong;
            // Bytes kept until the end of the message: a character split between two frames stays whole.
            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage)
                continue;
            var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            if (!translate)
                await send(text);
            else if (NodeShellProtocol.ToTermProxy(text) is { } translated)
                await send(translated);
            message.SetLength(0);
        }

        return null;
    }

    private static async Task PingAsync(Func<string, Task> send, TimeProvider time, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(_PingInterval, time, ct);
            await send(TermProxyProtocol.Ping);
        }
    }

    /// <summary>
    ///     Recheck of an open shell: active account, "Node maintenance" function still granted on this datacenter, datacenter
    ///     still registered, arming still in progress (root shell: closed with "armement terminé" as soon as it expires or is removed).
    /// </summary>
    internal static async Task<ConsoleCheck?> CheckAsync(AccessInputs? inputs, string datacenterId, IAccessResolver access, IInventoryService inventory,
        ILogger logger, CancellationToken ct, IExternalPresence? presence = null, Func<DatacenterRecord, bool>? armed = null)
    {
        try
        {
            // Person that their source (directory, OpenID) no longer finds: treated as a disabled account, the already open shell closes.
            if (inputs is not null && presence is not null && !await presence.StillPresentAsync(inputs.PrincipalId, ct))
                return new ConsoleCheck(false, false, true);
            var exists = true;
            var stillArmed = true;
            try
            {
                var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
                stillArmed = armed?.Invoke(datacenter) ?? true;
            }
            catch (ApiException)
            {
                exists = false;
            }

            if (inputs is null)
                return new ConsoleCheck(true, true, exists, stillArmed);
            var rights = await access.ResolveAsync(inputs, ct);
            return new ConsoleCheck(rights.Active, CanOpen(rights.Grants, datacenterId), exists, stillArmed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Database temporarily unreachable: the shell goes on, the next recheck will decide.
            logger.LogWarning(ex, "Shell : revérification des droits impossible");
            return null;
        }
    }

    /// <summary>Does the right to open the shell still hold? The "Node maintenance" function on this datacenter, as at opening.</summary>
    internal static bool CanOpen(IReadOnlyCollection<AccessGrant> grants, string datacenterId) =>
        AccessRules.Allows(grants, Capabilities.NodesMaintenance, ScopeType.Datacenter, datacenterId, datacenterId);

    /// <summary>nodes/{noeud}/vncwebsocket?port=…&amp;vncticket=…: the termproxy session, relative to the entry node's API.</summary>
    internal static string TerminalTarget(NodeShellSession session) =>
        $"nodes/{session.Node}/vncwebsocket?port={session.Port.ToString(CultureInfo.InvariantCulture)}&vncticket={Uri.EscapeDataString(session.Ticket)}";

    private static async Task CloseAsync(WebSocket socket, string? reason)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
            return;
        try
        {
            using var timeout = new CancellationTokenSource(TermProxySession.CloseTimeout);
            await socket.CloseOutputAsync(reason is null ? WebSocketCloseStatus.NormalClosure : WebSocketCloseStatus.PolicyViolation, WebSocketRelay.Fit(reason),
                timeout.Token);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException)
        {
            // Already closed on the other side.
        }
    }

    private static async Task Quietly(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException)
        {
            // Fin de session.
        }
    }

    private static async Task<string?> Quietly(Task<string?> task)
    {
        try
        {
            return await task;
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException)
        {
            return null;
        }
    }
}
