using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>Nature of a boot order device.</summary>
public enum BootKind
{
    Disk,
    Cdrom,
    Network
}

/// <summary>Row of the "Boot order" window: the device (disk or card), its nature and whether it is in the order.</summary>
public sealed record BootItem(string Key, BootKind Kind, bool Enabled, GuestDisk? Disk, GuestNetwork? Network);

/// <summary>
///     Boot order of a VM (Proxmox key "boot", "order=scsi0;ide2;net0"): put a CD drive first to boot from
///     the ISO just inserted, put it back last on ejection.
/// </summary>
public static class BootOrderRules
{
    private const string Prefix = "order=";

    /// <summary>Devices of the order ("order=a;b" gives a, b); empty if the key is missing or has no "order=" (old form "cdn").</summary>
    public static IReadOnlyList<string> Order(string? boot)
    {
        if (string.IsNullOrWhiteSpace(boot))
            return [];
        var part = boot.Split(',').FirstOrDefault(p => p.StartsWith(Prefix, StringComparison.Ordinal));
        return part is null ? [] : [.. part[Prefix.Length..].Split(';', StringSplitOptions.RemoveEmptyEntries)];
    }

    /// <summary>The drive is first in the order: the VM boots from it.</summary>
    public static bool IsFirst(string? boot, string key) => Order(boot) is [var first, ..] && string.Equals(first, key, StringComparison.Ordinal);

    /// <summary>
    ///     Disks to keep behind the drive when the order is unknown: no CD, cloud-init, unused volume, or efidisk / tpmstate
    ///     (Proxmox refuses with "invalid boot device 'efidisk0'").
    /// </summary>
    public static IEnumerable<string> Fallback(IEnumerable<GuestDisk> disks)
    {
        ArgumentNullException.ThrowIfNull(disks);
        return disks.Where(d => !d.IsCdrom && !d.IsUnused && !d.IsCloudInit && !d.IsEfiOrTpm).Select(d => d.Key);
    }

    /// <summary>
    ///     Value of "boot" with the drive first. Without a known order (key missing), the disks come after it, in the given order;
    ///     the other options of the key ("legacy=…") remain.
    /// </summary>
    /// <param name="boot">Current value of "boot" (null: missing).</param>
    /// <param name="key">Drive to put first.</param>
    /// <param name="fallback">Devices to keep behind when the order is unknown (disks of the VM).</param>
    public static string WithFirst(string? boot, string key, IEnumerable<string> fallback)
    {
        var current = Order(boot);
        IEnumerable<string> rest = current.Count > 0 ? current : fallback;
        var order = new[] { key }.Concat(rest.Where(k => !string.Equals(k, key, StringComparison.Ordinal)));
        return Rebuild(boot, order);
    }

    /// <summary>Value of "boot" with the drive taken out of first place and put back last (it remains a fallback, ignored when empty).</summary>
    public static string WithoutFirst(string? boot, string key)
    {
        var current = Order(boot);
        if (current.Count == 0 || !string.Equals(current[0], key, StringComparison.Ordinal))
            return boot ?? "";
        return Rebuild(boot, current.Skip(1).Append(key));
    }

    /// <summary>
    ///     Value of "boot" (pending) without the drives <paramref name="keys" /> that the current order (<paramref name="current" />) does not
    ///     mention: a hot-inserted CD is added to the order by Proxmox, pending a reboot; once ejected it no longer belongs there and the order
    ///     goes back to the current one (no more phantom change). Unchanged if there is nothing to remove or if the order would end up empty.
    /// </summary>
    public static string WithoutAdded(string? boot, string? current, IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var order = Order(boot);
        var live = Order(current);
        var drop = keys.Where(k => order.Contains(k, StringComparer.Ordinal) && !live.Contains(k, StringComparer.Ordinal)).ToHashSet(StringComparer.Ordinal);
        var left = order.Where(k => !drop.Contains(k)).ToList();
        return drop.Count == 0 || left.Count == 0 ? boot ?? "" : Rebuild(boot, left);
    }

    /// <summary>Value of "boot" with this order (the other options of the key, "legacy=…", remain).</summary>
    public static string WithOrder(string? boot, IEnumerable<string> order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return Rebuild(boot, order);
    }

    /// <summary>Value of "boot" without this device (a detached disk leaves the order); unchanged if it is not in it or if the order would end up empty.</summary>
    public static string WithoutDevice(string? boot, string key)
    {
        var current = Order(boot);
        if (!current.Contains(key, StringComparer.Ordinal))
            return boot ?? "";
        var left = current.Where(k => !string.Equals(k, key, StringComparison.Ordinal)).ToList();
        return left.Count == 0 ? boot ?? "" : Rebuild(boot, left);
    }

    /// <summary>
    ///     Rows of the "Boot order" window: first the devices of the order (ticked, in that order), then those not in it
    ///     (unticked). Without a known order (key missing), the disks, the CD drives then the cards, all ticked, as Proxmox tries them ("cdn" by
    ///     default). Only a data disk, a CD drive or a card appears there (no cloud-init, EFI, TPM, or unused volume).
    /// </summary>
    public static IReadOnlyList<BootItem> Items(string? boot, IEnumerable<GuestDisk> disks, IEnumerable<GuestNetwork> networks)
    {
        ArgumentNullException.ThrowIfNull(disks);
        ArgumentNullException.ThrowIfNull(networks);
        var candidates = disks.Where(d => !d.IsUnused && !d.IsCloudInit && !d.IsEfiOrTpm && d.Key != "rootfs")
            .Select(d => (d.Key, Kind: d.IsCdrom ? BootKind.Cdrom : BootKind.Disk, Disk: (GuestDisk?)d, Net: (GuestNetwork?)null))
            .Concat(networks.Select(n => (n.Key, Kind: BootKind.Network, Disk: (GuestDisk?)null, Net: (GuestNetwork?)n))).ToList();
        var order = Order(boot);
        IEnumerable<string> ordered = order.Count > 0
            ? order.Where(k => candidates.Any(c => c.Key == k))
            : candidates.OrderBy(c => c.Kind switch { BootKind.Disk => 0, BootKind.Cdrom => 1, _ => 2 }).Select(c => c.Key);
        var onList = ordered.ToList();
        return
        [
            .. onList.Select(k => candidates.First(c => c.Key == k)).Select(c => new BootItem(c.Key, c.Kind, true, c.Disk, c.Net)),
            .. candidates.Where(c => !onList.Contains(c.Key)).Select(c => new BootItem(c.Key, c.Kind, false, c.Disk, c.Net))
        ];
    }

    /// <summary>First refusal of an order (empty, key unknown to the machine or not bootable, duplicate); null if it is suitable.</summary>
    public static string? Refusal(IReadOnlyList<string> order, IEnumerable<BootItem> allowed)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(allowed);
        if (order.Count == 0)
            return Resources.Messages.Validation_BootEmpty;
        var keys = allowed.Select(i => i.Key).ToHashSet(StringComparer.Ordinal);
        if (order.Any(k => !keys.Contains(k)))
            return Resources.Messages.Validation_BootUnknown;
        return order.Distinct(StringComparer.Ordinal).Count() != order.Count ? Resources.Messages.Validation_BootDuplicate : null;
    }

    private static string Rebuild(string? boot, IEnumerable<string> order)
    {
        var others = (boot ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Where(p => !p.StartsWith(Prefix, StringComparison.Ordinal));
        return string.Join(',', others.Prepend(string.Create(CultureInfo.InvariantCulture, $"{Prefix}{string.Join(';', order)}")));
    }
}
