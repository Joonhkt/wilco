using Entities.Models;
using Wilco.Api.Mcp;

namespace Wilco.Api.Services;

/// <summary>
///     CPU contention of the Load report (pure core): PSI "some" pressure (<c>pressurecpusome</c>, % of time) of each host as a series, and of
///     each running
///     VM (average, p95, peak) read from the guest RRD (Proxmox VE 9). Without the field, nothing is made up: empty lists.
/// </summary>
internal static class LoadContentionRules
{
    private const string Field = "pressurecpusome";

    public static LoadContentionDto? Build(IReadOnlyList<PeakNode> nodes, IReadOnlyList<PeakGuest> guests, LoadCapacityThresholds t, LoadTraceDto trace)
    {
        var hosts = nodes.Select(n => (n.Name, Values: n.Rows.Select(r => r[Field]).OfType<double>().ToList())).Where(n => n.Values.Count > 0)
            .Select(n => new LoadContentionNodeDto { Node = n.Name, Points = n.Values, P95 = McpMetricsRules.Percentile(n.Values, 0.95) }).OrderBy(n => n.Node, StringComparer.Ordinal).ToList();
        var vms = guests.Where(g => g.Running).Select(g => (Guest: g, Values: g.Rows.Select(r => r[Field]).OfType<double>().ToList())).Where(g => g.Values.Count > 0)
            .Select(g => new LoadContentionVmDto
            {
                VmId = g.Guest.VmId, Name = g.Guest.Name, Node = g.Guest.Node, Average = g.Values.Average(), P95 = McpMetricsRules.Percentile(g.Values, 0.95), Max = g.Values.Max()
            }).Where(v => v.P95 > 0).OrderByDescending(v => v.P95).ThenBy(v => v.VmId).Take(Math.Max(1, t.ContentionTop)).ToList();
        return hosts.Count == 0 && vms.Count == 0
            ? null
            : new LoadContentionDto { Nodes = hosts, Vms = vms, Trace = trace with { Sources = [LoadSource.NodeRrd, LoadSource.GuestRrd] } };
    }
}
