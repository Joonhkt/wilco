using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Tiles of the Reports home (pure core, tested), computed on the last readings of each report:
///     host RAM and worst case of DR Capacity, 4 update counters, Ceph (health, pools, space), links between sites.
/// </summary>
public static class ReportTiles
{
    /// <summary>No datacenter to read (fresh install): the tile says so, instead of a "reading" that never ends.</summary>
    public static bool NoDatacenter(ReportsSummaryDto? summary) => summary is { Datacenters: 0 };

    /// <summary>Worst case of the loss of a host, all datacenters combined; null without any reading.</summary>
    public static CapacityTileDto? Capacity(IReadOnlyList<CapacityReportDto> reports)
    {
        ArgumentNullException.ThrowIfNull(reports);
        if (reports.Count == 0)
            return null;
        var nodes = reports.SelectMany(r => r.Nodes.Where(n => n.Online).Select(n => (Report: r, Node: n))).ToList();
        IReadOnlyList<PraTileClusterDto> clusters =
            [.. reports.Select(r => new PraTileClusterDto(r.Datacenter.Name, [.. r.Nodes.Select(n => new PraTileHostDto(n.Node, PraView.Ram(n)))],
                ClusterRam(r), r.Datacenter.Id))];
        var noRoom = nodes.Where(x => x.Node.Unplaced.Count > 0).OrderByDescending(x => x.Node.Unplaced.Count).FirstOrDefault();
        if (noRoom.Node is not null)
            return Tile(CapacityTileOutcome.NoRoom, noRoom.Node.Unplaced.Count, noRoom) with { Clusters = clusters };
        var stay = nodes.Where(x => x.Node.NotRelocatable.Count > 0).OrderByDescending(x => x.Node.NotRelocatable.Count).FirstOrDefault();
        if (stay.Node is not null)
            return Tile(CapacityTileOutcome.SomeStay, stay.Node.NotRelocatable.Count, stay) with { Clusters = clusters };
        return new CapacityTileDto { Outcome = CapacityTileOutcome.AllRestart, Datacenters = reports.Count, Clusters = clusters };

        CapacityTileDto Tile(CapacityTileOutcome outcome, int guests, (CapacityReportDto Report, NodeCapacityDto Node) worst) => new()
        {
            Outcome = outcome, Guests = guests, WorstNode = worst.Node.Node, WorstDatacenter = worst.Report.Datacenter.Name, Datacenters = reports.Count
        };
    }

    /// <summary>
    ///     Used RAM of a cluster (tile): on its online hosts, like the home and the datacenter page; an offline host keeps its
    ///     total RAM in Proxmox but uses nothing, it would lower the percentage (15% instead of 26%).
    /// </summary>
    public static double ClusterRam(CapacityReportDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var online = report.Nodes.Where(n => n.Online).ToList();
        return DisplayFormat.Ratio(online.Sum(n => n.MemUsed), online.Sum(n => n.MemTotal));
    }

    /// <summary>The 4 host counters (up to date, to update, many updates, reboot), on their total (offline excluded).</summary>
    public static UpdatesTileDto? Updates(IReadOnlyList<IReadOnlyList<NodeUpdatesDto>> datacenters, int manyThreshold)
    {
        ArgumentNullException.ThrowIfNull(datacenters);
        if (datacenters.Count == 0)
            return null;
        var nodes = datacenters.SelectMany(d => d).ToList();
        var counts = UpdateTriage.Counts(nodes, manyThreshold);
        return new UpdatesTileDto
        {
            UpToDate = counts.UpToDate, ToUpdate = counts.ToUpdate, Many = counts.Many, Reboots = counts.Reboot, HostsTotal = counts.Total, Unread = counts.Unread
        };
    }

    /// <summary>
    ///     Ceph clusters read: health alerts (other than HEALTH_OK), pools to adjust with one click, used space of each (fullest first);
    ///     null without Ceph.
    /// </summary>
    public static CephTileDto? Ceph(IReadOnlyList<CephReportDto> reports, CephCapacityThresholds thresholds, IReadOnlyList<HealthDecisionDto>? ignored = null)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(thresholds);
        var available = reports.Where(r => r.Available).ToList();
        if (available.Count == 0)
            return null;
        return new CephTileDto
        {
            Clusters = available.Count,
            Alerts = available.Where(r => r.Health != CephHealth.Ok).Sum(r => ActiveAlerts(r, ignored)),
            PoolsToAdjust = available.Sum(CephReportView.PoolsToAdjust),
            Gauges = [.. available.Where(r => CephReportView.Used(r) is not null)
                .Select(r => new CephTileClusterDto(r.Datacenter.Name, CephReportView.Used(r)!.Value))
                .OrderByDescending(g => g.Used)],
            Warning = thresholds.Warning,
            Critical = thresholds.Critical
        };
    }

    /// <summary>
    ///     Active Ceph alerts of a cluster: those Health ignores ("Ignore" rule) do not count, as on the Ceph page;
    ///     a degraded status without readable detail counts as one.
    /// </summary>
    public static int ActiveAlerts(CephReportDto report, IReadOnlyList<HealthDecisionDto>? ignored)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.HealthChecks.Count == 0)
            return 1;
        var rules = ignored is null ? [] : HealthAlertRules.CephIgnored(ignored, report.Datacenter.Id);
        return report.HealthChecks.Count(c => !HealthAlertRules.IsCephCheckIgnored(rules, CheckCode(c)));
    }

    /// <summary>Ceph code of a report alert ("SLOW_OPS : 3 slow ops" → "SLOW_OPS").</summary>
    private static string CheckCode(string check)
    {
        var at = check.IndexOf(" : ", StringComparison.Ordinal);
        return at < 0 ? check : check[..at];
    }

    /// <summary>
    ///     Vulnerabilities tile: software at risk (from end of support) and the detail by severity, medium ones included (the sum of the
    ///     pills makes the big number, like the report counters).
    /// </summary>
    public static (int AtRisk, int Critical, int High, int Medium, int EndOfLife) Vulnerabilities(IReadOnlyList<VulnerableSoftwareDto> software)
    {
        ArgumentNullException.ThrowIfNull(software);
        int Count(SoftwareRisk risk) => software.Count(s => s.Risk == risk);
        return (software.Count(s => s.Risk >= SoftwareRisk.EndOfLife), Count(SoftwareRisk.Critical), Count(SoftwareRisk.High), Count(SoftwareRisk.Medium),
            Count(SoftwareRisk.EndOfLife));
    }

    /// <summary>Sites and typed links (tunnels, jumps) of the tile diagram.</summary>
    public static NetworkTileDto Network(NetworkReportDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new NetworkTileDto
        {
            Sites = NetworkSiteLinks.Sites(report),
            Links = NetworkSiteLinks.Build(report),
            Established = report.Tunnels.Count(t => t.Status == NetworkTunnelStatus.Up),
            Tunnels = report.Tunnels.Count
        };
    }
}
