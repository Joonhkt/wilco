using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Ceph says whether the daemons of these nodes can stop ("ceph-ok-to-stop", SSH key, read only).</summary>
public interface ICephStopReader
{
    /// <summary>Daemons of these nodes asked about TOGETHER (OSDs of all nodes in one call, monitors in one call, active MDS in one call).</summary>
    Task<CephStopReading> ReadAsync(DatacenterRecord datacenter, IReadOnlyCollection<string> nodes, CancellationToken ct);

    /// <summary>
    ///     A single daemon ("Restart Ceph on a node"): <paramref name="kind" /> "osd", "mon" or "mds", <paramref name="id" /> its
    ///     no. or name; one "ceph-ok-to-stop kind:id" call from a reached node with an up-to-date script, preferably other than
    ///     <paramref name="node" />.
    /// </summary>
    Task<CephStopVerdict> ReadServiceAsync(DatacenterRecord datacenter, string node, string kind, string id, CancellationToken ct);
}

/// <summary>
///     OSDs and monitors taken from the Ceph overview, MDS from GET nodes/{node}/ceph/mds; the command runs from an online, reached node
///     with an up-to-date script, outside the targeted nodes if there is one (otherwise one of them). No key, no reached node, old script or
///     failure:
///     the family is Unknown with the reason. No cache.
/// </summary>
internal sealed class CephStopReader(
    NodeSshService ssh,
    ICephService ceph,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    ILogger<CephStopReader> logger) : ICephStopReader
{
    public async Task<CephStopReading> ReadAsync(DatacenterRecord datacenter, IReadOnlyCollection<string> nodes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        var targets = nodes.ToHashSet(StringComparer.Ordinal);
        var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        // Ceph unreadable (a view in error has Installed false) or OSD tree not read: nothing is granted.
        if (CephStopRules.Unreadable(overview) is { } unreadable)
            return Uniform(new CephStopVerdict(CephStopAnswer.Unknown, unreadable), [], [], [], false);
        if (!overview.Installed)
            return Uniform(new CephStopVerdict(CephStopAnswer.Yes, null), [], [], [], false);

        IReadOnlyList<int> osdIds = [.. overview.Hosts.Where(h => targets.Contains(h.Name)).SelectMany(h => h.Osds).Select(o => o.Id).Distinct().Order()];
        IReadOnlyList<string> monitors = [.. overview.Monitors.Where(m => targets.Contains(m.Name)).Select(m => m.Name).Distinct(StringComparer.Ordinal)];

        var online = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).ToList();
        IReadOnlyList<CephMdsDto>? mdsList = null;
        string? mdsError = null;
        try
        {
            var from = online.FirstOrDefault(n => !targets.Contains(n)) ?? (online.Count > 0 ? online[0] : overview.Node);
            mdsList = from is null ? [] : CephCreateParsers.Mds(await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{from}/ceph/mds", ct: ct));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Liste des MDS illisible sur {Datacenter}", datacenter.Id);
            mdsError = e.Message;
        }

        IReadOnlyList<string> activeMds = [.. (mdsList ?? []).Where(m => CephStopRules.HoldsRank(m.State) && m.Host is { } host && targets.Contains(host)).Select(m => m.Name)];
        var standby = (mdsList ?? []).Any(m => CephStopRules.IsStandby(m.State) && (m.Host is null || !targets.Contains(m.Host)));

        var (runner, reason) = await RunnerAsync(datacenter, online, targets, ct);
        var osds = await AskAsync(datacenter, runner, reason, "osd", [.. osdIds.Select(id => id.ToString(CultureInfo.InvariantCulture))], ct);
        var mons = await AskAsync(datacenter, runner, reason, "mon", monitors, ct);
        var mds = mdsError is not null
            ? new CephStopVerdict(CephStopAnswer.Unknown, mdsError)
            : await AskAsync(datacenter, runner, reason, "mds", activeMds, ct);
        return new CephStopReading(osds, mons, mds, osdIds, monitors, activeMds, standby, mdsList is null || mdsList.Count > 0);
    }

    public async Task<CephStopVerdict> ReadServiceAsync(DatacenterRecord datacenter, string node, string kind, string id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        var online = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).ToList();
        var (runner, reason) = await RunnerAsync(datacenter, online, new HashSet<string>(StringComparer.Ordinal) { node }, ct);
        return await AskAsync(datacenter, runner, reason, kind, [id], ct);
    }

    private static CephStopReading Uniform(CephStopVerdict verdict, IReadOnlyList<int> osds, IReadOnlyList<string> mons, IReadOnlyList<string> mds, bool standby) =>
        new(verdict, verdict, verdict, osds, mons, mds, standby);

    /// <summary>Node the command runs from: online, reached, up-to-date script, preferably outside the targeted nodes; otherwise the reason.</summary>
    private async Task<(string? Node, string? Reason)> RunnerAsync(DatacenterRecord datacenter, IReadOnlyList<string> online, HashSet<string> targets,
        CancellationToken ct)
    {
        if (!await ssh.IsReadyAsync(ct))
            return (null, Messages.NodeSsh_NoKey);
        var joined = await ssh.JoinedAsync(datacenter.Id, ct);
        var candidates = online.Where(joined.ContainsKey).OrderBy(n => targets.Contains(n)).ThenBy(n => n, StringComparer.Ordinal).ToList();
        if (candidates.Count == 0)
            return (null, string.Format(CultureInfo.CurrentCulture, Messages.NodeSsh_NotJoined, (online.Count > 0 ? online[0] : targets.FirstOrDefault() ?? "?")));
        // A node with an up-to-date script first; otherwise a reached node, for which RunAsync says why the command does not run (script too old).
        return (candidates.FirstOrDefault(n => joined[n] >= NodeSshRules.BootCephSince) ?? candidates[0], null);
    }

    private async Task<CephStopVerdict> AskAsync(DatacenterRecord datacenter, string? runner, string? reason, string kind, IReadOnlyList<string> ids,
        CancellationToken ct)
    {
        if (ids.Count == 0)
            return new CephStopVerdict(CephStopAnswer.Yes, null);
        if (runner is null)
            return new CephStopVerdict(CephStopAnswer.Unknown, reason);
        if (NodeSshRules.CephOkToStopArgument(kind, ids) is not { } argument)
            return new CephStopVerdict(CephStopAnswer.Unknown, $"{kind}: {string.Join(',', ids)}");
        var run = await ssh.RunAsync(datacenter, runner, NodeSshCommand.CephOkToStop, AppUser.System, static _ => Task.CompletedTask, ct, argument);
        return run.Success
            ? CephStopRules.Parse(run.Output)
            : new CephStopVerdict(CephStopAnswer.Unknown, run.ErrorText?.ToString() ?? (run.ErrorAndTail() is { Length: > 0 } error ? error : run.Stderr));
    }
}
