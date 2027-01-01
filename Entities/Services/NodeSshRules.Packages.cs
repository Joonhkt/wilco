namespace Entities.Services;

/// <summary>
///     Package updates in VMs: three script commands, all on a VM of the node (QEMU agent, qm guest exec) or a container (pct exec),
///     never on the node itself. "pkg-update" runs apt or dnf detached in the VM (systemd unit wilco-paquets-&lt;id&gt;, otherwise
///     setsid: the QEMU agent may restart during its own update) and returns at once; "pkg-status" reads the output again from a
///     line, then the end (code, reboot needed); "pkg-pending" reads the pending updates (read only). Arguments checked by the
///     script; packages are passed as arguments, never in a script.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that updates the packages of VMs.</summary>
    public const int PackagesSince = 25;

    /// <summary>
    ///     Everything sent into the VM in pure ASCII (the QEMU agent of Debian 13 fails on an accented argument: code 125 on every VM).
    ///     The three commands require it: an older script is updated before "pkg-update", and reads are refused ("old script") rather
    ///     than run.
    /// </summary>
    public const int PackagesAsciiSince = 26;

    /// <summary>"pkg-update": maximum named packages ("one package" mode: the package and those of its source).</summary>
    public const int PackagesMax = 20;

    /// <summary>
    ///     "upgrade-only" argument (pkg[,pkg…]); null if the script would refuse it: none, too many, or a name that is not one ("name-" asks apt
    ///     to remove the package).
    /// </summary>
    public static string? UpgradeOnlyArgument(IReadOnlyList<string> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        var names = packages.Distinct(StringComparer.Ordinal).ToList();
        return names.Count is 0 or > PackagesMax || names.Any(n => !PackageUpdateRules.IsPackageName(n) || n.EndsWith('-')) ? null : string.Join(',', names);
    }

    /// <summary>The same update, by hand in the console of the node.</summary>
    public static string UpgradeOnlyManual(IReadOnlyList<string> packages) => "apt update && apt install --only-upgrade " + string.Join(' ', packages);

    /// <summary>Packages that "upgrade-only" refused to remove ("Remv name [version]…" lines of the simulation); empty: it did not refuse.</summary>
    public static IReadOnlyList<string> UpgradeOnlyRemovals(string? output) =>
        [.. (output ?? "").Split('\n').Where(l => l.StartsWith("Remv ", StringComparison.Ordinal)).Select(l => l.Split(' ')[1].Trim()).Distinct(StringComparer.Ordinal)];

    /// <summary>
    ///     An official Debian suite at end of life (Release missing or 404, packages 404 on the security mirror) is switched to
    ///     archive.debian.org during "pkg-update", then the update is run again once. <see cref="NodeSshCommand.PkgUpdate" /> requires it.
    /// </summary>
    public const int PackagesArchiveSince = 45;

    /// <summary>
    ///     CentOS 7 / 8 (mirror.centos.org mirrors removed), AlmaLinux and Rocky at end of life are switched to their vault during
    ///     "pkg-update", then the update is run again once; RHEL is only named (no public repository).
    ///     <see cref="NodeSshCommand.PkgUpdate" /> requires it.
    /// </summary>
    public const int PackagesVaultSince = 46;

    /// <summary>
    ///     PfSense, OPNsense and TrueNAS SCALE updated like other VMs (same button, snapshot before, output followed).
    ///     Invariants: never an automatic reboot of a firewall or a NAS (reboot offered and armed); "all" mode only; never a major
    ///     update (same pfSense branch, same OPNsense series, same TrueNAS train); TrueNAS CORE (FreeBSD) refused.
    ///     <see cref="NodeSshCommand.PkgUpdate" /> requires it.
    /// </summary>
    public const int PackagesAppliancesSince = 48;
}
