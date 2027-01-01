namespace Entities.Services;

/// <summary>
///     Second corosync link: "corosync-ping &lt;ip&gt;" tests an address from this node (read only); "corosync-conf-read" returns
///     /etc/pve/corosync.conf (read only); "corosync-link-write" replaces corosync.conf with the text received on standard input.
///     Invariants checked again on the node before writing: cluster in quorum, config_version exactly +1, no line removed (apart
///     from the old config_version), lines of link 0 and of the nodes identical, only addresses of links 1 to 7,
///     "interface { linknumber }" blocks and the version added. The old file is kept in /root ("saved="), the new one installed as
///     Proxmox says (corosync.conf.new then mv), reloaded, then awaited: version loaded and quorum. Otherwise rollback: the saved
///     file is put back with config_version +2 ("rolledback=", exit 4); if quorum is lost, the restore command is given (exit 5).
///     Everything sent to the node is pure ASCII.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "corosync-ping", "corosync-conf-read" and "corosync-link-write".</summary>
    public const int CorosyncSince = 47;

    /// <summary>"corosync-links" returns the state of this node's corosync links (read only).</summary>
    public const int CorosyncLinksSince = 51;

    /// <summary>"chrony-tracking" returns <c>chronyc tracking</c> (read only, clock offset in milliseconds).</summary>
    public const int ChronySince = 54;

    /// <summary>"nic-speeds" returns the negotiated speed of each physical card (read only).</summary>
    public const int NicSpeedsSince = 55;

    /// <summary>
    ///     "corosync-link-edit" replaces corosync.conf with the text received (address of a link 1 to 7 changed, link 1 to 7 removed,
    ///     knet priority). Checked again on the node before writing: quorum, config_version exactly +1, lines of link 0 and of the nodes
    ///     identical (linknumber 0 included), balanced braces, only address lines of links 1 to 7, interface block lines and priority
    ///     lines added or removed. Applied then awaited: version loaded, quorum AND as many votes as before; otherwise rollback
    ///     (config_version +2, exit 4), quorum lost: restore command (exit 5).
    /// </summary>
    public const int CorosyncEditSince = 65;
}
