using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Action chosen by the diagnosis of an OSD (Health, "Fix").</summary>
public enum CephOsdGesture
{
    /// <summary>Nothing safe for wilco to do (OSD destroyed, cause not read without a key): the reason is given.</summary>
    None,

    /// <summary>Service stuck or started before the quorum: reset-failed and start again ("Restart the OSD service").</summary>
    Unblock,

    /// <summary>OSD stopped without a cause read, or slow: restart with noout set then removed by the same action.</summary>
    Restart,

    /// <summary>Disk missing, or OSD still slow after a restart: take the OSD out, wait for the data to be copied again, notify.</summary>
    TakeOut,

    /// <summary>OSD running but out ("out"): put it back "in".</summary>
    BackIn
}

/// <summary>
///     Rules of the Ceph actions in Health (pure core): choice of the action for an OSD, slow OSD targeted, redundancy before taking an OSD out,
///     rule spreading a pool across sites.
/// </summary>
public static partial class CephHealthFixRules
{
    /// <summary>Names of the monitors mentioned in the lines of an alert ("mon.pve2 clock skew 0.3s"), in order, no duplicates (the monitor bears the name of its node).</summary>
    public static IReadOnlyList<string> MonitorNames(IEnumerable<string>? lines) =>
        [.. (lines ?? []).SelectMany(l => MonNameRegex().Matches(l).Select(m => m.Groups[1].Value)).Distinct(StringComparer.Ordinal)];

    /// <summary>Copies wanted by "Set redundancy to 3": size 3, min_size 2.</summary>
    public const int RedundantSize = 3;

    public const int RedundantMinSize = 2;

    /// <summary>Replicated pools without a spare copy (size 1): those targeted by the POOL_NO_REDUNDANCY alert.</summary>
    public static IReadOnlyList<CephPoolDto> NoRedundancy(IEnumerable<CephPoolDto> pools) =>
        [.. pools.Where(p => p.Size == 1 && !string.Equals(p.Type, "erasure", StringComparison.OrdinalIgnoreCase)).OrderBy(p => p.Name, StringComparer.Ordinal)];

    /// <summary>
    ///     Why the pools (<see cref="NoRedundancy" />) cannot go to three copies, null if they can: Ceph not healthy (nothing would be copied), a rule
    ///     that places fewer copies, fewer than three nodes with a running OSD of the class, or not enough room for the two copies to add.
    /// </summary>
    public static string? RedundancyRefusal(CephOverviewDto overview, IReadOnlyList<CephPoolDto> targets)
    {
        ArgumentNullException.ThrowIfNull(overview);
        ArgumentNullException.ThrowIfNull(targets);
        if (CephSiteRules.HealthReasons(overview) is { Count: > 0 } reasons)
            return string.Format(CultureInfo.CurrentCulture, Messages.CephFix_RedundancyUnhealthy, ObjectList.Block(reasons));
        foreach (var pool in targets)
            if (overview.CrushRules.FirstOrDefault(r => r.Name == pool.CrushRule) is { } rule
                && CephCrushRuleRules.MaxCopies(rule, overview.CrushRoots) is { } max && max < RedundantSize)
                return string.Format(CultureInfo.CurrentCulture, Messages.CephFix_RedundancyRule, pool.Name, rule.Name, max);
        var nearfull = overview.Capacity?.NearfullRatio ?? new CephCapacityDto().NearfullRatio;
        foreach (var deviceClass in targets.Select(p => p.DeviceClass).Distinct(StringComparer.Ordinal).ToList())
        {
            var osds = overview.Hosts.SelectMany(h => h.Osds)
                .Where(o => o.Up && o.In && !string.IsNullOrEmpty(o.Host) && (deviceClass is null || o.DeviceClass == deviceClass)).ToList();
            var hosts = osds.GroupBy(o => o.Host!, StringComparer.Ordinal).ToList();
            if (hosts.Count < RedundantSize)
                return string.Format(CultureInfo.CurrentCulture, Messages.CephFix_RedundancyNeedsHosts, RedundantSize, hosts.Count);
            // A pool without a class shares these disks: its copies count too.
            var data = targets.Where(p => deviceClass is null || p.DeviceClass is null || p.DeviceClass == deviceClass)
                .Sum(p => p.BytesUsed > 0 ? (double)p.BytesUsed : p.StoredBytes ?? 0);
            if (data <= 0)
                continue;
            if (osds.Any(o => o.Total is not > 0 || o.Used is null))
                return Messages.CephFix_RedundancyUnread;
            // One copy at most per node: what a node can still take, under the nearfull threshold, on top of the share it already holds.
            var total = osds.Sum(o => (double)o.Total!.Value);
            var room = hosts.Sum(h =>
            {
                var size = h.Sum(o => (double)o.Total!.Value);
                return Math.Min(Math.Max(0, size * nearfull - h.Sum(o => (double)o.Used!.Value)), data * (1 - size / total));
            });
            var wanted = data * (RedundantSize - 1);
            if (room < wanted * 0.999)
                return string.Format(CultureInfo.CurrentCulture, Messages.CephFix_RedundancyNoRoom, DisplayFormat.Bytes((long)wanted), DisplayFormat.Bytes((long)room));
        }

        return null;
    }

    /// <summary>
    ///     Pool whose planned min_size exceeds the copies it has today: applied at once, Ceph stops its reads and writes until the copies exist.
    ///     Reason for the refusal, null if none.
    /// </summary>
    public static string? MinAboveCopies(IEnumerable<CephPoolSpread> planned, IReadOnlyList<CephPoolDto> pools)
    {
        ArgumentNullException.ThrowIfNull(planned);
        ArgumentNullException.ThrowIfNull(pools);
        return planned.Select(p => (Plan: p, Now: pools.FirstOrDefault(x => x.Name == p.Pool))).FirstOrDefault(p => p.Now is { Size: > 0 } now && p.Plan.MinSize > now.Size) is { Now: { } found } bad
            ? MinAboveCopies(found, bad.Plan.MinSize)
            : null;
    }

    /// <summary>The same refusal for one pool.</summary>
    public static string MinAboveCopies(CephPoolDto pool, int minSize)
    {
        ArgumentNullException.ThrowIfNull(pool);
        return string.Format(CultureInfo.CurrentCulture, Messages.CephPoolEdit_MinAboveCopies, pool.Name, pool.Size, minSize);
    }

    [GeneratedRegex(@"\bmon\.([A-Za-z0-9_-]+)", RegexOptions.CultureInvariant)]
    private static partial Regex MonNameRegex();

    [GeneratedRegex(@"\bosd\.(\d+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex OsdNameRegex();

    /// <summary>Identifiers of the OSDs mentioned in a Ceph text ("osd.3 observed slow operation…"), in order, no duplicates.</summary>
    public static IReadOnlyList<int> OsdIdsIn(string? text) => string.IsNullOrEmpty(text)
        ? []
        : OsdNameRegex().Matches(text).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Distinct().ToList();

    /// <summary>
    ///     OSD to handle first among those stopped or out: stopped before out, then the lowest number. A destroyed OSD is only targeted
    ///     if there is no other.
    /// </summary>
    public static CephOsdDto? FirstStopped(IEnumerable<CephOsdDto> osds) => osds
        .Where(o => o.Status is "down" or "destroyed" || !o.In)
        .OrderBy(o => o.Status == "destroyed" ? 2 : o.Up ? 1 : 0)
        .ThenBy(o => o.Id)
        .FirstOrDefault();

    /// <summary>
    ///     Action for an OSD that is stopped or out (<paramref name="failure" />: its cause read through the SSH key, null without a reading):
    ///     running but out → put back in; disk missing → take out; fixable cause → start again; cause not read → restart; destroyed or key
    ///     refused → nothing.
    /// </summary>
    public static CephOsdGesture ChooseStopped(CephOsdDto osd, CephFailureDto? failure)
    {
        ArgumentNullException.ThrowIfNull(osd);
        if (osd.Status == "destroyed")
            return CephOsdGesture.None;
        if (osd.Up)
            return osd.In ? CephOsdGesture.None : CephOsdGesture.BackIn;
        if (failure is not { Diagnosed: true })
            return CephOsdGesture.Restart;
        return failure.Cause switch
        {
            CephFailureCause.DiskMissing => CephOsdGesture.TakeOut,
            CephFailureCause.KeyRefused => CephOsdGesture.None,
            _ when failure.CanFix => CephOsdGesture.Unblock,
            _ => CephOsdGesture.Restart
        };
    }

    /// <summary>
    ///     Slow OSD to handle: the first one mentioned by the Ceph alert (<paramref name="cited" />) that exists, otherwise the slowest one whose
    ///     latency reaches <paramref name="slowMs" />.
    /// </summary>
    public static CephOsdDto? SlowTarget(IReadOnlyList<CephOsdDto> osds, IReadOnlyList<int> cited, double slowMs)
    {
        ArgumentNullException.ThrowIfNull(osds);
        ArgumentNullException.ThrowIfNull(cited);
        foreach (var id in cited)
        {
            if (osds.FirstOrDefault(o => o.Id == id) is { } osd)
                return osd;
        }

        return osds.Where(o => Latency(o) >= slowMs && slowMs > 0).OrderByDescending(Latency).FirstOrDefault();
    }

    /// <summary>
    ///     Still slow after a restart done by Health within the window: move on to "Take the OSD out" instead of restarting again.
    ///     Worn disk (SMART failed or wear below the threshold): "Take the OSD out" right away, a restart would change nothing.
    /// </summary>
    public static CephOsdGesture ChooseSlow(DateTimeOffset? restartedAt, DateTimeOffset now, TimeSpan window, bool diskWorn = false) =>
        diskWorn || restartedAt is { } at && now - at <= window ? CephOsdGesture.TakeOut : CephOsdGesture.Restart;

    /// <summary>
    ///     Redundancy invariant before taking an OSD out: the OSDs already stopped or out (except the target) plus the target must not leave any
    ///     pool with fewer copies than its min_size (size − lost ≥ min_size). Reason for the refusal (pool, copies), null if taking it out is
    ///     allowed.
    /// </summary>
    public static string? OutRefusal(IReadOnlyList<CephPoolDto> pools, IEnumerable<CephOsdDto> osds, int targetId) =>
        OutShortfall(pools, osds, targetId) is var (pool, lost)
            ? string.Format(CultureInfo.CurrentCulture, Messages.CephFix_OutRefused, pool.Name, pool.Size, pool.MinSize, lost)
            : null;

    /// <summary>
    ///     Core of <see cref="OutRefusal" />, shared with "Take out" on the Ceph page: first pool that would no longer have enough copies, with the
    ///     number of OSDs out of service, target included; null if taking it out is allowed.
    /// </summary>
    public static (CephPoolDto Pool, int Lost)? OutShortfall(IReadOnlyList<CephPoolDto> pools, IEnumerable<CephOsdDto> osds, int targetId)
    {
        ArgumentNullException.ThrowIfNull(pools);
        ArgumentNullException.ThrowIfNull(osds);
        var lost = osds.Where(o => o.Id != targetId && (!o.Up || !o.In)).Select(o => o.Id).Distinct().Count() + 1;
        var pool = pools.Where(p => p.Size > 0).FirstOrDefault(p => p.Size - lost < Math.Max(1, p.MinSize));
        return pool is null ? null : (pool, lost);
    }

    /// <summary>"Spread the pools across sites": one pool at a time, the next one when Ceph is clean (default).</summary>
    public const string SpreadOneByOne = "un-par-un";

    /// <summary>"Spread the pools across sites": all the pools at once.</summary>
    public const string SpreadAll = "tous";

    /// <summary>
    ///     Rule that already spreads across sites, with the same disk class as the pool (that of another pool with the same number of copies: a
    ///     rule proven with n copies may place fewer in a single site, or be unable to place more), null if there is none:
    ///     it is then created through "Ceph sites".
    /// </summary>
    public static string? SpreadRule(IReadOnlyList<CephPoolDto> pools, string pool)
    {
        ArgumentNullException.ThrowIfNull(pools);
        var target = pools.FirstOrDefault(p => p.Name == pool);
        return target is null
            ? null
            : pools.FirstOrDefault(p => p.SpreadsSites == true && p.CrushRule is not null && p.Name != pool && p.Size == target.Size
                                        && string.Equals(p.DeviceClass, target.DeviceClass, StringComparison.Ordinal))?.CrushRule;
    }

    private static double Latency(CephOsdDto o) => CephPageRules.Latency(o);
}
