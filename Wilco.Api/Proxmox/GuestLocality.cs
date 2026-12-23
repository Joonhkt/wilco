using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>
///     What ties a VM to its node: disks on a non-shared storage, host devices and resources. Such a VM does not start again
///     elsewhere if its node goes down (neither by HA nor by hand), unless its local disks are replicated (pvesr).
/// </summary>
internal sealed record GuestLocality
{
    /// <summary>Non-shared storages of its disks (excluding CD drives, cloud-init and unused disks).</summary>
    public IReadOnlyList<string> LocalStorages { get; init; } = [];

    /// <summary>Host devices and resources, ready to display ("PCI hostpci0", "USB usb0").</summary>
    public IReadOnlyList<string> LocalResources { get; init; } = [];

    /// <summary>The same, rewritten in the language of their rendering (empty: <see cref="LocalResources" /> as is).</summary>
    public IReadOnlyList<LocalText> LocalResourceTexts { get; init; } = [];

    /// <summary>ISOs mounted from a non-shared storage ("local:iso/debian.iso"): the restart fails where they are missing.</summary>
    public IReadOnlyList<string> LocalIsos { get; init; } = [];

    /// <summary>Nodes that have a replicated copy of all its local disks (ZFS replication already synced).</summary>
    public IReadOnlyList<string> ReplicatedTo { get; init; } = [];

    /// <summary>Unreadable configuration: the reason (nothing is then guaranteed).</summary>
    public string? Error { get; init; }

    public static GuestLocality Unreadable(string error) => new() { Error = error };

    /// <summary>Why it could not start again on another node ("local disk on zfs-fast", "PCI hostpci0"), or null.</summary>
    public string? Blocker => BlockerText?.ToString();

    /// <summary><see cref="Blocker" />, written in the language of its rendering (background Health: in each language).</summary>
    public LocalText? BlockerText =>
        Error is not null ? LocalText.Format(() => Messages.N3_Local_Unreadable, Error)
        : LocalResources.Count > 0 ? new LocalText(() => string.Join(", ", LocalResourceTexts.Count == LocalResources.Count
            ? LocalResourceTexts.Select(t => t.ToString())
            : LocalResources))
        : LocalStorages.Count > 0 && ReplicatedTo.Count == 0 ? LocalText.Format(() => Messages.N3_Local_Disk, string.Join(", ", LocalStorages))
        : null;

    /// <summary>Nodes where it could start again: null = any (shared disks), otherwise the targets of its replication.</summary>
    public IReadOnlySet<string>? RestartNodes =>
        Blocker is null && LocalStorages.Count > 0 ? ReplicatedTo.ToHashSet(StringComparer.Ordinal) : null;
}

/// <summary>
///     Reading of a VM's configuration (pure core, tested), on the same rules as Proxmox for a migration
///     (check_local_resources, local disks): <c>hostpciN</c>, <c>usbN</c> (except spice), <c>serialN</c> (except socket),
///     <c>parallelN</c>, <c>virtiofsN</c>, <c>ivshmem</c>, <c>devN</c> (container), physical disk or mount of a host path,
///     disk on a non-shared storage. A storage present on all nodes (local-lvm) is still local: HA does not restart a
///     VM whose disk stayed on the lost node.
/// </summary>
internal static partial class GuestLocalityRules
{
    [GeneratedRegex(@"^(?<kind>hostpci|usb|serial|parallel|virtiofs|dev)\d+$|^(?<kind>hostpci|hostusb|ivshmem)$", RegexOptions.CultureInvariant)]
    private static partial Regex LocalResourceKey();

    /// <param name="type">QEMU or LXC.</param>
    /// <param name="config">GET .../config, as text.</param>
    /// <param name="storages">Storages of the datacenter by identifier ("shared" flag, type).</param>
    /// <param name="replicatedTo">Nodes where a replication of the VM has already synced at least once.</param>
    public static GuestLocality Analyze(GuestType type, IReadOnlyDictionary<string, string> config, IReadOnlyDictionary<string, StorageSummary> storages,
        IReadOnlyCollection<string> replicatedTo)
    {
        var localStorages = new List<string>();
        var resources = new List<string>();
        var resourceTexts = new List<LocalText>();
        var isos = new List<string>();
        var replicable = true;

        foreach (var (key, value) in config.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (LocalResource(type, key, value) is { } resource)
            {
                resources.Add(resource);
                resourceTexts.Add(new LocalText(() => LocalResource(type, key, value) ?? resource));
                continue;
            }

            if (ProxmoxValidator.DiskKey(key) is not null || GuestConfigParser.ParseDisk(key, value) is not { IsUnused: false, IsCloudInit: false } disk)
                continue;

            if (disk.Storage is null)
            {
                // Absolute path: physical disk passed to the VM, or mount of a host folder in the container. "none": empty drive.
                if (disk.Volume.StartsWith('/') && !disk.IsCdrom)
                {
                    var mount = LocalText.Format(() => type == GuestType.Lxc ? Messages.N3_Local_HostMount : Messages.N3_Local_PhysicalDisk, key, disk.Volume);
                    resources.Add(mount.ToString());
                    resourceTexts.Add(mount);
                }

                continue;
            }

            storages.TryGetValue(disk.Storage, out var storage);
            if (storage is { Shared: true })
                continue;
            if (disk.IsCdrom)
            {
                isos.Add($"{disk.Storage}:{disk.Volume}");
                continue;
            }

            if (!localStorages.Contains(disk.Storage, StringComparer.Ordinal))
                localStorages.Add(disk.Storage);
            // Proxmox replication only copies ZFS volumes, and not those marked replicate=0.
            if (storage?.Type != "zfspool" || value.Contains("replicate=0", StringComparison.Ordinal))
                replicable = false;
        }

        return new GuestLocality
        {
            LocalStorages = localStorages,
            LocalResources = resources,
            LocalResourceTexts = resourceTexts,
            LocalIsos = isos,
            ReplicatedTo = localStorages.Count > 0 && replicable
                ? replicatedTo.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()
                : []
        };
    }

    /// <summary>Host resource designated by this configuration key, ready to display, or null.</summary>
    internal static string? LocalResource(GuestType type, string key, string value)
    {
        if (LocalResourceKey().Match(key) is not { Success: true } match)
            return null;

        var kind = match.Groups["kind"].Value;
        var first = value.Split(',')[0].Trim();
        return kind switch
        {
            // "spice": USB redirection from the client workstation, not a host device; "socket": serial port recreated on the target.
            "usb" when type == GuestType.Qemu && (first.Equals("spice", StringComparison.OrdinalIgnoreCase) || first.Equals("host=spice", StringComparison.OrdinalIgnoreCase)) => null,
            "serial" when first.Equals("socket", StringComparison.Ordinal) => null,
            "hostpci" when type == GuestType.Qemu => F(Messages.N3_Local_Pci, key),
            "usb" or "hostusb" when type == GuestType.Qemu => F(Messages.N3_Local_Usb, key),
            "serial" when type == GuestType.Qemu => F(Messages.N3_Local_Serial, key),
            "parallel" when type == GuestType.Qemu => F(Messages.N3_Local_Parallel, key),
            "ivshmem" when type == GuestType.Qemu => F(Messages.N3_Local_SharedMemory, key),
            "virtiofs" when type == GuestType.Qemu => F(Messages.N3_Local_SharedFolder, key),
            "dev" when type == GuestType.Lxc => F(Messages.N3_Local_Device, key),
            _ => null
        };
    }
}

/// <summary>"Put the VMs under HA" tool (pure core, tested): which VMs to propose, which to tick by default, and why.</summary>
internal static class HaToolRules
{
    /// <summary>"Proposed" column of the preview: "HA: started" / "HA: stopped" (the value sent to the API remains started / stopped).</summary>
    public static string ProposedLabel(bool running) => F(Messages.Tool_Item_Ha,
        running ? Messages.Tool_Item_Ha_Started : Messages.Tool_Item_Ha_Stopped);

    /// <summary>
    ///     Local disk or host device: not feasible (HA could not restart it elsewhere). Replicated local disk,
    ///     Lab VM: feasible but not ticked by default, with the warning. Local ISO mounted: ticked, with the remark.
    /// </summary>
    public static (bool Applicable, bool Preselected, string? Reason) Assess(GuestSummary guest, GuestLocality locality)
    {
        if (locality.Blocker is { } blocker)
            return (false, false, locality.Error is null ? F(Messages.N3_Ha_LocalBlocker, blocker) : blocker);
        if (locality.RestartNodes is { Count: > 0 } nodes)
        {
            // The storages say where the disk is (a location value, inline); the restart nodes are objects, one per line.
            var storages = string.Join(", ", locality.LocalStorages);
            return (true, false, F(Messages.N3_Ha_Replicated, storages, ObjectList.Block(nodes.Order(StringComparer.Ordinal))));
        }

        if (IsLabo(guest))
            return (true, false, Messages.N3_Ha_Labo);
        return locality.LocalIsos.Count > 0
            ? (true, true, F(Messages.N3_Ha_LocalIso, ObjectList.Block(locality.LocalIsos)))
            : (true, true, null);
    }

    public static bool IsLabo(GuestSummary guest) =>
        guest.Tags.Any(t => string.Equals(t, BackupPolicy.LaboTag, StringComparison.OrdinalIgnoreCase));
}
