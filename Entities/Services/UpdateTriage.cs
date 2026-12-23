using Entities.Models;

namespace Entities.Services;

/// <summary>Where a host is filed in Updates (a single box, the most urgent first).</summary>
public enum UpdateCategory
{
    /// <summary>New kernel installed, not loaded yet: restart to plan.</summary>
    Reboot,

    /// <summary>Pending packages above the "many" threshold, or security fix.</summary>
    Many,

    ToUpdate,

    /// <summary>Offline or unreadable list.</summary>
    Unknown,

    UpToDate
}

/// <summary>Color of the package count: green below the threshold, orange above, red only for a security fix.</summary>
public enum UpdateLevel
{
    Few,
    Many,
    Security
}

/// <summary>Why Health reports the pending updates of a host.</summary>
public enum UpdateHealthReason
{
    None,

    /// <summary>At least the "many packages" threshold pending.</summary>
    Many,

    /// <summary>A Proxmox package (pve-manager, proxmox-ve) or a kernel is waiting.</summary>
    Core
}

/// <summary>The 4 counters of the home page and of the top of the Updates page.</summary>
public sealed record UpdateCounts(int UpToDate, int ToUpdate, int Many, int Reboot, int Unread = 0)
{
    /// <summary>Hosts read: the sum of the first 4 counters (an offline or unreadable host is reported separately, "not read", outside this total).</summary>
    public int Total => UpToDate + ToUpdate + Many + Reboot;
}

/// <summary>
///     Host updates (pure core, tested): box of each host, color of the package count, security fixes ("*-security" origin of the
///     Proxmox apt list) and counters.
/// </summary>
public static class UpdateTriage
{
    /// <summary>Package coming from a security repository: origin "trixie-security", "Debian-Security"…</summary>
    public static bool IsSecurityOrigin(string? origin) =>
        origin is not null && origin.Contains("security", StringComparison.OrdinalIgnoreCase);

    /// <summary>Package that makes up Proxmox or its kernel: pve-manager, proxmox-ve, proxmox-kernel-*, pve-kernel-*.</summary>
    public static bool IsCorePackage(string? package) =>
        package is "pve-manager" or "proxmox-ve" || (package is not null && (package.StartsWith("proxmox-kernel", StringComparison.Ordinal)
                                                                              || package.StartsWith("pve-kernel", StringComparison.Ordinal)));

    /// <summary>
    ///     Pending updates to report in Health: a waiting Proxmox package or kernel (first), otherwise at least
    ///     <paramref name="manyThreshold" /> packages. Host offline or list unreadable: nothing.
    /// </summary>
    public static UpdateHealthReason HealthReason(NodeUpdatesDto node, int manyThreshold)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!node.Online || node.Error is not null)
            return UpdateHealthReason.None;
        if (node.KernelUpdatePending || node.Packages.Any(p => IsCorePackage(p.Package)))
            return UpdateHealthReason.Core;
        return node.Packages.Count > 0 && node.Packages.Count >= Math.Max(1, manyThreshold) ? UpdateHealthReason.Many : UpdateHealthReason.None;
    }

    public static UpdateLevel Level(NodeUpdatesDto node, int manyThreshold)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Packages.Any(p => p.Security))
            return UpdateLevel.Security;
        return node.Packages.Count >= Math.Max(1, manyThreshold) ? UpdateLevel.Many : UpdateLevel.Few;
    }

    public static UpdateCategory Category(NodeUpdatesDto node, int manyThreshold)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!node.Online || (node.Error is not null && node.Packages.Count == 0))
            return UpdateCategory.Unknown;
        if (node.RebootRequired)
            return UpdateCategory.Reboot;
        if (node.Packages.Count == 0)
            return UpdateCategory.UpToDate;
        return Level(node, manyThreshold) == UpdateLevel.Few ? UpdateCategory.ToUpdate : UpdateCategory.Many;
    }

    /// <summary>Hosts to handle first: restart, security, many packages, then the package count and the name.</summary>
    public static IReadOnlyList<NodeUpdatesDto> ToTreat(IEnumerable<NodeUpdatesDto> nodes, int manyThreshold) =>
        [.. nodes.Where(n => Category(n, manyThreshold) != UpdateCategory.UpToDate)
            .OrderBy(n => Category(n, manyThreshold))
            .ThenByDescending(n => Level(n, manyThreshold))
            .ThenByDescending(n => n.Packages.Count)
            .ThenBy(n => n.Node, StringComparer.Ordinal)];

    /// <summary>PBS server read like a host (counts of the Updates tile and of the report: no restart detected).</summary>
    public static NodeUpdatesDto PbsAsNode(string name, PbsUpdatesDto pbs)
    {
        ArgumentNullException.ThrowIfNull(pbs);
        return new NodeUpdatesDto
        {
            Node = name, Online = true, Error = pbs.Error, PveVersion = pbs.Version, RunningKernel = pbs.RunningKernel, Packages = pbs.Packages,
            KernelUpdatePending = pbs.KernelUpdatePending
        };
    }

    /// <summary>
    ///     Counters at the top of the Updates report: datacenter hosts AND PBS servers (otherwise the packages of a PBS
    ///     would be missing from the boxes), like the tile of the Reports home page (<see cref="ReportTiles.Updates" />).
    /// </summary>
    public static UpdateCounts ReportCounts(IEnumerable<IReadOnlyList<NodeUpdatesDto>?> hostGroups, int manyThreshold) =>
        Counts(hostGroups.SelectMany(g => g ?? []), manyThreshold);

    /// <summary>Counters of online hosts (an unreachable host is in none of them).</summary>
    public static UpdateCounts Counts(IEnumerable<NodeUpdatesDto> nodes, int manyThreshold)
    {
        var categories = nodes.Select(n => Category(n, manyThreshold)).ToList();
        return new UpdateCounts(categories.Count(c => c == UpdateCategory.UpToDate), categories.Count(c => c == UpdateCategory.ToUpdate),
            categories.Count(c => c == UpdateCategory.Many), categories.Count(c => c == UpdateCategory.Reboot),
            categories.Count(c => c == UpdateCategory.Unknown));
    }
}
