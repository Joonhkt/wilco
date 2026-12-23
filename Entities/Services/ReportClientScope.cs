using Entities.Models;

namespace Entities.Services;

/// <summary>
///     "Client" filter of the Vulnerabilities, Backups and Services reports: keeps only the VMs of the client's pool (datacenter, VM number),
///     like the client pill of Health. Without a chosen client, everything is kept.
/// </summary>
public static class ReportClientScope
{
    /// <summary>Is the VM kept? Null <paramref name="scope" />: no client chosen, everything is kept.</summary>
    public static bool Keeps(IReadOnlySet<(string DatacenterId, int VmId)>? scope, string datacenterId, int vmId) =>
        scope is null || scope.Contains((datacenterId, vmId));

    /// <summary>Services: the datacenters without the VMs outside the client (a datacenter with no VM left disappears).</summary>
    public static List<DatacenterServicesDto> Services(IEnumerable<DatacenterServicesDto> datacenters, IReadOnlySet<(string DatacenterId, int VmId)>? scope) =>
        scope is null
            ? [.. datacenters]
            : [.. datacenters.Select(dc => dc with { Guests = [.. dc.Guests.Where(g => Keeps(scope, dc.DatacenterId, g.VmId))] })
                .Where(dc => dc.Guests.Count > 0)];

    /// <summary>
    ///     Links: only those with one end being a VM of the client, the sites published to a VM of the client, and the proxy
    ///     boxes still connected. Null <paramref name="scope" />: everything is kept.
    /// </summary>
    public static LinksDto Links(LinksDto links, IReadOnlySet<(string DatacenterId, int VmId)>? scope)
    {
        if (scope is null)
            return links;
        bool Mine(LinkEndDto? end) => end is { Kind: LinkEndKind.Vm, DatacenterId: { } dc, VmId: { } vm } && Keeps(scope, dc, vm);
        var kept = links.Links.Where(l => Mine(l.From) || Mine(l.To)).ToList();
        var keys = kept.SelectMany(l => new[] { l.From.Key, l.To.Key }).ToHashSet();
        return links with
        {
            Links = kept,
            Sites = [.. links.Sites.Where(site => Mine(site.Target))],
            Proxies = [.. links.Proxies.Where(proxy => keys.Contains(proxy.Key))]
        };
    }

    /// <summary>
    ///     Backups: the VM lists (late, Lab, largest) reduced to the client; VMs of the client = <paramref name="scope" />, including those
    ///     late or outside any backup; protected = the rest (outside Lab). Runs, volume and datastores remain those of the server.
    /// </summary>
    public static BackupsReportDto Backups(BackupsReportDto report, IReadOnlySet<(string DatacenterId, int VmId)> scope)
    {
        var late = report.LateGuests.Where(g => Keeps(scope, g.DatacenterId, g.VmId)).ToList();
        var labo = report.Labo.Where(g => Keeps(scope, g.DatacenterId, g.VmId)).ToList();
        // VMs of the client that the report really counts (neither template, nor Lab, nor greyed VM outside backups): never the whole pool.
        var guests = report.Counted is { } counted
            ? Math.Max(counted.Count(g => Keeps(scope, g.DatacenterId, g.VmId)), late.Count)
            : Math.Max(scope.Count - labo.Count, late.Count);
        var uncovered = late.Count(g => g.Job is null);
        return report with
        {
            Guests = guests,
            Late = late.Count - uncovered,
            Uncovered = uncovered,
            Protected = guests - late.Count,
            LateGuests = late,
            Labo = labo,
            Biggest = [.. report.Biggest.Where(g => Keeps(scope, g.DatacenterId, g.VmId))],
            UncertainOwner = [.. report.UncertainOwner.Where(g => Keeps(scope, g.DatacenterId, g.VmId))]
        };
    }
}
