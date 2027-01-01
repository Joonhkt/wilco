using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;
using static Wilco.Api.Services.TolerantReads;

namespace Wilco.Api.Services;

/// <summary>Network of a node modified from the Network tab.</summary>
public interface INodeNetworkEditService
{
    Task<NodeNetworkStateDto> GetAsync(string datacenterId, string node, CancellationToken ct);

    /// <summary>Bridge, bond or VLAN created or modified, written as pending (nothing is applied); armed, audited.</summary>
    Task<NodeNetworkStateDto> SaveAsync(string datacenterId, string node, NodeIfaceEditRequest request, AppUser user, CancellationToken ct);

    /// <summary>Interface removed as pending; never the management chain or an interface in use; armed, audited.</summary>
    Task<NodeNetworkStateDto> DeleteAsync(string datacenterId, string node, string iface, AppUser user, CancellationToken ct);

    /// <summary>Pending changes cancelled (DELETE /nodes/{n}/network); armed, audited.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="user">Person.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="shown">Pending changes shown in the window (<see cref="NodeNetworkStateDto.Changes" />): refused if they changed; null: nothing shown.</param>
    Task<NodeNetworkStateDto> CancelAsync(string datacenterId, string node, AppUser user, CancellationToken ct, string? shown = null);

    /// <summary>Changes applied with automatic revert ("net-guard" key command set first); one node at a time; armed, audited.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="user">Person.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="shown">Pending changes shown in the window (<see cref="NodeNetworkStateDto.Changes" />): refused if they changed; null: nothing shown.</param>
    Task<NodeNetworkStateDto> ApplyAsync(string datacenterId, string node, AppUser user, CancellationToken ct, string? shown = null);

    /// <summary>
    ///     Nodes of the datacenter where an applied change is still waiting for "Keep" (revert timer running): "Align names" does not
    ///     start during that time (the timer would put the old file back over the renamed bridges).
    /// </summary>
    IReadOnlyList<string> GuardedNodes(string datacenterId);

    /// <summary>
    ///     Network of a node changed elsewhere with its own revert timer (MTU fix of Health): never at the same time as an "Apply", another
    ///     change waiting for "Keep", an alignment, an SDN job or a maintenance; the timer counts as running until <paramref name="change" />
    ///     ends or calls the action it receives (network kept or put back). Left in place when the change fails without saying so.
    /// </summary>
    Task AloneAsync(string datacenterId, string node, AppUser user, int seconds, string summary, Func<Action, Task> change, CancellationToken ct);

    /// <summary>
    ///     "Keep": only if the reload is over and the application still reaches the node through the API and through the key, in a cluster that
    ///     still has its quorum; otherwise the automatic revert takes its course.
    /// </summary>
    Task<NodeNetworkStateDto> KeepAsync(string datacenterId, string node, AppUser user, CancellationToken ct);

    /// <summary>"Revert now": the old configuration put back right away through the key.</summary>
    Task<NodeNetworkStateDto> RevertAsync(string datacenterId, string node, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Why "Apply" is closed to a person without the whole datacenter (<see cref="NodeMemberRules.MayApplyNetwork" />):
    ///     other VMs are running on this node; null: allowed.
    /// </summary>
    Task<string?> MemberApplyRefusalAsync(string datacenterId, string node, AccessScope maintain, AccessScope guests, CancellationToken ct);

    /// <summary>
    ///     Why the network of the node does not change now: a node that loses the cluster while its HA watchdog is held restarts after about 60 s,
    ///     before the return of its old network, with every VM on it. Null: no node would restart. "Evacuate": the maintenance of the node ends it.
    /// </summary>
    Task<(string? Reason, bool Evacuate)> HaRefusalAsync(DatacenterRecord datacenter, string node, CancellationToken ct);
}

/// <summary>
///     Network of a node (no. 47). Writes pending through the API (armed client, veto); "Apply" first sets the revert timer on the
///     node through the maintenance key ("net-guard"), then applies through the API: without "Keep" within the delay (Settings), the
///     node puts the old configuration back by itself, even if the application can no longer reach it. A failed apply puts the old
///     configuration back right away. One node at a time per datacenter; running reverts kept in memory (lost when the application restarts:
///     the
///     node timer performs the revert anyway).
/// </summary>
internal sealed class NodeNetworkEditService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    NodeSshService ssh,
    IAuditService audit,
    ITaskTracker tracker,
    IJobRunner jobs,
    ISettingsService settings,
    TimeProvider time,
    ILogger<NodeNetworkEditService> logger) : INodeNetworkEditService
{
    /// <summary>Running reverts (key "datacenter/node"); a past revert stays shown for 10 minutes.</summary>
    private readonly ConcurrentDictionary<string, NodeNetworkGuardDto> _Guards = new(StringComparer.Ordinal);

    /// <summary>Reload tasks not over when "Apply" returned (key "datacenter/node"): "Keep" and "Revert" wait for their end.</summary>
    private readonly ConcurrentDictionary<string, string> _Reloads = new(StringComparer.Ordinal);

    /// <summary>Nodes ("datacenter/node") whose "Apply" lost its answer: the change may still be pending there.</summary>
    private readonly ConcurrentDictionary<string, bool> _Unsure = new(StringComparer.Ordinal);

    /// <summary>One "Apply", "Keep" or "Revert" at a time per datacenter.</summary>
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _Apply = new(StringComparer.Ordinal);

    private SemaphoreSlim Gate(DatacenterRecord datacenter) => _Apply.GetOrAdd(datacenter.Id, _ => new SemaphoreSlim(1, 1));

    /// <summary>Wait for the reload task (ifreload) before returning; beyond that, the countdown is enough.</summary>
    private static readonly TimeSpan _ReloadWait = TimeSpan.FromSeconds(30);

    private static string E(string value) => Uri.EscapeDataString(value);
    private static string Key(string datacenterId, string node) => $"{datacenterId}/{node}";

    public async Task<NodeNetworkStateDto> GetAsync(string datacenterId, string node, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return (await ReadAsync(datacenter, node, ct)).State;
    }

    public async Task<string?> MemberApplyRefusalAsync(string datacenterId, string node, AccessScope maintain, AccessScope guests, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(maintain);
        // Whole datacenter: allowed; without the node either: the function check answers (403 or 404), nothing to say here.
        if (maintain.CoversDatacenter(datacenterId) || !maintain.CoversNode(datacenterId, node))
            return null;
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return NodeMemberRules.MayApplyNetwork(maintain, guests, datacenterId, node, await inventory.GetGuestsAsync(datacenter, ct))
            ? null
            : F(Messages.NodeNet_OtherGuests, node);
    }

    public async Task<NodeNetworkStateDto> SaveAsync(string datacenterId, string node, NodeIfaceEditRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var name = NodeNetworkEditRules.NameOf(request);
        var (state, _, unread) = await ReadAsync(datacenter, node, ct);
        var reasons = new List<string>(NodeNetworkEditRules.EditRefusals(request, state.Interfaces, state.Management, state.ManagementChain));
        if (unread is not null)
            reasons.Add(unread);
        if (state.Guard is { Expired: false })
            reasons.Add(F(Messages.NodeNet_GuardRunning, node));
        if (AlignmentRunning(datacenter.Id) is { } aligning)
            reasons.Add(aligning);
        if (reasons.Count > 0)
            throw await RefuseAsync(user, datacenter, node, name, reasons);
        var form = NodeNetworkEditRules.Form(request, state.Interfaces.FirstOrDefault(i => i.Name == name));
        var path = request.Create ? $"nodes/{E(node)}/network" : $"nodes/{E(node)}/network/{E(name)}";
        var details = $"{(request.Create ? "POST" : "PUT")} {path} {string.Join(' ', form.Select(kv => $"{kv.Key}={kv.Value}"))}";
        await WriteAsync(datacenter, user, node, name, AuditActions.NodeNetworkEdit, details,
            w => request.Create ? w.PostAsync(path, form, ct) : w.PutAsync(path, form, ct));
        return (await ReadAsync(datacenter, node, ct)).State;
    }

    public async Task<NodeNetworkStateDto> DeleteAsync(string datacenterId, string node, string iface, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var (state, _, unread) = await ReadAsync(datacenter, node, ct);
        var (guests, unreadGuests) = state.Interfaces.Any(i => i.Name == iface && i.Type == "bridge") ? await GuestsOnBridgeAsync(datacenter, node, iface, ct) : ([], []);
        var reasons = new List<string>(NodeNetworkEditRules.DeleteRefusals(iface, state.Interfaces, state.ManagementChain, guests));
        if (unread is not null)
            reasons.Add(unread);
        if (GuestCards.Refusal(unreadGuests) is { } unreadCards)
            reasons.Add(unreadCards);
        if (state.Guard is { Expired: false })
            reasons.Add(F(Messages.NodeNet_GuardRunning, node));
        if (AlignmentRunning(datacenter.Id) is { } aligning)
            reasons.Add(aligning);
        if (reasons.Count > 0)
            throw await RefuseAsync(user, datacenter, node, iface, reasons);
        var path = $"nodes/{E(node)}/network/{E(iface)}";
        await WriteAsync(datacenter, user, node, iface, AuditActions.NodeNetworkEdit, $"DELETE {path}", w => w.DeleteAsync(path, ct: ct));
        return (await ReadAsync(datacenter, node, ct)).State;
    }

    public async Task<NodeNetworkStateDto> CancelAsync(string datacenterId, string node, AppUser user, CancellationToken ct, string? shown = null)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        // "Align names" writes the same pending file: cancelling during its writing step would make them cross.
        if (AlignmentRunning(datacenter.Id) is { } aligning)
            throw await RefuseAsync(user, datacenter, node, node, [aligning]);
        // Saved by somebody else since the window was shown: never thrown away unseen.
        if (shown is not null && shown != (await ReadAsync(datacenter, node, ct)).State.Changes)
        {
            await LogAsync(user, datacenter, node, AuditActions.NodeNetworkApply, Messages.NodeNet_Changed, false);
            throw ApiException.Conflict(Messages.NodeNet_Changed);
        }

        var path = $"nodes/{E(node)}/network";
        await WriteAsync(datacenter, user, node, node, AuditActions.NodeNetworkApply, $"DELETE {path} ({Messages.NodeNet_AuditCancel})",
            w => w.DeleteAsync(path, ct: ct));
        return (await ReadAsync(datacenter, node, ct)).State;
    }

    public async Task<NodeNetworkStateDto> ApplyAsync(string datacenterId, string node, AppUser user, CancellationToken ct, string? shown = null)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        try
        {
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForAudit(AuditActions.NodeNetworkApply, null), ct);
        }
        catch (ApiException ex)
        {
            await LogAsync(user, datacenter, node, AuditActions.NodeNetworkApply, ex.Message, false);
            throw;
        }

        await Gate(datacenter).WaitAsync(ct);
        try
        {
            var (state, changes, _) = await ReadAsync(datacenter, node, ct);
            var version = (await ssh.JoinedAsync(datacenter.Id, ct)).GetValueOrDefault(node);
            var reasons = new List<string>(NodeNetworkEditRules.ApplyRefusals(node, state.Pending, await ssh.IsReadyAsync(ct), version, state.Guard,
                state.OtherNodeGuarded));
            // A maintenance is running: a network reload in the middle of emptying would break its migrations.
            if (jobs.GetRecent().FirstOrDefault(j => j.DatacenterId == datacenter.Id && j.Tool == ToolIds.Maintenance && !j.IsFinished) is { } running)
                reasons.Add(F(Messages.NetworkAlign_MaintenanceRunning, running.Title));
            if (AlignmentRunning(datacenter.Id) is { } aligning)
                reasons.Add(aligning);
            if (state.HaBlocked is { } ha)
                reasons.Add(ha);
            if (reasons.Count > 0)
                throw await RefuseAsync(user, datacenter, node, node, reasons);
            // Saved by somebody else since the window was shown: never applied unseen.
            if (shown is not null && shown != state.Changes)
            {
                await LogAsync(user, datacenter, node, AuditActions.NodeNetworkApply, Messages.NodeNet_Changed, false);
                throw ApiException.Conflict(Messages.NodeNet_Changed);
            }

            var seconds = (int)settings.GetInteger(NoeudsSettings.NetworkRevertSeconds);
            var argument = NodeSshRules.NetApplyArgument(seconds) ?? throw ApiException.InvalidState(F(Messages.NodeNet_GuardFailed, node, seconds));
            // 1. Revert timer set on the node: nothing is applied as long as it is not.
            var guard = await ssh.RunAsync(datacenter, node, NodeSshCommand.NetGuard, user, _ => Task.CompletedTask, ct, argument,
                auditDetails: F(Messages.NodeNet_AuditGuard, node, seconds, changes), auditAction: AuditActions.NodeNetworkApply);
            if (!guard.Success)
                throw ApiException.InvalidState(F(Messages.NodeNet_GuardFailed, node, guard.ErrorAndTail()));
            var now = time.GetUtcNow();
            _Reloads.TryRemove(Key(datacenter.Id, node), out _);
            _Unsure.TryRemove(Key(datacenter.Id, node), out _);
            _Guards[Key(datacenter.Id, node)] = new NodeNetworkGuardDto
            {
                AppliedAt = now, RevertAt = now.AddSeconds(seconds), Seconds = seconds, User = user.Email, Summary = changes
            };

            // 2. Apply through the API (armed client): Proxmox replaces the file then reloads (srvreload task).
            var path = $"nodes/{E(node)}/network";
            string? upid;
            try
            {
                upid = await WriteAsync(datacenter, user, node, node, AuditActions.NodeNetworkApply, $"PUT {path}", w => w.PutAsync(path, ct: CancellationToken.None));
            }
            catch (ApiException ex)
            {
                throw ApiException.InvalidState(await UndoAfterFailureAsync(datacenter, node, user, ex));
            }

            // 3. Reload task followed; a clear failure puts the old configuration back right away. No answer: the timer takes its course.
            if (upid is not null && await ReloadFailedAsync(datacenter, upid, node, user) is { } failure)
                throw ApiException.InvalidState(await RevertNowAsync(datacenter, node, user, F(Messages.NodeNet_ReloadFailed, node, failure)));
            inventory.Invalidate(datacenter.Id);
            return (await ReadAsync(datacenter, node, CancellationToken.None)).State;
        }
        finally
        {
            Gate(datacenter).Release();
        }
    }

    public async Task AloneAsync(string datacenterId, string node, AppUser user, int seconds, string summary, Func<Action, Task> change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        if (!await Gate(datacenter).WaitAsync(0, ct))
            throw ApiException.InvalidState(F(Messages.NodeNet_Refused, F(Messages.NodeNet_ReloadRunning, node)));
        try
        {
            if (GuardedNodes(datacenter.Id) is { Count: > 0 } guarded)
                throw ApiException.InvalidState(F(Messages.NodeNet_OneNode, ObjectList.Block(guarded)));
            if (jobs.GetRecent().FirstOrDefault(j => j.DatacenterId == datacenter.Id && j.Tool == ToolIds.Maintenance && !j.IsFinished) is { } running)
                throw ApiException.InvalidState(F(Messages.NetworkAlign_MaintenanceRunning, running.Title));
            if (AlignmentRunning(datacenter.Id) is { } aligning)
                throw ApiException.InvalidState(aligning);
            if ((await HaRefusalAsync(datacenter, node, ct)).Reason is { } ha)
                throw ApiException.InvalidState(ha);
            var now = time.GetUtcNow();
            var key = Key(datacenter.Id, node);
            _Reloads.TryRemove(key, out _);
            _Unsure.TryRemove(key, out _);
            _Guards[key] = new NodeNetworkGuardDto { AppliedAt = now, RevertAt = now.AddSeconds(seconds), Seconds = seconds, User = user.Email, Summary = summary };
            await change(() => _Guards.TryRemove(key, out _));
            _Guards.TryRemove(key, out _);
        }
        finally
        {
            Gate(datacenter).Release();
        }
    }

    public async Task<NodeNetworkStateDto> KeepAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return await SettleAsync(datacenter, node, user, async guard =>
        {
            // Answer lost at "Apply" and change still pending: nothing new to keep yet, and stopping the timer would let it apply later without a rollback.
            if (_Unsure.ContainsKey(Key(datacenter.Id, node)) && await StillPendingAsync(datacenter, node, ct))
            {
                var waiting = F(Messages.NodeNet_KeepPending, node, ClockText.Seconds(guard.RevertAt));
                await LogAsync(user, datacenter, node, AuditActions.NodeNetworkApply, waiting, false);
                throw ApiException.InvalidState(waiting);
            }

            // the application must reach the node through the API and through the key, and the node its cluster: otherwise, keeping would freeze a
            // configuration that cuts one of them off.
            var reader = clients.CreateReader(datacenter);
            JsonElement cluster;
            try
            {
                await reader.GetAsync<JsonElement>($"nodes/{E(node)}/status", ct: ct);
                cluster = await reader.GetAsync<JsonElement>("cluster/status", ct: ct);
            }
            catch (ApiException ex)
            {
                await LogAsync(user, datacenter, node, AuditActions.NodeNetworkApply, ex.Message, false);
                throw ApiException.InvalidState(F(Messages.NodeNet_KeepUnreachable, node, ClockText.Seconds(guard.RevertAt)));
            }

            if (!InCluster(cluster, node))
            {
                var refusal = F(Messages.NodeNet_KeepNoQuorum, node, ClockText.Seconds(guard.RevertAt));
                await LogAsync(user, datacenter, node, AuditActions.NodeNetworkApply, refusal, false);
                throw ApiException.InvalidState(refusal);
            }

            var keep = await ssh.RunAsync(datacenter, node, NodeSshCommand.NetKeep, user, _ => Task.CompletedTask, ct,
                auditDetails: F(Messages.NodeNet_AuditKeep, node), auditAction: AuditActions.NodeNetworkApply);
            if (!keep.Success)
                throw ApiException.InvalidState(F(Messages.NodeNet_KeepFailed, node, keep.ErrorAndTail(), ClockText.Seconds(guard.RevertAt)));
        }, ct);
    }

    public async Task<NodeNetworkStateDto> RevertAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return await SettleAsync(datacenter, node, user, async guard =>
        {
            var revert = await ssh.RunAsync(datacenter, node, NodeSshCommand.NetRevert, user, _ => Task.CompletedTask, ct,
                auditDetails: F(Messages.NodeNet_AuditRevert, node), auditAction: AuditActions.NodeNetworkApply);
            if (revert.ExitCode == NodeSshRules.NetNotInServiceExit)
                throw ApiException.InvalidState(F(Messages.NodeNet_NotInService, node));
            if (!revert.Success)
                throw ApiException.InvalidState(F(Messages.NodeNet_RevertFailed, node, revert.ErrorAndTail(), ClockText.Seconds(guard.RevertAt)));
        }, ct);
    }

    /// <summary>
    ///     "Keep" or "Revert", never during the reload ("Apply" still running, or its task not over: the network read would not be the final one)
    ///     nor during an alignment or an SDN job (the timer on the node may be theirs). Refused: the timer of the node goes on.
    /// </summary>
    private async Task<NodeNetworkStateDto> SettleAsync(DatacenterRecord datacenter, string node, AppUser user, Func<NodeNetworkGuardDto, Task> settle, CancellationToken ct)
    {
        await RunningGuardAsync(datacenter, node, user, ct);
        if (!await Gate(datacenter).WaitAsync(0, ct))
            throw await RefuseAsync(user, datacenter, node, node, [F(Messages.NodeNet_ReloadRunning, node)]);
        try
        {
            // Read again under the lock: the "Apply" that just ended may have put the old configuration back itself.
            var guard = await RunningGuardAsync(datacenter, node, user, ct);
            if (AlignmentRunning(datacenter.Id) is { } aligning)
                throw await RefuseAsync(user, datacenter, node, node, [aligning]);
            if (await ReloadRunningAsync(datacenter, node, ct))
                throw await RefuseAsync(user, datacenter, node, node, [F(Messages.NodeNet_ReloadRunning, node)]);
            await settle(guard);
            _Guards.TryRemove(Key(datacenter.Id, node), out _);
            _Unsure.TryRemove(Key(datacenter.Id, node), out _);
        }
        finally
        {
            Gate(datacenter).Release();
        }

        inventory.Invalidate(datacenter.Id);
        return (await ReadAsync(datacenter, node, ct)).State;
    }

    /// <summary>The reload task that "Apply" did not see end still runs; unreadable: not known, the checks of "Keep" decide.</summary>
    private async Task<bool> ReloadRunningAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        if (!_Reloads.TryGetValue(Key(datacenter.Id, node), out var upid))
            return false;
        var task = await OptionalAsync(clients.CreateReader(datacenter), $"nodes/{E(node)}/tasks/{E(upid)}/status", ct);
        if (task.ValueKind != JsonValueKind.Object)
            return false;
        if (NodeParsers.Text(task, "status") == "running")
            return true;
        _Reloads.TryRemove(Key(datacenter.Id, node), out _);
        return false;
    }

    /// <summary>Changes still waiting on the node; unreadable: they may be.</summary>
    private async Task<bool> StillPendingAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        try
        {
            return NetworkAlignmentService.HasPendingChanges(await clients.CreateReader(datacenter).GetEnvelopeAsync($"nodes/{E(node)}/network", ct));
        }
        catch (ApiException)
        {
            return true;
        }
    }

    /// <summary>GET cluster/status: the node online, and the cluster quorate (a node alone has no cluster line).</summary>
    private static bool InCluster(JsonElement status, string node)
    {
        var lines = PveJson.Objects(status).ToList();
        return lines.Any(l => NodeParsers.Text(l, "type") == "node" && NodeParsers.Text(l, "name") == node && NodeParsers.Flag(l, "online"))
               && lines.Where(l => NodeParsers.Text(l, "type") == "cluster").All(l => NodeParsers.Flag(l, "quorate"));
    }

    // ------------------------------------------------------------------ lecture

    /// <summary>State of the network of a node; "Unread": the addresses of the cluster could not be read, the management chain may miss a link.</summary>
    private async Task<(NodeNetworkStateDto State, string Changes, string? Unread)> ReadAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var envelope = await reader.GetEnvelopeAsync($"nodes/{E(node)}/network", ct);
        var data = envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("data", out var d) ? d : default;
        var interfaces = NodeParsers.Network(data);
        var pending = NetworkAlignmentService.HasPendingChanges(envelope);
        var changes = pending && envelope.TryGetProperty("changes", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "";
        var (status, statusError) = await TryAsync(() => reader.GetAsync<JsonElement>("cluster/status", ct: ct));
        var addresses = new HashSet<string>(NetworkAlignmentRules.AccessAddresses(node, status,
            await OptionalAsync(reader, "cluster/config/nodes", ct)), StringComparer.Ordinal);
        foreach (var url in datacenter.FallbackUrls.Prepend(datacenter.ApiUrl))
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip))
                addresses.Add(ip.ToString());
        }

        var management = NodeNetworkEditRules.Management(interfaces, addresses);
        var version = (await ssh.JoinedAsync(datacenter.Id, ct)).GetValueOrDefault(node);
        var keyReady = await ssh.IsReadyAsync(ct);
        var blocked = !keyReady ? F(Messages.NodeNet_NoKey, node)
            : version is null || version < NodeSshRules.NetGuardSince ? F(Messages.NodeNet_OldScript, node, NodeSshRules.NetGuardSince) : null;
        var (haBlocked, evacuate) = pending ? await HaRefusalAsync(datacenter, node, ct) : (null, false);
        var state = new NodeNetworkStateDto
        {
            Interfaces = interfaces,
            Management = management,
            ManagementChain = NodeNetworkEditRules.Chain(interfaces, management),
            Pending = pending,
            Changes = changes.Length > 0 ? changes : null,
            Guard = Guard(datacenter.Id, node),
            OtherNodeGuarded = _Guards.Where(g => g.Key.StartsWith($"{datacenter.Id}/", StringComparison.Ordinal) && g.Key != Key(datacenter.Id, node)
                                                  && !NodeNetworkEditRules.Expired(g.Value, time.GetUtcNow()))
                .Select(g => g.Key[(datacenter.Id.Length + 1)..]).FirstOrDefault(),
            RevertSeconds = (int)settings.GetInteger(NoeudsSettings.NetworkRevertSeconds),
            ApplyBlocked = blocked,
            HaBlocked = haBlocked,
            EvacuateFirst = evacuate
        };
        return (state, changes.Length > 0 ? changes.Replace('\n', ' ') : "", statusError is null ? null : F(Messages.NodeNet_AddressesUnread, node, statusError));
    }

    public async Task<(string? Reason, bool Evacuate)> HaRefusalAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        var reader = clients.CreateReader(datacenter);
        try
        {
            JsonElement status;
            try
            {
                status = await reader.GetAsync<JsonElement>("cluster/ha/status/manager_status", ct: ct);
            }
            catch (ProxmoxApiException ex) when (ex.ProxmoxStatus is 404 or 501)
            {
                // This Proxmox has no HA.
                return (null, false);
            }

            if (HaFencingRules.Watched(status, node) is { } resources)
                return resources.Count == 0
                    ? (F(Messages.NodeNet_HaResting, node), false)
                    : (F(Messages.NodeNet_HaActive, node, ObjectList.Block(resources)), true);
            // Its vote goes with its network: without a quorum, the others lose the lock of their agent and restart.
            var nodes = await inventory.GetNodesAsync(datacenter, ct);
            var others = nodes.Where(n => n.Name != node && n.Online && HaFencingRules.Watched(status, n.Name) is not null).Select(n => n.Name).ToList();
            if (others.Count == 0)
                return (null, false);
            var (quorum, votes) = await ClusterFacts.ReadQuorumVotesAsync(reader, nodes, ct);
            var reason = QuorumRules.GroupLossBreaksQuorum(votes, [node], quorum.QDevice) switch
            {
                false => null,
                true => F(Messages.NodeNet_HaQuorum, node, ObjectList.Block(others)),
                null => F(Messages.NodeNet_HaUnread, node, quorum.QDeviceError ?? "QDevice")
            };
            return (reason, false);
        }
        catch (ApiException ex)
        {
            return (F(Messages.NodeNet_HaUnread, node, ex.Message), false);
        }
    }

    public IReadOnlyList<string> GuardedNodes(string datacenterId)
    {
        var prefix = $"{datacenterId}/";
        var now = time.GetUtcNow();
        return [.. _Guards.Where(g => g.Key.StartsWith(prefix, StringComparison.Ordinal) && !NodeNetworkEditRules.Expired(g.Value, now))
            .Select(g => g.Key[prefix.Length..]).Order(StringComparer.Ordinal)];
    }

    /// <summary>"Align names" or an SDN job (it applies the pending file of every node) running on the datacenter: never together.</summary>
    private string? AlignmentRunning(string datacenterId) =>
        jobs.GetRecent().FirstOrDefault(j => j.DatacenterId == datacenterId && j.Tool is ToolIds.NetworkAlign or ToolIds.Sdn && !j.IsFinished) switch
        {
            null => null,
            { Tool: ToolIds.Sdn } sdn => F(Messages.NetworkAlign_SdnRunning, sdn.Title),
            _ => Messages.NetworkAlign_AlreadyRunning
        };

    /// <summary>Running or past revert (marked "Expired"); a revert past for more than 10 minutes is forgotten.</summary>
    private NodeNetworkGuardDto? Guard(string datacenterId, string node)
    {
        if (!_Guards.TryGetValue(Key(datacenterId, node), out var guard))
            return null;
        var now = time.GetUtcNow();
        if (now - guard.RevertAt > TimeSpan.FromMinutes(10))
        {
            _Guards.TryRemove(Key(datacenterId, node), out _);
            return null;
        }

        return guard with { Expired = NodeNetworkEditRules.Expired(guard, now) };
    }

    private async Task<NodeNetworkGuardDto> RunningGuardAsync(DatacenterRecord datacenter, string node, AppUser user, CancellationToken ct)
    {
        if (Guard(datacenter.Id, node) is not { } guard)
            throw ApiException.InvalidState(F(Messages.NodeNet_NoGuard, node));
        if (!guard.Expired)
            return guard;
        // The delay is over: the node says what it did with its previous network (nothing said: an older script, which put it back).
        var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.Facts, user, _ => Task.CompletedTask, ct);
        throw ApiException.InvalidState(F((run.Success ? NodeTuningRules.ParseFacts(run.Output)?.NetworkReturn : null) switch
        {
            NodeNetworkReturn.Waiting or NodeNetworkReturn.Alone => Messages.NodeNet_NotBackYet,
            NodeNetworkReturn.Trying => Messages.NodeNet_NotInService,
            NodeNetworkReturn.Stuck => Messages.NodeNet_Stuck,
            _ => Messages.NodeNet_GuardExpired
        }, node));
    }

    /// <summary>VMs and containers of the node with a card plugged into the bridge (removal refused), and the ones whose cards could not be read.</summary>
    private async Task<(IReadOnlyList<string> Plugged, IReadOnlyList<string> Unread)> GuestsOnBridgeAsync(DatacenterRecord datacenter, string node, string bridge,
        CancellationToken ct)
    {
        inventory.Invalidate(datacenter.Id);
        var (read, unread) = await GuestCards.ReadAsync(clients.CreateReader(datacenter), (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => g.Node == node),
            settings.GetInteger(OperationsSettings.BulkParallelism), ct);
        return ([.. read.Where(r => NetworkAlignmentRules.CardsOn(r.Config, bridge).Count > 0).Select(r => GuestCards.Name(r.Guest))], unread);
    }

    // ------------------------------------------------------------------ failures and reverts

    /// <summary>
    ///     The "Apply" call failed. Changes no longer pending: the file was replaced, old configuration put back right away. Still pending and
    ///     clearly refused (4xx): nothing was replaced, timer stopped by "net-keep", the pending changes remain. Still pending without a clear
    ///     refusal (answer lost): Proxmox may still apply them, the timer goes on.
    /// </summary>
    private async Task<string> UndoAfterFailureAsync(DatacenterRecord datacenter, string node, AppUser user, ApiException failure)
    {
        var reason = failure.Message;
        bool stillPending;
        try
        {
            var envelope = await clients.CreateReader(datacenter).GetEnvelopeAsync($"nodes/{E(node)}/network", CancellationToken.None);
            stillPending = NetworkAlignmentService.HasPendingChanges(envelope);
        }
        catch (ApiException)
        {
            stillPending = false;
        }

        if (!stillPending)
            return await RevertNowAsync(datacenter, node, user, F(Messages.NodeNet_ApplyFailed, node, reason));
        if (!ClearlyRefused(failure))
        {
            _Unsure[Key(datacenter.Id, node)] = true;
            var at = _Guards.TryGetValue(Key(datacenter.Id, node), out var guard) ? ClockText.Seconds(guard.RevertAt) : "";
            return F(Messages.NodeNet_ApplyUnsure, node, reason, at);
        }

        var keep = await ssh.RunAsync(datacenter, node, NodeSshCommand.NetKeep, user, _ => Task.CompletedTask, CancellationToken.None,
            auditDetails: F(Messages.NodeNet_AuditDisarm, node), auditAction: AuditActions.NodeNetworkApply);
        if (keep.Success)
            _Guards.TryRemove(Key(datacenter.Id, node), out _);
        return F(Messages.NodeNet_NothingApplied, node, reason);
    }

    /// <summary>Refused before anything was done: a 4xx of Proxmox, or of the application (arming). No answer or a 5xx proves nothing.</summary>
    internal static bool ClearlyRefused(ApiException failure) =>
        (failure is ProxmoxApiException proxmox ? proxmox.ProxmoxStatus : failure.StatusCode) is >= 400 and < 500;

    /// <summary>Old configuration put back through the key; if the key does not answer, the node timer will do it at the set time.</summary>
    private async Task<string> RevertNowAsync(DatacenterRecord datacenter, string node, AppUser user, string reason)
    {
        var revert = await ssh.RunAsync(datacenter, node, NodeSshCommand.NetRevert, user, _ => Task.CompletedTask, CancellationToken.None,
            auditDetails: F(Messages.NodeNet_AuditRevert, node), auditAction: AuditActions.NodeNetworkApply);
        inventory.Invalidate(datacenter.Id);
        if (revert.Success)
        {
            _Guards.TryRemove(Key(datacenter.Id, node), out _);
            return F(Messages.NodeNet_Reverted, reason);
        }

        if (revert.ExitCode == NodeSshRules.NetNotInServiceExit)
            return $"{reason} {F(Messages.NodeNet_NotInService, node)}";
        logger.LogWarning("Réseau de {Node} : retour immédiat impossible ({Error}), la minuterie du nœud le fera", node, revert.Error);
        var at = _Guards.TryGetValue(Key(datacenter.Id, node), out var guard) ? ClockText.Seconds(guard.RevertAt) : "";
        return F(Messages.NodeNet_RevertLater, reason, at);
    }

    /// <summary>Reason for the reload task failure, null if it succeeded or could not be read in time.</summary>
    private async Task<string?> ReloadFailedAsync(DatacenterRecord datacenter, string upid, string node, AppUser user)
    {
        _Reloads[Key(datacenter.Id, node)] = upid;
        try
        {
            await tracker.TrackAsync(datacenter, upid, F(Messages.NodeNet_TaskApply, node), user);
            using var timeout = new CancellationTokenSource(_ReloadWait);
            var task = await tracker.WaitAsync(upid, timeout.Token);
            _Reloads.TryRemove(Key(datacenter.Id, node), out _);
            return task.State == TaskState.Error ? task.ExitStatus ?? "error" : null;
        }
        catch (Exception ex) when (ex is OperationCanceledException or ApiException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ write and audit

    /// <summary>Write through the armed client, audited on success as on failure; returns the UPID of a task.</summary>
    private async Task<string?> WriteAsync(DatacenterRecord datacenter, AppUser user, string node, string name, string action, string details,
        Func<ProxmoxClient, Task<string?>> write)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = $"{node} · {name}", Datacenter = datacenter, Details = details };
        try
        {
            var upid = await write(clients.CreateWriter(datacenter, user));
            await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, context with { Duration = stopwatch.Elapsed, Upid = upid });
            return upid;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }

    private async Task LogAsync(AppUser user, DatacenterRecord datacenter, string name, string action, string details, bool success) =>
        await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id,
            new AuditContext { EntityName = name, Datacenter = datacenter, Success = success, Details = details });

    private async Task<ApiException> RefuseAsync(AppUser user, DatacenterRecord datacenter, string node, string name, IReadOnlyList<string> reasons)
    {
        var message = string.Join(Words.Semicolon, reasons);
        await LogAsync(user, datacenter, $"{node} · {name}", AuditActions.NodeNetworkEdit, message, false);
        return ApiException.InvalidState(F(Messages.NodeNet_Refused, message));
    }
}
