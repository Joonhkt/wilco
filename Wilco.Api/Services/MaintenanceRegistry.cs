using Wilco.Connecteur.Proxmox;
using System.Collections.Concurrent;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Running node maintenances (an unfinished job, suspended included), shared by the maintenance wizard (only one node at a
///     time per cluster) and by evacuation (a node in maintenance is not a target). In memory: on API restart, the running
///     jobs are noted as interrupted, there is no running maintenance any more.
/// </summary>
internal sealed class MaintenanceRegistry(IJobRunner jobs, IProxmoxClientFactory clients, EntryAvoidance? avoidance = null, ISettingsService? settings = null,
    TimeProvider? time = null)
{
    private readonly TimeProvider _Time = time ?? TimeProvider.System;
    private readonly AsyncTtlCache<IReadOnlySet<string>> _NoKvm = new(time ?? TimeProvider.System);

    private readonly ConcurrentDictionary<(string Datacenter, string Node), string> _Active = new();
    private readonly ConcurrentDictionary<string, string> _Clusters = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _Starting = new(StringComparer.Ordinal);

    /// <summary>
    ///     Reserves the datacenter while a mass action is started (maintenance, evacuation, return, rebalancing): two simultaneous
    ///     starts do not yet see each other's job, the second is refused. False: a start is already in progress there.
    /// </summary>
    public bool TryReserve(string datacenterId) => _Starting.TryAdd(datacenterId, 0);

    /// <summary>End of the start reserved by <see cref="TryReserve" /> (the started job is then visible as running).</summary>
    public void Release(string datacenterId) => _Starting.TryRemove(datacenterId, out _);

    /// <summary>Notes the update of the whole cluster started on this datacenter.</summary>
    public void RegisterCluster(string datacenterId, string jobId) => _Clusters[datacenterId] = jobId;

    /// <summary>Update of the whole cluster running on this datacenter, null otherwise.</summary>
    public JobDto? ActiveCluster(string datacenterId)
    {
        if (!_Clusters.TryGetValue(datacenterId, out var id))
            return null;
        if (jobs.Get(id) is { IsFinished: false } job)
            return job;
        _Clusters.TryRemove(new KeyValuePair<string, string>(datacenterId, id));
        return null;
    }

    /// <summary>Notes the maintenance started on this node.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node in maintenance.</param>
    /// <param name="jobId">Maintenance job.</param>
    /// <param name="ids">Known name and addresses of the node: it is no longer wilco's entry point for as long as the maintenance lasts.</param>
    public void Register(string datacenterId, string node, string jobId, IReadOnlyCollection<string>? ids = null)
    {
        _Active[(datacenterId, node)] = jobId;
        avoidance?.Set(datacenterId, node, ids is { Count: > 0 } ? ids : [node], () => Active(datacenterId, node) is not null);
    }

    /// <summary>
    ///     Cluster maintenance moved on to server <paramref name="node" />: the other servers noted for this job are released (they can
    ///     receive VMs again), this one is noted.
    /// </summary>
    public void MoveTo(string datacenterId, string node, string jobId, IReadOnlyCollection<string>? ids = null)
    {
        foreach (var key in _Active.Where(p => p.Key.Datacenter == datacenterId && p.Value == jobId && p.Key.Node != node).Select(p => p.Key).ToList())
        {
            _Active.TryRemove(new KeyValuePair<(string, string), string>(key, jobId));
            avoidance?.Remove(datacenterId, key.Node);
        }

        Register(datacenterId, node, jobId, ids);
    }

    /// <summary>
    ///     Cluster maintenance moved on to a group of servers stopped together ("Zone by zone"): the servers noted for this job
    ///     outside the group are released, all those of the group are noted (none receives the VMs of another, none is the entry point).
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="nodes">Servers of the group.</param>
    /// <param name="jobId">Job of the cluster maintenance.</param>
    /// <param name="idsByNode">Known name and addresses of each server; absent: its name only.</param>
    public void MoveToGroup(string datacenterId, IReadOnlyCollection<string> nodes, string jobId, IReadOnlyDictionary<string, IReadOnlyCollection<string>>? idsByNode = null)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        foreach (var key in _Active.Where(p => p.Key.Datacenter == datacenterId && p.Value == jobId && !nodes.Contains(p.Key.Node, StringComparer.Ordinal))
                     .Select(p => p.Key).ToList())
        {
            _Active.TryRemove(new KeyValuePair<(string, string), string>(key, jobId));
            avoidance?.Remove(datacenterId, key.Node);
        }

        foreach (var node in nodes)
            Register(datacenterId, node, jobId, idsByNode?.GetValueOrDefault(node));
    }

    /// <summary>Maintenance running on this node, null otherwise (a finished maintenance is forgotten).</summary>
    public JobDto? Active(string datacenterId, string node)
    {
        if (!_Active.TryGetValue((datacenterId, node), out var id))
            return null;
        if (jobs.Get(id) is { IsFinished: false } job)
            return job;
        _Active.TryRemove(new KeyValuePair<(string, string), string>((datacenterId, node), id));
        return null;
    }

    /// <summary>Maintenances running on this datacenter: node → job.</summary>
    public IReadOnlyDictionary<string, JobDto> ActiveIn(string datacenterId)
    {
        var result = new Dictionary<string, JobDto>(StringComparer.Ordinal);
        foreach (var node in _Active.Keys.Where(k => k.Datacenter == datacenterId).Select(k => k.Node).ToList())
        {
            if (Active(datacenterId, node) is { } job)
                result[node] = job;
        }

        return result;
    }

    /// <summary>Maintenances running on this datacenter: node → job title (wizard checks).</summary>
    public IReadOnlyDictionary<string, string> TitlesIn(string datacenterId) =>
        ActiveIn(datacenterId).ToDictionary(p => p.Key, p => p.Value.Title, StringComparer.Ordinal);

    /// <summary>
    ///     Nodes that cannot receive the VMs of <paramref name="source" />: application maintenance in progress, or HA maintenance
    ///     (read on the cluster, tolerant: HA unreadable = none).
    /// </summary>
    /// <param name="datacenter">Datacenter.</param>
    /// <param name="source">Source node (never listed).</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="returningTo">Return of the VMs to the node whose maintenance is ending: its maintenance does not refuse it (missing KVM does).</param>
    /// <param name="needsKvm">False for a container: it starts without KVM.</param>
    public async Task<IReadOnlyDictionary<string, string>> UnavailableTargetsAsync(DatacenterRecord datacenter, string source, CancellationToken ct,
        string? returningTo = null, bool needsKvm = true)
    {
        var ha = await ClusterFacts.ReadHaMaintenanceNodesAsync(clients.CreateReader(datacenter), ct);
        var maintenance = MaintenancePlanner.UnavailableTargets(source, TitlesIn(datacenter.Id), ha).Where(u => u.Key != returningTo);
        // Node that no longer virtualizes: never a target, the reason said, even for a return.
        return NodeKvmRules.Merge(maintenance, needsKvm ? await NoKvmNodesAsync(datacenter, ct) : [], source);
    }

    /// <summary>
    ///     Online nodes where no VM can start (<see cref="ClusterFacts.ReadNoKvmNodesAsync" />), kept for the duration of the "readings
    ///     kept between two previews" (Settings; 0: re-read every time); <paramref name="fresh" />: re-read right away (check
    ///     on the return of a node). Never a failure: unreadable cluster, no node removed.
    /// </summary>
    public async Task<IReadOnlySet<string>> NoKvmNodesAsync(DatacenterRecord datacenter, CancellationToken ct, bool fresh = false)
    {
        if (fresh)
            _NoKvm.Invalidate(datacenter.Id);
        var keep = TimeSpan.FromSeconds(Math.Max(0, settings?.GetInteger(MaintenanceSettings.PreviewReuseSeconds) ?? 0));
        try
        {
            return await _NoKvm.GetOrAddAsync(datacenter.Id, keep, async token =>
            {
                var reader = clients.CreateReader(datacenter);
                var nodes = await reader.GetAsync<List<PveResource>>("cluster/resources", new Dictionary<string, string?> { ["type"] = "node" }, token);
                return await ClusterFacts.ReadNoKvmNodesAsync(reader, nodes.Where(n => n is { Node: not null, Status: "online" }).Select(n => n.Node!), _Time.GetUtcNow(), token);
            }, ct);
        }
        catch (ApiException)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }
}
