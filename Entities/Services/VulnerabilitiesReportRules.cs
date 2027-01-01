using System.Globalization;
using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Pure core of the Vulnerabilities page (code-behind <c>VulnerabilitiesReport.razor.cs</c>): Object, VM, Datacenter and search filters,
///     count of VMs read, link of a VM, reason why a "Fix" is greyed out, freshness texts. Tested.
/// </summary>
public static class VulnerabilitiesReportRules
{
    /// <summary>VM / Node filter ("?object="): "vm", "node", empty or other for everything.</summary>
    public static bool KindMatches(string? kind, GuestRefDto guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return kind switch { "vm" => guest.Node is null, "node" => guest.Node is not null, _ => true };
    }

    /// <summary>Object and VM filters ("?vm=dc:n"): is the machine in them?</summary>
    public static bool InScope(string? kind, (string DatacenterId, int VmId)? vm, GuestRefDto guest) =>
        KindMatches(kind, guest) && (vm is not { } one || (guest.DatacenterId == one.DatacenterId && guest.VmId == one.VmId));

    /// <summary>Common filters of the page: chosen datacenter (empty: all), Object, system (OS) and VM of the address.</summary>
    public static bool KeepsBase(GuestRefDto guest, string datacenterId, string? kind, string? osQuery, (string DatacenterId, int VmId)? vm)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return (datacenterId.Length == 0 || guest.DatacenterId == datacenterId) && KindMatches(kind, guest) && OsMajorRules.Matches(osQuery, guest.Os)
               && (vm is not { } one || (guest.DatacenterId == one.DatacenterId && guest.VmId == one.VmId));
    }

    /// <summary>VM of the address ("?vm=dc:n"), null: all or malformed address.</summary>
    public static (string DatacenterId, int VmId)? ParseVm(string? value)
    {
        if (value is { } vm && vm.LastIndexOf(':') is var colon and > 0
            && int.TryParse(vm[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var vmId))
            return (vm[..colon], vmId);
        return null;
    }

    /// <summary>Page of the VM (Software tab) or of the node (Vulnerabilities tab).</summary>
    public static string GuestHref(GuestRefDto guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return guest.Node is { } node
            ? $"/datacenters/{Uri.EscapeDataString(guest.DatacenterId)}/nodes/{Uri.EscapeDataString(node)}?tab=vulnerabilities"
            : $"{AppLinks.Guest(guest.DatacenterId, guest.VmId)}?tab=software";
    }

    /// <summary>Machines (VMs, containers, nodes) carrying at least one vulnerable software, of a datacenter (empty: all).</summary>
    public static int FlawedMachineCount(VulnerabilityReportDto report, string datacenterId)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.Guests.Count(g => datacenterId.Length == 0 || g.Guest.DatacenterId == datacenterId);
    }

    /// <summary>VMs read that are shown (chosen datacenter); "My VMs": their own running ones, minus those not read.</summary>
    public static int ReadCount(VulnerabilityReportDto report, string datacenterId, bool mine, IReadOnlySet<(string DatacenterId, int VmId)>? mineSet)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (mine && mineSet is { } own)
        {
            var inScope = own.Count(m => datacenterId.Length == 0 || m.DatacenterId == datacenterId);
            return Math.Max(0, inScope - report.Unread.Count(u => (datacenterId.Length == 0 || u.Guest.DatacenterId == datacenterId) && own.Contains((u.Guest.DatacenterId, u.Guest.VmId))));
        }

        return datacenterId.Length == 0 ? report.Read : report.ReadByDatacenter.GetValueOrDefault(datacenterId);
    }

    /// <summary>Search of the list by software: name and version, category (displayed label), vulnerability identifiers or name of a VM.</summary>
    public static bool MatchesSoftware(VulnerableSoftwareDto row, string search, string categoryLabel)
    {
        ArgumentNullException.ThrowIfNull(row);
        return search.Length == 0 || $"{row.Name} {row.Version}".Contains(search, StringComparison.OrdinalIgnoreCase)
                                  || categoryLabel.Contains(search, StringComparison.OrdinalIgnoreCase)
                                  || row.Ids.Any(id => id.Contains(search, StringComparison.OrdinalIgnoreCase))
                                  || row.Guests.Any(g => g.Name.Contains(search, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Search of the list by VM: its name or one of its software.</summary>
    public static bool MatchesGuest(VulnerableGuestDto guest, string search)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return search.Length == 0 || guest.Guest.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                                  || guest.Software.Any(s => s.Contains(search, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Key of an open row (software and version).</summary>
    public static string RowKey(VulnerableSoftwareDto row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return $"{row.Key}|{row.Version}";
    }

    /// <summary>At-risk packages of a system, in their own rows ("openssl, sudo").</summary>
    public static IReadOnlyList<string> SystemPackages(IReadOnlyList<VulnerableSoftwareDto> rows, VulnerableSoftwareDto system)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(system);
        return
        [
            .. rows.Where(r => r.Category == SoftwareCategory.Package && r.Support.System == $"{system.Name} {system.Version}".Trim())
                .Select(r => r.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
        ];
    }

    /// <summary>"No fix yet" (greyed out) for vulnerabilities without a fixed version, excluding end of support.</summary>
    public static bool NoFixYet(VulnerableSoftwareDto row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Fix is { Version: null, Unfixed: > 0 } && row.Support.State != SupportState.EndOfLife;
    }

    /// <summary>Share read, from 0 to 100; 100 when there is nothing to read.</summary>
    public static int Percent(int done, int total) => total <= 0 ? 100 : (int)Math.Round(100.0 * Math.Min(done, total) / total);

    /// <summary>"vulnerabilities up to date at 04:00" (today), otherwise "vulnerabilities as of 20/10".</summary>
    public static string FreshText(DateTimeOffset at, DateTime now)
    {
        var local = at.ToLocalTime();
        return local.Date == now.Date
            ? T("failles à jour à {0}", local.ToString("HH:mm", CultureInfo.CurrentCulture))
            : T("failles au {0}", local.ToString("dd/MM", CultureInfo.CurrentCulture));
    }

    /// <summary>Title of the banner for up-to-date machines waiting for a fix: the number of those machines, never a sentence about the whole report.</summary>
    public static string AwaitingTitle(int count) =>
        count == 1 ? T("1 machine à jour attend un correctif") : T("{0} machines à jour attendent un correctif", count);

    /// <summary>Label of a family of machines in the banner for up-to-date machines waiting for a fix.</summary>
    public static string FamilyLabel(GuestFamily family) => family switch
    {
        GuestFamily.Lxc => "LXC",
        GuestFamily.Docker => T("Docker"),
        GuestFamily.Node => T("Hôtes"),
        _ => "VM"
    };

    /// <summary>Targets of the updates window: VMs only (not nodes), once each.</summary>
    public static List<GuestTarget> Targets(IEnumerable<GuestRefDto> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return [.. guests.Where(g => g.Node is null).Select(g => new GuestTarget { DatacenterId = g.DatacenterId, VmId = g.VmId }).DistinctBy(t => (t.DatacenterId, t.VmId))];
    }

    /// <summary>Proxmox hosts among the machines, once each: the updates window names them, and never updates them itself.</summary>
    public static List<GuestRefDto> Hosts(IEnumerable<GuestRefDto> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return [.. guests.Where(g => g.Node is not null).DistinctBy(g => (g.DatacenterId, g.Node)).OrderBy(g => g.Node, StringComparer.Ordinal)];
    }

    /// <summary>"Fix" of the bulk bar greyed out: view as, nothing fixable, Windows and Linux mixed, too many packages; null: enabled.</summary>
    public static string? ResolveBlocked(IReadOnlyList<VulnerableGuestDto> guests, bool viewingAs)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var fixes = guests.SelectMany(g => g.Fixes).Distinct(StringComparer.Ordinal).Count();
        return viewingAs ? T("Lecture seule (voir comme)")
            : fixes == 0 ? T("Rien de corrigeable sur ces VM : pas encore de correctif connu")
            : guests.Where(g => g.Fixes.Count > 0).Select(g => g.Windows).Distinct().Count() > 1 ? T("VM Windows et Linux : à résoudre séparément")
            : fixes > NodeSshRules.PackagesMax ? T("{0} paquets ou KB au plus à la fois ; cochez moins de VM", NodeSshRules.PackagesMax)
            : null;
    }

    /// <summary>
    ///     One row per software that can be updated in one click: a package (or KBs on Windows) that fixes, a known version;
    ///     never "no fix yet".
    /// </summary>
    public static bool HasUpdate(VulnerableSoftwareDto row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Fix is { Package: not null } fix && !NoFixYet(row) && (fix.Windows ? fix.Packages.Count > 0 : fix.Version is not null);
    }

    /// <summary>Label of a row button: "Update openssl on 2 VMs", "Install KB5068861" (Windows).</summary>
    public static string UpdateLabel(VulnerableSoftwareDto row, int guests)
    {
        ArgumentNullException.ThrowIfNull(row);
        var fix = row.Fix ?? new FixDto();
        if (fix.Windows && fix.Packages.Count > 0)
            return fix.Packages.Count == 1
                ? guests > 1 ? T("Installer {0} sur {1} VM", fix.Packages[0], guests) : T("Installer {0}", fix.Packages[0])
                : guests > 1 ? T("Installer les {0} KB sur {1} VM", fix.Packages.Count, guests) : T("Installer les {0} KB", fix.Packages.Count);
        var target = fix.Package ?? row.Name;
        return guests > 1 ? T("Mettre à jour {0} sur {1} VM", target, guests) : T("Mettre à jour {0}", target);
    }

    /// <summary>
    ///     Bulk update of rows by software (boxes, "Update everything"): the targeted VMs (once each, nodes excluded), the packages
    ///     or KBs to install (once each) and the reason of a greyed button (view as, nothing fixable, Windows and Linux mixed, too many packages).
    /// </summary>
    public static SoftwareUpdateTargets SoftwareUpdatePlan(IReadOnlyList<VulnerableSoftwareDto> rows, bool viewingAs)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var fixable = rows.Where(HasUpdate).ToList();
        var guests = fixable.SelectMany(r => r.Guests).Where(g => g.Node is null).DistinctBy(g => (g.DatacenterId, g.VmId)).ToList();
        var packages = fixable.SelectMany(r => r.Fix!.Packages.Count > 0 ? r.Fix.Packages : [r.Fix.Package!]).Distinct(StringComparer.Ordinal).ToList();
        var blocked = viewingAs ? T("Lecture seule (voir comme)")
            : fixable.Count == 0 || guests.Count == 0 || packages.Count == 0 ? T("Rien de corrigeable sur ces VM : pas encore de correctif connu")
            : fixable.Select(r => r.Fix!.Windows).Distinct().Count() > 1 ? T("VM Windows et Linux : à résoudre séparément")
            : packages.Count > NodeSshRules.PackagesMax ? T("{0} paquets ou KB au plus à la fois ; cochez moins de VM", NodeSshRules.PackagesMax)
            : null;
        return new SoftwareUpdateTargets(guests, packages, blocked);
    }

    /// <summary>Current snoozes: a review date that has passed no longer counts; the closest first.</summary>
    public static List<VulnerabilityMuteDto> ActiveMutes(IEnumerable<VulnerabilityMuteDto> mutes, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(mutes);
        return [.. mutes.Where(m => m.ReviewOn >= today).OrderBy(m => m.ReviewOn).ThenBy(m => m.Value, StringComparer.Ordinal)];
    }

    /// <summary>Name of a VM of the address, read in the report (software, at-risk VMs, not read); null: unknown.</summary>
    public static string? VmName(VulnerabilityReportDto? report, (string DatacenterId, int VmId) vm) =>
        report?.Software.SelectMany(s => s.Guests).Concat(report.Guests.Select(g => g.Guest)).Concat(report.Unread.Select(u => u.Guest))
            .FirstOrDefault(g => g.DatacenterId == vm.DatacenterId && g.VmId == vm.VmId)?.Name;
}

/// <summary>Bulk update of rows by software: targeted VMs, packages or KBs, reason it is greyed out (null: enabled).</summary>
public sealed record SoftwareUpdateTargets(IReadOnlyList<GuestRefDto> Guests, IReadOnlyList<string> Packages, string? Blocked);
