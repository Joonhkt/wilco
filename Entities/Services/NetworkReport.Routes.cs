using Entities.Models;

namespace Entities.Services;

/// <summary>Hops of the Network report: traceroute targets of each datacenter, paths attached to the nodes, summary for the diagram.</summary>
public static partial class NetworkReport
{
    /// <summary>
    ///     Hop targets of each datacenter: the main gateway of each of the other datacenters, then each PBS (its address),
    ///     without duplicates; only IPv4 ones are kept (the script only accepts those).
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<NetworkRouteTarget>> RouteTargets(IReadOnlyList<NetworkDatacenterFacts> datacenters,
        IReadOnlyList<NetworkPbsFacts> servers)
    {
        ArgumentNullException.ThrowIfNull(datacenters);
        ArgumentNullException.ThrowIfNull(servers);
        var ordered = datacenters.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var nodes = ordered.SelectMany(d => d.Nodes.Select(n => Placed.Of(n with { DatacenterId = d.Id }))).ToList();
        var placed = servers.Select(p => Placed.Of(p.Host)).ToList();
        placed = placed.Select(p => p with { DatacenterId = Attach(p, nodes, ordered) }).ToList();
        return RouteTargets(ordered, nodes, placed);
    }

    private static Dictionary<string, IReadOnlyList<NetworkRouteTarget>> RouteTargets(IReadOnlyList<NetworkDatacenterFacts> datacenters, IReadOnlyList<Placed> nodes,
        IReadOnlyList<Placed> servers)
    {
        var hosts = nodes.Concat(servers).ToList();
        var gateways = datacenters
            .Select(d => (Datacenter: d, Gateway: MainGateway(hosts.Where(h => h.DatacenterId == d.Id).ToList())))
            .Where(g => NodeSshRules.IsRouteTarget(g.Gateway))
            .Select(g => new NetworkRouteTarget(g.Gateway!, NetworkRouteTargetKind.Gateway, g.Datacenter.Name, g.Datacenter.Id))
            .ToList();
        var pbs = servers.Where(s => NodeSshRules.IsRouteTarget(s.Ip)).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(s => new NetworkRouteTarget(s.Ip!, NetworkRouteTargetKind.Pbs, s.Name, s.DatacenterId))
            .ToList();
        return datacenters.ToDictionary(d => d.Id,
            d => (IReadOnlyList<NetworkRouteTarget>)gateways.Where(g => g.DatacenterId != d.Id).Concat(pbs).DistinctBy(t => t.Ip).ToList(),
            StringComparer.Ordinal);
    }

    /// <summary>Hops of a node, each path named after its target; a path to a target the report does not know (or no longer knows) is removed.</summary>
    private static NetworkRoutesDto? Labelled(NetworkRoutesDto? routes, IReadOnlyList<NetworkRouteTarget> targets)
    {
        if (routes is null)
            return null;
        var byIp = targets.ToDictionary(t => t.Ip, StringComparer.Ordinal);
        return routes with
        {
            Traces = routes.Traces.Where(t => byIp.ContainsKey(t.Target))
                .Select(t => t with { TargetName = byIp[t.Target].Name, TargetKind = byIp[t.Target].Kind, TargetDatacenterId = byIp[t.Target].DatacenterId })
                .ToList()
        };
    }

    /// <summary>
    ///     For each datacenter and each target: the shortest path recorded by its nodes that reaches it (otherwise the first recorded), and
    ///     how many nodes reach it. A target that no node has traced does not appear.
    /// </summary>
    private static IReadOnlyList<NetworkRouteSummaryDto> RouteSummaries(IReadOnlyList<NetworkDatacenterFacts> datacenters, IReadOnlyList<NetworkHostDto> rows,
        IReadOnlyDictionary<string, IReadOnlyList<NetworkRouteTarget>> targets)
    {
        var summaries = new List<NetworkRouteSummaryDto>();
        foreach (var dc in datacenters)
        {
            var read = rows.Where(r => r.Kind == NetworkHostKind.Node && r.DatacenterId == dc.Id && r.Routes is { Error: null }).ToList();
            foreach (var target in targets.GetValueOrDefault(dc.Id) ?? [])
            {
                var traces = read.SelectMany(r => r.Routes!.Traces.Where(t => t.Target == target.Ip).Select(t => (Node: r.Name, Trace: t))).ToList();
                if (traces.Count == 0)
                    continue;
                var reached = traces.Where(t => t.Trace.Reached).OrderBy(t => t.Trace.HopCount).ThenBy(t => t.Trace.Ms ?? double.MaxValue).ToList();
                var best = reached.Count > 0 ? reached[0] : traces[0];
                summaries.Add(new NetworkRouteSummaryDto
                {
                    FromId = dc.Id, Target = target, Nodes = traces.Count, ReachedBy = reached.Count, HopCount = best.Trace.HopCount, Ms = best.Trace.Ms,
                    Node = best.Node, Hops = best.Trace.Hops
                });
            }
        }

        return summaries;
    }
}
