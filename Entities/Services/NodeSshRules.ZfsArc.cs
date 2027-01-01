namespace Entities.Services;

/// <summary>
///     ZFS ARC: lines "zfs=…", "arc-…" added to "boot-facts" (read only; zfs module absent: "zfs=0" and nothing else; an unreadable
///     value gives "?", never a failure or a wait: "zpool list" runs apart, 12 s at most) and write "zfs-arc-max bytes" (everything
///     checked before writing; value set on the module and read back in arcstats, kept in /etc/modprobe.d/zfs.conf, zfs_arc_max of
///     another file commented out, initramfs rebuilt if the root is on ZFS, never during apt, dpkg or another initramfs).
///     Root not on ZFS: no initramfs (Proxmox help): the zfs module is loaded there only to mount a ZFS root, otherwise it is loaded
///     from the root and reads /etc/modprobe.d. Messages in ASCII, without accents even in the comments.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version (1.0.0-beta.2) whose "boot-facts" reads the ARC and that knows "zfs-arc-max": an older script is updated first.</summary>
    public const int ZfsArcSince = KernelPurgeSeriesSince;
}
