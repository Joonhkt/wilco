using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Node whose CPU governor is not the wanted one ("CPU governor" check of the Health page).</summary>
public sealed record GovernorDeviation(string Node, string Current, string Wanted, bool Chosen, GovernorCause Cause = GovernorCause.Unknown);

public interface INodeTuningService
{
    /// <summary>
    ///     Nodes of a datacenter (or the PBS): governor, subscription banner and script, read through the SSH key on the joined nodes.
    /// </summary>
    Task<NodeTuningListDto> GetAsync(EndpointKind kind, string endpointId, AppUser user, CancellationToken ct);

    /// <summary>Sets the CPU governor of a node (kept on restart) and remembers it for the node: arming, audit.</summary>
    /// <summary>
    ///     Sets the governor of a node and keeps it on restart. Remembered for this node, unless <paramref name="followDefault" />: the governor
    ///     from
    ///     Settings is applied and the node follows the setting again.
    /// </summary>
    Task<NodeTuningDto> SetGovernorAsync(string datacenterId, string node, string governor, AppUser user, bool followDefault, CancellationToken ct);

    /// <summary>Removes the "no subscription" banner of a node or a PBS and remembers to apply it again after each update: arming, audit.</summary>
    Task<NodeTuningDto> RemoveNagAsync(EndpointKind kind, string endpointId, string node, AppUser user, CancellationToken ct);

    /// <summary>"CPU governor" check of the Health page: online and joined nodes that differ, unreadable nodes.</summary>
    Task<(IReadOnlyList<GovernorDeviation> Deviations, IReadOnlyList<LocalText> Skipped)> GovernorDeviationsAsync(DatacenterRecord datacenter,
        IReadOnlyList<NodeSummary> nodes, CancellationToken ct);

    /// <summary>
    ///     "SSH key script" check of Health: joined nodes and their version read at the last contact (nothing is read again); empty
    ///     without a key.
    /// </summary>
    Task<IReadOnlyDictionary<string, int?>> ScriptVersionsAsync(string endpointId, CancellationToken ct);

    /// <summary>
    ///     Output of <c>corosync-cfgtool -s</c> of each online and joined node whose script knows it (read-only);
    ///     an unreadable node is absent (nothing is asserted), empty without an SSH key.
    /// </summary>
    Task<IReadOnlyDictionary<string, string>> CorosyncLinkOutputsAsync(DatacenterRecord datacenter, IReadOnlyList<NodeSummary> nodes, CancellationToken ct);

    /// <summary>
    ///     Clock offset of each online and joined node with its time source, in milliseconds (<c>chronyc tracking</c>, read-only); an unreadable
    ///     node (without chrony, old script) is absent; empty without an SSH key.
    /// </summary>
    Task<IReadOnlyDictionary<string, double>> ClockOffsetsAsync(DatacenterRecord datacenter, IReadOnlyList<NodeSummary> nodes, CancellationToken ct);

    /// <summary>
    ///     Negotiated speed (Mb/s) of each physical card of a node, read by the SSH script ("nic-speeds", read-only); empty if
    ///     the key is missing, the node is not joined, its script is older or the reading fails (the page then shows nothing).
    /// </summary>
    Task<IReadOnlyDictionary<string, int>> NicSpeedsAsync(string datacenterId, string node, CancellationToken ct);
}

/// <summary>
///     Tunings of the nodes and PBS through the maintenance SSH key (Tools › Tunings): CPU governor chosen per node
///     (performance by default, setting), "no subscription" banner removed and applied again after each update launched by
///     the application. Only the nodes already joined (key tried in Integrations) are read or set: never a first contact here. The
///     choices are kept in the database (<see cref="NodePreferenceRow" />); each setting goes through <see cref="NodeSshService.RunAsync" />
///     (arming veto, audit, script update if needed).
/// </summary>
internal sealed class NodeTuningService(
    NodeSshService ssh,
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IInventoryService inventory,
    IDbContextFactory<WilcoDbContext> contexts,
    ISettingsService settings,
    IOptions<WilcoOptions> options,
    TimeProvider time,
    HealthAfterChange health) : INodeTuningService
{
    /// <summary>Governor from the "Optimisations: proposed CPU governor" setting.</summary>
    private string DefaultGovernor => NodeTuningRules.Wanted(null, settings.GetText(MaintenanceSettings.DefaultGovernor));

    public async Task<NodeTuningListDto> GetAsync(EndpointKind kind, string endpointId, AppUser user, CancellationToken ct)
    {
        var endpoint = await EndpointAsync(kind, endpointId, ct);
        var hasKey = await ssh.IsReadyAsync(ct);
        var joined = await ssh.JoinedAsync(endpoint.Id, ct);
        var preferences = await PreferencesAsync(endpoint.Id, ct);
        IReadOnlyList<(string Name, bool Online)> nodes = kind == EndpointKind.Pbs
            ? [(NodeSshRules.PbsNode, true)]
            : (await inventory.GetNodesAsync(endpoint, ct)).Select(n => (n.Name, n.Online)).OrderBy(n => n.Name, StringComparer.Ordinal).ToList();
        var rows = await BoundedParallel.MapAsync(nodes, 8, n =>
            ReadAsync(endpoint, n.Name, n.Online, hasKey, joined.TryGetValue(n.Name, out var version), version, preferences.GetValueOrDefault(n.Name), user, ct), ct);
        return new NodeTuningListDto
        {
            EndpointId = endpoint.Id, EndpointName = endpoint.Name, Kind = endpoint.Kind, HasKey = hasKey, Simulated = options.Value.SimulatedNodeShell,
            DefaultGovernor = DefaultGovernor, Nodes = rows
        };
    }

    public async Task<NodeTuningDto> SetGovernorAsync(string datacenterId, string node, string governor, AppUser user, bool followDefault,
        CancellationToken ct)
    {
        if (followDefault)
            governor = DefaultGovernor;
        if (NodeValidator.Governor(governor) is { } invalid)
            throw ApiException.Validation(invalid);
        var endpoint = await EndpointAsync(EndpointKind.Pve, datacenterId, ct);
        await ssh.EnsureJoinedAsync(endpoint, node, ct);

        // Governor offered by the node? Read again first (the script checks it too): a clear refusal rather than an error code.
        var facts = await FactsAsync(endpoint, node, user, ct);
        if (NodeTuningRules.Refusal(facts, governor, node) is { } refusal)
            throw ApiException.InvalidState(refusal);

        var run = await ssh.RunAsync(endpoint, node, NodeSshCommand.Governor, user, _ => Task.CompletedTask, ct, governor);
        if (!run.Success)
            throw ApiException.ConnectorUnavailable(run.Error ?? "", run.Tail);
        await SavePreferenceAsync(endpoint.Id, node, user, p => p.Governor = followDefault ? null : governor, ct);
        // "Governor" item of Health: checked again in the background, like after the other actions that fix an item.
        health.Request(endpoint.Id);
        return await RowAsync(endpoint, node, user, ct);
    }

    public async Task<NodeTuningDto> RemoveNagAsync(EndpointKind kind, string endpointId, string node, AppUser user, CancellationToken ct)
    {
        var endpoint = await EndpointAsync(kind, endpointId, ct);
        node = kind == EndpointKind.Pbs ? NodeSshRules.PbsNode : node;
        await ssh.EnsureJoinedAsync(endpoint, node, ct);
        var run = await ssh.RunAsync(endpoint, node, NodeSshCommand.NagRemove, user, _ => Task.CompletedTask, ct);
        if (!run.Success)
            throw ApiException.ConnectorUnavailable(run.Error ?? "", run.Tail);
        await SavePreferenceAsync(endpoint.Id, node, user, p => p.RemoveSubscriptionNag = true, ct);
        return await RowAsync(endpoint, node, user, ct);
    }

    /// <summary>Removing the banner has been requested for this node: maintenance applies it again after the update.</summary>
    internal async Task<bool> WantsNagRemovalAsync(string endpointId, string node, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.NodePreferences.AnyAsync(p => p.DatacenterId == endpointId && p.Node == node && p.RemoveSubscriptionNag, ct);
    }

    /// <summary>
    ///     Applies the banner removal again after an update (the proxmox-widget-toolkit package may have put it back): arming, audit.
    /// </summary>
    internal Task<NodeSshRun> ReapplyNagAsync(DatacenterRecord endpoint, string node, AppUser user, Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct) =>
        ssh.RunAsync(endpoint, node, NodeSshCommand.NagRemove, user, onLines, ct);

    /// <summary>
    ///     "CPU governor" check of the Health page: online and joined nodes whose governor is not the wanted one (chosen for them,
    ///     otherwise the one of the setting). Without an SSH key, nothing is read or reported; an unreadable node (unreachable, script too old)
    ///     goes into the
    ///     checks not done.
    /// </summary>
    public async Task<(IReadOnlyList<GovernorDeviation> Deviations, IReadOnlyList<LocalText> Skipped)> GovernorDeviationsAsync(DatacenterRecord datacenter,
        IReadOnlyList<NodeSummary> nodes, CancellationToken ct)
    {
        if (!await ssh.IsReadyAsync(ct))
            return ([], []);
        var joined = await ssh.JoinedAsync(datacenter.Id, ct);
        var preferences = await PreferencesAsync(datacenter.Id, ct);
        var fallback = DefaultGovernor;
        var reads = await BoundedParallel.MapAsync(nodes.Where(n => n.Online && joined.ContainsKey(n.Name)).OrderBy(n => n.Name, StringComparer.Ordinal), 8, async n =>
        {
            var run = await ssh.RunAsync(datacenter, n.Name, NodeSshCommand.Facts, AppUser.System, _ => Task.CompletedTask, ct);
            return (n.Name, run, Facts: run.Success ? NodeTuningRules.ParseFacts(run.Output) : null);
        }, ct);
        var deviations = new List<GovernorDeviation>();
        var skipped = new List<LocalText>();
        foreach (var (node, run, facts) in reads)
        {
            if (facts is null)
            {
                skipped.Add(LocalText.Format(() => Messages.Sante_GovernorSkipped, datacenter.Name, node,
                    run.ErrorText ?? (run.Error is { } error ? (LocalText)error : new LocalText(() => Messages.NodeTuning_FactsUnreadable))));
                continue;
            }

            var chosen = preferences.GetValueOrDefault(node)?.Governor;
            var wanted = NodeTuningRules.Wanted(chosen, fallback);
            if (NodeTuningRules.Deviates(facts, wanted))
                deviations.Add(new GovernorDeviation(node, facts.Governor!, wanted, chosen is not null, NodeTuningRules.CauseOf(facts, wanted)));
        }

        return (deviations, skipped);
    }

    public async Task<IReadOnlyDictionary<string, string>> CorosyncLinkOutputsAsync(DatacenterRecord datacenter, IReadOnlyList<NodeSummary> nodes,
        CancellationToken ct)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!await ssh.IsReadyAsync(ct))
            return result;
        var joined = await ssh.JoinedAsync(datacenter.Id, ct);
        var reads = await BoundedParallel.MapAsync(nodes.Where(n => n.Online && joined.TryGetValue(n.Name, out var v) && v >= NodeSshRules.CorosyncLinksSince)
            .OrderBy(n => n.Name, StringComparer.Ordinal), 8, async n =>
                (n.Name, Run: await ssh.RunAsync(datacenter, n.Name, NodeSshCommand.CorosyncLinks, AppUser.System, _ => Task.CompletedTask, ct)), ct);
        foreach (var (node, run) in reads.Where(r => r.Run.Success))
            result[node] = run.Output;
        return result;
    }

    public async Task<IReadOnlyDictionary<string, double>> ClockOffsetsAsync(DatacenterRecord datacenter, IReadOnlyList<NodeSummary> nodes, CancellationToken ct)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        if (!await ssh.IsReadyAsync(ct))
            return result;
        var joined = await ssh.JoinedAsync(datacenter.Id, ct);
        var reads = await BoundedParallel.MapAsync(nodes.Where(n => n.Online && joined.TryGetValue(n.Name, out var v) && v >= NodeSshRules.ChronySince)
            .OrderBy(n => n.Name, StringComparer.Ordinal), 8, async n =>
                (n.Name, Run: await ssh.RunAsync(datacenter, n.Name, NodeSshCommand.ChronyTracking, AppUser.System, _ => Task.CompletedTask, ct)), ct);
        foreach (var (node, run) in reads.Where(r => r.Run.Success))
            if (ChronyRules.OffsetMilliseconds(run.Output) is { } ms)
                result[node] = ms;
        return result;
    }

    public async Task<IReadOnlyDictionary<string, int>> NicSpeedsAsync(string datacenterId, string node, CancellationToken ct)
    {
        var none = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!await ssh.IsReadyAsync(ct))
            return none;
        var endpoint = await EndpointAsync(EndpointKind.Pve, datacenterId, ct);
        if (!(await ssh.JoinedAsync(endpoint.Id, ct)).TryGetValue(node, out var version) || version < NodeSshRules.NicSpeedsSince)
            return none;
        var run = await ssh.RunAsync(endpoint, node, NodeSshCommand.NicSpeeds, AppUser.System, _ => Task.CompletedTask, ct);
        return run.Success ? NicSpeedRules.Parse(run.Output) : none;
    }

    public async Task<IReadOnlyDictionary<string, int?>> ScriptVersionsAsync(string endpointId, CancellationToken ct) =>
        await ssh.IsReadyAsync(ct) ? await ssh.JoinedAsync(endpointId, ct) : new Dictionary<string, int?>(StringComparer.Ordinal);

    private async Task<NodeTuningDto> RowAsync(DatacenterRecord endpoint, string node, AppUser user, CancellationToken ct)
    {
        var joined = await ssh.JoinedAsync(endpoint.Id, ct);
        var preference = (await PreferencesAsync(endpoint.Id, ct)).GetValueOrDefault(node);
        return await ReadAsync(endpoint, node, true, true, joined.ContainsKey(node), joined.GetValueOrDefault(node), preference, user, ct);
    }

    private async Task<NodeTuningDto> ReadAsync(DatacenterRecord endpoint, string node, bool online, bool hasKey, bool joined, int? version,
        NodePreferenceRow? preference, AppUser user, CancellationToken ct)
    {
        var wanted = NodeTuningRules.Wanted(preference?.Governor, DefaultGovernor);
        var row = new NodeTuningDto
        {
            Node = node, Label = NodeSshService.EntityName(endpoint, node), Online = online, Joined = joined, ScriptVersion = version,
            ScriptState = NodeSshRules.ScriptState(version), WantedGovernor = wanted, GovernorChosen = preference?.Governor is not null,
            NagRemovalWanted = preference?.RemoveSubscriptionNag == true
        };
        if (!hasKey)
            return row with { Error = Messages.NodeSsh_NoKey };
        if (!online)
            return row with { Error = F(Messages.NodeTuning_Offline, node) };
        if (!joined)
            return row with { Error = F(Messages.NodeSsh_NotJoined, row.Label) };

        var run = await ssh.RunAsync(endpoint, node, NodeSshCommand.Facts, user, _ => Task.CompletedTask, ct);
        var facts = run.Success ? NodeTuningRules.ParseFacts(run.Output) : null;
        var seen = facts?.Version ?? (await ssh.JoinedAsync(endpoint.Id, ct)).GetValueOrDefault(node);
        row = row with { ScriptVersion = seen, ScriptState = NodeSshRules.ScriptState(seen) };
        return facts is null
            ? row with { Error = run.Error ?? Messages.NodeTuning_FactsUnreadable }
            : row with { Facts = facts, GovernorDeviates = NodeTuningRules.Deviates(facts, wanted) };
    }

    private async Task<NodeFacts?> FactsAsync(DatacenterRecord endpoint, string node, AppUser user, CancellationToken ct)
    {
        var run = await ssh.RunAsync(endpoint, node, NodeSshCommand.Facts, user, _ => Task.CompletedTask, ct);
        if (!run.Success)
            throw ApiException.ConnectorUnavailable(run.Error ?? "", run.Tail);
        return NodeTuningRules.ParseFacts(run.Output) ?? throw ApiException.ConnectorUnavailable(Messages.NodeTuning_FactsUnreadable, run.Tail);
    }

    private async Task<Dictionary<string, NodePreferenceRow>> PreferencesAsync(string endpointId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.NodePreferences.AsNoTracking().Where(p => p.DatacenterId == endpointId).ToDictionaryAsync(p => p.Node, StringComparer.Ordinal, ct);
    }

    private async Task SavePreferenceAsync(string endpointId, string node, AppUser user, Action<NodePreferenceRow> change, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.NodePreferences.FirstOrDefaultAsync(p => p.DatacenterId == endpointId && p.Node == node, ct);
        if (row is null)
        {
            row = new NodePreferenceRow { DatacenterId = endpointId, Node = node };
            db.NodePreferences.Add(row);
        }

        change(row);
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = user.Email;
        await db.SaveChangesAsync(ct);
    }

    private async Task<DatacenterRecord> EndpointAsync(EndpointKind kind, string endpointId, CancellationToken ct) =>
        await (kind == EndpointKind.Pbs ? pbsServers.GetAsync(endpointId, ct) : datacenters.GetAsync(endpointId, ct))
        ?? throw ApiException.NotFound(F(Messages.Error_Datacenter_NotFound, endpointId));
}
