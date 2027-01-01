using Wilco.Contrats;
using Wilco.Api.Services.Connexion;
using System.Globalization;
using System.Net.WebSockets;
using System.Security.Authentication;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Hubs;

/// <summary>
///     WebSocket relay of the VNC console: the interface connects to it with the session opened by POST .../console, the API opens the
///     Proxmox vncwebsocket (token and TLS of the datacenter) and copies the stream both ways. Once open, the console is
///     closed with a message at its maximum duration, or as soon as a re-check of the rights ("securite.console.*" settings) fails.
///     Terminal session (termproxy of a guest): same path, but the stream is translated like that of the shell of a node
///     (<see cref="NodeShellRelay" />: "utilisateur:ticket" authentication, "i" + keystrokes, "r" + size).
/// </summary>
internal static class ConsoleRelay
{
    public const string Path = "/api/console/{sessionId}";

    /// <summary>Rights of the relay, taken as is by the relay of the interface.</summary>
    internal const string Roles = UserRoles.ConsoleRelay;

    public static void MapConsoleRelay(this WebApplication app) =>
        app.Map(Path, HandleAsync).RequireRelayAuthorization(Roles);

    private static async Task HandleAsync(HttpContext http, string sessionId, IConsoleSessionStore sessions, IInventoryService inventory,
        IProxmoxClientFactory clients, ICurrentUserAccessor users, IAccessResolver access,
        ISettingsService settings, TimeProvider time, ILoggerFactory loggers, IClientRegistry clientRegistry, IExternalPresence presence)
    {
        var logger = loggers.CreateLogger(typeof(ConsoleRelay));
        if (!http.WebSockets.IsWebSocketRequest)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var user = users.Current;
        // Single use, reserved to the user who opened it, short validity: an intercepted identifier is useless.
        if (sessions.Take(sessionId, user.Id) is not { } session)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var datacenter = await inventory.GetDatacenterAsync(session.DatacenterId, http.RequestAborted);
        WebSocket upstream;
        try
        {
            // Same number as the ticket: one opening, counted once in what was signed.
            OperationScope.Current = session.OperationNumber;
            // The zone connector opens the socket to the same entry node as the requests (hence as the vncproxy), with the TLS policy of the datacenter.
            upstream = await clients.OpenSessionSocketAsync(datacenter, user, session.Mode == ConsoleMode.Terminal ? NatureFlux.Terminal : NatureFlux.Vnc,
                SessionTarget(session), http.RequestAborted);
        }
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException or AuthenticationException or InvalidOperationException)
        {
            logger.LogWarning("Console de {Path} sur {Datacenter} : connexion Proxmox impossible ({Message})", session.GuestPath, datacenter.Name, ex.Message);
            http.Response.StatusCode = StatusCodes.Status502BadGateway;
            return;
        }

        using (upstream)
        {
            var protocol = http.WebSockets.WebSocketRequestedProtocols.Contains("binary") ? "binary" : null;
            using var downstream = await http.WebSockets.AcceptWebSocketAsync(protocol);
            logger.LogInformation("Console ouverte : {Path} sur {Datacenter} par {User}", session.GuestPath, datacenter.Name, user.Email);

            if (session.Mode == ConsoleMode.Terminal)
            {
                await RunTerminalAsync(http, downstream, upstream, session, datacenter.Name, user.Email, inventory, access, settings, time, logger, clientRegistry, presence);
                return;
            }

            // Rights recalculated with the inputs of this request (identity, roles and groups of the token): a removal made from the Permissions
            // page, or a disabled account, closes the console at the next re-check.
            var inputs = http.Items[WilcoClaimsTransformation.AccessInputsItem] as AccessInputs;
            using var watch = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
            var stop = ConsoleWatchdog.WatchAsync(
                token => CheckAsync(inputs, session.DatacenterId, ConsoleSessionRules.VmIdOf(session.GuestPath), access, inventory, logger, token, session.ClientCode, clientRegistry, presence),
                TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(SecuritySettings.ConsoleMaxSessionMinutes))),
                TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(SecuritySettings.ConsoleRightsCheckSeconds))), time, watch.Token);
            await WebSocketRelay.RunAsync(downstream, upstream, http.RequestAborted, stop);
            await watch.CancelAsync();
            var reason = await stop;
            logger.LogInformation("Console fermée : {Path} sur {Datacenter} par {User} ({Reason})", session.GuestPath, datacenter.Name, user.Email,
                reason ?? "fin de session");
        }
    }

    /// <summary>
    ///     Terminal of a VM or container: session translated like the shell of a node, without waiting for a prompt (a silent serial port displays nothing
    ///     before the first keystroke). Same closures as VNC: maximum duration, rights re-checked.
    /// </summary>
    private static async Task RunTerminalAsync(HttpContext http, WebSocket downstream, WebSocket upstream, ConsoleSession session, string datacenterName,
        string email, IInventoryService inventory, IAccessResolver access, ISettingsService settings, TimeProvider time, ILogger logger,
        IClientRegistry clientRegistry, IExternalPresence presence)
    {
        logger.LogInformation("Terminal ouvert : {Path} sur {Datacenter} par {User}", session.GuestPath, datacenterName, email);
        var inputs = http.Items[WilcoClaimsTransformation.AccessInputsItem] as AccessInputs;
        var vmId = ConsoleSessionRules.VmIdOf(session.GuestPath);
        var maxMessage = (int)Math.Clamp(settings.GetInteger(SecuritySettings.ShellMessageKilobytes) * 1024, 1024, int.MaxValue / 4);
        var (reason, _) = await NodeShellRelay.RunAsync(downstream, upstream, session.ProxmoxUser, session.Ticket,
            F(Messages.Console_Terminal_AuthRefused, vmId), null, NodeShellStartDetector.Started(), maxMessage,
            token => ConsoleWatchdog.WatchAsync(
                t => CheckAsync(inputs, session.DatacenterId, vmId, access, inventory, logger, t, session.ClientCode, clientRegistry, presence),
                TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(SecuritySettings.ConsoleMaxSessionMinutes))),
                TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(SecuritySettings.ConsoleRightsCheckSeconds))), time, token),
            time, http.RequestAborted);
        logger.LogInformation("Terminal fermé : {Path} sur {Datacenter} par {User} ({Reason})", session.GuestPath, datacenterName, email, reason ?? "fin de session");
    }

    /// <summary>
    ///     Re-check of an open console: active account, "VM console" function still given on this VM (its pool is read again:
    ///     a VM moved out of the operator's pool closes their console), datacenter still registered. Also serves the Docker logs (same function)
    ///     and the Docker terminal (<paramref name="function" />: "VM command", root in the guest). Console opened from the page of a client (<paramref name="clientCode" />): "VM access" on this client
    ///     and VM still in its pool.
    /// </summary>
    internal static async Task<ConsoleCheck?> CheckAsync(AccessInputs? inputs, string datacenterId, int vmId, IAccessResolver access,
        IInventoryService inventory, ILogger logger, CancellationToken ct, string? clientCode = null, IClientRegistry? clientRegistry = null,
        IExternalPresence? presence = null, string function = Capabilities.VmConsole)
    {
        try
        {
            // Person that their source (directory, OpenID) no longer finds: treated like a disabled account, the already open session closes.
            if (inputs is not null && presence is not null && !await presence.StillPresentAsync(inputs.PrincipalId, ct))
                return new ConsoleCheck(false, false, true);
            var exists = true;
            string? pool = null;
            try
            {
                await inventory.GetDatacenterAsync(datacenterId, ct);
            }
            catch (ApiException)
            {
                exists = false;
            }

            if (exists)
            {
                try
                {
                    pool = (await inventory.FindGuestAsync(datacenterId, vmId, ct)).Guest.Pool;
                }
                catch (ApiException ex)
                {
                    // VM unreadable for now (Proxmox unreachable…): the next recheck will decide.
                    logger.LogInformation("Console : pool de la VM {VmId} illisible ({Message})", vmId, ex.Message);
                    return null;
                }
            }

            if (inputs is null)
                return new ConsoleCheck(true, true, exists);
            var rights = await access.ResolveAsync(inputs, ct);
            if (clientCode is null || clientRegistry is null)
                return new ConsoleCheck(rights.Active, ConsoleSessionRules.CanOperate(rights.Grants, datacenterId, vmId, pool, function), exists);
            // Page removed or client deleted: no more console.
            var client = await clientRegistry.FindAsync(clientCode, ct);
            return new ConsoleCheck(rights.Active, client is { IsDestroyed: false } && ConsoleSessionRules.CanOpenForClient(rights.Grants, client, vmId, pool), exists);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Database temporarily unreachable: the console goes on, the next recheck will decide.
            logger.LogWarning(ex, "Console : revérification des droits impossible");
            return null;
        }
    }

    /// <summary>nodes/{noeud}/{qemu|lxc}/{vmid}/vncwebsocket?port=…&amp;vncticket=…: the session to open, relative to the entry node's API.</summary>
    internal static string SessionTarget(ConsoleSession session) =>
        $"{session.GuestPath}/vncwebsocket?port={session.Port.ToString(CultureInfo.InvariantCulture)}&vncticket={Uri.EscapeDataString(session.Ticket)}";
}
