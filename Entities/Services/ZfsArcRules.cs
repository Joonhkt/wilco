using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     ZFS ARC of a node (pure core): reading of the "zfs=", "arc-…" lines of "boot-facts", Health alert, proposed maximum and bounds
///     of the chosen maximum. Proposed maximum: the larger of the Proxmox floor (2 GB + 1 GB per TB of pool) and the target of the
///     Proxmox 8.1+ installer (10% of RAM, 16 GB at most), never above the alert threshold nor at or below the ARC minimum (ZFS would
///     ignore the maximum).
/// </summary>
public static class ZfsArcRules
{
    public const long Gib = 1L << 30;
    public const long Tib = 1L << 40;

    /// <summary>
    ///     ARC lines in the "boot-facts" output; null if the zfs module is not loaded ("zfs=0") or if the script does not give them
    ///     (older script). A "?" value is unreadable (null).
    /// </summary>
    public static NodeZfsArc? Parse(string? output)
    {
        string? zfs = null, rootFs = null;
        long? size = null, cMax = null, cMin = null, paramMax = null, paramMin = null, memKb = null;
        long pools = 0;
        var poolsUnread = false;
        var configured = new List<ZfsArcConf>();
        foreach (var raw in (output ?? "").Split('\n'))
        {
            var line = raw.Trim();
            var at = line.IndexOf('=', StringComparison.Ordinal);
            if (at <= 0)
                continue;
            var value = line[(at + 1)..];
            switch (line[..at])
            {
                case "zfs": zfs = value; break;
                case "arc-size": size = Number(value); break;
                case "arc-c-max": cMax = Number(value); break;
                case "arc-c-min": cMin = Number(value); break;
                case "arc-param-max": paramMax = Number(value); break;
                case "arc-param-min": paramMin = Number(value); break;
                case "mem-total-kb": memKb = Number(value); break;
                case "root-fs": rootFs = value is "" or "?" ? null : value; break;
                case "zpool-size" when Number(value) is { } pool && pool <= long.MaxValue - pools: pools += pool; break;
                case "zpool-size": poolsUnread = true; break;
                case "arc-conf" when value.IndexOf(' ', StringComparison.Ordinal) is var space and > 0 && space < value.Length - 1:
                    configured.Add(new ZfsArcConf(value[(space + 1)..], Number(value[..space])));
                    break;
            }
        }

        return zfs != "1" ? null
            : new NodeZfsArc(size, cMax, cMin, paramMax, paramMin, memKb is { } kb && kb <= long.MaxValue / 1024 ? kb * 1024 : null, configured, rootFs, pools)
                { PoolsUnread = poolsUnread };
    }

    /// <summary>Alert threshold in bytes (share of RAM), null if the RAM is unreadable.</summary>
    public static long? ThresholdBytes(NodeZfsArc arc, ZfsArcPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(arc);
        ArgumentNullException.ThrowIfNull(policy);
        return arc.MemTotal is { } ram ? ram / 100 * policy.ThresholdPercent : null;
    }

    /// <summary>Proxmox floor in GB: the base, plus the "per TB" setting for each started TB of ZFS pool.</summary>
    public static long FloorGib(NodeZfsArc arc, ZfsArcPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(arc);
        ArgumentNullException.ThrowIfNull(policy);
        var tib = arc.PoolBytes <= 0 ? 0 : (arc.PoolBytes + Tib - 1) / Tib;
        return policy.BaseGib + tib * policy.PerTibGib;
    }

    /// <summary>
    ///     Target in GB, without the ARC minimum: the larger of the floor and the installer's share of RAM (capped), brought below the
    ///     alert threshold without ever going under the floor. Null if the RAM is unreadable.
    /// </summary>
    public static long? TargetGib(NodeZfsArc arc, ZfsArcPolicy policy)
    {
        if (ThresholdBytes(arc, policy) is not { } threshold || arc.MemTotal is not { } ram)
            return null;
        var installer = Math.Min(ram / 100 * policy.TargetPercent / Gib, policy.CapGib);
        return Math.Max(FloorGib(arc, policy), Math.Min(installer, threshold / Gib));
    }

    /// <summary>
    ///     Alert: ARC readable, above the threshold (share of RAM), its allowed maximum too, and larger than the target (there is something
    ///     left to reduce). A maximum already brought below the threshold triggers nothing, even if the ARC has not finished emptying yet. Pool
    ///     size unreadable: nothing (the floor is unknown).
    /// </summary>
    public static bool Alert(NodeZfsArc arc, ZfsArcPolicy policy) =>
        arc is { Size: { } size, CMax: { } cMax, PoolsUnread: false } && ThresholdBytes(arc, policy) is { } threshold && TargetGib(arc, policy) is { } target
        && size > threshold && cMax > threshold && cMax > target * Gib;

    /// <summary>
    ///     Bounds of the chosen maximum, in whole GB: at least the floor and above the ARC minimum (c_min: ZFS ignores a maximum at or below
    ///     it), under the RAM and under the maximum in force (c_max: the action reduces, it never raises). Null if the RAM is unreadable.
    /// </summary>
    public static (long Min, long Max)? Bounds(NodeZfsArc arc, ZfsArcPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(arc);
        if (arc.MemTotal is not { } ram)
            return null;
        var aboveMin = Math.Max(arc.CMin ?? 0, arc.ParamMin ?? 0) / Gib + 1;
        var below = arc.CMax is { } cMax ? Math.Min(ram, cMax) : ram;
        return (Math.Max(FloorGib(arc, policy), aboveMin), (below - 1) / Gib);
    }

    /// <summary>Proposed maximum in GB: the target, raised above the ARC minimum if needed; null if the RAM is unreadable.</summary>
    public static long? ProposedGib(NodeZfsArc arc, ZfsArcPolicy policy) =>
        TargetGib(arc, policy) is { } target && Bounds(arc, policy) is { } bounds ? Math.Max(target, bounds.Min) : null;

    /// <summary>Share of RAM in whole % (rounded to nearest), 0 if the RAM is unreadable.</summary>
    public static int Percent(long bytes, long? ram) => ram is > 0 ? (int)Math.Round(bytes * 100.0 / ram.Value, MidpointRounding.AwayFromZero) : 0;

    /// <summary>Bytes in GB for a text ("12,5"), one decimal at most, in the current language.</summary>
    public static string GibText(long bytes) => (bytes / (double)Gib).ToString("0.#", CultureInfo.CurrentCulture);

    /// <summary>Argument of "zfs-arc-max": the maximum in bytes (script format: 9 to 14 digits), null if out of bounds.</summary>
    public static string? Argument(long gib) =>
        gib is >= 1 and <= 90_000 ? (gib * Gib).ToString(CultureInfo.InvariantCulture) : null;

    private static long? Number(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
}
