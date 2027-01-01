using System.Collections.Concurrent;
using System.Security.Cryptography;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Ssh;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Shell of a node opened through termproxy (port, ticket) or through the maintenance SSH key (<see cref="Terminal" />), waiting for the
///     browser WebSocket connection.</summary>
public sealed record NodeShellSession(
    string Id,
    string DatacenterId,
    string Node,
    int Port,
    string Ticket,
    string ProxmoxUser,
    string UserId,
    string? OperationNumber,
    DateTimeOffset ExpiresAt,
    INodePty? Terminal = null)
{
    /// <summary>Neither the ticket nor the session identifier is displayed, even in a log.</summary>
    public override string ToString() => $"{nameof(NodeShellSession)} {{ DatacenterId = {DatacenterId}, Node = {Node}, UserId = {UserId}, Ticket = *** }}";
}

/// <summary>
///     Shell of a node in wilco, like the console of a VM: POST /nodes/{node}/termproxy without a command, under the veto of
///     <see cref="ProxmoxClient" />.SendAsync: arming requested (no more exemption), audited (success and
///     failure), then a single-use session for the WebSocket (<c>Hubs/NodeShellRelay</c>). The "Node maintenance" right on the
///     datacenter is checked by the controller, then checked again during the session.
/// </summary>
public interface INodeShellService
{
    Task<NodeShellSessionDto> OpenAsync(string datacenterId, string node, AppUser user, CancellationToken ct, long? aiConversation = null);

    /// <summary>
    ///     Removes and returns the session if it exists, has not expired and belongs to this user. Someone else's stays with its
    ///     owner; an expired session is removed and its closing recorded (the log has no opening without an end).
    /// </summary>
    Task<NodeShellSession?> TakeAsync(string id, string userId);

    /// <summary>
    ///     Window closed before the connection: the session of this user is removed and its closing recorded under the
    ///     number of the opening; unknown or already taken: nothing.
    /// </summary>
    Task AbandonAsync(string datacenterId, string node, string id, AppUser user);

    /// <summary>
    ///     End of a shell taken by the relay (end, error, cancellation): its SSH terminal is closed and its slot in the per-person limit
    ///     released; no effect the second time and for a termproxy session.
    /// </summary>
    ValueTask ReleaseAsync(NodeShellSession session);

    /// <summary>
    ///     The node refused the pseudo-terminal at the last try of the key shell (authorized_keys line without "pty")
    ///     : the "Set up the host" card says to paste the key again. Forgotten as soon as a key shell succeeds.
    /// </summary>
    bool PtyRefused(string datacenterId, string node);
}

internal sealed class NodeShellService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time,
    NodeSshService ssh,
    IOptions<WilcoOptions> options,
    ILogger<NodeShellService> logger) : INodeShellService
{
    /// <summary>SSH terminal size at opening; the browser sends its own as soon as it is connected.</summary>
    private const int StartColumns = 80;

    private const int StartRows = 24;

    /// <summary>Nodes that refused the pseudo-terminal (key to paste again), and since when: termproxy for the duration of the setting.</summary>
    private readonly ConcurrentDictionary<(string Datacenter, string Node), DateTimeOffset> _PtyRefused = new();

    /// <summary>Slots of the key shells (waiting or connected) and deadline of the sessions not yet connected.</summary>
    private readonly NodeShellLedger _Ledger = new(time);

    private readonly ConcurrentDictionary<string, NodeShellSession> _Sessions = new(StringComparer.Ordinal);

    /// <summary>Who opened each session, and on which datacenter: to record a closing without connection (abandon, expiration).</summary>
    private readonly ConcurrentDictionary<string, (AppUser User, DatacenterRecord Datacenter)> _Owners = new(StringComparer.Ordinal);

    public bool PtyRefused(string datacenterId, string node) => _PtyRefused.ContainsKey((datacenterId, node));

    public async Task<NodeShellSessionDto> OpenAsync(string datacenterId, string node, AppUser user, CancellationToken ct, long? aiConversation = null)
    {
        if (NodeValidator.Name(node) is { } error)
            throw ApiException.Validation(error);
        var overview = await inventory.GetOverviewAsync(datacenterId, user, ct);
        var summary = overview.Nodes.FirstOrDefault(n => string.Equals(n.Name, node, StringComparison.Ordinal))
                      ?? throw ApiException.NotFound(F(Messages.Noeuds_Error_NotFound, node, overview.Datacenter.Name));
        if (!summary.Online)
            throw ApiException.InvalidState(F(Messages.NodeShell_Offline, summary.Name));

        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var context = new AuditContext
        {
            EntityName = summary.Name, Datacenter = datacenter,
            Detail = aiConversation is { } conversation
                ? AuditDetail.Of(nameof(Messages.NodeShell_Audit_OpenedAi), summary.Name, conversation)
                : AuditDetail.Of(nameof(Messages.NodeShell_Audit_Opened), summary.Name)
        };
        // Shell through the maintenance key: root in a real pseudo-terminal, without a login screen; otherwise termproxy, with the reason.
        var state = await ssh.ShellStateAsync(datacenter, summary.Name, ct);
        var key = (datacenter.Id, summary.Name);
        var refusedSince = _PtyRefused.TryGetValue(key, out var since) ? since : (DateTimeOffset?)null;
        var fallback = NodeShellRouteRules.Choose(new NodeShellRouteInputs(state.HasKey, state is { HostKey: not null, Confirmed: true }, state.ScriptVersion,
            refusedSince is { } at && time.GetUtcNow() - at < TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(SecuritySettings.ShellPtyRetryMinutes))),
            clients.IsRemote(datacenter), options.Value.SimulatedNodeShell));
        if (fallback == NodeShellFallback.None)
        {
            var (opened, refused) = await OpenSshAsync(datacenter, summary.Name, state, user, context with
            {
                Detail = aiConversation is { } ai
                    ? AuditDetail.Of(nameof(Messages.NodeShell_Audit_OpenedSshAi), summary.Name, ai)
                    : AuditDetail.Of(nameof(Messages.NodeShell_Audit_OpenedSsh), summary.Name)
            }, ct);
            if (opened is not null)
                return opened;
            fallback = refused;
        }

        // Proxmox only opens a direct shell to root@pam; for any other account, its login screen: shown as is, one signs in there
        // with an account of the node (PO's choice).
        PveVncProxy proxy;
        try
        {
            proxy = await clients.CreateWriter(datacenter, user).PostDataAsync<PveVncProxy>($"nodes/{summary.Name}/termproxy", null, ct);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.NodeShell, AuditEntityTypes.Node, summary.Name,
                context.Failed(ex.Message));
            if (ex is ProxmoxApiException { ProxmoxStatus: 403 })
                throw ApiException.Forbidden(F(Messages.NodeShell_Refused, summary.Name, ex.Message));
            throw;
        }

        // The termproxy UPID lives for the duration of the session: it is not followed as a task, but noted to give the task back to its author
        // (Tasks menu, Tasks page: not "launched outside the application"). The number is picked up at closing.
        var number = await audit.LogAsync(user, AuditActions.NodeShell, AuditEntityTypes.Node, summary.Name, context with { SessionUpid = proxy.Upid });
        await PurgeAsync();
        var session = new NodeShellSession(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(), datacenter.Id, summary.Name, proxy.Port,
            proxy.Ticket, proxy.User ?? "", user.Id, number,
            time.GetUtcNow() + TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(SecuritySettings.ConsoleTicketSeconds))));
        Keep(session, user, datacenter);
        return new NodeShellSessionDto { SessionId = session.Id, Node = summary.Name, ExpiresAt = session.ExpiresAt, Note = NodeShellRouteRules.Note(fallback), Fallback = fallback };
    }

    /// <summary>
    ///     Opening through the key: per-person limit, arming checked again here before any connection (as termproxy passes the veto), then the
    ///     pseudo-terminal through the connector. The slot is reserved in one block after the purge of expired sessions, before the opening, and
    ///     released if the opening does not succeed. Audit of the opening (success and failure, route "ssh"). A refused pseudo-terminal, a changed
    ///     host key or an unreachable node return the reason for falling back to termproxy; an arming or rights refusal goes up as is.
    /// </summary>
    private async Task<(NodeShellSessionDto? Session, NodeShellFallback Fallback)> OpenSshAsync(DatacenterRecord datacenter, string node,
        NodeShellSshState state, AppUser user, AuditContext context, CancellationToken ct)
    {
        await PurgeAsync();
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        if (!_Ledger.TryReserve(id, user.Id, (int)Math.Clamp(settings.GetInteger(SecuritySettings.ShellMaxPerUser), 1, int.MaxValue), out var open))
            throw ApiException.InvalidState(F(Messages.NodeShell_TooMany, open));

        INodePty? terminal = null;
        var kept = false;
        try
        {
            var fallback = NodeShellFallback.None;
            try
            {
                await clients.EnsureNodeCommandArmedAsync(datacenter, user, NodeSshCommand.Shell, ct);
                terminal = await clients.OpenNodePtyAsync(datacenter, user, node, new SshNodeTarget(state.Address, state.HostKey), StartColumns, StartRows, ct);
            }
            catch (ApiException ex)
            {
                await audit.LogAsync(user, AuditActions.NodeShell, AuditEntityTypes.Node, node, context.Failed(ex.Message));
                throw;
            }
            catch (NodeShellUnreachableException ex) when (ex.PtyRefused)
            {
                _PtyRefused[(datacenter.Id, node)] = time.GetUtcNow();
                fallback = NodeShellFallback.PtyRefused;
            }
            catch (NodeShellHostKeyException)
            {
                fallback = NodeShellFallback.HostKeyChanged;
            }
            catch (NodeShellUnreachableException)
            {
                fallback = NodeShellFallback.SshFailed;
            }

            if (terminal is null)
            {
                logger.LogWarning("Shell de {Node} sur {Datacenter} : clé de maintenance non utilisable ({Fallback}), termproxy", node, datacenter.Name, fallback);
                await audit.LogAsync(user, AuditActions.NodeShell, AuditEntityTypes.Node, node, context.Failed(NodeShellRouteRules.Note(fallback) ?? ""));
                return (null, fallback);
            }

            _PtyRefused.TryRemove((datacenter.Id, node), out _);
            var number = await audit.LogAsync(user, AuditActions.NodeShell, AuditEntityTypes.Node, node, context);
            var session = new NodeShellSession(id, datacenter.Id, node, 0, "", "",
                user.Id, number, time.GetUtcNow() + TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(SecuritySettings.ConsoleTicketSeconds))), terminal);
            Keep(session, user, datacenter);
            kept = true;
            return (new NodeShellSessionDto { SessionId = session.Id, Node = node, ExpiresAt = session.ExpiresAt, Ssh = true }, NodeShellFallback.None);
        }
        finally
        {
            // Opening that does not succeed (fallback, refusal, cancellation, exception): the slot is released, the terminal, if any, closed.
            if (!kept)
            {
                _Ledger.Release(id);
                if (terminal is not null)
                    await terminal.DisposeAsync();
            }
        }
    }

    public async ValueTask ReleaseAsync(NodeShellSession session)
    {
        if (session.Terminal is { } terminal && _Ledger.Release(session.Id))
            await terminal.DisposeAsync();
    }

    /// <summary>Session waiting for the browser; closed at its deadline even if nobody else opens a shell (no purge to wait for).</summary>
    private void Keep(NodeShellSession session, AppUser user, DatacenterRecord datacenter)
    {
        _Owners[session.Id] = (user, datacenter);
        _Sessions[session.Id] = session;
        _Ledger.Arm(session.Id, session.ExpiresAt - time.GetUtcNow(), () => ExpireAsync(session.Id));
    }

    private async Task ExpireAsync(string id)
    {
        try
        {
            if (!_Sessions.TryRemove(id, out var session))
                return;
            await DropAsync(session);
            if (_Owners.TryRemove(id, out var owner))
                await CloseAuditAsync(session, owner.User, owner.Datacenter, Messages.NodeShell_Expired);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Shell d'un nœud : fermeture d'une session échue impossible");
        }
    }

    /// <summary>Session never connected (abandon, expiration): its SSH terminal is closed, its slot freed.</summary>
    private Task DropAsync(NodeShellSession session)
    {
        _Ledger.Disarm(session.Id);
        return ReleaseAsync(session).AsTask();
    }

    public async Task<NodeShellSession?> TakeAsync(string id, string userId)
    {
        if (!_Sessions.TryGetValue(id, out var session) || session.UserId != userId || !_Sessions.TryRemove(id, out _))
            return null;
        _Owners.TryRemove(id, out var owner);
        _Ledger.Disarm(id);
        if (session.ExpiresAt > time.GetUtcNow())
            return session;
        await DropAsync(session);
        if (owner.User is not null)
            await CloseAuditAsync(session, owner.User, owner.Datacenter, Messages.NodeShell_Expired);
        return null;
    }

    public async Task AbandonAsync(string datacenterId, string node, string id, AppUser user)
    {
        if (!_Sessions.TryGetValue(id, out var session) || session.UserId != user.Id || session.DatacenterId != datacenterId || session.Node != node
            || !_Sessions.TryRemove(id, out _))
            return;
        await DropAsync(session);
        if (_Owners.TryRemove(id, out var owner))
            await CloseAuditAsync(session, owner.User, owner.Datacenter, Messages.NodeShell_Abandoned);
    }

    /// <summary>Sessions never connected in time: removed, their closing recorded (the log has no opening without an end).</summary>
    private async Task PurgeAsync()
    {
        var now = time.GetUtcNow();
        foreach (var expired in _Sessions.Values.Where(s => s.ExpiresAt <= now).ToList())
        {
            if (!_Sessions.TryRemove(expired.Id, out _))
                continue;
            await DropAsync(expired);
            if (_Owners.TryRemove(expired.Id, out var owner))
                await CloseAuditAsync(expired, owner.User, owner.Datacenter, Messages.NodeShell_Expired);
        }
    }

    private Task CloseAuditAsync(NodeShellSession session, AppUser user, DatacenterRecord datacenter, string reason) =>
        audit.LogAsync(user, AuditActions.NodeShell, AuditEntityTypes.Node, session.Node, new AuditContext
        {
            EntityName = session.Node, Datacenter = datacenter, OperationNumber = session.OperationNumber,
            Detail = AuditDetail.Of(nameof(Messages.NodeShell_Audit_Closed), session.Node, reason)
        });
}
