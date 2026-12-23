using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Live snapshot of a QEMU VM whose config has an EFI disk ("efidisk0") without "ovmf" BIOS (SeaBIOS by default): QEMU never
///     attaches this disk, the internal snapshot (QMP "blockdev-snapshot-internal-sync") fails on "drive-efidisk0", same for deleting a
///     live snapshot. VM powered off: Proxmox works at storage level and it goes through. Pure core, tested.
/// </summary>
public static partial class SnapshotQemuRules
{
    /// <summary>True if the snapshot (or its deletion) of a running VM will fail: QEMU running, "efidisk0" present, BIOS other than "ovmf"
    /// (missing = seabios).</summary>
    public static bool EfiWithoutOvmf(GuestType type, bool running, IEnumerable<GuestDisk> disks, string? bios) =>
        type == GuestType.Qemu && running
        && disks.Any(d => string.Equals(d.Key, "efidisk0", StringComparison.Ordinal))
        && !string.Equals(bios?.Trim(), "ovmf", StringComparison.OrdinalIgnoreCase);

    /// <summary>The disk QEMU cannot find, read in a task error ("Cannot find device='drive-efidisk0' nor node-name='drive-efidisk0'"); otherwise
    /// null.</summary>
    public static string? MissingDrive(string? taskError)
    {
        if (string.IsNullOrEmpty(taskError))
            return null;
        var match = MissingDriveRegex().Match(taskError);
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex(@"Cannot find device='drive-(\w+)' nor node-name", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex MissingDriveRegex();
}
