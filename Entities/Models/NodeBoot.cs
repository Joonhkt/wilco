namespace Entities.Models;

/// <summary>
///     EFI partition of a node read by "boot-facts": size and free space in KB (unknown free space: null, never "full"),
///     mount point (null: not mounted), tracked by proxmox-boot-tool or not.
/// </summary>
public sealed record NodeEsp(string Device, string Uuid, long TotalKb, long? FreeKb, string? Mounted, bool Tracked);

/// <summary>
///     Boot of a node read by "boot-facts": running kernel, space of /boot (null: not read),
///     installed kernel packages, size of a kernel (vmlinuz + initrd, KB), proxmox-boot-tool, EFI partitions and efibootmgr output.
/// </summary>
public sealed record NodeBootFacts(string Node, string Running, bool Efi, long? BootFreeKb, long? BootTotalKb, bool BootOwn,
    IReadOnlyList<string> Kernels, long KernelSizeKb, bool ProxmoxBootTool, IReadOnlyList<NodeEsp> Esps, IReadOnlyList<string> Efibootmgr)
{
    /// <summary>Versions pinned by proxmox-boot-tool (pin and next-boot pin), kept by the purge; "?": pin unreadable.</summary>
    public IReadOnlyList<string> Pins { get; init; } = [];

    /// <summary>ZFS cache (ARC) of the node; null: zfs module not loaded, or script that does not read it yet.</summary>
    public NodeZfsArc? Zfs { get; init; }
}

/// <summary>Place where a new kernel is written ("/boot" or an EFI partition) and its free space in KB (null: unknown).</summary>
public sealed record NodeBootTarget(string Name, long? FreeKb);

/// <summary>Boot fault of a UEFI node (known case after pve8to9: two EFI partitions, only one kept up to date).</summary>
public enum NodeBootProblem
{
    /// <summary>Without proxmox-boot-tool, no EFI partition mounted on /boot/efi: grub will not be updated there.</summary>
    EspNotMounted,

    /// <summary>EFI partitions neither tracked nor mounted next to others kept up to date: their disk will not boot on its own.</summary>
    EspNotMaintained,

    /// <summary>The current UEFI entry (BootCurrent) is not in BootOrder.</summary>
    EntryNotInOrder
}
