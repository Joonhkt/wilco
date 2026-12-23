using System.Globalization;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>Network card of a backup: bridge (or SDN VNet) and VLAN if any.</summary>
public sealed record RestoreNic(string Key, string Bridge, int? Tag);

/// <summary>What a restore will recreate, read from the configuration of the backup: network cards and disk storages.</summary>
public sealed record RestoreConfig(IReadOnlyList<RestoreNic> Nics, IReadOnlyList<string> Storages);

/// <summary>Right a restore asks of Proxmox: a privilege on a path ("SDN.Use" on "/sdn/zones/Demo/DEMO").</summary>
public sealed record RestoreRight(string Path, string Privilege, string? Alternative = null)
{
    /// <summary>Right granted: <see cref="Privilege" />, or <see cref="Alternative" /> when Proxmox is satisfied with either one.</summary>
    public bool IsGranted(IReadOnlySet<string> granted)
    {
        ArgumentNullException.ThrowIfNull(granted);
        return granted.Contains(Privilege) || (Alternative is not null && granted.Contains(Alternative));
    }
}

/// <summary>
///     Token rights to check before restoring a backup onto a VM (pure core). Proxmox only checks them during the task, once
///     the VM is stopped and partly overwritten: the configuration of the backup (GET nodes/{node}/vzdump/extractconfig) says which
///     network cards and which storages will be recreated, then the effective rights of the token (GET access/permissions?path=…) are compared
///     with what Proxmox will require: <c>SDN.Use</c> on "/sdn/zones/{zone}/{pont}[/{vlan}]" (zone "localnetwork" for a bridge that is not
///     an SDN VNet) and <c>Datastore.AllocateSpace</c> on "/storage/{stockage}" for each target storage.
/// </summary>
public static partial class RestoreAccessRules
{
    public const string SdnUse = "SDN.Use";
    public const string AllocateSpace = "Datastore.AllocateSpace";
    public const string Audit = "Datastore.Audit";

    /// <summary>Zone of the node bridges that are not SDN VNets (Proxmox VE 8 rule).</summary>
    public const string LocalNetworkZone = "localnetwork";

    /// <summary>
    ///     Reads the configuration of a backup (text of qemu-server.conf or pct.conf): "netN" cards with their bridge and VLAN,
    ///     disk storages (VM: ideN, sataN, scsiN, virtioN, efidisk0, tpmstate0; container: rootfs, mpN; plus the
    ///     "#qmdump#map" lines of a VMA archive). Snapshots ("[nom]" sections), CD drives, bind mount points
    ///     ("/chemin") and unused disks are ignored.
    /// </summary>
    public static RestoreConfig ParseConfig(string? config)
    {
        var nics = new List<RestoreNic>();
        var storages = new List<string>();
        foreach (var line in BackupConfigLines.Head(config))
        {
            if (line.StartsWith("#qmdump#map:", StringComparison.Ordinal))
            {
                // "#qmdump#map:scsi0:drive-scsi0:ceph-vm:raw:": the original storage of the disk (empty: the default one).
                var parts = line.Split(':');
                if (parts.Length > 3 && parts[3].Length > 0)
                    storages.Add(parts[3]);
                continue;
            }

            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
                continue;
            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (NicKeyRegex().IsMatch(key))
            {
                var options = Options(value);
                if (options.GetValueOrDefault("bridge") is { Length: > 0 } bridge)
                {
                    var tag = int.TryParse(options.GetValueOrDefault("tag"), NumberStyles.None, CultureInfo.InvariantCulture, out var t) ? t : (int?)null;
                    nics.Add(new RestoreNic(key, bridge, tag));
                }
            }
            else if (DiskKeyRegex().IsMatch(key) && DiskStorage(value) is { } storage)
                storages.Add(storage);
        }

        return new RestoreConfig(nics, [.. storages.Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>
    ///     Rights required by the restore: <c>SDN.Use</c> for each card (zone of the VNet, otherwise "localnetwork"; VLAN added to the
    ///     path if set), <c>Datastore.AllocateSpace</c> on the chosen storage, otherwise on each original storage of the disks.
    /// </summary>
    /// <param name="config">Configuration of the backup.</param>
    /// <param name="vnetZones">SDN VNets of the datacenter and their zone (empty: no SDN).</param>
    /// <param name="targetStorage">Storage where to recreate all the disks; null: the original ones.</param>
    public static IReadOnlyList<RestoreRight> Required(RestoreConfig config, IReadOnlyDictionary<string, string?> vnetZones, string? targetStorage)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(vnetZones);
        var rights = new List<RestoreRight>();
        foreach (var nic in config.Nics)
        {
            var zone = vnetZones.TryGetValue(nic.Bridge, out var z) && !string.IsNullOrWhiteSpace(z) ? z : LocalNetworkZone;
            var path = $"/sdn/zones/{zone}/{nic.Bridge}" + (nic.Tag is { } tag ? "/" + tag.ToString(CultureInfo.InvariantCulture) : "");
            rights.Add(new RestoreRight(path, SdnUse));
        }

        IEnumerable<string> storages = string.IsNullOrWhiteSpace(targetStorage) ? config.Storages : config.Storages.Count > 0 ? [targetStorage.Trim()] : [];
        rights.AddRange(storages.Select(s => new RestoreRight($"/storage/{s}", AllocateSpace)));
        return [.. rights.Distinct()];
    }

    /// <summary>Required rights the token does not have, according to its effective privileges on each path.</summary>
    public static IReadOnlyList<RestoreRight> Missing(IReadOnlyList<RestoreRight> required, IReadOnlyDictionary<string, IReadOnlySet<string>> privileges)
    {
        ArgumentNullException.ThrowIfNull(required);
        ArgumentNullException.ThrowIfNull(privileges);
        return [.. required.Where(r => !privileges.TryGetValue(r.Path, out var granted) || !r.IsGranted(granted))];
    }

    /// <summary>
    ///     Readable list of the missing rights: "SDN.Use sur /sdn/zones/Demo/DEMO, Datastore.Audit ou Datastore.AllocateSpace sur
    ///     /storage/local".
    /// </summary>
    public static string Describe(IEnumerable<RestoreRight> rights) =>
        string.Join(", ", rights.Select(r => r.Alternative is { } other
            ? string.Format(CultureInfo.CurrentCulture, Resources.Messages.Restore_RightEither, r.Privilege, other, r.Path)
            : string.Format(CultureInfo.CurrentCulture, Resources.Messages.Restore_Right, r.Privilege, r.Path)));

    private static Dictionary<string, string> Options(string value)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equal = part.IndexOf('=', StringComparison.Ordinal);
            if (equal > 0)
                options[part[..equal]] = part[(equal + 1)..];
        }

        return options;
    }

    /// <summary>Storage of a disk ("ceph-vm:vm-101-disk-0,size=32G" → "ceph-vm"); null for a CD, "none" or a path.</summary>
    /// <summary>
    ///     Storage of the rootfs of a container ("rootfs: ceph-ct:vm-200-disk-0" → "ceph-ct"): Proxmox restores a container onto "local" if
    ///     no storage is given, and "local" often does not accept containers; "original storages" therefore sends this one.
    /// </summary>
    public static string? RootFsStorage(string? config)
    {
        foreach (var line in BackupConfigLines.Head(config))
        {
            if (line.StartsWith("rootfs:", StringComparison.Ordinal))
                return DiskStorage(line["rootfs:".Length..].Trim());
        }

        return null;
    }

    /// <summary>
    ///     Storage of a container restored without a choice: that of its current rootfs (where it is) if it accepts containers on the node,
    ///     otherwise that of the rootfs of the backup; null if neither is usable (the caller refuses, the user chooses one).
    /// </summary>
    public static string? ContainerStorage(string? current, string? fromBackup, IReadOnlyCollection<string> rootdirStorages)
    {
        if (current is { Length: > 0 } && rootdirStorages.Contains(current, StringComparer.Ordinal))
            return current;
        return fromBackup is { Length: > 0 } && rootdirStorages.Contains(fromBackup, StringComparer.Ordinal) ? fromBackup : null;
    }

    private static string? DiskStorage(string value)
    {
        var parts = value.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Any(p => p is "media=cdrom") || parts[0] is "none" or "cdrom" || parts[0].StartsWith('/'))
            return null;
        var colon = parts[0].IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? parts[0][..colon] : null;
    }

    [GeneratedRegex(@"^net\d+\z", RegexOptions.CultureInvariant)]
    private static partial Regex NicKeyRegex();

    [GeneratedRegex(@"^((ide|sata|scsi|virtio|mp)\d+|efidisk0|tpmstate0|rootfs)\z", RegexOptions.CultureInvariant)]
    private static partial Regex DiskKeyRegex();
}
