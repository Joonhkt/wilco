using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Sensitive actions: Ceph": settings of a modified pool (what is omitted keeps its value, like the prefilled
///     window), object named in the arming request (flags, disks, sites, alerts), reply of "Clean up the alerts".
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>"Edit the pool": the settings read from the pool, each given value replacing them.</summary>
    public static CephPoolEditRequest CephPoolEdit(CephPoolDto current, int? size, int? minSize, double? targetRatio, string? autoscale)
    {
        ArgumentNullException.ThrowIfNull(current);
        return new CephPoolEditRequest
        {
            Size = size ?? current.Size,
            MinSize = minSize ?? current.MinSize,
            TargetRatio = targetRatio ?? current.TargetRatio,
            Autoscale = string.IsNullOrWhiteSpace(autoscale) ? current.Autoscale ?? "on" : autoscale.Trim()
        };
    }

    /// <summary>
    ///     Changed Ceph flags, as a request name that does not depend on the language: "+noout +norebalance" (pause), all four (advanced pause),
    ///     "-noout -norebalance -nobackfill -norecover" (resume), "+noscrub" or "-noscrub" (a single flag).
    /// </summary>
    public static string CephFlagsName(bool pause, bool advanced, string? flag)
    {
        if (!string.IsNullOrWhiteSpace(flag))
            return (pause ? "+" : "-") + flag.Trim();
        string[] flags = pause && !advanced ? ["noout", "norebalance"] : ["noout", "norebalance", "nobackfill", "norecover"];
        return string.Join(' ', flags.Select(f => (pause ? "+" : "-") + f));
    }

    /// <summary>Disk given to a tool, "node:/dev/sdX"; null if it does not have this form.</summary>
    public static CephDiskRef? CephDisk(string? text) =>
        text?.Trim().Split(':', 2) is [{ Length: > 0 } node, { Length: > 0 } dev] && dev.StartsWith("/dev/", StringComparison.Ordinal)
            ? new CephDiskRef { Node = node.Trim(), DevPath = dev.Trim() }
            : null;

    /// <summary>Site of a node given to a tool, "node=site" or "node=site/zone" ("node=": no site); null without a node.</summary>
    public static CephSiteAssignment? CephSite(string? text)
    {
        if (text?.Trim().Split('=', 2) is not [{ Length: > 0 } node, var place])
            return null;
        var parts = place.Split('/', 2);
        return new CephSiteAssignment
        {
            Node = node.Trim(), Site = parts[0].Trim() is { Length: > 0 } site ? site : null,
            Zone = parts.Length > 1 && parts[1].Trim() is { Length: > 0 } zone ? zone : null
        };
    }

    /// <summary>OSD disks to create, as a request name: "pve1:/dev/sdb pve2:/dev/sdc" (in the order of the nodes then of the disks).</summary>
    public static string CephDisksName(IEnumerable<CephDiskRef> disks) =>
        TokenArmingRules.ObjectName(string.Join(' ', disks.Select(d => $"{d.Node.Trim()}:{d.DevPath.Trim()}").Order(StringComparer.Ordinal)));

    /// <summary>Site (and zone) of each node, as a request name: "pve1=A pve2=B/z1" (in the order of the nodes).</summary>
    public static string CephSitesName(IEnumerable<CephSiteAssignment> nodes, bool spreadPools, bool fourCopies) =>
        TokenArmingRules.ObjectName(string.Join(' ', nodes.Select(n => $"{n.Node.Trim()}={n.Site?.Trim()}{(string.IsNullOrWhiteSpace(n.Zone) ? "" : "/" + n.Zone.Trim())}")
            .Order(StringComparer.Ordinal)) + (spreadPools ? fourCopies ? " (4)" : " (2)" : ""));

    /// <summary>Wanted value of a pool, as a request name: "ceph-vm → 128" (any other value requires another approval).</summary>
    public static string CephPoolValueName(string pool, object value) =>
        TokenArmingRules.ObjectName(string.Create(CultureInfo.InvariantCulture, $"{pool.Trim()} → {value}"));

    /// <summary>"Clean up the alerts": crashes archived and events muted, then the remaining alerts and the health read again.</summary>
    public static string CephAlertsCleaned(CephAlertsCleanDto result, int limit)
    {
        ArgumentNullException.ThrowIfNull(result);
        var head = string.Format(C, Messages.Mcp_SCeph_AlertsCleaned, result.Archived.Count, result.Muted.Count, result.Health);
        return result.Remaining.Count == 0
            ? head
            : head + Environment.NewLine + Lines(result.Remaining, c => Words.Labeled(c.Code, c.Message), limit);
    }
}
