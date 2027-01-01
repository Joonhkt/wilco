using Entities.Localization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     A line of the Health list: a single point, or several points of the same type (same check, same severity, same block) gathered under
///     a single title giving their number. Each point keeps its action ("Set up", "Ignore", link) in the detail.
/// </summary>
public sealed record HealthRow(IReadOnlyList<HealthFindingDto> Findings)
{
    public bool IsGroup => Findings.Count > 1;

    public HealthFindingDto First => Findings[0];

    /// <summary>
    ///     Stable identity of the line (open or collapsed from one render to the next): that of the first point, which does not change as long as
    ///     the group lives.
    /// </summary>
    public string Id => First.Key ?? First.Title;
}

/// <summary>
///     Core of the grouping of the Health list. The counts (counters, rings, "points to see") remain those of the points: only the
///     display of the list gathers.
/// </summary>
public static class HealthGrouping
{
    /// <summary>
    ///     Lines of the list, in order of arrival (a group takes the place of its first point). The points gathered are those of the same block,
    ///     check and severity that each target an object (node, VM, storage, disk…); a point of an unknown check (kept before the identifier
    ///     was added) or that applies to the whole block stays alone.
    /// </summary>
    public static IReadOnlyList<HealthRow> Rows(IEnumerable<HealthFindingDto> findings)
    {
        ArgumentNullException.ThrowIfNull(findings);
        var rows = new List<HealthRow>();
        var groups = new Dictionary<(string Check, HealthSeverity Severity, string? Block), List<HealthFindingDto>>();
        foreach (var finding in findings)
        {
            if (finding.Check is not { Length: > 0 } check || string.IsNullOrEmpty(finding.Subject))
            {
                rows.Add(new HealthRow([finding]));
                continue;
            }

            var key = (check, finding.Severity, finding.DatacenterName);
            if (groups.TryGetValue(key, out var list))
            {
                list.Add(finding);
                continue;
            }

            list = [finding];
            groups[key] = list;
            rows.Add(new HealthRow(list));
        }

        return rows;
    }

    /// <summary>Title of a group ("Pending updates on 5 hosts"); without a formula for the check: "Family: 5 points of the same type".</summary>
    public static string Title(HealthRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!row.IsGroup)
            return row.First.Title;
        return Format(row.First.Check) is { } format
            ? Text.T(format, row.Findings.Count)
            : Text.T("{0} : {1} points du même type", row.First.Category, row.Findings.Count);
    }

    /// <summary>
    ///     True for the checks whose fixing action is part of the maintenance of a node (pending packages, reboot, old kernels and space in
    ///     /boot): their group offers the maintenance of the whole datacenter. The others (dynamic RAM, services, storages…) keep their actions
    ///     per point.
    /// </summary>
    public static bool FixedByDatacenterMaintenance(string? check) => check is "node-updates" or "node-reboot" or "node-kernels" or "node-boot-space";

    /// <summary>A group line of points fixed by the maintenance of a node: it carries "Maintenance of the whole datacenter".</summary>
    public static bool OffersDatacenterMaintenance(HealthRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.IsGroup && FixedByDatacenterMaintenance(row.First.Check);
    }

    private static string? Format(string? check) => check switch
    {
        "node-updates" => "Mises à jour en attente sur {0} hôtes",
        "node-reboot" => "Redémarrage à prévoir sur {0} hôtes",
        "node-offline" => "{0} hôtes hors ligne",
        "node-ram" => "RAM élevée sur {0} hôtes",
        "node-cpu" => "CPU élevé sur {0} hôtes",
        "node-swap" => "Swap utilisé sur {0} hôtes",
        "node-iowait" => "Attente disque élevée sur {0} hôtes",
        "node-peak-cpu" => "Pic de CPU sur {0} hôtes",
        "node-peak-ram" => "Pic de RAM sur {0} hôtes",
        "node-peak-disk" => "Pic de disque sur {0} hôtes",
        "host-subscription" => "Abonnement à revoir sur {0} hôtes",
        "host-clock" => "Horloge à revoir sur {0} hôtes",
        "host-dns" => "DNS à revoir sur {0} hôtes",
        "certificate" => "Certificats à renouveler sur {0} hôtes",
        "node-certificate-default" => "Certificat par défaut sur {0} hôtes",
        "ipmi-certificate" => "Empreinte de la carte de gestion changée sur {0} hôtes",
        "ipmi-unreachable" => "Carte de gestion injoignable sur {0} hôtes",
        "node-boot-space" => "Plus de place pour un noyau sur {0} hôtes",
        "node-kernels" => "Anciens noyaux à purger sur {0} hôtes",
        "node-zfs-arc" => "ARC ZFS trop gros sur {0} hôtes",
        "balloon-unused" => "RAM dynamique à activer sur {0} hôtes",
        "service-failed" => "{0} services en échec",
        "disk-zfs" => "{0} pools ZFS à regarder",
        "storage-full" => "{0} stockages presque pleins",
        "vm-locked" => "{0} VM verrouillées",
        "temp-storage-left" => "{0} stockages temporaires restés",
        "guest-left-off" => "{0} VM éteintes par {app}, pas redémarrées",
        "disk-smart" => "{0} disques en alerte SMART",
        "disk-wearout" => "{0} disques usés",
        _ => null
    };
}
