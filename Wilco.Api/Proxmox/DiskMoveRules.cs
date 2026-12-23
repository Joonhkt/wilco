using Entities.Models;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>Disk of a VM to move: the VM, its node, and the disk as its configuration describes it.</summary>
internal sealed record DiskMoveCandidate(int VmId, string Node, GuestDisk Disk, GuestType Type = GuestType.Qemu);

/// <summary>Deletion of an unused volume (unusedN): destroyed, gone or changed (nothing is destroyed), also held elsewhere (refusal).</summary>
internal enum UnusedRemoval
{
    Destroy,
    Gone,
    Shared
}

/// <summary>
///     "Move the disks" tool, pure core: possible target storages at preview time, and disks still movable at launch (the preview is
///     computed again: a stale preview never moves another disk, nor to a storage missing from the VM's node).
/// </summary>
internal static class DiskMoveRules
{
    /// <summary>
    ///     Deletion of the source actually requested from Proxmox: never for a VM with snapshots (Proxmox refuses "you can't move a disk
    ///     with snapshots and delete the source": the source is then kept).
    /// </summary>
    public static bool DeleteSource(bool requested, bool hasSnapshots) => requested && !hasSnapshots;

    /// <summary>The requested deletion is brought back to 0 (VM with snapshots): the old volume stays as unusedN, the space is not freed.</summary>
    public static bool SourceKept(bool requested, bool hasSnapshots) => requested && !DeleteSource(requested, hasSnapshots);

    /// <summary>
    ///     Snapshots to delete before moving (choice "Delete the snapshots, then move"): all those of the VM if requested and it has some,
    ///     otherwise none (they stay, the disk is copied, the source remains).
    /// </summary>
    public static IReadOnlyList<string> SnapshotsToDelete(bool requested, bool hasSnapshots, IReadOnlyList<string> names) => requested && hasSnapshots ? names : [];

    /// <summary>
    ///     Snapshots deleted before the move: the VM name (or its number) must have been typed again, as for deleting a snapshot (the API
    ///     revalidates the window); true without snapshot deletion.
    /// </summary>
    public static bool SnapshotsConfirmed(bool requested, bool hasSnapshots, string? confirmName, string guestName, int vmId) =>
        !(requested && hasSnapshots) || ConfirmNameRules.MatchesGuest(confirmName, guestName, vmId);

    /// <summary>
    ///     Snapshots deleted first: those seen in the window are exactly those of the VM at launch, not one more (never a snapshot the
    ///     person has not seen), not one less (even if none are left); true without snapshot deletion.
    /// </summary>
    public static bool SnapshotsSeen(bool requested, IReadOnlyCollection<string> seen, IReadOnlyCollection<string> current) =>
        !requested || seen.ToHashSet(StringComparer.Ordinal).SetEquals(current);

    /// <summary>
    ///     "Delete the disk" refused: CD drive, cloud-init, EFI, TPM, rootfs of a container, or disk of a template (like the interface,
    ///     which does not offer it); null if the disk can be removed.
    /// </summary>
    public static string? RemoveRefusal(GuestDisk disk, bool template)
    {
        ArgumentNullException.ThrowIfNull(disk);
        if (template)
            return F(Entities.Resources.Messages.Disk_TemplateNotRemovable, disk.Key);
        return disk.IsCdrom || disk.IsCloudInit || disk.IsEfiOrTpm || disk.Key == "rootfs"
            ? F(Entities.Resources.Messages.Disk_NotRemovable, disk.Key)
            : null;
    }

    /// <summary>
    ///     The unusedN entries of the configuration that hold exactly this volume, compared by its full identifier ("storage:volume"): each
    ///     storage has its own vm-&lt;id&gt;-disk-0, comparing the name alone destroyed the volume of another storage. Only a
    ///     single result is deleted; none or several: nothing is destroyed.
    /// </summary>
    public static IReadOnlyList<GuestDisk> UnusedHolding(IEnumerable<GuestDisk> disks, string? volumeId)
    {
        ArgumentNullException.ThrowIfNull(disks);
        return string.IsNullOrEmpty(volumeId) ? [] : disks.Where(d => d.IsUnused && string.Equals(d.VolumeId, volumeId, StringComparison.Ordinal)).ToList();
    }

    /// <summary>
    ///     Unused volume (unusedN) deleted through its bin icon, without detaching: it is only destroyed if the key still holds
    ///     exactly this volume (full identifier) and no other entry of the configuration (other unusedN or attached disk) holds
    ///     it. Otherwise nothing is destroyed: <see cref="UnusedRemoval.Gone" /> (key changed or gone), <see cref="UnusedRemoval.Shared" />.
    /// </summary>
    public static UnusedRemoval UnusedRemovalFor(IEnumerable<GuestDisk> disks, string key, string? volumeId)
    {
        ArgumentNullException.ThrowIfNull(disks);
        if (string.IsNullOrEmpty(volumeId))
            return UnusedRemoval.Gone;
        var holding = disks.Where(d => string.Equals(d.VolumeId, volumeId, StringComparison.Ordinal)).ToList();
        if (!holding.Any(d => d.IsUnused && string.Equals(d.Key, key, StringComparison.Ordinal)))
            return UnusedRemoval.Gone;
        return holding.Count == 1 ? UnusedRemoval.Destroy : UnusedRemoval.Shared;
    }

    /// <summary>Active storage that accepts VM disks (images) or container disks (rootdir).</summary>
    public static bool AcceptsDisks(StorageSummary storage) =>
        storage.Active && (storage.Content.Contains("images", StringComparison.Ordinal) || storage.Content.Contains("rootdir", StringComparison.Ordinal));

    /// <summary>Content the target storage must accept: "rootdir" for a container volume, "images" for a VM disk.</summary>
    public static string ContentFor(GuestType type) => type == GuestType.Lxc ? "rootdir" : "images";

    /// <summary>Does the active storage of this node accept this disk (depending on the guest type)?</summary>
    public static bool Takes(IEnumerable<StorageSummary> storages, string node, string target, GuestType type) =>
        storages.Any(s => s.Node == node && s.Storage == target && s.Active && s.Accepts(ContentFor(type)));

    /// <summary>
    ///     Why this disk does not go to <paramref name="target" /> (storage inactive on the node, content type refused); null if it goes
    ///     there or if the target is not on the node.
    /// </summary>
    public static string? TargetRefusal(IEnumerable<StorageSummary> storages, string node, string target, GuestType type) =>
        storages.FirstOrDefault(s => s.Node == node && s.Storage == target) is not { } storage || Takes(storages, node, target, type) ? null
            : !storage.Active ? F(Entities.Resources.Messages.Tool_DiskMove_Inactive, target)
            : type == GuestType.Lxc ? F(Entities.Resources.Messages.Tool_DiskMove_NoContainers, target) : F(Entities.Resources.Messages.Tool_DiskMove_NoVmDisks, target);

    /// <summary>Possible targets for the disks of <paramref name="source" /> held by these nodes: present on each of them.</summary>
    public static IReadOnlyList<string> Targets(IEnumerable<StorageSummary> storages, string source, IReadOnlyCollection<string> nodes) =>
        storages
            .Where(s => AcceptsDisks(s) && s.Storage != source)
            .GroupBy(s => s.Storage, StringComparer.Ordinal)
            .Where(g => nodes.All(n => g.Any(s => s.Node == n)))
            .Select(g => g.Key)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    ///     Requested disks still movable to <paramref name="target" />: the disk still exists (same key), it is movable, it is not already
    ///     on the target, and the target is active on the VM's current node. A duplicate is launched only once.
    /// </summary>
    /// <param name="requested">VMID and disk key (scsi0, rootfs…), as the preview proposed them.</param>
    /// <param name="current">Disks read again just now (VM, node, disk).</param>
    /// <param name="storages">Storages of the datacenter, per node.</param>
    /// <param name="target">Target storage.</param>
    public static IReadOnlyList<DiskMoveCandidate> Retained(IEnumerable<(int VmId, string Disk)> requested, IReadOnlyCollection<DiskMoveCandidate> current,
        IReadOnlyCollection<StorageSummary> storages, string target) =>
        requested.Distinct()
            .Select(r => current.FirstOrDefault(c => c.VmId == r.VmId && string.Equals(c.Disk.Key, r.Disk, StringComparison.Ordinal)))
            .OfType<DiskMoveCandidate>()
            .Where(c => c.Disk.Movable && !string.Equals(c.Disk.Storage, target, StringComparison.Ordinal)
                                      && Takes(storages, c.Node, target, c.Type))
            .ToList();
}
