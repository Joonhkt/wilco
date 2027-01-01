using System.Diagnostics;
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

/// <summary>"Align names" of the node network (Health, item "Network with different names").</summary>
public interface INetworkAlignmentService
{
    /// <summary>Proposal read again (read-only): changes, affected VMs, excluded ones with their reason.</summary>
    Task<NetworkAlignmentDto> GetAsync(string datacenterId, CancellationToken ct);

    /// <summary>
    ///     Checked lines validated again against the proposal read again, then a job: one node at a time. Arming required, refusals audited.
    /// </summary>
    Task<JobDto> ApplyAsync(string datacenterId, NetworkAlignmentApplyRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     "Pin and restart": nodes validated again against the proposal read again (cards to pin), then the maintenance of each, one at a
    ///     time (pinning through the SSH key, empty, restart, bring back, names verified). Arming required, refusals audited.
    /// </summary>
    Task<JobDto> PinAsync(string datacenterId, NicPinRequest request, AppUser user, CancellationToken ct);

    /// <summary>"Pin and restart" these nodes: destination storages to choose per target node (read-only).</summary>
    Task<IReadOnlyList<ArrivalChoiceDto>> PinArrivalsAsync(string datacenterId, NicPinRequest request, CancellationToken ct);
}

/// <summary>
///     Alignment of the names of the node network: reading of the network of each node, of the access addresses (cluster, corosync), of the SDN
///     bridges and of the VM cards; proposal by <see cref="NetworkAlignmentRules" />. Applying is a job, one node at a time: old bridge
///     removed and new one created with the same configuration (pending), applied (ifreload), node read again and VM and container cards
///     reconnected right away. The rollback timer of the node ("net-guard", maintenance key) is set before applying and stopped once the node
///     answers: a change that cuts the application off comes back by itself. On failure after "Apply", a real rollback (old bridge recreated,
///     reapplied) and the job stops. "Stop" never leaves the cards on a removed bridge, nor a change pending.
///     A node that already has pending changes is refused. Every write goes through the armed client (veto), audited on success as on
///     failure.
/// </summary>
internal sealed class NetworkAlignmentService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IJobRunner jobs,
    IAuditService audit,
    ITaskTracker tracker,
    IMaintenanceService maintenance,
    INodeNetworkEditService nodeNetwork,
    NodeSshService ssh,
    INetworkService networkReport,
    IWilcoAddress wilcoAddress,
    ISettingsService settings,
    TimeProvider time,
    ILogger<NetworkAlignmentService> logger) : INetworkAlignmentService
{
    /// <summary>One launch at a time.</summary>
    private static readonly SemaphoreSlim _Launch = new(1, 1);

    private static string E(string value) => Uri.EscapeDataString(value);

    public async Task<NetworkAlignmentDto> GetAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var (nodes, changes, read, _) = await ProposeAsync(datacenter, ct, fresh: false);
        var cards = await CardsAsync(clients.CreateReader(datacenter), read, ct);
        return new NetworkAlignmentDto { Nodes = nodes, Changes = changes.Select(ToDto).ToList(), Cards = cards.Select(ToDto).ToList() };
    }

    /// <summary>"Pin and restart" these nodes: target storages to choose per target node (VMs with local disks), read-only.</summary>
    public async Task<IReadOnlyList<ArrivalChoiceDto>> PinArrivalsAsync(string datacenterId, NicPinRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await maintenance.NicPinArrivalsAsync(await inventory.GetDatacenterAsync(datacenterId, ct), request.Nodes ?? [], ct);
    }

    public async Task<JobDto> PinAsync(string datacenterId, NicPinRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Nodes is null)
            throw ApiException.Validation(Messages.NetworkAlign_PinNodesMissing);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var name = string.Join(", ", request.Nodes);
        try
        {
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.NicPinning, ct);
        }
        catch (ApiException ex)
        {
            await LogPinAsync(user, datacenter, name, ex.Message, false);
            throw;
        }

        await _Launch.WaitAsync(ct);
        try
        {
            if (jobs.GetRecent().Any(j => j.DatacenterId == datacenter.Id && j.Tool == ToolIds.NetworkAlign && !j.IsFinished))
                throw await RefusePinAsync(user, datacenter, name, [Messages.NetworkAlign_AlreadyRunning]);
            var (_, _, read, _) = await ProposeAsync(datacenter, ct);
            var (accepted, refusals) = NicPinningRules.Validate(await CardsAsync(clients.CreateReader(datacenter), read, ct), request.Nodes);
            if (refusals.Count > 0)
                throw await RefusePinAsync(user, datacenter, name, refusals);
            var plan = accepted.Select(a => new NicPinNode(a.Node, [.. a.Cards.Select(c => $"{c.From}:{c.To}")])).ToList();
            JobDto job;
            try
            {
                job = await maintenance.StartNicPinningAsync(datacenter, plan, request.ArrivalStorages ?? new Dictionary<string, string>(), user, ct);
            }
            catch (ApiException ex)
            {
                await LogPinAsync(user, datacenter, name, ex.Message, false);
                throw;
            }

            await LogPinAsync(user, datacenter, name,
                string.Join(Words.Semicolon, accepted.SelectMany(a => a.Cards.Select(c => $"{c.Node} : {NicPinningRules.Command(c.From, c.To)}"))), true);
            return job;
        }
        finally
        {
            _Launch.Release();
        }
    }

    public async Task<JobDto> ApplyAsync(string datacenterId, NetworkAlignmentApplyRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        // A null item ("changes": [null]) is refused outright: the operation name, the audit and the validation read each line.
        if (request.Changes is null || request.Changes.Any(c => c is null))
            throw ApiException.Validation(Messages.NetworkAlign_NothingChosen);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var name = string.Join(", ", request.Changes.Select(c => $"{c.Node}:{c.From}→{c.To}"));
        try
        {
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForTool(ToolIds.NetworkAlign), ct);
        }
        catch (ApiException ex)
        {
            await LogAsync(user, datacenter, name, ex.Message, false);
            throw;
        }

        await _Launch.WaitAsync(ct);
        try
        {
            if (jobs.GetRecent().Any(j => j.DatacenterId == datacenter.Id && j.Tool == ToolIds.NetworkAlign && !j.IsFinished))
                throw await RefuseAsync(user, datacenter, name, [Messages.NetworkAlign_AlreadyRunning]);
            // A maintenance (including "Pin and restart") is running: a net-apply + ifreload on a pinned node not yet restarted would break its network.
            if (jobs.GetRecent().FirstOrDefault(j => j.DatacenterId == datacenter.Id && j.Tool == ToolIds.Maintenance && !j.IsFinished) is { } maintenance)
                throw await RefuseAsync(user, datacenter, name, [F(Messages.NetworkAlign_MaintenanceRunning, maintenance.Title)]);
            if (Blocked(datacenter) is { } blocked)
                throw await RefuseAsync(user, datacenter, name, [blocked]);
            var (_, proposal, _, unread) = await ProposeAsync(datacenter, ct);
            if (unread.Count > 0)
                throw await RefuseAsync(user, datacenter, name, unread);
            var (accepted, refusals) = NetworkAlignmentRules.Validate(proposal, request.Changes);
            if (refusals.Count > 0)
                throw await RefuseAsync(user, datacenter, name, refusals);
            if (await NoRollbackAsync(datacenter, accepted, ct) is { Count: > 0 } unguarded)
                throw await RefuseAsync(user, datacenter, name, unguarded);
            if (await HaRefusalsAsync(datacenter, accepted, ct) is { Count: > 0 } watched)
                throw await RefuseAsync(user, datacenter, name, watched);

            var phases = new List<JobPhase>
            {
                JobPhase.Of(Messages.NetworkAlign_Phase_Check, [new JobStep(Messages.NetworkAlign_Phase_Check, async (context, token) =>
                {
                    var (_, fresh, _, missing) = await ProposeAsync(datacenter, token);
                    var (again, reasons) = NetworkAlignmentRules.Validate(fresh, request.Changes);
                    reasons = [.. reasons, .. missing, .. await NoRollbackAsync(datacenter, again, token), .. await HaRefusalsAsync(datacenter, again, token)];
                    if (Blocked(datacenter) is { } since)
                        reasons = [.. reasons, since];
                    if (reasons.Count > 0)
                        throw await RefuseAsync(user, datacenter, name, reasons);
                    await context.ReportAsync(F(Messages.NetworkAlign_Checked, again.Count));
                    return null;
                }) { Guard = true }])
            };
            phases.AddRange(accepted.GroupBy(c => c.Node, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => JobPhase.Of(F(Messages.NetworkAlign_Phase_Node, g.Key), NodeSteps(datacenter, user, g.Key, g.ToList()))));
            return await jobs.StartPhasesAsync(ToolIds.NetworkAlign, F(Messages.NetworkAlign_Title, datacenter.Name), datacenter, user, phases,
                AppLinks.Datacenter(datacenter.Id));
        }
        finally
        {
            _Launch.Release();
        }
    }

    /// <summary>
    ///     Reason not to rename now: a change of the Network tab of a node waits for "Keep" (its timer would undo the renamed bridges), or an SDN
    ///     job runs (it reloads every node and would apply the bridges between their removal and their creation).
    /// </summary>
    private string? Blocked(DatacenterRecord datacenter)
    {
        if (nodeNetwork.GuardedNodes(datacenter.Id) is { Count: > 0 } guarded)
            return F(Messages.NetworkAlign_NodeGuardRunning, ObjectList.Block(guarded));
        return jobs.GetRecent().FirstOrDefault(j => j.DatacenterId == datacenter.Id && j.Tool == ToolIds.Sdn && !j.IsFinished) is { } sdn
            ? F(Messages.NetworkAlign_SdnRunning, sdn.Title)
            : null;
    }

    // ------------------------------------------------------------------ job

    /// <summary>
    ///     Steps of a node: prepare (refused if changes are already pending; remove the old bridge, create the new one), set the rollback timer
    ///     and apply, then check, stop the timer and reconnect all the cards right away (the VMs do not stay cut off), the failed ones listed in
    ///     the report. Steps tied together: "Stop" cancels what is only pending, and what is applied is always reconnected.
    /// </summary>
    private IReadOnlyList<JobStep> NodeSteps(DatacenterRecord datacenter, AppUser user, string node, IReadOnlyList<AlignmentChange> changes)
    {
        var path = $"nodes/{E(node)}/network";
        var summary = string.Join(", ", changes.Select(c => $"{c.From} → {c.To}"));
        // Network read before any change: what is needed to recreate the old bridge if applying fails.
        var before = default(JsonElement);
        // Rollback timer running on the node: when it puts the old network back (null: not set).
        DateTimeOffset? revertAt = null;
        return
        [
            new(F(Messages.NetworkAlign_Step_Prepare, node, summary), async ct =>
            {
                var envelope = await clients.CreateReader(datacenter).GetEnvelopeAsync(path, ct);
                if (HasPendingChanges(envelope))
                    throw ApiException.InvalidState(F(Messages.NetworkAlign_Refused, NetworkAlignmentRules.Reason(AlignmentExclusion.Pending, "")));
                before = envelope.TryGetProperty("data", out var data) ? data : default;
                try
                {
                    foreach (var change in changes)
                    {
                        var form = NetworkAlignmentRules.CreateForm(before, change.From, change.To);
                        await WriteAsync(datacenter, user, node, $"DELETE {path}/{change.From}", w => w.DeleteAsync($"{path}/{E(change.From)}", ct: ct));
                        await WriteAsync(datacenter, user, node, $"POST {path} {string.Join(' ', form.Select(kv => $"{kv.Key}={kv.Value}"))}",
                            w => w.PostAsync(path, form, ct));
                    }
                }
                catch (ApiException ex)
                {
                    // Nothing applied: cancelling the pending changes is enough (there was no other change in them, checked above).
                    await CancelPendingAsync(datacenter, user, node, path);
                    throw ApiException.InvalidState(F(Messages.NetworkAlign_Reverted, ex.Message));
                }
                catch (OperationCanceledException)
                {
                    // Job interrupted between the removal of the old bridge and the creation of the new one: the pending changes are cancelled too, otherwise the
                    // node keeps "bridge removed" pending (next "Align" refused, bridge removed for real at the first "Apply").
                    await CancelPendingAsync(datacenter, user, node, path);
                    throw;
                }

                return null;
            }) { Guard = true },
            new(F(Messages.NetworkAlign_Step_Apply, node), async (context, ct) =>
            {
                if (context.Interrupted.IsCancellationRequested)
                {
                    await CancelPendingAsync(datacenter, user, node, path);
                    throw new JobStepSkippedException(Messages.NetworkAlign_Stopped);
                }

                try
                {
                    revertAt = await SetTimerAsync(datacenter, user, node, summary, ct);
                }
                catch (Exception ex) when (ex is ApiException or OperationCanceledException)
                {
                    // Nothing applied without the timer (the node also refuses it when another change already waits for "Keep").
                    await CancelPendingAsync(datacenter, user, node, path);
                    throw;
                }

                try
                {
                    return await WriteAsync(datacenter, user, node, $"PUT {path}", w => w.PutAsync(path, ct: ct));
                }
                catch (ApiException ex)
                {
                    throw ApiException.InvalidState(await RollBackAsync(datacenter, user, node, path, changes, before, ex.Message, revertAt));
                }
            })
            {
                Guard = true,
                WithPrevious = true,
                Explain = async (message, _) => await RollBackAsync(datacenter, user, node, path, changes, before, message ?? "", revertAt)
            },
            new(F(Messages.NetworkAlign_Step_Control, node), async (context, ct) =>
            {
                JsonElement network;
                try
                {
                    network = await clients.CreateReader(datacenter).GetAsync<JsonElement>(path, ct: ct);
                }
                catch (ApiException)
                {
                    network = default;
                }

                if (network.ValueKind != JsonValueKind.Array || changes.Any(c => !NetworkAlignmentRules.Applied(network, c.From, c.To)))
                    throw ApiException.InvalidState(await RollBackAsync(datacenter, user, node, path, changes, before, F(Messages.NetworkAlign_NotAnswering, node), revertAt));

                // Timer stopped before any card moves: fired afterwards, it would bring the old bridge back under cards already on the new one.
                if (revertAt is not null && await KeepAsync(datacenter, user, node) is { } notKept)
                    throw ApiException.InvalidState(await RollBackAsync(datacenter, user, node, path, changes, before, notKept, revertAt));
                revertAt = null;

                inventory.Invalidate(datacenter.Id);
                // Cards reconnected right away, all in this step (running VM: hot change of the bridge, accepted by
                // Proxmox); a failed card does not stop the others, it is listed in the report.
                var failed = new List<string>();
                foreach (var change in await WithArrivalsAsync(datacenter, node, changes, ct))
                {
                    foreach (var guest in change.Guests)
                    {
                        try
                        {
                            await RewireAsync(datacenter, user, node, guest, change.From, change.To, ct);
                        }
                        catch (ApiException ex)
                        {
                            failed.Add($"{guest.VmId} {guest.Name}".Trim() + $" ({change.From} → {change.To} : {ex.Message})");
                        }
                    }
                }

                await context.ReportAsync(F(Messages.NetworkAlign_Checked, changes.Count));
                if (failed.Count > 0)
                    context.Warn(F(Messages.NetworkAlign_NotRewired, string.Join(Words.Semicolon, failed)));
                return null;
            }) { Guard = true, WithPrevious = true }
        ];
    }

    /// <summary>Nodes of the changes without a possible automatic rollback (no maintenance key, script too old): nothing is written there.</summary>
    private async Task<IReadOnlyList<string>> NoRollbackAsync(DatacenterRecord datacenter, IEnumerable<AlignmentChange> changes, CancellationToken ct)
    {
        var ready = await ssh.IsReadyAsync(ct);
        var joined = await ssh.JoinedAsync(datacenter.Id, ct);
        return
        [
            .. changes.Select(c => c.Node).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .SelectMany(n => NodeNetworkEditRules.ApplyRefusals(n, true, ready && joined.ContainsKey(n), joined.GetValueOrDefault(n), null, null))
        ];
    }

    /// <summary>Nodes of the changes that HA would restart if the change cut them off (<see cref="INodeNetworkEditService.HaRefusalAsync" />): nothing is written.</summary>
    private async Task<IReadOnlyList<string>> HaRefusalsAsync(DatacenterRecord datacenter, IEnumerable<AlignmentChange> changes, CancellationToken ct)
    {
        var refusals = new List<string>();
        foreach (var node in changes.Select(c => c.Node).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if ((await nodeNetwork.HaRefusalAsync(datacenter, node, ct)).Reason is { } reason)
                refusals.Add(reason);
        }

        return refusals;
    }

    /// <summary>
    ///     Rollback timer set on the node through the maintenance key before applying; returns when the old network comes back by itself. No key,
    ///     script too old or refusal of the node: nothing is applied.
    /// </summary>
    private async Task<DateTimeOffset> SetTimerAsync(DatacenterRecord datacenter, AppUser user, string node, string summary, CancellationToken ct)
    {
        var version = (await ssh.JoinedAsync(datacenter.Id, ct)).GetValueOrDefault(node);
        var seconds = (int)settings.GetInteger(NoeudsSettings.NetworkRevertSeconds);
        if (version is null or < NodeSshRules.NetGuardSince || !await ssh.IsReadyAsync(ct))
            throw ApiException.InvalidState(F(Messages.NodeNet_OldScript, node, NodeSshRules.NetGuardSince));
        var argument = NodeSshRules.NetApplyArgument(seconds) ?? throw ApiException.InvalidState(F(Messages.NodeNet_GuardFailed, node, seconds));
        var guard = await ssh.RunAsync(datacenter, node, NodeSshCommand.NetGuard, user, _ => Task.CompletedTask, ct, argument,
            auditDetails: F(Messages.NodeNet_AuditGuard, node, seconds, summary), auditAction: AuditActions.NetworkAlign);
        if (!guard.Success)
            throw ApiException.InvalidState(F(Messages.NodeNet_GuardFailed, node, guard.ErrorAndTail()));
        return time.GetUtcNow().AddSeconds(seconds);
    }

    /// <summary>Applied network kept on the node (timer stopped); returns the reason if it could not be.</summary>
    private async Task<string?> KeepAsync(DatacenterRecord datacenter, AppUser user, string node)
    {
        try
        {
            var keep = await ssh.RunAsync(datacenter, node, NodeSshCommand.NetKeep, user, _ => Task.CompletedTask, CancellationToken.None,
                auditDetails: F(Messages.NodeNet_AuditKeep, node), auditAction: AuditActions.NetworkAlign);
            return keep.Success ? null : $"{node} : {keep.ErrorAndTail()}";
        }
        catch (ApiException ex)
        {
            return $"{node} : {ex.Message}";
        }
    }

    /// <summary>
    ///     Guests to reconnect, read again on the node once the bridges are renamed: a VM created or migrated there since the plan is on the old
    ///     bridge too. Those of the plan that cannot be read any more stay in the list (reported as not reconnected).
    /// </summary>
    private async Task<IReadOnlyList<AlignmentChange>> WithArrivalsAsync(DatacenterRecord datacenter, string node, IReadOnlyList<AlignmentChange> changes,
        CancellationToken ct)
    {
        IReadOnlyList<AlignmentChange> fresh;
        try
        {
            fresh = NetworkAlignmentRules.WithGuests(changes, (await CardsOfGuestsAsync(datacenter, new HashSet<string>([node], StringComparer.Ordinal), ct)).Read);
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Alignement réseau de {Node} : VM non relues ({Error}), celles du plan sont rebranchées", node, ex.Message);
            return changes;
        }

        return
        [
            .. fresh.Zip(changes, (now, planned) => now with
            {
                Guests = [.. now.Guests.Concat(planned.Guests.Where(p => now.Guests.All(g => g.VmId != p.VmId))).OrderBy(g => g.VmId)]
            })
        ];
    }

    /// <summary>Cards of a VM or a container still on the old bridge, reconnected to the new one (configuration read again).</summary>
    private async Task RewireAsync(DatacenterRecord datacenter, AppUser user, string node, NetworkAlignmentGuestDto guest, string from, string to,
        CancellationToken ct)
    {
        var kind = guest.Type == GuestType.Lxc ? "lxc" : "qemu";
        var config = $"nodes/{E(node)}/{kind}/{guest.VmId}/config";
        var current = await clients.CreateReader(datacenter).GetAsync<JsonElement>(config, ct: ct);
        var form = NetworkAlignmentRules.CardsOn(current, from)
            .Select(key => new KeyValuePair<string, string?>(key, NetworkAlignmentRules.Rewrite(NodeParsers.Text(current, key)!, from, to)))
            .ToList();
        if (form.Count > 0)
            await WriteAsync(datacenter, user, node, $"PUT {config} {string.Join(' ', form.Select(kv => $"{kv.Key}={kv.Value}"))}",
                w => w.PutAsync(config, form, ct));
    }

    /// <summary>"changes" attribute of GET /nodes/{node}/network: changes are waiting to be applied.</summary>
    internal static bool HasPendingChanges(JsonElement envelope) =>
        envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("changes", out var changes)
        && changes.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) && (changes.ValueKind != JsonValueKind.String || changes.GetString() is { Length: > 0 });

    /// <summary>Pending changes of the node cancelled (DELETE /nodes/{node}/network), audited; an error here does not hide another.</summary>
    private async Task<bool> CancelPendingAsync(DatacenterRecord datacenter, AppUser user, string node, string path)
    {
        try
        {
            await WriteAsync(datacenter, user, node, $"DELETE {path}", w => w.DeleteAsync(path, ct: CancellationToken.None));
            return true;
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Alignement réseau de {Node} : annulation impossible : {Error}", node, ex.Message);
            return false;
        }
    }

    /// <summary>
    ///     Real rollback after "Apply": Proxmox replaces the file before reloading, so cancelling the pending changes is not enough.
    ///     The pending changes are cancelled; the node puts its kept file back itself when its timer is set (<paramref name="revertAt" />), otherwise
    ///     the network is read again; for each bridge already renamed, the new one is removed and the old one
    ///     recreated with its previous configuration, then everything is reapplied. Returns the report message (rolled back, or incomplete:
    ///     network to check, or put back by the timer of the node).
    /// </summary>
    private async Task<string> RollBackAsync(DatacenterRecord datacenter, AppUser user, string node, string path, IReadOnlyList<AlignmentChange> changes,
        JsonElement before, string reason, DateTimeOffset? revertAt)
    {
        var ct = CancellationToken.None;
        await CancelPendingAsync(datacenter, user, node, path);
        try
        {
            if (revertAt is { } timer)
            {
                var revert = await ssh.RunAsync(datacenter, node, NodeSshCommand.NetRevert, user, _ => Task.CompletedTask, ct,
                    auditDetails: F(Messages.NodeNet_AuditRevert, node), auditAction: AuditActions.NetworkAlign);
                // The node is still putting its own file back: writing the bridges now would cross it.
                var told = revert.Success ? F(Messages.NetworkAlign_Reverted, reason) : revert.ExitCode switch
                {
                    NodeSshRules.NetBusyExit => F(Messages.NodeNet_RevertLater, $"{reason}.", ClockText.Seconds(timer)),
                    NodeSshRules.NetNotInServiceExit => $"{reason}. {F(Messages.NodeNet_NotInService, node)}",
                    _ => null
                };
                if (told is not null)
                {
                    inventory.Invalidate(datacenter.Id);
                    return told;
                }
            }

            var network = await clients.CreateReader(datacenter).GetAsync<JsonElement>(path, ct: ct);
            var renamed = changes.Where(c => NetworkAlignmentRules.Applied(network, c.From, c.To)).ToList();
            foreach (var change in renamed)
            {
                var form = NetworkAlignmentRules.CreateForm(before, change.From, change.From);
                await WriteAsync(datacenter, user, node, $"DELETE {path}/{change.To}", w => w.DeleteAsync($"{path}/{E(change.To)}", ct: ct));
                await WriteAsync(datacenter, user, node, $"POST {path} {string.Join(' ', form.Select(kv => $"{kv.Key}={kv.Value}"))}",
                    w => w.PostAsync(path, form, ct));
            }

            if (renamed.Count > 0)
                await WriteAsync(datacenter, user, node, $"PUT {path}", w => w.PutAsync(path, ct: ct));
            inventory.Invalidate(datacenter.Id);
            return F(Messages.NetworkAlign_Reverted, reason);
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Alignement réseau de {Node} : retour en arrière incomplet : {Error}", node, ex.Message);
            await CancelPendingAsync(datacenter, user, node, path);
            return revertAt is { } at ? F(Messages.NodeNet_RevertLater, $"{reason}.", ClockText.Seconds(at)) : F(Messages.NetworkAlign_RevertFailed, reason, node);
        }
    }

    /// <summary>Write through the armed client, audited on success as on failure; returns the UPID of a task (awaited by the job).</summary>
    private async Task<string?> WriteAsync(DatacenterRecord datacenter, AppUser user, string node, string details, Func<ProxmoxClient, Task<string?>> write)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = node, Datacenter = datacenter, Details = details };
        try
        {
            var upid = await write(clients.CreateWriter(datacenter, user));
            await audit.LogAsync(user, AuditActions.NetworkAlign, AuditEntityTypes.Datacenter, datacenter.Id, context with { Duration = stopwatch.Elapsed, Upid = upid });
            logger.LogInformation("Alignement réseau de {Datacenter} : {Details} par {User}", datacenter.Name, details, user.Email);
            // Task followed (task banner), awaited by the job.
            if (upid is not null)
                await tracker.TrackAsync(datacenter, upid, F(Messages.NetworkAlign_Title, datacenter.Name), user);
            return upid;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.NetworkAlign, AuditEntityTypes.Datacenter, datacenter.Id, context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }

    private async Task LogAsync(AppUser user, DatacenterRecord datacenter, string name, string details, bool success) =>
        await audit.LogAsync(user, AuditActions.NetworkAlign, AuditEntityTypes.Datacenter, datacenter.Id,
            new AuditContext { EntityName = name, Datacenter = datacenter, Success = success, Details = details });

    private async Task LogPinAsync(AppUser user, DatacenterRecord datacenter, string name, string details, bool success) =>
        await audit.LogAsync(user, AuditActions.NicPinning, AuditEntityTypes.Datacenter, datacenter.Id,
            new AuditContext { EntityName = name, Datacenter = datacenter, Success = success, Details = details });

    private async Task<ApiException> RefusePinAsync(AppUser user, DatacenterRecord datacenter, string name, IReadOnlyList<string> reasons)
    {
        var refusal = F(Messages.NicPin_Refused, string.Join(Words.Semicolon, reasons));
        await LogPinAsync(user, datacenter, name, refusal, false);
        return ApiException.InvalidState(refusal);
    }

    private async Task<ApiException> RefuseAsync(AppUser user, DatacenterRecord datacenter, string name, IReadOnlyList<string> reasons)
    {
        var refusal = F(Messages.NetworkAlign_Refused, string.Join(Words.Semicolon, reasons));
        await LogAsync(user, datacenter, name, refusal, false);
        return ApiException.InvalidState(refusal);
    }

    // ------------------------------------------------------------------ lecture

    /// <summary>
    ///     Online nodes read, proposal with the affected VMs (configurations read on the concerned nodes only). "Unread": what could not be read
    ///     (access addresses, SDN, cards of a VM) and could exclude a bridge or be left on a bridge that goes away; nothing is renamed then.
    /// </summary>
    private async Task<(IReadOnlyList<string> Nodes, IReadOnlyList<AlignmentChange> Changes, IReadOnlyList<AlignmentNode> Read, IReadOnlyList<string> Unread)> ProposeAsync(
        DatacenterRecord datacenter, CancellationToken ct, bool fresh = true)
    {
        // Just reading the window does not empty the datacenter caches for everyone; "Apply" and "Pin" read afresh.
        if (fresh)
            inventory.Invalidate(datacenter.Id);
        var reader = clients.CreateReader(datacenter);
        var online = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        var unread = new List<string>();
        var status = await NeededAsync("cluster/status");
        var corosync = await OptionalAsync(reader, "cluster/config/nodes", ct);
        var zones = await NeededAsync("cluster/sdn/zones");
        var vnets = await NeededAsync("cluster/sdn/vnets");
        var nodes = new List<AlignmentNode>();
        foreach (var node in online)
        {
            var envelope = await reader.GetEnvelopeAsync($"nodes/{E(node)}/network", ct);
            var network = envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("data", out var data) ? data : default;
            nodes.Add(new AlignmentNode(node, network, NetworkAlignmentRules.AccessAddresses(node, status, corosync)) { Pending = HasPendingChanges(envelope) });
        }

        var changes = NetworkAlignmentRules.Propose(nodes, NetworkAlignmentRules.SdnBridges(zones), NetworkAlignmentRules.VnetNames(vnets));
        var touched = changes.Select(c => c.Node).ToHashSet(StringComparer.Ordinal);
        var (cards, unreadGuests) = await CardsOfGuestsAsync(datacenter, touched, ct);
        if (GuestCards.Refusal(unreadGuests) is { } refusal)
            unread.Add(refusal);
        var withGuests = NetworkAlignmentRules.WithGuests(changes, cards);
        return (online, touched.Count == 0 ? withGuests : NetworkAlignmentRules.WithoutWilco(withGuests, await WilcoGuests.ReadAsync(networkReport, wilcoAddress, datacenter, fresh, logger, ct)), nodes, unread);

        // Read that must succeed before a change; Proxmox without the SDN (or older than it) does not know the path.
        async Task<JsonElement> NeededAsync(string path)
        {
            try
            {
                return await reader.GetAsync<JsonElement>(path, ct: ct);
            }
            catch (ApiException ex)
            {
                if (ex is not ProxmoxApiException { ProxmoxStatus: 404 or 501 })
                    unread.Add(F(Messages.NetworkAlign_Unread, path, ex.Message));
                return default;
            }
        }
    }

    /// <summary>Network cards of the VMs and containers of these nodes, and the names of those whose configuration could not be read.</summary>
    private async Task<(IReadOnlyList<AlignmentGuest> Read, IReadOnlyList<string> Unread)> CardsOfGuestsAsync(DatacenterRecord datacenter, IReadOnlySet<string> nodes,
        CancellationToken ct)
    {
        var (read, unread) = await GuestCards.ReadAsync(clients.CreateReader(datacenter), (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => nodes.Contains(g.Node)),
            settings.GetInteger(OperationsSettings.BulkParallelism), ct);
        return ([.. read.Select(r => new AlignmentGuest(r.Guest.Node, r.Guest.VmId, r.Guest.Name, r.Guest.Type, r.Guest.IsRunning, NetworkAlignmentRules.Nets(r.Config)))],
            unread);
    }

    /// <summary>Physical cards to pin; a node older than Proxmox VE 9 (version read) does not have the tool: its cards are excluded.</summary>
    private static async Task<IReadOnlyList<NicPinChange>> CardsAsync(ProxmoxClient reader, IReadOnlyList<AlignmentNode> read, CancellationToken ct)
    {
        var cards = NicPinningRules.Propose(read);
        var withoutTool = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in cards.Select(c => c.Node).Distinct(StringComparer.Ordinal))
        {
            if (NicPinningRules.PveMajor(await OptionalAsync(reader, $"nodes/{E(node)}/version", ct)) is < 9)
                withoutTool.Add(node);
        }

        return withoutTool.Count == 0 ? cards : NicPinningRules.Propose(read, withoutTool);
    }

    private static NetworkCardPinDto ToDto(NicPinChange card) => new()
    {
        Node = card.Node, From = card.From, To = card.To, Command = NicPinningRules.Command(card.From, card.To),
        Excluded = card.Excluded is { } why ? NicPinningRules.Reason(why, card.To) : null
    };

    private static NetworkAlignmentChangeDto ToDto(AlignmentChange change) => new()
    {
        Node = change.Node, From = change.From, To = change.To, Guests = change.Guests, Taken = change.Taken, Addresses = change.Addresses,
        Excluded = change.Excluded is { } why ? NetworkAlignmentRules.Reason(why, change.To) : null
    };
}
