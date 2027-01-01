using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     What a move must never lose or mix up: disks that the backup leaves out, options that the arrival does not recreate, disks missing on
///     arrival, a VM taken for the copy of another. Pure core, tested.
/// </summary>
public static partial class RelocationSafetyRules
{
    /// <summary>Raw "lxc.*" lines of a container: Proxmox gives them apart, as a list.</summary>
    public const string RawLxc = "lxc.*";

    /// <summary>Keys of the disks that a move through the PBS would leave behind: excluded, detached, or folder of the host bound to a container.</summary>
    public static IReadOnlyList<string> LeftByBackup(GuestType type, IReadOnlyDictionary<string, string> config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var bound = type == GuestType.Lxc
            ? config.Where(kv => kv.Key.StartsWith("mp", StringComparison.Ordinal) && kv.Value.StartsWith('/')).Select(kv => kv.Key)
            : [];
        var detached = config.Keys.Where(k => k.StartsWith("unused", StringComparison.Ordinal));
        return [.. BackupExclusionRules.ExcludedDisks(type, config).Concat(bound).Concat(detached).Order(StringComparer.Ordinal)];
    }

    /// <summary>
    ///     Options that Proxmox only recreates for root@pam itself: a token, even of root ("root@pam!x"), is another user. What a mere privilege
    ///     opens (mapped device, shared folder, privileged container…) is not here; PCI and USB devices are refused as local resources.
    ///     Sources: qemu-server 9.2.26, pve-container 6.1.30, pve-storage 9.1.26.
    /// </summary>
    /// <param name="type">QEMU or LXC.</param>
    /// <param name="config">What Proxmox copies: running values of a VM, <see cref="RawLxc" /> for the raw lines of a container.</param>
    /// <param name="byPbs">Restore of a backup, which checks far less than the direct link.</param>
    public static IReadOnlyList<string> RootOnly(GuestType type, IReadOnlyDictionary<string, string> config, bool byPbs)
    {
        ArgumentNullException.ThrowIfNull(config);
        var unprivileged = config.GetValueOrDefault("unprivileged") == "1";
        return
        [
            .. config.Where(kv => type == GuestType.Lxc ? ContainerRootOnly(kv.Key, kv.Value, unprivileged, byPbs) : !byPbs && VmRootOnly(kv.Key, kv.Value))
                .Select(kv => kv.Key).Order(StringComparer.Ordinal)
        ];
    }

    /// <summary>
    ///     Changes of a VM that wait for its next start: the direct link copies the running values and leaves them behind. Settings changed, added
    ///     or removed; a container is stopped first, it has none.
    /// </summary>
    /// <param name="type">QEMU or LXC.</param>
    /// <param name="next">Configuration with the changes that wait.</param>
    /// <param name="running">Running values.</param>
    public static IReadOnlyList<string> PendingLeft(GuestType type, IReadOnlyDictionary<string, string> next, IReadOnlyDictionary<string, string> running)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(running);
        return type == GuestType.Lxc
            ? []
            : [.. next.Keys.Union(running.Keys).Where(k => k != "digest" && next.GetValueOrDefault(k) != running.GetValueOrDefault(k)).Order(StringComparer.Ordinal)];
    }

    /// <summary>Direct link only: a restore (PVE/QemuServer.pm, check_restore_permissions) only looks at bridges and devices.</summary>
    private static bool VmRootOnly(string key, string value) =>
        // PVE/API2/Qemu.pm, $check_vm_modify_config_perm: "only root can set", every option without a privilege of its own.
        key is "affinity" or "amd-sev" or "arch" or "args" or "hookscript" or "hugepages" or "intel-tdx" or "ivshmem" or "keephugepages" or "spice_enhancements"
        || ParallelKeyRegex().IsMatch(key)
        // PVE/API2/Qemu.pm, $update_vm_api: "only root can modify … config for real devices".
        || (SerialKeyRegex().IsMatch(key) && value != "socket")
        // PVE/Storage.pm, check_volume_access: "Only root can pass arbitrary filesystem paths".
        || (VmDiskKeyRegex().IsMatch(key) && value.StartsWith('/'));

    private static bool ContainerRootOnly(string key, string value, bool unprivileged, bool byPbs) =>
        // PVE/LXC/Create.pm, sanitize_and_merge_config: "restore manually as root"; PVE/API2/LXC.pm, mtunnel: dropped without a word.
        key == RawLxc
        // PVE/API2/LXC.pm: mount "only possible for root" at the restore; PVE/LXC.pm, check_ct_modify_config_perm, by the direct link.
        || (MountKeyRegex().IsMatch(key) && value.StartsWith('/'))
        // PVE/LXC.pm, check_ct_modify_config_perm: "only allowed for root@pam". A restore takes them back as they are.
        || (!byPbs && (key == "hookscript" || DeviceKeyRegex().IsMatch(key)
                       || (key == "features" && (!unprivileged || value.Split(',').Any(f => !f.StartsWith("nesting=", StringComparison.Ordinal))))));

    [GeneratedRegex(@"^parallel\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex ParallelKeyRegex();

    [GeneratedRegex(@"^serial\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex SerialKeyRegex();

    [GeneratedRegex(@"^(ide|sata|scsi|virtio|efidisk|tpmstate)\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex VmDiskKeyRegex();

    [GeneratedRegex(@"^(rootfs|mp\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex MountKeyRegex();

    [GeneratedRegex(@"^dev\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex DeviceKeyRegex();

    /// <summary>
    ///     Keys of the disks attached at the departure that are missing or smaller on arrival. CD and cloud-init drives ignored; the size of
    ///     the EFI and TPM volumes depends on the storage, only their presence counts.
    /// </summary>
    public static IReadOnlyList<string> MissingOnArrival(IEnumerable<GuestDisk> source, IEnumerable<GuestDisk> arrived)
    {
        var there = arrived.Where(Holds).ToDictionary(d => d.Key, StringComparer.Ordinal);
        return
        [
            .. source.Where(Holds).Where(d => !there.TryGetValue(d.Key, out var copy)
                                              || (!d.IsEfiOrTpm && d.SizeBytes is { } wanted && copy.SizeBytes is { } got && got < wanted))
                .Select(d => d.Key).Order(StringComparer.Ordinal)
        ];
    }

    private static bool Holds(GuestDisk disk) => disk is { IsCdrom: false, IsCloudInit: false, IsUnused: false } && disk.Volume != "none";

    /// <summary>
    ///     Do two configurations belong to the same machine? The unique identifier (smbios1) must be the same as soon as one side has it, and
    ///     the network cards must share a MAC address. Nothing to compare: no, a doubt is never a copy.
    /// </summary>
    public static bool SameMachine(string? smbiosA, IEnumerable<string?> macsA, string? smbiosB, IEnumerable<string?> macsB)
    {
        var (uuidA, uuidB) = (OsLabelRules.SmbiosUuid(smbiosA), OsLabelRules.SmbiosUuid(smbiosB));
        if (!string.Equals(uuidA, uuidB, StringComparison.OrdinalIgnoreCase))
            return false;
        var (left, right) = (Known(macsA), Known(macsB));
        if (left.Count == 0 || right.Count == 0)
            return uuidA is not null;
        return left.Overlaps(right);
    }

    private static HashSet<string> Known(IEnumerable<string?> macs) => macs.OfType<string>().Where(m => m.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
}
