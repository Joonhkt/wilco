namespace Entities.Services;

/// <summary>
///     First-level Ceph troubleshooting: three commands on a Ceph service of the node (osd.N, mon.node, mgr.node,
///     mds.name). "ceph-diag" reads, without changing anything, its systemd state (ActiveState, SubState, Result) and the last 20
///     lines of its journal; the output is read with <see cref="CephRescueRules.Parse" />. "ceph-reset" lifts the systemd block
///     (reset-failed, nothing else). "ceph-unblock" does reset-failed then restarts the service (restart: it starts a stopped
///     service and restarts a monitor out of quorum). The service name is checked by the script. Ceph consistency check:
///     "ceph-layout" (read only) lists the folders of /var/lib/ceph and the running services; "ceph-dir-clean" sets aside the folder
///     of a monitor or manager that is not running; "ceph-conf-write" replaces ceph.conf with the text received on standard input,
///     the old one kept on the node. Everything sent to the node is pure ASCII.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "ceph-diag", "ceph-reset" and "ceph-unblock" (30: 29 does not have "ceph-layout", "ceph-dir-clean" or "ceph-conf-write").</summary>
    public const int CephRescueSince = 30;
}
