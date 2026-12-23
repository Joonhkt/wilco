using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Reports › Installed (by default the list of everything, with filters as in the inventory): one line per software over
///     all the VMs read, its VMs, its versions, the VMs to update (behind the most recent one of their system, or with a vulnerability), the
///     most severe vulnerability; Datacenter, System, State filters; key figures.
/// </summary>
public static class InstalledListRules
{
    /// <summary>"up to date" state: no VM behind nor with a vulnerability.</summary>
    public const string UpToDate = "ok";

    /// <summary>"to update" state: at least one VM behind or with a vulnerability.</summary>
    public const string ToUpdate = "update";

    /// <summary>"vulnerability" state: at least one VM with a counted vulnerability.</summary>
    public const string Vulnerable = "vuln";

    public const string Linux = "Linux";
    public const string Windows = "Windows";

    /// <summary>System family of a VM: Windows (registry or system read), otherwise Linux.</summary>
    public static string Family(GuestRefDto guest, GuestSoftwareDto read)
    {
        ArgumentNullException.ThrowIfNull(guest);
        ArgumentNullException.ThrowIfNull(read);
        return string.Equals(read.Manager, Windows, StringComparison.OrdinalIgnoreCase) || (guest.Os ?? "").StartsWith(Windows, StringComparison.OrdinalIgnoreCase)
            ? Windows
            : Linux;
    }

    /// <summary>System of the VM ("Debian 12"), its family if it is not read.</summary>
    public static string System(GuestRefDto guest, GuestSoftwareDto read) =>
        string.IsNullOrWhiteSpace(guest?.Os) ? Family(guest!, read) : guest.Os!;

    /// <summary>
    ///     VMs kept by the Datacenter and System filters (empty: all); a system choice stands for its family ("Linux") or the exact
    ///     system ("Debian 12").
    /// </summary>
    public static IReadOnlyList<(GuestRefDto Guest, GuestSoftwareDto Read)> Kept(IReadOnlyList<(GuestRefDto Guest, GuestSoftwareDto Read)> guests,
        IReadOnlyCollection<string>? datacenters, IReadOnlyCollection<string>? systems)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var dcs = (datacenters ?? []).Where(d => d.Length > 0).ToHashSet(StringComparer.Ordinal);
        var oses = (systems ?? []).Where(s => s.Length > 0).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. guests.Where(g => (dcs.Count == 0 || dcs.Contains(g.Guest.DatacenterId))
                                 && (oses.Count == 0 || oses.Contains(Family(g.Guest, g.Read)) || oses.Contains(System(g.Guest, g.Read))))
        ];
    }

    /// <summary>Systems of the VMs read (filter choices): the families, then each system, with their number of VMs.</summary>
    public static IReadOnlyList<InstalledSystemDto> Systems(IReadOnlyList<(GuestRefDto Guest, GuestSoftwareDto Read)> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var read = guests.Where(g => g.Read.Packages.Count > 0).ToList();
        var families = read.GroupBy(g => Family(g.Guest, g.Read)).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new InstalledSystemDto(g.Key, g.Key, g.Count()));
        var systems = read.Where(g => !string.IsNullOrWhiteSpace(g.Guest.Os)).GroupBy(g => (System: g.Guest.Os!, Family: Family(g.Guest, g.Read)))
            .OrderBy(g => g.Key.Family, StringComparer.Ordinal).ThenBy(g => g.Key.System, StringComparer.CurrentCulture)
            .Select(g => new InstalledSystemDto(g.Key.System, g.Key.Family, g.Count()));
        return [.. families, .. systems];
    }

    /// <summary>
    ///     One line per software (package name) whose name contains <paramref name="query" /> (empty: all), sorted by default: the most VMs to
    ///     update first, then the most versions, then the most VMs, then by name.
    /// </summary>
    public static IReadOnlyList<InstalledPackageDto> Rows(IReadOnlyList<(GuestRefDto Guest, GuestSoftwareDto Read)> guests, string? query)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var text = (query ?? "").Trim();
        return
        [
            .. guests.SelectMany(g => g.Read.Packages.Where(p => text.Length == 0 || p.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
                    .Select(p => (g.Guest, g.Read, Package: p)))
                .GroupBy(h => h.Package.Name, StringComparer.Ordinal)
                .Select(g =>
                {
                    var hits = g.Select(h => (h.Guest, h.Read, h.Package)).ToList();
                    var worst = hits.MaxBy(h => (h.Package.Severity, h.Package.Count)).Package;
                    return new InstalledPackageDto
                    {
                        Name = g.Key, Guests = hits.Select(h => Key(h.Guest)).Distinct().Count(),
                        Versions = hits.Select(h => h.Package.Version).Distinct(StringComparer.Ordinal).Count(),
                        ToUpdate = Stale(hits).Count, Vulnerable = hits.Where(h => h.Package.Count > 0).Select(h => Key(h.Guest)).Distinct().Count(),
                        Severity = worst.Severity, Count = worst.Count,
                        Families = [.. hits.Select(h => Family(h.Guest, h.Read)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]
                    };
                })
                .OrderByDescending(r => r.ToUpdate).ThenByDescending(r => r.Versions).ThenByDescending(r => r.Guests).ThenBy(r => r.Name, StringComparer.Ordinal)
        ];
    }

    /// <summary>
    ///     VMs to update for the same package: a counted vulnerability, or a version older than the most recent one seen on the same system
    ///     (two distributions do not have the same numbers: never compared with each other).
    /// </summary>
    public static IReadOnlySet<(string DatacenterId, int VmId)> Stale(IReadOnlyList<(GuestRefDto Guest, GuestSoftwareDto Read, PackageDto Package)> hits)
    {
        ArgumentNullException.ThrowIfNull(hits);
        var stale = hits.Where(h => h.Package.Count > 0).Select(h => Key(h.Guest)).ToHashSet();
        foreach (var system in hits.GroupBy(h => (h.Package.Name, System(h.Guest, h.Read))))
        {
            var order = PackageVersions.ForManager(system.First().Read.Manager);
            var newest = system.Select(h => h.Package.Version).Max(order);
            stale.UnionWith(system.Where(h => order.Compare(h.Package.Version, newest) < 0).Select(h => Key(h.Guest)));
        }

        return stale;
    }

    /// <summary>State of a line for the filter: vulnerability, otherwise to update, otherwise up to date; "to update" checked also keeps the vulnerabilities.</summary>
    public static bool Matches(InstalledPackageDto row, IReadOnlyCollection<string>? states)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (states is null || states.Count == 0)
            return true;
        return (states.Contains(UpToDate) && row.ToUpdate == 0 && row.Vulnerable == 0)
               || (states.Contains(ToUpdate) && row.ToUpdate > 0)
               || (states.Contains(Vulnerable) && row.Vulnerable > 0);
    }

    /// <summary>Lines kept by the State filter.</summary>
    public static IReadOnlyList<InstalledPackageDto> Filter(IReadOnlyList<InstalledPackageDto> rows, IReadOnlyCollection<string>? states) =>
        [.. (rows ?? throw new ArgumentNullException(nameof(rows))).Where(r => Matches(r, states))];

    /// <summary>Key figures (before the State filter, so that each tile keeps its number): software, to update, with a vulnerability, up to date.</summary>
    public static (int Software, int ToUpdate, int Vulnerable, int UpToDate) Counts(IReadOnlyList<InstalledPackageDto> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return (rows.Count, rows.Count(r => r.ToUpdate > 0), rows.Count(r => r.Vulnerable > 0), rows.Count(r => r.ToUpdate == 0 && r.Vulnerable == 0));
    }

    /// <summary>List of the address ("?state=update,vuln"): non-empty values, without duplicates.</summary>
    public static IReadOnlySet<string> Split(string? value) =>
        TextRules.CommaList(value).ToHashSet(StringComparer.Ordinal);

    /// <summary>Address value of a checked list, null if nothing is checked (parameter removed).</summary>
    public static string? Join(IReadOnlyCollection<string> values) =>
        values.Count == 0 ? null : string.Join(',', values.Order(StringComparer.Ordinal));

    private static (string DatacenterId, int VmId) Key(GuestRefDto guest) => (guest.DatacenterId, guest.VmId);
}
