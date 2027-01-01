namespace Entities.Services;

/// <summary>
///     Align Ceph versions: "ceph-upgrade" updates only the Ceph packages already installed on the node, without stopping or
///     restarting the services (the application then restarts them one by one, see <see cref="CephAlignRules" />). No argument;
///     everything sent to the node is pure ASCII. Like "upgrade", apt runs in a detached systemd unit: a lost connection does not
///     stop it.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "ceph-upgrade" (28, still to be installed: its number has not changed).</summary>
    public const int CephUpgradeSince = 28;
}
