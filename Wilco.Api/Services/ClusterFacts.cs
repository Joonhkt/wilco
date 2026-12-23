using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>pvesr replications of a datacenter (state per node), and what could not be read.</summary>
internal sealed record ReplicationSnapshot(IReadOnlyList<PveReplicationJob> Jobs, LocalText? Error)
{
    public static ReplicationSnapshot None { get; } = new([], null);
}

/// <summary>
///     Resilience readings shared by the tools, capacity and health: quorum (QDevice), replications, what ties
///     each VM to its node, HA node preferences. Tolerant readings: a missing permission or an absent API endpoint gives
///     "unknown" with the reason, never an error.
/// </summary>
internal static class ClusterFacts
{
    private const int ReadParallelism = 8;

    /// <summary>
    ///     Quorum: nodes of the inventory with their votes (GET /cluster/config/nodes, "quorum_votes"; unreadable: one vote each) and
    ///     QDevice (GET /cluster/config/qdevice).
    /// </summary>
    public static async Task<QuorumDto> ReadQuorumAsync(ProxmoxClient reader, IReadOnlyList<NodeSummary> nodes, CancellationToken ct) =>
        (await ReadQuorumVotesAsync(reader, nodes, ct)).Quorum;

    /// <summary>The quorum, and the votes of each node (name, votes, online): enough to count the quorum without a group of nodes ("Zone by
    /// zone").</summary>
    public static async Task<(QuorumDto Quorum, IReadOnlyList<(string Node, int Votes, bool Online)> Votes)> ReadQuorumVotesAsync(ProxmoxClient reader,
        IReadOnlyList<NodeSummary> nodes, CancellationToken ct)
    {
        var votesTask = ReadVotesAsync(reader, ct);
        QDeviceState state;
        string? host = null, error = null;
        try
        {
            (state, host) = QuorumRules.ParseQDevice(await reader.GetAsync<JsonElement>("cluster/config/qdevice", ct: ct));
        }
        catch (ApiException ex) when (QuorumRules.MeansNotConfigured(ex.Message) || QuorumRules.MeansNotConfigured(ex.TechnicalDetails))
        {
            state = QDeviceState.Absent;
        }
        catch (ApiException ex)
        {
            (state, error) = (QDeviceState.Unknown, ex.Message);
        }

        var votes = await votesTask;
        IReadOnlyList<(string Node, int Votes, bool Online)> byNode = [.. nodes.Select(n => (n.Name, votes.GetValueOrDefault(n.Name, 1), n.Online))];
        return (QuorumRules.Describe([.. byNode.Select(n => (n.Votes, n.Online))], state, host, error), byNode);
    }

    /// <summary>Votes of each node (corosync.conf); nothing if the list cannot be read (single node, missing permission): one vote each.</summary>
    private static async Task<IReadOnlyDictionary<string, int>> ReadVotesAsync(ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            return QuorumRules.ParseVotes(await reader.GetAsync<JsonElement>("cluster/config/nodes", ct: ct));
        }
        catch (ApiException)
        {
            return new Dictionary<string, int>();
        }
    }

    /// <summary>Replications: cluster list (GET /cluster/replication), then state of each on the online nodes.</summary>
    public static async Task<ReplicationSnapshot> ReadReplicationAsync(ProxmoxClient reader, IReadOnlyList<NodeSummary> nodes, CancellationToken ct)
    {
        List<PveReplicationJob> jobs;
        try
        {
            jobs = await reader.GetAsync<List<PveReplicationJob>>("cluster/replication", ct: ct);
        }
        catch (ApiException ex)
        {
            return new ReplicationSnapshot([], ex.Text);
        }

        if (jobs.Count == 0)
            return ReplicationSnapshot.None;

        var perNode = await Task.WhenAll(nodes.Where(n => n.Online).Select(async node =>
        {
            try
            {
                return (Jobs: await reader.GetAsync<List<PveReplicationJob>>($"nodes/{node.Name}/replication", ct: ct), Error: (LocalText?)null);
            }
            catch (ApiException ex)
            {
                return (Jobs: new List<PveReplicationJob>(), Error: LocalText.Format(() => Messages.Words_Labeled, node.Name, ex.Text));
            }
        }));
        var statuses = perNode.SelectMany(p => p.Jobs).DistinctBy(j => j.Id).ToList();
        return new ReplicationSnapshot(statuses, perNode.Select(p => p.Error).FirstOrDefault(e => e is not null));
    }

    /// <summary>What ties each VM to its node, according to its configuration (read a few at a time) and the replications.</summary>
    public static async Task<IReadOnlyDictionary<int, GuestLocality>> ReadLocalityAsync(ProxmoxClient reader, IReadOnlyList<GuestSummary> guests,
        IReadOnlyList<StorageSummary> storages, ReplicationSnapshot replication, CancellationToken ct)
    {
        var byId = storages.GroupBy(s => s.Storage, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        using var gate = new SemaphoreSlim(ReadParallelism);
        var results = await Task.WhenAll(guests.Select(async g =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var path = $"nodes/{g.Node}/{InventoryMapper.PathSegment(g.Type)}/{g.VmId}/config";
                var config = PveJson.TextMap(await reader.GetAsync<JsonElement>(path, ct: ct));
                return (g.VmId, Locality: GuestLocalityRules.Analyze(g.Type, config, byId, NodeHealthRules.ReplicaTargets(replication.Jobs, g.VmId, g.Node)));
            }
            catch (ApiException ex)
            {
                return (g.VmId, Locality: GuestLocality.Unreadable(ex.Message));
            }
            finally
            {
                gate.Release();
            }
        }));
        return results.ToDictionary(r => r.VmId, r => r.Locality);
    }

    /// <summary>
    ///     Node preferences of each HA resource: groups (PVE 8) or node affinity rules (PVE 9), each read if it
    ///     exists on this version. Empty if HA is unreadable.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, HaAffinity>> ReadHaAffinityAsync(ProxmoxClient reader, CancellationToken ct)
    {
        var resources = await TryAsync(() => reader.GetAsync<List<PveHaResourceEntry>>("cluster/ha/resources", ct: ct));
        if (resources is not { Count: > 0 })
            return new Dictionary<string, HaAffinity>(StringComparer.Ordinal);
        var groups = await TryAsync(() => reader.GetAsync<List<PveHaGroup>>("cluster/ha/groups", ct: ct)) ?? [];
        var rules = await TryAsync(() => reader.GetAsync<List<PveHaRule>>("cluster/ha/rules", ct: ct)) ?? [];
        return HaAffinityRules.Resolve(resources, groups, rules);
    }

    /// <summary>
    ///     Nodes whose local HA agent (LRM) is in maintenance ("ha-manager crm-command node-maintenance enable"): HA removes its
    ///     resources from them, they are not targets. Empty if HA is unreadable.
    /// </summary>
    public static async Task<IReadOnlySet<string>> ReadHaMaintenanceNodesAsync(ProxmoxClient reader, CancellationToken ct) =>
        ((await ReadLrmStatesAsync(reader, ct))?.Where(s => s.Value == ToolHaMaintenance.LrmMaintenance).Select(s => s.Key) ?? [])
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    ///     Online nodes that cannot start any VM (<see cref="NodeKvmRules" />): read only, per node,
    ///     GET /nodes/{node}/status (<c>cpuinfo.hvm</c>, <c>uptime</c>) then the last "Start" task finished since its startup
    ///     (GET /nodes/{node}/tasks, typefilter=qmstart, since, limit=1). Tolerant: an unreadable node virtualizes (never removed on a doubt).
    /// </summary>
    public static async Task<IReadOnlySet<string>> ReadNoKvmNodesAsync(ProxmoxClient reader, IEnumerable<string> onlineNodes, DateTimeOffset now, CancellationToken ct)
    {
        var read = await Task.WhenAll(onlineNodes.Distinct(StringComparer.Ordinal).Select(async node =>
        {
            var status = await TryAsync(async () => (object)await reader.GetAsync<JsonElement>($"nodes/{node}/status", ct: ct));
            return (node, NoKvm: status is JsonElement json && await NodeNoKvmAsync(reader, node, json, now, ct));
        }));
        return read.Where(r => r.NoKvm).Select(r => r.node).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    ///     The node cannot start any VM, according to its already read status (<c>cpuinfo.hvm</c>, <c>uptime</c>) then its last "Start" task finished
    ///     since its startup: the single rule of the maintenance and of the node page (<see cref="NodeKvmRules.Unavailable" />). Tolerant:
    ///     unreadable = virtualizes.
    /// </summary>
    public static async Task<bool> NodeNoKvmAsync(ProxmoxClient reader, string node, JsonElement status, DateTimeOffset now, CancellationToken ct)
    {
        var hvm = NodeParsers.Hvm(status);
        if (hvm == false)
            return true;
        var boot = now.AddSeconds(-(NodeParsers.Number(status, "uptime") ?? 0)).ToUnixTimeSeconds();
        var starts = await TryAsync(() => reader.GetAsync<List<PveTaskListItem>>($"nodes/{node}/tasks", new Dictionary<string, string?>
        {
            ["typefilter"] = "qmstart", ["since"] = boot.ToString(System.Globalization.CultureInfo.InvariantCulture), ["limit"] = "1"
        }, ct));
        return NodeKvmRules.Unavailable(hvm, starts?.FirstOrDefault()?.Status);
    }

    /// <summary>
    ///     State of the local HA agent (LRM) of each node ("active", "idle", "maintenance"…), read from cluster/ha/status/current; null if
    ///     HA is unreadable (HA maintenance detection: nothing is then observed).
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, string>?> ReadLrmStatesAsync(ProxmoxClient reader, CancellationToken ct)
    {
        var status = await TryAsync(() => reader.GetAsync<List<PveHaStatusItem>>("cluster/ha/status/current", ct: ct));
        return status?.Where(s => s is { Type: "lrm", Node: not null })
            .GroupBy(s => s.Node!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => HaStatusParser.State(g.First().Status), StringComparer.Ordinal);
    }

    /// <summary>
    ///     State of each node seen by the HA manager (CRM: "online", "maintenance"…), read from cluster/ha/status/manager_status; null if
    ///     unreadable.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, string>?> ReadHaNodeStatusAsync(ProxmoxClient reader, CancellationToken ct) =>
        await TryAsync(async () => (object)await reader.GetAsync<System.Text.Json.JsonElement>("cluster/ha/status/manager_status", ct: ct)) is System.Text.Json.JsonElement json
            ? HaReturnRules.NodeStatus(json)
            : null;

    /// <summary>HA master of the cluster (CRM, cluster/ha/status/current); null if HA is unreadable or has no master.</summary>
    public static async Task<string?> ReadHaMasterAsync(ProxmoxClient reader, CancellationToken ct) =>
        (await TryAsync(() => reader.GetAsync<List<PveHaStatusItem>>("cluster/ha/status/current", ct: ct)))?
        .FirstOrDefault(s => s is { Type: "master", Node: not null })?.Node;

    /// <summary>HA shutdown policy of the datacenter (cluster/options, "ha"); null if the options are unreadable (Sys.Audit permission on /).</summary>
    public static async Task<string?> ReadHaShutdownPolicyAsync(ProxmoxClient reader, CancellationToken ct)
    {
        var options = await TryAsync(async () => (object)await reader.GetAsync<System.Text.Json.JsonElement>("cluster/options", ct: ct));
        if (options is not System.Text.Json.JsonElement json)
            return null;
        // "ha" comes as an object { shutdown_policy } (Proxmox splits the property) or as a "shutdown_policy=…" string: both are read.
        return ClusterConfigParsers.Properties(json, "ha", "shutdown_policy").GetValueOrDefault("shutdown_policy") is { Length: > 0 } policy
            ? policy
            : HaPolicyRules.Default;
    }

    private static async Task<T?> TryAsync<T>(Func<Task<T>> read) where T : class
    {
        try
        {
            return await read();
        }
        catch (ApiException)
        {
            // API endpoint absent on this version (groups in PVE 9, rules in PVE 8) or missing permission: we do without.
            return null;
        }
    }
}
