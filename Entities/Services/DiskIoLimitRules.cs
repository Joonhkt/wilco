using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of the I/O cap of a disk: reading and rewriting of the <c>mbps_rd</c>, <c>mbps_wr</c>, <c>iops_rd</c> and
///     <c>iops_wr</c> options of a disk line ("ceph-ssd:vm-201-disk-0,size=200G,mbps_rd=40"), the other options kept in their order;
///     value proposed as a share of the average throughput of the last hour.
/// </summary>
public static class DiskIoLimitRules
{
    public const long MaxMbps = 100_000;
    public const long MinIops = 10;
    public const long MaxIops = 10_000_000;

    private const double MiB = 1024 * 1024;
    private static readonly string[] _Keys = ["mbps_rd", "mbps_wr", "iops_rd", "iops_wr"];

    public static IoLimitsDto Parse(string? line)
    {
        long? Get(string key) => Parts(line).FirstOrDefault(p => p.StartsWith(key + "=", StringComparison.Ordinal)) is { } part
            && double.TryParse(part[(key.Length + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0
            ? (long)Math.Ceiling(value)
            : null;
        return new IoLimitsDto { MbpsRead = Get("mbps_rd"), MbpsWrite = Get("mbps_wr"), IopsRead = Get("iops_rd"), IopsWrite = Get("iops_wr") };
    }

    /// <summary>The line with these caps: an empty field removes the option, the other options stay as they are.</summary>
    public static string WithLimits(string line, IoLimitsDto limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var kept = Parts(line).Where(p => !_Keys.Any(k => p.StartsWith(k + "=", StringComparison.Ordinal))).ToList();
        void Add(string key, long? value)
        {
            if (value is { } v)
                kept.Add(key + "=" + v.ToString(CultureInfo.InvariantCulture));
        }

        Add("mbps_rd", limits.MbpsRead);
        Add("mbps_wr", limits.MbpsWrite);
        Add("iops_rd", limits.IopsRead);
        Add("iops_wr", limits.IopsWrite);
        return string.Join(',', kept);
    }

    /// <summary>A data disk that a cap can target: no CD drive, cloud-init, unused volume, EFI or TPM.</summary>
    public static bool IsEligible(GuestDisk disk)
    {
        ArgumentNullException.ThrowIfNull(disk);
        return disk is { IsCdrom: false, IsCloudInit: false, IsUnused: false, IsEfiOrTpm: false, Storage: not null };
    }

    /// <summary>
    ///     Typed field of a cap: empty, no cap (null); otherwise an integer, which <see cref="Invalid" /> then bounds; false for
    ///     a text that is not one (never read as empty: it would remove the cap).
    /// </summary>
    public static bool TryReadField(string? text, out long? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        if (!long.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
            return false;
        value = parsed;
        return true;
    }

    /// <summary>Error message of an out-of-range cap; null if it is acceptable.</summary>
    public static string? Invalid(IoLimitsDto limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if (new[] { limits.MbpsRead, limits.MbpsWrite }.Any(v => v is < 1 or > MaxMbps))
            return "mbps";
        return new[] { limits.IopsRead, limits.IopsWrite }.Any(v => v is < MinIops or > MaxIops) ? "iops" : null;
    }

    /// <summary>
    ///     Proposed cap: <paramref name="percent" /> % of the average throughput (bytes per second) of the last hour, in MB/s, at least 1;
    ///     null below 1 MB/s (nothing to cap). Operations are not proposed: Proxmox does not keep their history.
    /// </summary>
    public static IoLimitsDto? Propose(double averageReadBps, double averageWriteBps, int percent)
    {
        long? Mbps(double bps) => bps / MiB < 1 ? null : Math.Max(1, (long)Math.Ceiling(bps / MiB * percent / 100));
        var read = Mbps(averageReadBps);
        var write = Mbps(averageWriteBps);
        return read is null && write is null ? null : new IoLimitsDto { MbpsRead = read, MbpsWrite = write };
    }

    private static IEnumerable<string> Parts(string? line) => TextRules.CommaList(line);
}
