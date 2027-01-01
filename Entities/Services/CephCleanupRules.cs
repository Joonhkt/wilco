using Entities.Constants;
using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "Make room" (Ceph): space alerts read from the Ceph view (OSDs and pools beyond Ceph's nearfull threshold, alerts
///     OSD_*FULL, POOL_*, MON_DISK_*), "ceph-space" reading through the SSH key, actions offered (RBD trash, upmap rebalancing, monitor
///     database compaction, old logs) with their risk and the reason to gray them out, revalidation of the request (pure core, tested).
///     Nothing is ticked by default; snapshots are only listed (link to each VM).
/// </summary>
public static class CephCleanupRules
{
    /// <summary>Identifier of the rebalancing (only one for the cluster).</summary>
    public const string BalancerId = "balancer";

    /// <summary>Ceph alerts that report a lack of space (OSDs, pools, disk or database of the monitors).</summary>
    public static IReadOnlySet<string> SpaceChecks { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "OSD_NEARFULL", "OSD_BACKFILLFULL", "OSD_FULL", "POOL_NEARFULL", "POOL_FULL", "MON_DISK_LOW", "MON_DISK_CRIT", "MON_DISK_BIG"
    };

    /// <summary>Red alerts (writes blocked or monitor about to stop).</summary>
    private static readonly HashSet<string> _DangerChecks = new(StringComparer.Ordinal) { "OSD_FULL", "POOL_FULL", "MON_DISK_CRIT" };

    /// <summary>"ceph-space" reading of a node: trash per pool, monitor databases, monitor disk, journal, balancer.</summary>
    public sealed record SpaceRead(
        IReadOnlyDictionary<string, int> Trash,
        IReadOnlyList<(string Monitor, long Kb)> Stores,
        int? MonDiskPercent,
        long? JournalKb,
        string? BalancerMode,
        bool? BalancerActive);

    /// <summary>Identifier of an action, sent back at launch.</summary>
    public static string GestureId(CephCleanupKind kind, string? target) => kind switch
    {
        CephCleanupKind.TrashPurge => "trash:" + target,
        CephCleanupKind.MonCompact => "compact:" + target,
        CephCleanupKind.MonLogs => "logs:" + target,
        _ => BalancerId
    };

    /// <summary>Active space alert (not muted): Health adds "Clean up" to it.</summary>
    public static bool IsSpaceCheck(string? code) => code is not null && SpaceChecks.Contains(code);

    /// <summary>
    ///     Output of "ceph-space": lines <c>trash=pool:n</c>, <c>mon-store=nom:Ko</c>, <c>mon-disk=%</c>, <c>journal=Ko</c>,
    ///     <c>balancer=mode:0|1</c>; a malformed line is ignored.
    /// </summary>
    public static SpaceRead ParseSpace(string? output)
    {
        var trash = new Dictionary<string, int>(StringComparer.Ordinal);
        var stores = new List<(string, long)>();
        int? disk = null;
        long? journal = null;
        string? mode = null;
        bool? active = null;
        foreach (var raw in (output ?? "").Split('\n'))
        {
            var line = raw.Trim();
            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
                continue;
            var (key, value) = (line[..eq], line[(eq + 1)..]);
            var colon = value.LastIndexOf(':');
            var (left, right) = colon > 0 ? (value[..colon], value[(colon + 1)..]) : ("", value);
            switch (key)
            {
                case "trash" when left.Length > 0 && int.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out var n):
                    trash[left] = n;
                    break;
                case "mon-store" when left.Length > 0 && long.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out var kb):
                    stores.Add((left, kb));
                    break;
                case "mon-disk" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var pct) && pct <= 100:
                    disk = pct;
                    break;
                case "journal" when long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var j):
                    journal = j;
                    break;
                case "balancer" when left.Length > 0 && right is "0" or "1":
                    (mode, active) = (left, right == "1");
                    break;
            }
        }

        return new SpaceRead(trash, stores, disk, journal, mode, active);
    }

    /// <summary>
    ///     Space alerts, most serious first: OSDs beyond Ceph's nearfull threshold (red at the full threshold), pools beyond the same threshold
    ///     (usage or quota), then every other Ceph space alert (an OSD or pool already reported is not repeated).
    /// </summary>
    public static IReadOnlyList<CephCleanupSignalDto> Signals(CephOverviewDto overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        var capacity = overview.Capacity ?? new CephCapacityDto();
        var checks = overview.Checks.Where(c => !c.Muted && IsSpaceCheck(c.Code)).ToList();
        var signals = new List<CephCleanupSignalDto>();
        var full = overview.Hosts.SelectMany(h => h.Osds).Where(o => o.UsedRatio >= capacity.NearfullRatio).OrderByDescending(o => o.UsedRatio).ToList();
        if (full.Count > 0)
            signals.Add(new CephCleanupSignalDto
            {
                Text = F(Messages.CephClean_Signal_Osd, string.Join(", ", full.Select(o => F(Messages.CephClean_Item_Percent, o.Name, Percent(o.UsedRatio!.Value)))),
                    Percent(capacity.NearfullRatio)),
                Danger = full.Any(o => o.UsedRatio >= capacity.FullRatio) || checks.Any(c => c.Code == "OSD_FULL")
            });
        var pools = overview.Pools.Where(p => !p.System).Select(p => (Pool: p, Ratio: PoolRatio(p))).Where(p => p.Ratio >= capacity.NearfullRatio)
            .OrderByDescending(p => p.Ratio).ToList();
        if (pools.Count > 0)
            signals.Add(new CephCleanupSignalDto
            {
                Text = F(Messages.CephClean_Signal_Pool, string.Join(", ", pools.Select(p => F(Messages.CephClean_Item_Percent, p.Pool.Name, Percent(p.Ratio))))),
                Danger = pools.Any(p => p.Ratio >= capacity.FullRatio) || checks.Any(c => c.Code == "POOL_FULL")
            });
        foreach (var check in checks)
        {
            if ((full.Count > 0 && check.Code.StartsWith("OSD_", StringComparison.Ordinal)) || (pools.Count > 0 && check.Code.StartsWith("POOL_", StringComparison.Ordinal)))
                continue;
            signals.Add(new CephCleanupSignalDto
            {
                Text = F(Messages.CephClean_Signal_Check, check.Code, check.Message),
                Danger = _DangerChecks.Contains(check.Code) || check.Severity == CephHealth.Err
            });
        }

        return [.. signals.OrderByDescending(s => s.Danger)];
    }

    /// <summary>Fill level of a pool: the higher of its usage (Ceph) and its quota.</summary>
    public static double PoolRatio(CephPoolDto pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        var quota = CephPoolRules.QuotaFraction(pool) ?? 0;
        return Math.Max(pool.PercentUsed, quota);
    }

    /// <summary>Ceph healthy enough to rebalance: not degraded, in error or unreadable.</summary>
    public static bool HealthyEnough(CephLevel level) => level is CephLevel.Ok or CephLevel.Watch;

    /// <summary>
    ///     Actions offered, in the order of the window: trash of each pool that has some, rebalancing if the balancer is not already in
    ///     upmap and active, database of each monitor tied to its node, old logs of each monitor node. Ceph operation in progress:
    ///     everything is grayed out (the API would refuse); Ceph not healthy: rebalancing is grayed out.
    /// </summary>
    public static IReadOnlyList<CephCleanupGestureDto> Gestures(IReadOnlyList<CephCleanupPoolDto> pools, string? balancerMode, bool? balancerActive,
        IReadOnlyList<CephCleanupMonDto> monitors, CephLevel level, string? runningTitle)
    {
        ArgumentNullException.ThrowIfNull(pools);
        ArgumentNullException.ThrowIfNull(monitors);
        var running = runningTitle is null ? null : F(Messages.CephClean_Running, runningTitle);
        var gestures = new List<CephCleanupGestureDto>();
        foreach (var pool in pools.Where(p => p.TrashImages > 0))
            gestures.Add(new CephCleanupGestureDto
            {
                Id = GestureId(CephCleanupKind.TrashPurge, pool.Name), Kind = CephCleanupKind.TrashPurge, Target = pool.Name,
                Label = F(Messages.CephClean_Gesture_Trash, pool.Name), Gain = F(Messages.CephClean_Gain_Images, pool.TrashImages),
                Risk = Messages.CephClean_Risk_Definitive, Definitive = true, DisabledReason = running
            });
        if (balancerMode is not null && !(balancerMode == "upmap" && balancerActive == true))
            gestures.Add(new CephCleanupGestureDto
            {
                Id = BalancerId, Kind = CephCleanupKind.Balancer, Label = Messages.CephClean_Gesture_Balancer,
                Gain = F(Messages.CephClean_Gain_Balancer, balancerMode, balancerActive == true ? Messages.CephClean_On : Messages.CephClean_Off),
                Risk = Messages.CephClean_Risk_Io, DisabledReason = running ?? (HealthyEnough(level) ? null : Messages.CephClean_NotHealthy)
            });
        foreach (var mon in monitors.Where(m => m is { Node: not null, StoreBytes: > 0 } && NodeSshRules.CephDaemonArgument(m.Name) is not null))
            gestures.Add(new CephCleanupGestureDto
            {
                Id = GestureId(CephCleanupKind.MonCompact, mon.Name), Kind = CephCleanupKind.MonCompact, Target = mon.Name,
                Label = F(Messages.CephClean_Gesture_Compact, mon.Name), Gain = F(Messages.CephClean_Gain_Store, InventoryFigures.Size(mon.StoreBytes!.Value)),
                Risk = Messages.CephClean_Risk_Low, DisabledReason = running
            });
        foreach (var node in monitors.Where(m => m is { Node: not null, JournalBytes: > 0 }).GroupBy(m => m.Node!, StringComparer.Ordinal))
            gestures.Add(new CephCleanupGestureDto
            {
                Id = GestureId(CephCleanupKind.MonLogs, node.Key), Kind = CephCleanupKind.MonLogs, Target = node.Key,
                Label = F(Messages.CephClean_Gesture_Logs, node.Key), Gain = InventoryFigures.Size(node.First().JournalBytes!.Value),
                Risk = Messages.CephClean_Risk_None, DisabledReason = running
            });
        return gestures;
    }

    /// <summary>
    ///     Request revalidated against the re-read actions: at least one, each still offered and not grayed out. Returns the reason for the
    ///     refusal, null if it passes; <paramref name="changed" />: a requested action is no longer offered as is (409).
    /// </summary>
    public static string? Refusal(IReadOnlyCollection<string>? requested, IReadOnlyList<CephCleanupGestureDto> gestures, out bool changed)
    {
        ArgumentNullException.ThrowIfNull(gestures);
        changed = false;
        if (requested is null || requested.Count == 0)
            return Messages.CephClean_NothingChosen;
        var byId = gestures.ToDictionary(g => g.Id, StringComparer.Ordinal);
        foreach (var id in requested)
        {
            if (!byId.TryGetValue(id, out var gesture))
            {
                changed = true;
                return Messages.CephClean_Changed;
            }

            if (gesture.DisabledReason is { } reason)
                return reason;
        }

        return null;
    }

    /// <summary>
    ///     Trash of a pool read again right before it is emptied: still filled, and holding nothing more than what was shown. Unread: no.
    /// </summary>
    public static bool TrashAsShown(IReadOnlyList<CephCleanupPoolDto> shown, IReadOnlyList<CephCleanupPoolDto> now, string? pool)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(now);
        return now.FirstOrDefault(p => p.Name == pool)?.TrashImages is > 0 and var left && left <= shown.FirstOrDefault(p => p.Name == pool)?.TrashImages;
    }

    /// <summary>Monitors, that of node <paramref name="node" /> first (Ceph menu of a node page), then by name.</summary>
    public static IReadOnlyList<CephCleanupMonDto> Focus(IEnumerable<CephCleanupMonDto> monitors, string? node) =>
        [.. monitors.OrderBy(m => node is not null && m.Node == node ? 0 : 1).ThenBy(m => m.Name, StringComparer.Ordinal)];

    private static int Percent(double ratio) => (int)Math.Round(Math.Clamp(ratio, 0, 1) * 100, MidpointRounding.AwayFromZero);

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    /// <summary>Reason a reading is impossible on a monitor, without the leading node name (the row already displays it).</summary>
    public static string? MonitorError(string node, string? error)
    {
        foreach (var head in new[] { node + " : ", node + ": " })
            if (error is not null && error.StartsWith(head, StringComparison.Ordinal))
                return error[head.Length..];
        return error;
    }
}
