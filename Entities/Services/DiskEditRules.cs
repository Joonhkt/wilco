using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "Edit the disk" (VM page), "Detach" and "Attach": cache, discard, SSD, IO thread, I/O mode and
///     backup of an existing disk, rebuilt configuration line (unknown options kept), bus and slot of an attached volume.
///     Pure core, tested.
/// </summary>
public static class DiskEditRules
{
    /// <summary>Proxmox cache modes; empty: no setting (the Proxmox one).</summary>
    public static readonly IReadOnlyList<string> CacheModes = ["", "none", "directsync", "writethrough", "writeback", "unsafe"];

    /// <summary>Proxmox I/O modes; empty: the Proxmox one.</summary>
    public static readonly IReadOnlyList<string> AioModes = ["", "io_uring", "native", "threads"];

    // Last number of each disk bus of a VM (Proxmox: scsi 0-30, virtio 0-15, sata 0-5, ide 0-3).
    private static readonly IReadOnlyDictionary<string, int> _BusMax = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["scsi"] = 30, ["virtio"] = 15, ["sata"] = 5, ["ide"] = 3
    };

    /// <summary>Buses where a volume can be attached, in the order offered.</summary>
    public static readonly IReadOnlyList<string> Buses = ["scsi", "virtio", "sata", "ide"];

    /// <summary>The disk can be edited: a data disk of a VM (no CD drive, cloud-init, unused volume, EFI or TPM).</summary>
    public static bool IsEditable(GuestDisk disk)
    {
        ArgumentNullException.ThrowIfNull(disk);
        return disk is { IsCdrom: false, IsCloudInit: false, IsUnused: false, IsEfiOrTpm: false, Storage: not null } && Bus(disk.Key) is "scsi" or "virtio" or "sata" or "ide";
    }

    /// <summary>The disk can be detached: a data disk or its volume drive (IsEditable), nothing else.</summary>
    public static bool IsDetachable(GuestDisk disk) => IsEditable(disk);

    /// <summary>Bus of a disk key ("scsi1" gives "scsi"), null without letters.</summary>
    public static string? Bus(string key)
    {
        var letters = new string(key.TakeWhile(char.IsLetter).ToArray());
        return letters.Length == 0 ? null : letters;
    }

    /// <summary>
    ///     First free slot of a bus ("scsi2") in the given configuration; null if the bus is unknown or full.
    /// </summary>
    public static string? FirstFreeSlot(string bus, IEnumerable<string> configKeys)
    {
        ArgumentNullException.ThrowIfNull(configKeys);
        if (!_BusMax.TryGetValue(bus ?? "", out var max))
            return null;
        var used = configKeys.ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i <= max; i++)
        {
            var key = string.Create(CultureInfo.InvariantCulture, $"{bus}{i}");
            if (!used.Contains(key))
                return key;
        }

        return null;
    }

    /// <summary>
    ///     Slot of the cloud-init drive: the first free ide (ide0 to ide3), otherwise the first free sata; null if everything is taken.
    ///     A requested bus ("ide" or "sata") is the only one tried.
    /// </summary>
    public static string? CloudInitKey(IEnumerable<string> configKeys, string? bus = null)
    {
        ArgumentNullException.ThrowIfNull(configKeys);
        var keys = configKeys as IReadOnlyCollection<string> ?? [.. configKeys];
        return bus switch
        {
            "ide" or "sata" => FirstFreeSlot(bus, keys),
            null or "" => FirstFreeSlot("ide", keys) ?? FirstFreeSlot("sata", keys),
            _ => null
        };
    }

    /// <summary>Key valid for this bus ("scsi5": number within the bus limit).</summary>
    public static bool IsSlot(string? key) =>
        key is { Length: > 1 } && Bus(key) is { } bus && _BusMax.TryGetValue(bus, out var max)
        && int.TryParse(key.AsSpan(bus.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index <= max
        && key == bus + index.ToString(CultureInfo.InvariantCulture);

    /// <summary>First refusal of a disk change (unknown mode, SSD on virtio, IO thread outside its bus); null if it is fine.</summary>
    public static string? Refusal(UpdateDiskRequest request, string? scsiController)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!CacheModes.Contains(request.Cache ?? "", StringComparer.Ordinal))
            return Messages.Validation_DiskCache;
        if (!AioModes.Contains(request.Aio ?? "", StringComparer.Ordinal))
            return Messages.Validation_DiskAio;
        if (request.Ssd && Bus(request.Disk) == "virtio")
            return Messages.Disk_SsdNotVirtio;
        return request.IoThread && !DiskAddRules.AcceptsIoThread(request.Disk, scsiController) ? Messages.Disk_IoThreadNotHere : null;
    }

    /// <summary>
    ///     New line of the disk: cache, discard, SSD, IO thread, I/O mode, backup; the order of the current options is kept, unknown
    ///     options too (rates, size, format…). <paramref name="current" />: the current line ("local-lvm:vm-101-disk-0,cache=writeback,size=32G").
    /// </summary>
    public static string Value(string current, UpdateDiskRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var parts = TextRules.CommaList(current);
        var volume = parts.Length > 0 ? parts[0] : "";
        var pairs = parts.Skip(1).Select(p => p.Split('=', 2)).Select(p => (Key: p[0], Value: p.Length > 1 ? p[1] : "")).ToList();
        Set(pairs, "cache", string.IsNullOrEmpty(request.Cache) ? null : request.Cache);
        Set(pairs, "aio", string.IsNullOrEmpty(request.Aio) ? null : request.Aio);
        Set(pairs, "discard", request.Discard ? "on" : null);
        Set(pairs, "ssd", request.Ssd ? "1" : null);
        Set(pairs, "iothread", request.IoThread ? "1" : null);
        Set(pairs, "backup", request.Backup ? null : "0");
        return string.Join(',', pairs.Select(p => p.Value.Length == 0 ? p.Key : $"{p.Key}={p.Value}").Prepend(volume));
    }

    /// <summary>
    ///     Settings that, on a running VM, only take effect at the next boot (cache, SSD, IO thread, I/O mode) among those the request
    ///     changes; empty if the VM is stopped or if nothing of the kind changes. Said in the dialog; Proxmox keeps the rest pending by itself.
    /// </summary>
    public static IReadOnlyList<string> AtRestart(GuestDisk disk, UpdateDiskRequest request, bool running)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(request);
        if (!running)
            return [];
        var changes = new List<string>();
        if (!string.Equals(disk.Cache ?? "", request.Cache ?? "", StringComparison.Ordinal))
            changes.Add("cache");
        if (disk.Ssd != request.Ssd)
            changes.Add("ssd");
        if (disk.IoThread != request.IoThread)
            changes.Add("iothread");
        if (!string.Equals(disk.Aio ?? "", request.Aio ?? "", StringComparison.Ordinal))
            changes.Add("aio");
        return changes;
    }

    /// <summary>The request changes nothing on the disk.</summary>
    public static bool Unchanged(GuestDisk disk, UpdateDiskRequest request)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(request);
        return string.Equals(disk.Cache ?? "", request.Cache ?? "", StringComparison.Ordinal) && string.Equals(disk.Aio ?? "", request.Aio ?? "", StringComparison.Ordinal)
               && disk.Discard == request.Discard && disk.Ssd == request.Ssd && disk.IoThread == request.IoThread && disk.BackupOff == !request.Backup;
    }

    /// <summary>The volume under this key is the one the window showed (null: nothing shown).</summary>
    public static bool IsShown(GuestDisk disk, string? shownVolume)
    {
        ArgumentNullException.ThrowIfNull(disk);
        return string.IsNullOrEmpty(shownVolume) || string.Equals(disk.VolumeId, shownVolume, StringComparison.Ordinal);
    }

    /// <summary>The request of the current disk, to prefill the dialog.</summary>
    public static UpdateDiskRequest Current(GuestDisk disk)
    {
        ArgumentNullException.ThrowIfNull(disk);
        return new UpdateDiskRequest { Disk = disk.Key, ShownVolume = disk.VolumeId, Cache = disk.Cache ?? "", Aio = disk.Aio ?? "", Discard = disk.Discard, Ssd = disk.Ssd, IoThread = disk.IoThread, Backup = !disk.BackupOff };
    }

    internal static void Set(List<(string Key, string Value)> pairs, string key, string? value)
    {
        var index = pairs.FindIndex(p => p.Key == key);
        if (value is null)
        {
            if (index >= 0)
                pairs.RemoveAt(index);
            return;
        }

        if (index >= 0)
            pairs[index] = (key, value);
        else
            pairs.Add((key, value));
    }
}
