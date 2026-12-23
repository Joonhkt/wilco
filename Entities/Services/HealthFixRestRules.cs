using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Pure rules of the last Health actions: service of a node to restart, VM of an "Old snapshot" item, Ceph pool quota raised, cut
///     corosync link.
/// </summary>
public static class HealthFixRestRules
{
    private const long OneGiB = 1L << 30;

    /// <summary>Share of the alert threshold (Ceph, "Pool quota: warning") aimed for once the quota is raised: 75 % of 80 % = 60 % by default.</summary>
    public const double QuotaTargetOfThreshold = 0.75;

    /// <summary>Usage aimed for after raising (0 to 1) for a given alert threshold (0 to 1): always below the threshold, so that the point disappears.</summary>
    public static double QuotaTarget(double warningFraction) => warningFraction * QuotaTargetOfThreshold;

    /// <summary>"nœud/service" subject of the "Failed service" point; null if unreadable or if the service name is outside the Proxmox alphabet.</summary>
    public static (string Node, string Service)? ServiceOf(string? subject)
    {
        var slash = subject?.IndexOf('/', StringComparison.Ordinal) ?? -1;
        if (slash <= 0 || slash == subject!.Length - 1)
            return null;
        var (node, service) = (subject[..slash], subject[(slash + 1)..]);
        return service.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '@') ? (node, service) : null;
    }

    /// <summary>"nœud/lien" subject of the "Corosync link cut" point: the node where corosync is to be restarted; null if unreadable.</summary>
    public static string? LinkNodeOf(string? subject)
    {
        var slash = subject?.IndexOf('/', StringComparison.Ordinal) ?? -1;
        return slash <= 0 ? null : subject![..slash];
    }

    /// <summary>Text shown and sent back with the action: "vmid:snapshot" separated by commas, in VM order.</summary>
    public static string SnapshotsShown(IEnumerable<(int VmId, string Name)> snapshots) =>
        string.Join(",", snapshots.OrderBy(s => s.VmId).ThenBy(s => s.Name, StringComparer.Ordinal).Select(s => $"{s.VmId.ToString(CultureInfo.InvariantCulture)}:{s.Name}"));

    /// <summary>
    ///     New quota of a pool: the current raw usage brought to <see cref="QuotaTarget" /> of the alert threshold, rounded up to the next GB,
    ///     never below the old quota nor above the script limit; null if the quota cannot go up any more.
    /// </summary>
    public static long? RaisedQuota(double usedBytes, long currentQuota, long max, double warningFraction)
    {
        var wanted = (long)Math.Ceiling(usedBytes / QuotaTarget(warningFraction) / OneGiB) * OneGiB;
        var raised = Math.Min(Math.Max(wanted, currentQuota + OneGiB), max);
        return raised > currentQuota ? raised : null;
    }
}
