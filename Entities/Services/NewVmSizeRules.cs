using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Sizes of "New VM": retained value within its bounds, added RAM, node fill, shade of the vCPU ring.</summary>
public static class NewVmSizeRules
{
    /// <summary>The value if it fits within the bounds (inclusive), otherwise null.</summary>
    public static int? Within(int? value, int min, int max) => value is { } v && v >= min && v <= max ? v : null;

    /// <summary>RAM that the creation adds to the node, in bytes: MB for an LXC, GB for a VM.</summary>
    public static long AddedMemoryBytes(bool lxc, int lxcMemoryMb, int? memoryGb) => lxc ? (long)lxcMemoryMb << 20 : (memoryGb ?? 0) * (1L << 30);

    /// <summary>Share of the node RAM taken (0 to 1), with <paramref name="addingBytes" /> on top; null if its RAM is unknown.</summary>
    public static double? MemFraction(NewVmNodeDto node, long addingBytes = 0) =>
        node.MemTotal > 0 ? (node.MemUsed + addingBytes) / (double)node.MemTotal : null;

    /// <summary>Refusal when the requested RAM exceeds that of the node; null: it fits, or the node RAM is unknown.</summary>
    public static string? NodeMemoryRefusal(NewVmNodeDto? node, long addedBytes) =>
        node is { MemTotal: > 0 } && addedBytes > node.MemTotal
            ? T("RAM plus grande que celle de {0} ({1})", node.Name, DisplayFormat.Bytes(node.MemTotal))
            : null;

    /// <summary>
    ///     Additional disks: refusal of the first storage absent from the node or too small for all the disks it receives; null: no additional
    ///     disk, first disk not placed yet, or everything fits.
    ///     <paramref name="count" />: number of VMs created at once (series), each has its disks.
    /// </summary>
    public static string? ExtraDisksRefusal(IReadOnlyList<NewVmStorageDto> nodeStorages, string? firstStorage, int? firstGb,
        IReadOnlyList<NewVmDiskRequest> extra, int count = 1)
    {
        if (extra.Count == 0 || firstStorage is null || firstGb is not { } first)
            return null;
        foreach (var (storageId, gb) in NewVmRules.DiskGbByStorage(firstStorage, first, extra))
        {
            if (nodeStorages.FirstOrDefault(s => s.Storage == storageId) is not { } storage)
                return Messages.NewVm_Error_StorageUnavailable;
            if (NewVmRules.StorageRefusal(storage, gb * Math.Max(1, count)) is { } refusal)
                return refusal;
        }

        return null;
    }

    /// <summary>Shade of the vCPU ring: green, orange from the configured ratio, red at the full ring (Settings).</summary>
    public static string CpuTone(double ratio, NewVmDefaultsDto defaults) =>
        ratio >= defaults.CpuRatioFull ? "refused" : ratio >= defaults.CpuRatioWarning ? "warn" : "ok";
}
