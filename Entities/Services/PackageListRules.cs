using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     List of a node's pending packages (pure core, tested): the kernel first, then by name; one-line summary ("kernel 6.8.12-4 →
///     6.8.12-5 + 11 packages") for the maintenance wizard and the cluster update.
/// </summary>
public static class PackageListRules
{
    /// <summary>
    ///     Kernel package (proxmox-kernel-*, pve-kernel-*, linux-image-*), excluding boot scripts (proxmox-kernel-helper, pve-kernel-helper:
    ///     proxmox-boot-tool, not a kernel to load).
    /// </summary>
    public static bool IsKernel(string package) =>
        (package.StartsWith("proxmox-kernel-", StringComparison.Ordinal) || package.StartsWith("pve-kernel-", StringComparison.Ordinal)
         || package.StartsWith("linux-image-", StringComparison.Ordinal))
        && !package.EndsWith("-helper", StringComparison.Ordinal);

    /// <summary>The package only takes effect after a restart of the host: a kernel, or the microcode of the processor.</summary>
    public static bool NeedsRestart(string package) => IsKernel(package) || package is "proxmox-default-kernel" or "intel-microcode" or "amd64-microcode";

    /// <summary>The kernel first, then the security fixes, then the rest; by name within each group.</summary>
    public static IReadOnlyList<PackageUpdateDto> Ordered(IEnumerable<PackageUpdateDto> packages) =>
        [.. packages.OrderBy(p => IsKernel(p.Package) ? 0 : p.Security ? 1 : 2).ThenBy(p => p.Package, StringComparer.Ordinal)];

    /// <summary>List to paste into a ticket: one line "package: current version → new version", the kernel first (same order as the screen).</summary>
    public static string CopyText(IEnumerable<PackageUpdateDto> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        return string.Join('\n', Ordered(packages).Select(p =>
            string.IsNullOrEmpty(p.OldVersion) ? $"{p.Package} : {p.Version}" : $"{p.Package} : {p.OldVersion} → {p.Version}"));
    }

    /// <summary>
    ///     One line: "kernel 6.8.12-4 → 6.8.12-5 + 11 packages" when a kernel is pending (versions if it has them), otherwise "12
    ///     packages"; empty without packages.
    /// </summary>
    public static string Summary(IReadOnlyList<PackageUpdateDto> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        if (packages.Count == 0)
            return "";
        var kernel = Ordered(packages).FirstOrDefault(p => IsKernel(p.Package));
        if (kernel is null)
            return Words.N(packages.Count, Messages.Packages_One, Messages.Packages_Many);
        var head = kernel.OldVersion is { Length: > 0 } before && kernel.Version is { Length: > 0 } after
            ? string.Format(CultureInfo.CurrentCulture, Messages.Packages_KernelFromTo, before, after)
            : Messages.Packages_Kernel;
        var others = packages.Count - 1;
        return others == 0 ? head : $"{head} + {Words.N(others, Messages.Packages_One, Messages.Packages_Many)}";
    }
}
