using System.Diagnostics;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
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
///     reconnected right away. On failure after "Apply", a real rollback (old bridge recreated, reapplied) and the job stops.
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
    ILogger<NetworkAlignmentService> logger) : INetworkAlignmentService
{
    /// <summary>One launch at a time.</summary>
    private static readonly SemaphoreSlim _Launch = new(1, 1);

    private static string E(string value) => Uri.EscapeDataString(value);

    public async Task<NetworkAlignmentDto> GetAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var (nodes, changes, read) = await ProposeAsync(datacenter, ct, fresh: false);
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
            await clients.EnsureArmedAsync(datacenter, user, ct);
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
            var (_, _, read) = await ProposeAsync(datacenter, ct);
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
            await clients.EnsureArmedAsync(datacenter, user, ct);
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
            // Network tab of a node: an applied change waiting for "Keep" would be undone by its timer after the bridges are renamed.
            if (nodeNetwork.GuardedNodes(datacenter.Id) is { Count: > 0 } guarded)
                throw await RefuseAsync(user, datacenter, name, [F(Messages.NetworkAlign_NodeGuardRunning, ObjectList.Block(guarded))]);
            var (_, proposal, _) = await ProposeAsync(datacenter, ct);
            var (accepted, refusals) = NetworkAlignmentRules.Validate(proposal, request.Changes);
            if (refusals.Count > 0)
                throw await RefuseAsync(user, datacenter, name, refusals);

            var phases = new List<JobPhase>
            {
                JobPhase.Of(Messages.NetworkAlign_Phase_Check, [new JobStep(Messages.NetworkAlign_Phase_Check, async (context, token) =>
                {
                    var (_, fresh, _) = await ProposeAsync(datacenter, token);
                    var (again, reasons) = NetworkAlignmentRules.Validate(fresh, request.Changes);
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

    // ------------------------------------------------------------------ job

    /// <summary>
    ///     Steps of a node: prepare (refused if changes are already pending; remove the old bridge, create the new one), apply,
    ///     then check and reconnect all the cards right away (the VMs do not stay cut off), the failed ones listed in the report.
    /// </summary>
    private IReadOnlyList<JobStep> NodeSteps(DatacenterRecord datacenter, AppUser user, string node, IReadOnlyList<AlignmentChange> changes)
    {
        var path = $"nodes/{E(node)}/network";
        var summary = string.Join(", ", changes.Select(c => $"{c.From} → {c.To}"));
        // Network read before any change: what is needed to recreate the old bridge if applying fails.
        var before = default(JsonElement);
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
            new(F(Messages.NetworkAlign_Step_Apply, node), async ct =>
            {
                try
                {
                    return await WriteAsync(datacenter, user, node, $"PUT {path}", w => w.PutAsync(path, ct: ct));
                }
                catch (ApiException ex)
                {
                    throw ApiException.InvalidState(await RollBackAsync(datacenter, user, node, path, changes, before, ex.Message));
                }
            })
            {
                Guard = true,
                Explain = async (message, _) => await RollBackAsync(datacenter, user, node, path, changes, before, message ?? "")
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
                    throw ApiException.InvalidState(await RollBackAsync(datacenter, user, node, path, changes, before, F(Messages.NetworkAlign_NotAnswering, node)));

                inventory.Invalidate(datacenter.Id);
                // Cards reconnected right away, all in this step (running VM: hot change of the bridge, accepted by
                // Proxmox); a failed card does not stop the others, it is listed in the report.
                var failed = new List<string>();
                foreach (var change in changes)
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
            }) { Guard = true }
        ];
    }

    /// <summary>Cards of a VM or a container still on the old bridge, reconnected to the new one (configuration read again).</summary>
    private async Task RewireAsync(DatacenterRecord datacenter, AppUser user, string node, NetworkAlignmentGuestDto guest, string from, string to,
        CancellationToken ct)
    {
        var kind = guest.Type == GuestType.Lxc ? "lxc" : "qemu";
        var config = $"nodes/{E(node)}/{kind}/{guest.VmId}/config";
        var current = await clients.CreateReader(datacenter).GetAsync<JsonElement>(config, ct: ct);
        var form = guest.Keys
            .Select(key => (Key: key, Value: NodeParsers.Text(current, key)))
            .Where(n => n.Value is not null && NetworkAlignmentRules.BridgeOf(n.Value) == from)
            .Select(n => new KeyValuePair<string, string?>(n.Key, NetworkAlignmentRules.Rewrite(n.Value!, from, to)))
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
    ///     The pending changes are cancelled, the network read again; for each bridge already renamed, the new one is removed and the old one
    ///     recreated with its previous configuration, then everything is reapplied. Returns the report message (rolled back, or incomplete:
    ///     network to check).
    /// </summary>
    private async Task<string> RollBackAsync(DatacenterRecord datacenter, AppUser user, string node, string path, IReadOnlyList<AlignmentChange> changes,
        JsonElement before, string reason)
    {
        var ct = CancellationToken.None;
        await CancelPendingAsync(datacenter, user, node, path);
        try
        {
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
            return F(Messages.NetworkAlign_RevertFailed, reason, node);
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

    /// <summary>Online nodes read, proposal with the affected VMs (configurations read on the concerned nodes only).</summary>
    private async Task<(IReadOnlyList<string> Nodes, IReadOnlyList<AlignmentChange> Changes, IReadOnlyList<AlignmentNode> Read)> ProposeAsync(DatacenterRecord datacenter, CancellationToken ct,
        bool fresh = true)
    {
        // Just reading the window does not empty the datacenter caches for everyone; "Apply" and "Pin" read afresh.
        if (fresh)
            inventory.Invalidate(datacenter.Id);
        var reader = clients.CreateReader(datacenter);
        var online = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        var status = await OptionalAsync(reader, "cluster/status", ct);
        var corosync = await OptionalAsync(reader, "cluster/config/nodes", ct);
        var zones = await OptionalAsync(reader, "cluster/sdn/zones", ct);
        var vnets = await OptionalAsync(reader, "cluster/sdn/vnets", ct);
        var nodes = new List<AlignmentNode>();
        foreach (var node in online)
        {
            var envelope = await reader.GetEnvelopeAsync($"nodes/{E(node)}/network", ct);
            var network = envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("data", out var data) ? data : default;
            nodes.Add(new AlignmentNode(node, network, NetworkAlignmentRules.AccessAddresses(node, status, corosync)) { Pending = HasPendingChanges(envelope) });
        }

        var changes = NetworkAlignmentRules.Propose(nodes, NetworkAlignmentRules.SdnBridges(zones), NetworkAlignmentRules.VnetNames(vnets));
        var touched = changes.Select(c => c.Node).ToHashSet(StringComparer.Ordinal);
        var guests = new List<AlignmentGuest>();
        foreach (var guest in (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => touched.Contains(g.Node)))
        {
            var kind = guest.Type == GuestType.Lxc ? "lxc" : "qemu";
            var config = await OptionalAsync(reader, $"nodes/{E(guest.Node)}/{kind}/{guest.VmId}/config", ct);
            if (config.ValueKind != JsonValueKind.Object)
                continue;
            var nets = config.EnumerateObject().Where(p => p.Name.StartsWith("net", StringComparison.Ordinal) && p.Name[3..].All(char.IsAsciiDigit) && p.Name.Length > 3)
                .Where(p => p.Value.ValueKind == JsonValueKind.String)
                .ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
            guests.Add(new AlignmentGuest(guest.Node, guest.VmId, guest.Name, guest.Type, guest.IsRunning, nets));
        }

        return (online, NetworkAlignmentRules.WithGuests(changes, guests), nodes);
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
