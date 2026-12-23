using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Group of an update, in display order.</summary>
public enum PackageGroup
{
    Kernel,
    Security,
    Proxmox,
    Ceph,
    System
}

/// <summary>Packages of a group: group name and packages (same order as <see cref="PackageListRules.Ordered" />).</summary>
public sealed record PackageGroupDto(PackageGroup Group, string Label, IReadOnlyList<PackageUpdateDto> Packages);

/// <summary>
///     What an update brings (pure core, tested): a title first ("Proxmox VE 9.0.10 → 9.0.11 · kernel 6.14.8 → 6.14.11 (reboot
///     needed) · 3 security fixes"), then groups (kernel, security, Proxmox, Ceph, system), each package in one click, the excerpt of
///     its changelog on demand.
/// </summary>
public static partial class PackageDigestRules
{
    private static readonly string[] _ProxmoxPrefixes = ["pve-", "proxmox-", "libpve-", "libproxmox-", "qemu-server", "lxc-pve", "lxcfs", "novnc-pve", "spiceterm", "vncterm", "pve"];
    private static readonly string[] _CephPrefixes = ["ceph", "librados", "librbd", "libcephfs", "libradosstriper", "python3-ceph", "python3-rados", "python3-rbd", "python3-cephfs", "radosgw", "rbd-"];

    /// <summary>Group of a package: the kernel, then a security fix, then Proxmox, Ceph, the rest of the system.</summary>
    public static PackageGroup GroupOf(PackageUpdateDto package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var name = package.Package;
        return PackageListRules.IsKernel(name) ? PackageGroup.Kernel
            : package.Security ? PackageGroup.Security
            : _CephPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)) ? PackageGroup.Ceph
            : _ProxmoxPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)) ? PackageGroup.Proxmox
            : PackageGroup.System;
    }

    /// <summary>Non-empty groups, in <see cref="PackageGroup" /> order.</summary>
    public static IReadOnlyList<PackageGroupDto> Groups(IEnumerable<PackageUpdateDto> packages) =>
    [
        .. PackageListRules.Ordered(packages).GroupBy(GroupOf).OrderBy(g => g.Key)
            .Select(g => new PackageGroupDto(g.Key, GroupLabel(g.Key), [.. g]))
    ];

    public static string GroupLabel(PackageGroup group) => group switch
    {
        PackageGroup.Kernel => Messages.Packages_Group_Kernel,
        PackageGroup.Security => Messages.Packages_Group_Security,
        PackageGroup.Proxmox => Messages.Packages_Group_Proxmox,
        PackageGroup.Ceph => Messages.Packages_Group_Ceph,
        _ => Messages.Packages_Group_System
    };

    /// <summary>
    ///     The title: Proxmox VE (pve-manager), the kernel (and "reboot needed"), Ceph (ceph-common), the number of security fixes;
    ///     without any of these, the number of packages. Empty without packages.
    /// </summary>
    /// <param name="packages">Pending packages.</param>
    /// <param name="rebootNeeded">A reboot will be needed (new kernel, or already requested by the node).</param>
    public static IReadOnlyList<string> Headline(IReadOnlyList<PackageUpdateDto> packages, bool rebootNeeded)
    {
        ArgumentNullException.ThrowIfNull(packages);
        if (packages.Count == 0)
            return [];
        var parts = new List<string>();
        if (packages.FirstOrDefault(p => p.Package == "pve-manager") is { } pve)
            parts.Add(FromTo(Messages.Packages_Head_Proxmox, pve));
        var kernel = PackageListRules.Ordered(packages).FirstOrDefault(p => PackageListRules.IsKernel(p.Package));
        if (kernel is not null)
        {
            var text = kernel.OldVersion is { Length: > 0 } && kernel.Version is { Length: > 0 }
                ? FromTo(Messages.Packages_Head_Kernel, kernel)
                : string.Format(CultureInfo.CurrentCulture, Messages.Packages_Head_KernelNew, KernelVersion(kernel));
            parts.Add(rebootNeeded ? string.Format(CultureInfo.CurrentCulture, Messages.Packages_Head_RebootNeeded, text) : text);
        }
        else if (rebootNeeded)
            parts.Add(Messages.Packages_Head_Reboot);

        if (packages.FirstOrDefault(p => p.Package == "ceph-common") is { } ceph)
            parts.Add(FromTo(Messages.Packages_Head_Ceph, ceph));
        var security = packages.Count(p => p.Security);
        if (security > 0)
            parts.Add(Words.N(security, Messages.Packages_Head_Security_One, Messages.Packages_Head_Security_Many));
        if (parts.Count == 0)
            parts.Add(Words.N(packages.Count, Messages.Packages_One, Messages.Packages_Many));
        return parts;
    }

    /// <summary>"Proxmox VE 9.0.10 → 9.0.11" (version alone if the old one is missing).</summary>
    private static string FromTo(string name, PackageUpdateDto package) =>
        package.OldVersion is { Length: > 0 } before && package.Version is { Length: > 0 } after && before != after
            ? $"{name} {before} → {after}"
            : $"{name} {package.Version}";

    /// <summary>Version of a new kernel, read in its name ("proxmox-kernel-6.14.11-2-pve-signed" → "6.14.11-2"), otherwise its version.</summary>
    private static string KernelVersion(PackageUpdateDto kernel) =>
        KernelInName().Match(kernel.Package) is { Success: true } m ? m.Groups[1].Value : kernel.Version ?? "";

    /// <summary>
    ///     Excerpt of the changelog (output of "apt changelog"): the first entry only (up to its "-- " signature), at most
    ///     <paramref name="maxLines" /> non-empty lines.
    /// </summary>
    public static string Excerpt(string? changelog, int maxLines)
    {
        if (string.IsNullOrWhiteSpace(changelog) || maxLines <= 0)
            return "";
        var lines = new List<string>();
        foreach (var raw in changelog.Replace("\r", "", StringComparison.Ordinal).Split('\n'))
        {
            if (raw.StartsWith(" -- ", StringComparison.Ordinal))
                break;
            if (raw.Trim().Length == 0)
                continue;
            lines.Add(raw.TrimEnd());
            if (lines.Count >= maxLines)
                break;
        }

        return string.Join('\n', lines);
    }

    /// <summary>Fixed vulnerabilities cited in the excerpt ("CVE-2025-1234"), without duplicates, in order.</summary>
    public static IReadOnlyList<string> Cves(string? text) =>
        string.IsNullOrEmpty(text) ? [] : [.. CveId().Matches(text).Select(m => m.Value).Distinct(StringComparer.Ordinal)];

    /// <summary>Valid Debian package name ("pve-manager", "libpve-common-perl"): nothing else is sent to Proxmox.</summary>
    public static bool IsPackageName(string? name) => name is { Length: > 0 and <= 128 } && PackageName().IsMatch(name);

    /// <summary>Valid Debian version ("9.0.11", "1:2.3-4+deb13u1"), or absent.</summary>
    public static bool IsVersion(string? version) => version is null || (version.Length <= 128 && PackageVersion().IsMatch(version));

    [GeneratedRegex(@"^[a-z0-9][a-z0-9+.\-]*\z")]
    private static partial Regex PackageName();

    [GeneratedRegex(@"^[A-Za-z0-9.+:~\-]+\z")]
    private static partial Regex PackageVersion();

    [GeneratedRegex(@"kernel-(\d+\.\d+\.\d+(?:-\d+)?)")]
    private static partial Regex KernelInName();

    [GeneratedRegex(@"CVE-\d{4}-\d{4,}")]
    private static partial Regex CveId();
}
