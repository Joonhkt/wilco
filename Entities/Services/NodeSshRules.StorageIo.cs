namespace Entities.Services;

/// <summary>
///     Live, storage other than Ceph: "disk-io &lt;seconds&gt;" reads on the node what Proxmox does not give for ZFS or LVM: the
///     operations, throughput and wait of ZFS pools (zpool iostat -l) and disks (iostat -x, sysstat package). Read only, no
///     installation: a missing tool is stated in the response ("zpool-absent", "iostat-absent"; "iostat-failed: reason" if the
///     installation of sysstat by the script, see <see cref="Dependencies" />, failed). Both measurements run at the same time, over
///     the requested seconds (1 to 10, bound of the script). Everything sent to the node is pure ASCII.
///     The output is read with <see cref="StorageIoParser" />.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "disk-io" (28, still to be installed: its number has not changed).</summary>
    public const int StorageIoSince = 28;

    /// <summary>"disk-io": maximum seconds of measurement (bound of the script).</summary>
    public const int StorageIoMaxSeconds = 10;

    /// <summary>SSH measurement of a node's storage: never shorter (one SSH connection per measurement), even with live at 1 s.</summary>
    public const int StorageIoMinSeconds = 5;
}
