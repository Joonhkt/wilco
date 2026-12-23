using Entities.Models;

namespace Entities.Services;

/// <summary>
///     A vulnerability detected in a VM (VM page › Software › Detected vulnerabilities): a running software, or a package (by source package,
///     "openssl" for openssl and libssl1.1) that does not carry a software already shown.
/// </summary>
public sealed record SoftwareFinding(string Key, SoftwareCategory Category, string Name, string Version, VulnerabilitySeverity Severity, int Count,
    IReadOnlyList<VulnerabilityDto> Vulnerabilities, FixDto? Fix, SoftwareDto? Software);

/// <summary>End of support of the system to state in the summary: past (since), or near (until).</summary>
public sealed record SystemSupport(bool Ended, DateOnly Date);

/// <summary>
///     A KB pending in Windows Update and the vulnerabilities it fixes according to MSRC ("missing KB"); <paramref name="Offered" /> false:
///     missing according to MSRC but not offered by Windows Update at the last reading.
/// </summary>
public sealed record PendingKb(WindowsUpdateDto Update, IReadOnlyList<VulnerabilityDto> Vulnerabilities, bool Offered = true);

/// <summary>What "Detected vulnerabilities" says without a vulnerability: checked, packages not read yet, or read but not checked (system
/// outside the database).</summary>
public enum NoFindingState
{
    Checked,
    PackagesNotRead,
    PackagesNotChecked
}

/// <summary>Where the updates of a VM stand: not read yet, up to date, or pending.</summary>
public enum PackageUpdateState
{
    Unread,
    UpToDate,
    Pending,
    ReadFailed
}

/// <summary>Pending updates of a VM: the state, their number and, among them, the security ones.</summary>
public sealed record PackageUpdates(PackageUpdateState State, int Count, int Security);

/// <summary>
///     Software tab of the VM page, on one page (pure core, tested): summary (system, main software, near end of support), detected
///     vulnerabilities (software and packages together, from the most severe to the least severe), pending KBs with the MSRC vulnerabilities they fix.
/// </summary>
public static class SoftwareSheetRules
{
    /// <summary>Main software shown in the summary, at most.</summary>
    public const int MainApps = 4;

    /// <summary>
    ///     Without a vulnerability found, what can honestly be said: "No known vulnerability" only if the packages are read and
    ///     checked; without packages read, or with a reason for not checking, only the running software has been.
    /// </summary>
    public static NoFindingState NoFinding(GuestSoftwareDto read)
    {
        ArgumentNullException.ThrowIfNull(read);
        return read.Packages.Count == 0 ? NoFindingState.PackagesNotRead
            : read.Notice is not null ? NoFindingState.PackagesNotChecked
            : NoFindingState.Checked;
    }

    /// <summary>The system read ("Ubuntu 20.04"), null if it is not.</summary>
    public static SoftwareDto? System(GuestSoftwareDto read)
    {
        ArgumentNullException.ThrowIfNull(read);
        return read.Software.FirstOrDefault(s => s.Category == SoftwareCategory.System);
    }

    /// <summary>
    ///     Full system version to state under the title: only if it brings more than the title ("Debian 13" → "Debian GNU/Linux 13
    ///     (trixie)"); null if it is empty or identical.
    /// </summary>
    public static string? FullOs(string? title, string? osFull)
    {
        var full = (osFull ?? "").Trim();
        return full.Length == 0 || string.Equals(full, (title ?? "").Trim(), StringComparison.OrdinalIgnoreCase) ? null : full;
    }

    /// <summary>Main running software ("nginx 1.18.0", "PHP 7.4.3"), in the order of "What runs", <see cref="MainApps" /> at most.</summary>
    public static IReadOnlyList<string> Apps(GuestSoftwareDto read)
    {
        ArgumentNullException.ThrowIfNull(read);
        return [.. read.Software.Where(s => s.Category != SoftwareCategory.System).Select(s => $"{s.Name} {s.Version}".Trim()).Distinct(StringComparer.Ordinal).Take(MainApps)];
    }

    /// <summary>
    ///     End of support of the system to state: past, or in less than <paramref name="soonDays" /> days (the single "near end of support" threshold);
    ///     null: followed longer, follows its distribution, or unknown date.
    /// </summary>
    public static SystemSupport? Support(SupportDto support, DateOnly today, int soonDays)
    {
        ArgumentNullException.ThrowIfNull(support);
        return support switch
        {
            { State: SupportState.EndOfLife, Date: { } since } => new SystemSupport(true, since),
            { State: SupportState.Supported, Date: { } until } when until < today.AddDays(Math.Max(0, soonDays)) => new SystemSupport(until < today, until),
            _ => null
        };
    }

    /// <summary>
    ///     Detected vulnerabilities: each software that has some, then each source package that has some and does not carry a software already
    ///     shown; from the most
    ///     severe to the least severe, then from most vulnerabilities to fewest, then by name.
    /// </summary>
    public static IReadOnlyList<SoftwareFinding> Findings(GuestSoftwareDto read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var software = read.Software.Where(s => s.Count > 0)
            .Select(s => new SoftwareFinding(s.Key, s.Category, s.Name, s.Version, s.Severity, s.Count, s.Vulnerabilities, s.Fix, s));
        var packages = read.Packages.Where(p => p.Count > 0 && p.Software is null).GroupBy(p => p.Source ?? p.Name, StringComparer.Ordinal)
            .Select(g =>
            {
                var worst = g.OrderByDescending(p => p.Severity).ThenByDescending(p => p.Count).First();
                var main = g.FirstOrDefault(p => p.Name == g.Key) ?? worst;
                return new SoftwareFinding("pkg:" + g.Key, SoftwareCategory.Package, main.Name, main.Version, worst.Severity, worst.Count, worst.Vulnerabilities, main.Fix ?? worst.Fix, null);
            });
        return [.. software.Concat(packages).OrderByDescending(f => f.Severity).ThenByDescending(f => f.Count).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Vulnerabilities not counted of a "Detected vulnerabilities" row: minor according to the distribution, muted.</summary>
    public static IReadOnlyList<VulnerabilityDto> Aside(GuestSoftwareDto read, SoftwareFinding finding)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(finding);
        return finding.Software is { } software
            ? software.Aside
            : [.. read.Packages.Where(p => "pkg:" + (p.Source ?? p.Name) == finding.Key).SelectMany(p => p.Aside).DistinctBy(v => v.Id, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    ///     Software and source packages whose vulnerabilities are all not counted (minor, muted): absent from "Detected vulnerabilities", collapsed
    ///     under it; by name.
    /// </summary>
    public static IReadOnlyList<(string Name, string Version, IReadOnlyList<VulnerabilityDto> Aside)> AsideOnly(GuestSoftwareDto read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var software = read.Software.Where(s => s.Count == 0 && s.Aside.Count > 0).Select(s => (s.Name, s.Version, s.Aside));
        var packages = read.Packages.Where(p => p.Software is null && p.Count == 0 && p.Aside.Count > 0).GroupBy(p => p.Source ?? p.Name, StringComparer.Ordinal)
            .Select(g => (g.Key, (g.FirstOrDefault(p => p.Name == g.Key) ?? g.First()).Version,
                (IReadOnlyList<VulnerabilityDto>)[.. g.SelectMany(p => p.Aside).DistinctBy(v => v.Id, StringComparer.OrdinalIgnoreCase)]));
        return [.. software.Concat(packages).OrderBy(x => x.Item1, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    ///     What has a vulnerability, named like "Detected vulnerabilities" (one row per software or source package): the packages window counts the
    ///     same thing (otherwise: "Security only · 152 packages" next to "Detected vulnerabilities · 75", binary packages on one side).
    /// </summary>
    public static IReadOnlyList<string> VulnerableNames(GuestSoftwareDto read) =>
        [.. Findings(read).Select(f => f.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>
    ///     Pending KBs (last Windows Update reading) and the system vulnerabilities they fix ("fixed by", MSRC database); those
    ///     that fix some first, in Windows Update order otherwise; then the KBs missing according to MSRC that Windows Update does not offer.
    /// </summary>
    public static IReadOnlyList<PendingKb> PendingKbs(IReadOnlyList<WindowsUpdateDto> updates, GuestSoftwareDto? read)
    {
        ArgumentNullException.ThrowIfNull(updates);
        var vulnerabilities = read is null ? [] : System(read)?.Vulnerabilities ?? [];
        var offered = updates.Select(u => u.Kb).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = vulnerabilities.Where(v => v.FixedBy is { } kb && !offered.Contains(kb)).GroupBy(v => v.FixedBy!, StringComparer.OrdinalIgnoreCase)
            .Select(g => new PendingKb(new WindowsUpdateDto { Id = "msrc:" + g.Key, Kb = g.Key }, [.. g], false));
        return
        [
            .. updates.Select(u => new PendingKb(u,
                    u.Kb is { } kb ? [.. vulnerabilities.Where(v => string.Equals(v.FixedBy, kb, StringComparison.OrdinalIgnoreCase))] : []))
                .OrderByDescending(p => p.Vulnerabilities.Count > 0),
            .. missing
        ];
    }

    /// <summary>
    ///     KBs that fix a system vulnerability according to MSRC but that Windows Update does not offer (last reading): shown as soon as
    ///     the Windows Update window opens, not only after the update (to know whether "Update everything" fixes the vulnerability).
    /// </summary>
    public static IReadOnlyList<string> MissingKbs(IReadOnlyList<WindowsUpdateDto> updates, GuestSoftwareDto? read) =>
        [.. PendingKbs(updates, read).Where(k => !k.Offered).Select(k => k.Update.Kb).OfType<string>()];

    /// <summary>KBs that fix a system vulnerability (offered or missing according to MSRC): the header number, that of the list.</summary>
    public static int KbsWithVulnerabilities(IReadOnlyList<PendingKb> kbs)
    {
        ArgumentNullException.ThrowIfNull(kbs);
        return kbs.Count(k => k.Vulnerabilities.Count > 0);
    }

    /// <summary>
    ///     Pending updates, as stated by the VM page header ("Updates · N" badge) and the Software tab (large badge): Windows,
    ///     those of Windows Update once read; otherwise the count read by the agent; nothing read: <see cref="PackageUpdateState.Unread" />.
    /// </summary>
    public static PackageUpdates Updates(GuestPackagesStateDto? packages)
    {
        if (packages is { Windows: false, PendingFailed: true })
            return new PackageUpdates(PackageUpdateState.ReadFailed, 0, 0);
        var (count, security) = packages switch
        {
            { Windows: true, PendingAt: not null } p => ((int?)p.Updates.Count, p.Updates.Count(u => u.Security)),
            { Pending: { } pending } p => (pending, p.PendingSecurity ?? 0),
            _ => (null, 0)
        };
        return count is not { } n ? new PackageUpdates(PackageUpdateState.Unread, 0, 0)
            : new PackageUpdates(n == 0 ? PackageUpdateState.UpToDate : PackageUpdateState.Pending, n, security);
    }
}
