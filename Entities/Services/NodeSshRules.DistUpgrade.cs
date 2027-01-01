namespace Entities.Services;

/// <summary>
///     Major version upgrade: "dist-check" (reading of a VM: system, space, held packages, pending ones, failed units,
///     repositories), "dist-upgrade" (Debian VM, detached like "pkg-update", read back by "pkg-status"), "pve8to9" (reading of
///     Proxmox's checks), "pve-upgrade" (repositories of a node rewritten then dist-upgrade in a detached systemd unit) and
///     "repo-back" (accepted third-party repositories restored for the target version). Invariants: a repository file is never
///     deleted; a copy (*.wilco-&lt;date&gt;) before any rewrite and a tar backup of /etc/apt; a third-party repository only renamed
///     (*.wilco-off-&lt;date&gt;); a file mixing Debian or Proxmox with a third party, or Proxmox in a VM: refusal before any write;
///     apt-get update failure: repositories put back as before; everything in ASCII, without apostrophes (strings of the VM).
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows the verbs of the version upgrade.</summary>
    public const int DistUpgradeSince = 71;

    /// <summary>"pve8to9": line that separates its output from the reading of the node's repositories ("dist-check" format).</summary>
    public const string SourcesMarker = "wilco-sources:";

    /// <summary>Systemd unit of "pve-upgrade".</summary>
    public const string MajorUpgradeUnit = "wilco-major.service";
}
