using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>"Add a disk" (VM page): drive of the new disk, configuration value. Pure core, tested.</summary>
public static class DiskAddRules
{
    /// <summary>Size of a new disk, in GB.</summary>
    public const int MinGb = 1;

    public const int MaxGb = 65536;

    /// <summary>Size outside 1 to 65 536 GB (empty, 0, negative, too large): said under the field while typing; null if it is fine.</summary>
    public static string? SizeRefusal(int? sizeGb) =>
        sizeGb is not { } size ? Messages.NewVm_Disk_Missing
        : size < MinGb ? string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Disk_Min, MinGb)
        : size > MaxGb ? string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Disk_Max, MaxGb)
        : null;

    // Last number accepted by Proxmox for each bus.
    private static readonly IReadOnlyDictionary<string, int> _BusMax = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["scsi"] = 30, ["virtio"] = 15, ["sata"] = 5
    };

    /// <summary>
    ///     Drive of the new disk: on the bus of the first data disk (scsi, virtio or sata; scsi otherwise), at the first free number
    ///     in the configuration (CD drives and volumes included). Null: no free number left on this bus.
    /// </summary>
    public static string? NextKey(IEnumerable<GuestDisk> disks, IEnumerable<string> configKeys)
    {
        var bus = disks.Where(GuestFacts.IsDataDisk).Select(d => DiskEditRules.Bus(d.Key)).FirstOrDefault(b => b is not null && _BusMax.ContainsKey(b)) ?? "scsi";
        var used = configKeys.ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i <= _BusMax[bus]; i++)
        {
            var key = string.Create(CultureInfo.InvariantCulture, $"{bus}{i}");
            if (!used.Contains(key))
                return key;
        }

        return null;
    }

    /// <summary>SCSI controller set when creating a VM: the only one where a SCSI disk can have its IO thread.</summary>
    public const string SingleScsiController = "virtio-scsi-single";

    /// <summary>
    ///     Configuration value of a new disk: "storage:size" (Proxmox creates the volume), followed by its options (<see cref="Options" />).
    /// </summary>
    public static string Value(string storage, int sizeGb, string key, string? scsiController, DiskOptions options) =>
        string.Create(CultureInfo.InvariantCulture, $"{storage}:{sizeGb}") + Options(key, scsiController, options);

    /// <summary>
    ///     Options of a new disk (",cache=writeback,discard=on,iothread=1,ssd=1"): the ticked boxes its drive accepts (IO thread:
    ///     <see cref="AcceptsIoThread" />), then SSD emulation, always set except on virtio (Proxmox refuses it on virtio).
    /// </summary>
    public static string Options(string key, string? scsiController, DiskOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var text = "";
        if (options.WriteBack)
            text += ",cache=writeback";
        if (options.Discard)
            text += ",discard=on";
        if (options.IoThread && AcceptsIoThread(key, scsiController))
            text += ",iothread=1";
        if (DiskEditRules.Bus(key) is "scsi" or "sata" or "ide")
            text += ",ssd=1";
        return text;
    }

    /// <summary>
    ///     The drive accepts an IO thread: virtio, or SCSI on the <see cref="SingleScsiController" /> controller (Proxmox ignores it elsewhere);
    ///     otherwise the box is greyed out.
    /// </summary>
    public static bool AcceptsIoThread(string key, string? scsiController) =>
        DiskEditRules.Bus(key) is var bus && (bus == "virtio" || (bus == "scsi" && scsiController == SingleScsiController));

    /// <summary>
    ///     What differs from the boxes ticked by default, shown on the folded row ("without write back", "without discard"); empty if nothing
    ///     differs. <paramref name="ioThreadAccepted" /> false: the greyed box does not count.
    /// </summary>
    public static IReadOnlyList<string> Changes(DiskOptions options, bool defaultWriteBack, bool ioThreadAccepted = true)
    {
        ArgumentNullException.ThrowIfNull(options);
        var changes = new List<string>();
        if (options.WriteBack != defaultWriteBack)
            changes.Add(options.WriteBack ? Messages.Disk_Change_WithWriteBack : Messages.Disk_Change_NoWriteBack);
        if (!options.Discard)
            changes.Add(Messages.Disk_Change_NoDiscard);
        if (!options.IoThread && ioThreadAccepted)
            changes.Add(Messages.Disk_Change_NoIoThread);
        return changes;
    }
}
