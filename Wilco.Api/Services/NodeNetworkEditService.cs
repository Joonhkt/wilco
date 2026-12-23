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
    Task<NodeNetworkStateDto> CancelAsync(string datacenterId, string node, AppUser user, CancellationToken ct);

    /// <summary>Changes applied with automatic revert ("net-guard" key command set first); one node at a time; armed, audited.</summary>
    Task<NodeNetworkStateDto> ApplyAsync(string datacenterId, string node, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Nodes of the datacenter where an applied change is still waiting for "Keep" (revert timer running): "Align names" does not
    ///     start during that time (the timer would put the old file back over the renamed bridges).
    /// </summary>
    IReadOnlyList<string> GuardedNodes(string datacenterId);

    /// <summary>
    ///     "Keep": only if the application still reaches the node through the API and through the key; otherwise the automatic revert takes its
    ///     course.
    /// </summary>
    Task<NodeNetworkStateDto> KeepAsync(string datacenterId, string node, AppUser user, CancellationToken ct);

    /// <summary>"Revert now": the old configuration put back right away through the key.</summary>
    Task<NodeNetworkStateDto> RevertAsync(string datacenterId, string node, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Why "Apply" is closed to a person without the whole datacenter (<see cref="NodeMemberRules.MayApplyNetwork" />):
    ///     other VMs are running on this node; null: allowed.
    /// </summary>
    Task<string?> MemberApplyRefusalAsync(string datacenterId, string node, AccessScope maintain, AccessScope guests, CancellationToken ct);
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

    /// <summary>One "Apply" at a time.</summary>
    private static readonly SemaphoreSlim _Apply = new(1, 1);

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
        var (state, _) = await ReadAsync(datacenter, node, ct);
        var reasons = new List<string>(NodeNetworkEditRules.EditRefusals(request, state.Interfaces, state.Management, state.ManagementChain));
        if (state.Guard is { Expired: false })
            reasons.Add(F(Messages.NodeNet_GuardRunning, node));
        if (AlignmentRunning(datacenter.Id) is { } aligning)
            reasons.Add(aligning);
        if (reasons.Count > 0)
            throw await RefuseAsync(user, datacenter, node, name, reasons);
        var form = NodeNetworkEditRules.Form(request);
        var path = request.Create ? $"nodes/{E(node)}/network" : $"nodes/{E(node)}/network/{E(name)}";
        var details = $"{(request.Create ? "POST" : "PUT")} {path} {string.Join(' ', form.Select(kv => $"{kv.Key}={kv.Value}"))}";
        await WriteAsync(datacenter, user, node, name, AuditActions.NodeNetworkEdit, details,
            w => request.Create ? w.PostAsync(path, form, ct) : w.PutAsync(path, form, ct));
        return (await ReadAsync(datacenter, node, ct)).State;
    }

    public async Task<NodeNetworkStateDto> DeleteAsync(string datacenterId, string node, string iface, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var (state, _) = await ReadAsync(datacenter, node, ct);
        var guests = state.Interfaces.Any(i => i.Name == iface && i.Type == "bridge") ? await GuestsOnBridgeAsync(datacenter, node, iface, ct) : [];
        var reasons = new List<string>(NodeNetworkEditRules.DeleteRefusals(iface, state.Interfaces, state.ManagementChain, guests));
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

    public async Task<NodeNetworkStateDto> CancelAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        // "Align names" writes the same pending file: cancelling during its writing step would make them cross.
        if (AlignmentRunning(datacenter.Id) is { } aligning)
            throw await RefuseAsync(user, datacenter, node, node, [aligning]);
        var path = $"nodes/{E(node)}/network";
        await WriteAsync(datacenter, user, node, node, AuditActions.NodeNetworkApply, $"DELETE {path} ({Messages.NodeNet_AuditCancel})",
            w => w.DeleteAsync(path, ct: ct));
        return (await ReadAsync(datacenter, node, ct)).State;
    }

    public async Task<NodeNetworkStateDto> ApplyAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        try
        {
            await clients.EnsureArmedAsync(datacenter, user, ct);
        }
        catch (ApiException ex)
        {
            await LogAsync(user, datacenter, node, AuditActions.NodeNetworkApply, ex.Message, false);
            throw;
        }

        await _Apply.WaitAsync(ct);
        try
        {
            var (state, changes) = await ReadAsync(datacenter, node, ct);
            var version = (await ssh.JoinedAsync(datacenter.Id, ct)).GetValueOrDefault(node);
            var reasons = new List<string>(NodeNetworkEditRules.ApplyRefusals(node, state.Pending, await ssh.IsReadyAsync(ct), version, state.Guard,
                state.OtherNodeGuarded));
            // A maintenance is running: a network reload in the middle of emptying would break its migrations.
            if (jobs.GetRecent().FirstOrDefault(j => j.DatacenterId == datacenter.Id && j.Tool == ToolIds.Maintenance && !j.IsFinished) is { } running)
                reasons.Add(F(Messages.NetworkAlign_MaintenanceRunning, running.Title));
            if (AlignmentRunning(datacenter.Id) is { } aligning)
                reasons.Add(aligning);
            if (reasons.Count > 0)
                throw await RefuseAsync(user, datacenter, node, node, reasons);

            var seconds = (int)settings.GetInteger(NoeudsSettings.NetworkRevertSeconds);
            var argument = NodeSshRules.NetApplyArgument(seconds) ?? throw ApiException.InvalidState(F(Messages.NodeNet_GuardFailed, node, seconds));
            // 1. Revert timer set on the node: nothing is applied as long as it is not.
            var guard = await ssh.RunAsync(datacenter, node, NodeSshCommand.NetGuard, user, _ => Task.CompletedTask, ct, argument,
                auditDetails: F(Messages.NodeNet_AuditGuard, node, seconds, changes), auditAction: AuditActions.NodeNetworkApply);
            if (!guard.Success)
                throw ApiException.InvalidState(F(Messages.NodeNet_GuardFailed, node, guard.ErrorAndTail()));
            var now = time.GetUtcNow();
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
                throw ApiException.InvalidState(await UndoAfterFailureAsync(datacenter, node, user, ex.Message));
            }

            // 3. Reload task followed; a clear failure puts the old configuration back right away. No answer: the timer takes its course.
            if (upid is not null && await ReloadFailedAsync(datacenter, upid, node, user) is { } failure)
                throw ApiException.InvalidState(await RevertNowAsync(datacenter, node, user, F(Messages.NodeNet_ReloadFailed, node, failure)));
            inventory.Invalidate(datacenter.Id);
            return (await ReadAsync(datacenter, node, CancellationToken.None)).State;
        }
        finally
        {
            _Apply.Release();
        }
    }

    public async Task<NodeNetworkStateDto> KeepAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var guard = RunningGuard(datacenter, node);
        // the application must reach the node through the API and through the key: otherwise, keeping would freeze a configuration that cuts it off.
        try
        {
            await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{E(node)}/status", ct: ct);
        }
        catch (ApiException ex)
        {
            await LogAsync(user, datacenter, node, AuditActions.NodeNetworkApply, ex.Message, false);
            throw ApiException.InvalidState(F(Messages.NodeNet_KeepUnreachable, node, ClockText.Seconds(guard.RevertAt)));
        }

        var keep = await ssh.RunAsync(datacenter, node, NodeSshCommand.NetKeep, user, _ => Task.CompletedTask, ct,
            auditDetails: F(Messages.NodeNet_AuditKeep, node), auditAction: AuditActions.NodeNetworkApply);
        if (!keep.Success)
            throw ApiException.InvalidState(F(Messages.NodeNet_KeepFailed, node, keep.ErrorAndTail(), ClockText.Seconds(guard.RevertAt)));
        _Guards.TryRemove(Key(datacenter.Id, node), out _);
        inventory.Invalidate(datacenter.Id);
        return (await ReadAsync(datacenter, node, ct)).State;
    }

    public async Task<NodeNetworkStateDto> RevertAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var guard = RunningGuard(datacenter, node);
        var revert = await ssh.RunAsync(datacenter, node, NodeSshCommand.NetRevert, user, _ => Task.CompletedTask, ct,
            auditDetails: F(Messages.NodeNet_AuditRevert, node), auditAction: AuditActions.NodeNetworkApply);
        if (!revert.Success)
            throw ApiException.InvalidState(F(Messages.NodeNet_RevertFailed, node, revert.ErrorAndTail(), ClockText.Seconds(guard.RevertAt)));
        _Guards.TryRemove(Key(datacenter.Id, node), out _);
        inventory.Invalidate(datacenter.Id);
        return (await ReadAsync(datacenter, node, ct)).State;
    }

    // ------------------------------------------------------------------ lecture

    private async Task<(NodeNetworkStateDto State, string Changes)> ReadAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var envelope = await reader.GetEnvelopeAsync($"nodes/{E(node)}/network", ct);
        var data = envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("data", out var d) ? d : default;
        var interfaces = NodeParsers.Network(data);
        var pending = NetworkAlignmentService.HasPendingChanges(envelope);
        var changes = pending && envelope.TryGetProperty("changes", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "";
        var addresses = new HashSet<string>(NetworkAlignmentRules.AccessAddresses(node, await OptionalAsync(reader, "cluster/status", ct),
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
            ApplyBlocked = blocked
        };
        return (state, changes.Length > 0 ? changes.Replace('\n', ' ') : "");
    }

    public IReadOnlyList<string> GuardedNodes(string datacenterId)
    {
        var prefix = $"{datacenterId}/";
        var now = time.GetUtcNow();
        return [.. _Guards.Where(g => g.Key.StartsWith(prefix, StringComparison.Ordinal) && !NodeNetworkEditRules.Expired(g.Value, now))
            .Select(g => g.Key[prefix.Length..]).Order(StringComparer.Ordinal)];
    }

    /// <summary>"Align names" running on the datacenter: both tools write the same pending file, never together.</summary>
    private string? AlignmentRunning(string datacenterId) =>
        jobs.GetRecent().Any(j => j.DatacenterId == datacenterId && j.Tool == ToolIds.NetworkAlign && !j.IsFinished) ? Messages.NetworkAlign_AlreadyRunning : null;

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

    private NodeNetworkGuardDto RunningGuard(DatacenterRecord datacenter, string node) =>
        Guard(datacenter.Id, node) switch
        {
            null => throw ApiException.InvalidState(F(Messages.NodeNet_NoGuard, node)),
            { Expired: true } => throw ApiException.InvalidState(F(Messages.NodeNet_GuardExpired, node)),
            { } guard => guard
        };

    /// <summary>VMs and containers of the node with a card plugged into the bridge (removal refused).</summary>
    private async Task<IReadOnlyList<string>> GuestsOnBridgeAsync(DatacenterRecord datacenter, string node, string bridge, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var found = new List<string>();
        foreach (var guest in (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => g.Node == node))
        {
            var kind = guest.Type == GuestType.Lxc ? "lxc" : "qemu";
            var config = await OptionalAsync(reader, $"nodes/{E(node)}/{kind}/{guest.VmId}/config", ct);
            if (config.ValueKind == JsonValueKind.Object && config.EnumerateObject().Any(p =>
                    p.Name.StartsWith("net", StringComparison.Ordinal) && p.Name.Length > 3 && p.Name[3..].All(char.IsAsciiDigit)
                    && p.Value.ValueKind == JsonValueKind.String && NetworkAlignmentRules.BridgeOf(p.Value.GetString()!) == bridge))
                found.Add($"{guest.VmId} {guest.Name}".Trim());
        }

        return found;
    }

    // ------------------------------------------------------------------ failures and reverts

    /// <summary>
    ///     The "Apply" call failed: if the changes are still pending, nothing was replaced (timer stopped by "net-keep",
    ///     the pending changes remain); otherwise the file was replaced: old configuration put back right away.
    /// </summary>
    private async Task<string> UndoAfterFailureAsync(DatacenterRecord datacenter, string node, AppUser user, string reason)
    {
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
        var keep = await ssh.RunAsync(datacenter, node, NodeSshCommand.NetKeep, user, _ => Task.CompletedTask, CancellationToken.None,
            auditDetails: F(Messages.NodeNet_AuditDisarm, node), auditAction: AuditActions.NodeNetworkApply);
        if (keep.Success)
            _Guards.TryRemove(Key(datacenter.Id, node), out _);
        return F(Messages.NodeNet_NothingApplied, node, reason);
    }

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

        logger.LogWarning("Réseau de {Node} : retour immédiat impossible ({Error}), la minuterie du nœud le fera", node, revert.Error);
        var at = _Guards.TryGetValue(Key(datacenter.Id, node), out var guard) ? ClockText.Seconds(guard.RevertAt) : "";
        return F(Messages.NodeNet_RevertLater, reason, at);
    }

    /// <summary>Reason for the reload task failure, null if it succeeded or could not be read in time.</summary>
    private async Task<string?> ReloadFailedAsync(DatacenterRecord datacenter, string upid, string node, AppUser user)
    {
        try
        {
            await tracker.TrackAsync(datacenter, upid, F(Messages.NodeNet_TaskApply, node), user);
            using var timeout = new CancellationTokenSource(_ReloadWait);
            var task = await tracker.WaitAsync(upid, timeout.Token);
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
