using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Traffic per interface and IOPS per disk of a VM (pure core, tested): Proxmox only gives counters accumulated since startup ("nics"
///     per tap, "blockstat" per disk); the rate is the difference between two readings over the time between them. Nothing at the first
///     reading nor for an interface or a disk that just appeared, and nothing when a counter goes backwards (VM restarted: its counters
///     started again from zero). Instantaneous values only, nothing is recorded.
/// </summary>
public static partial class GuestLiveRates
{
    /// <summary>Interface of a VM from its tap on the node: tap150011i0 → net0, tap100i2 → net2; null for another name (veth of a container…).</summary>
    public static string? NicKey(string? tap) =>
        // A number too long is no interface of Proxmox: left out, the other VMs of the datacenter are still read.
        tap is not null && TapName().Match(tap) is { Success: true } match
                        && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            ? "net" + index.ToString(CultureInfo.InvariantCulture)
            : null;

    /// <summary>Rate of each interface of <paramref name="current" />, in key order (net0, net1…).</summary>
    public static IReadOnlyList<NicRate> Nics(GuestLiveDto? previous, GuestLiveDto current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var seconds = Seconds(previous, current);
        var before = previous?.Nics.GroupBy(n => n.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return current.Nics.OrderBy(n => n.Key, KeyOrder.Instance).Select(n =>
        {
            var old = before?.GetValueOrDefault(n.Key);
            return new NicRate(n.Key, Rate(old?.NetIn, n.NetIn, seconds), Rate(old?.NetOut, n.NetOut, seconds));
        }).ToList();
    }

    /// <summary>IOPS and rates of each disk of <paramref name="current" />, in key order (scsi0, scsi1, virtio0…).</summary>
    public static IReadOnlyList<DiskRate> Disks(GuestLiveDto? previous, GuestLiveDto current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var seconds = Seconds(previous, current);
        var before = previous?.Disks.GroupBy(d => d.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return current.Disks.OrderBy(d => d.Key, KeyOrder.Instance).Select(d =>
        {
            var old = before?.GetValueOrDefault(d.Key);
            // A single counter going backwards is enough: the VM restarted, none of the four rates means anything.
            var reset = old is not null && (d.ReadOps < old.ReadOps || d.WriteOps < old.WriteOps || d.ReadBytes < old.ReadBytes || d.WriteBytes < old.WriteBytes);
            return reset
                ? new DiskRate(d.Key, null, null, null, null)
                : new DiskRate(d.Key, Rate(old?.ReadOps, d.ReadOps, seconds), Rate(old?.WriteOps, d.WriteOps, seconds), Rate(old?.ReadBytes, d.ReadBytes, seconds),
                    Rate(old?.WriteBytes, d.WriteBytes, seconds));
        }).ToList();
    }

    /// <summary>Keys (net0, scsi1…) in natural order: net2 before net10.</summary>
    public static IReadOnlyList<string> Order(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return [.. keys.Order(KeyOrder.Instance)];
    }

    /// <summary>Readable IOPS, always integers: "0", "&lt; 1" (never "0,2"), "12", "1 250".</summary>
    public static string Iops(double? perSecond) =>
        perSecond is not { } value ? "—"
        : value <= 0 ? "0"
        : value < 1 ? "< 1"
        : Math.Round(value).ToString("#,0", CultureInfo.CurrentCulture);

    /// <summary>Total read + write of a disk (IOPS, bytes/s); null as long as neither is known.</summary>
    public static (double? Iops, double? BytesPerSecond) Total(DiskRate rate)
    {
        ArgumentNullException.ThrowIfNull(rate);
        return (Sum(rate.ReadIops, rate.WriteIops), Sum(rate.ReadPerSecond, rate.WritePerSecond));
    }

    private static double? Sum(double? a, double? b) => a is null && b is null ? null : (a ?? 0) + (b ?? 0);

    private static double? Seconds(GuestLiveDto? previous, GuestLiveDto current) =>
        previous is not null && current.ReadAt > previous.ReadAt ? (current.ReadAt - previous.ReadAt).TotalSeconds : null;

    private static double? Rate(long? before, long now, double? seconds) =>
        before is { } old && seconds is > 0 && now >= old ? (now - old) / seconds.Value : null;

    [GeneratedRegex(@"^tap\d+i(\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex TapName();

    /// <summary>Natural order of keys: net2 before net10, scsi0 before scsi1.</summary>
    private sealed partial class KeyOrder : IComparer<string>
    {
        public static readonly KeyOrder Instance = new();

        public int Compare(string? x, string? y)
        {
            var (xs, xn) = Split(x ?? "");
            var (ys, yn) = Split(y ?? "");
            var bus = string.CompareOrdinal(xs, ys);
            return bus != 0 ? bus : xn.CompareTo(yn);
        }

        private static (string Bus, int Index) Split(string key) =>
            KeyParts().Match(key) is { Success: true } m && int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                ? (m.Groups[1].Value, index)
                : (key, -1);

        [GeneratedRegex(@"^([a-z]+)(\d+)$", RegexOptions.CultureInvariant)]
        private static partial Regex KeyParts();
    }
}
