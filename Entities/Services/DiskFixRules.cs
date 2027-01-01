using System.Globalization;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Disk actions of Health (degraded ZFS pool, worn disk): dialog choice passed through "shown",
///     faulted disk of a pool, disk of a pool recognized under its names, estimated end of life.
/// </summary>
public static class DiskFixRules
{
    /// <summary>"Bring back online" (zpool clear reopens a disk faulted by errors).</summary>
    public const string Online = "online";

    /// <summary>"Run a long test" (smart-test).</summary>
    public const string Smart = "smart";

    /// <summary>"Prepare the replacement" (worn disk: its ZFS pools offline, nothing erased).</summary>
    public const string Prepare = "prepare";

    private const string ReplacePrefix = "replace:";

    /// <summary>ZFS step of "Prepare" (<c>DiskPrepDto.Kind</c>).</summary>
    public const string KindZfs = "zfs";

    /// <summary>LVM step of "Prepare" (<c>DiskPrepDto.Kind</c>).</summary>
    public const string KindLvm = "lvm";

    /// <summary>ZFS states of a faulted disk (to be named and replaced).</summary>
    private static readonly string[] BadStates = ["FAULTED", "UNAVAIL", "REMOVED", "OFFLINE", "DEGRADED"];

    /// <summary>"replace:/dev/disk/by-id/…": replace with this disk.</summary>
    public static string Replace(string path) => ReplacePrefix + path;

    /// <summary>by-id path of a "replace:…" choice, otherwise null.</summary>
    public static string? ReplacePath(string? shown) =>
        shown is not null && shown.StartsWith(ReplacePrefix, StringComparison.Ordinal) && shown.Length > ReplacePrefix.Length ? shown[ReplacePrefix.Length..] : null;

    /// <summary>
    ///     Faulted disk of a pool: the first leaf (without child) whose state is not ONLINE; null if all are online.
    ///     <paramref name="devices" />: the flattened tree (depth, name, state, has children).
    /// </summary>
    public static string? Faulted(IEnumerable<(string Name, string State, bool Leaf)> devices) =>
        devices.FirstOrDefault(d => d.Leaf && BadStates.Contains(d.State, StringComparer.Ordinal)).Name;

    /// <summary>"Bring back online" only makes sense for a disk faulted by its errors (FAULTED, DEGRADED): zpool clear reopens it.</summary>
    public static bool CanOnline(string? state) => state is "FAULTED" or "DEGRADED";

    /// <summary>
    ///     Does the name of a disk in zpool status ("sdb", "sdb3", "ata-…-part3", "nvme0n1p3") designate this disk (/dev/sdb, by-id)?
    /// </summary>
    public static bool Names(string vdev, string devPath, string? byIdLink)
    {
        var kernel = devPath.StartsWith("/dev/", StringComparison.Ordinal) ? devPath[5..] : devPath;
        if (Same(vdev, kernel) || IsPartOf(vdev, kernel) && IsPartitionSuffix(kernel, vdev[kernel.Length..]))
            return true;
        if (byIdLink is null)
            return false;
        var id = byIdLink[(byIdLink.LastIndexOf('/') + 1)..];
        return Same(vdev, id) || IsPartOf(vdev, id) && vdev[id.Length..].StartsWith("-part", StringComparison.Ordinal);

        // An empty name (unread path) names no disk.
        static bool Same(string a, string b) => b.Length > 0 && string.Equals(a, b, StringComparison.Ordinal);
        static bool IsPartOf(string a, string b) => b.Length > 0 && a.StartsWith(b, StringComparison.Ordinal);

        // "sda" + "1"; "nvme0n1" + "p1": a kernel name ending with a digit only takes the "p" + digits suffix
        // (otherwise "nvme0n12" would pass for a partition of "nvme0n1"), the others only digits (otherwise "sdap1" for "sda").
        static bool IsPartitionSuffix(string kernelName, string rest) => kernelName.Length > 0 && char.IsAsciiDigit(kernelName[^1])
            ? rest.Length > 1 && rest[0] == 'p' && rest[1..].All(char.IsAsciiDigit)
            : rest.Length > 0 && rest.All(char.IsAsciiDigit);
    }

    /// <summary>
    ///     Free disk refused as the new one: no stable name (by-id), or smaller than the disk to replace (<paramref name="needed" />,
    ///     bytes, null: unknown); null: offered.
    /// </summary>
    public static string? SpareRefusal(string? byIdPath, long? size, long? needed) =>
        !NodeSshRules.IsByIdPath(byIdPath) ? Messages.Sante_Fix_Zfs_SpareNoId
        : needed is { } n && (size is null || size < n) ? Messages.Sante_Fix_Zfs_SpareSmall
        : null;

    /// <summary>
    ///     Estimated end of life: at the average wear rate since commissioning (life consumed / days powered on), the remaining life; null without
    ///     measurable wear or beyond ten years.
    /// </summary>
    public static DateOnly? EndOfLife(int? lifeLeft, long? powerOnHours, DateOnly today)
    {
        if (lifeLeft is not { } left || powerOnHours is not { } hours || hours < 24 || left is < 0 or >= 100)
            return null;
        var perDay = (100 - left) / (hours / 24d);
        var days = left / perDay;
        return days <= 3650 ? today.AddDays((int)Math.Ceiling(days)) : null;
    }

    /// <summary>Raw value of a SMART attribute ("24", "26280 (1095 0 0)", "1.2 TB"): the first integer, or null.</summary>
    public static long? RawNumber(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var digits = new string(raw.Trim().TakeWhile(c => char.IsAsciiDigit(c) || c == ',').Where(char.IsAsciiDigit).ToArray());
        return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    /// <summary>
    ///     SMART figures of a worn disk: reallocated sectors (ATA 5), bytes written (ATA 241 Total_LBAs_Written × 512, NVMe "Data
    ///     Units Written" × 512 000), power-on hours (ATA 9, NVMe "Power On Hours"); null for what the disk does not say.
    /// </summary>
    public static (long? Reallocated, long? Written, long? Hours) SmartFigures(IEnumerable<(string? Name, string? Raw)> attributes, string? text)
    {
        long? reallocated = null, written = null, hours = null;
        foreach (var (name, raw) in attributes)
        {
            switch (name)
            {
                case "Reallocated_Sector_Ct": reallocated = RawNumber(raw); break;
                case "Power_On_Hours": hours = RawNumber(raw); break;
                case "Total_LBAs_Written": written = RawNumber(raw) * 512; break;
            }
        }

        foreach (var line in (text ?? "").Split('\n'))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0)
                continue;
            var (key, value) = (line[..colon].Trim(), line[(colon + 1)..]);
            if (key == "Data Units Written")
                written ??= RawNumber(value) * 512000;
            else if (key == "Power On Hours")
                hours ??= RawNumber(value);
        }

        return (reallocated, written, hours);
    }
}
