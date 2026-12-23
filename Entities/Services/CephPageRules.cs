using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Arc of an SVG ring drawn with a dashed stroke (<c>stroke-dasharray</c> "length rest", <c>stroke-dashoffset</c>), the ring
///     rotated by -90° to start at twelve o'clock.
/// </summary>
public sealed record RingArc(double Length, double Rest, double Offset)
{
    /// <summary>Value of <c>stroke-dasharray</c>.</summary>
    public string DashArray => string.Create(CultureInfo.InvariantCulture, $"{Length:0.##} {Rest:0.##}");

    /// <summary>Value of <c>stroke-dashoffset</c>.</summary>
    public string DashOffset => string.Create(CultureInfo.InvariantCulture, $"{Offset:0.##}");
}

/// <summary>Type of a Ceph alert, for its icon and its action on the Ceph page.</summary>
public enum CephAlertKind
{
    Other,

    /// <summary>OSDMAP_FLAGS: flags set (noout…), with the command to clear them.</summary>
    Flags,

    /// <summary>POOL_TOO_FEW_PGS, POOL_TOO_MANY_PGS…: link to the PG calculation in Reports.</summary>
    PoolPgs
}

/// <summary>Action on an OSD, opened by an icon on its row (Ceph page) in its dialog (CephOsdActionDialog).</summary>
public enum CephOsdAction
{
    Recreate,
    Restart,
    Stop,
    Start,
    Remove,
    Out,
    In
}

/// <summary>Ceph page: rings, slow OSDs, host behind on version, alerts, reading to refresh (pure core, tested).</summary>
public static partial class CephPageRules
{
    /// <summary>
    ///     Icons of an OSD row, in order (reversible first, destructive set apart): Restart, Stop if the OSD is running or Start if it is
    ///     stopped, Take out if it is in the cluster or Put back in if it is out, then Recreate and Remove (disk wiped).
    /// </summary>
    public static IReadOnlyList<CephOsdAction> OsdRowActions(CephOsdDto osd) =>
        [CephOsdAction.Restart, osd.Up ? CephOsdAction.Stop : CephOsdAction.Start, osd.In ? CephOsdAction.Out : CephOsdAction.In, CephOsdAction.Recreate, CephOsdAction.Remove];

    /// <summary>
    ///     Choice kept after a re-read: <paramref name="current" /> if it is still offered, otherwise <paramref name="fallback" /> (tab gone,
    ///     flag already set).
    /// </summary>
    public static string KeptChoice(string current, IEnumerable<string> available, string fallback) =>
        available.Contains(current, StringComparer.Ordinal) ? current : fallback;

    /// <summary>"Recreate" and "Remove" wipe the disk: the only destructive actions of an OSD row, set apart from the others and in red.</summary>
    public static bool IsDestructive(CephOsdAction action) => action is CephOsdAction.Recreate or CephOsdAction.Remove;

    /// <summary>
    ///     "/ceph" address (without this, "No datacenter has Ceph" while the entry node restarts): datacenters
    ///     that have Ceph (read, or seen at the last successful reading), and those whose presence could never be read, pending; a read
    ///     error never becomes "no Ceph".
    /// </summary>
    public static (IReadOnlyList<CephDatacenterDto> WithCeph, IReadOnlyList<CephDatacenterDto> Pending) Home(IEnumerable<CephDatacenterDto> datacenters)
    {
        var all = datacenters.ToList();
        return (all.Where(d => d.Installed || (d.Error is not null && d.KnownInstalled)).ToList(),
            all.Where(d => !d.Installed && d.Error is not null && !d.KnownInstalled).ToList());
    }

    /// <summary>
    ///     Last reading served on opening is older than <paramref name="maxAgeSeconds" /> (setting "Node page: Ceph refresh"): the page
    ///     shows it and re-reads Ceph in the background. A reading dated in the future (clocks out of sync) is not refreshed.
    /// </summary>
    public static bool IsStale(DateTimeOffset checkedAt, DateTimeOffset now, long maxAgeSeconds) =>
        now - checkedAt > TimeSpan.FromSeconds(Math.Max(0, maxAgeSeconds));

    /// <summary>
    ///     Opening the Ceph page (without this, after stopping an OSD, it still said 9/9 for more than 20 s, the last
    ///     reading being less than 60 s old): the last reading is shown at once, then refreshed in the background as soon as it is older than
    ///     the minimum of the setting "Node page: Ceph re-read", once per opening, never on every render.
    /// </summary>
    public static bool RereadsOnOpen(DateTimeOffset checkedAt, DateTimeOffset now) =>
        IsStale(checkedAt, now, (long)(Settings.FicheDatacenterSettings.CephStaleSeconds.Min ?? 5));

    /// <summary>
    ///     <paramref name="count" /> equal arcs on a ring of circumference <paramref name="circumference" />, separated by a gap of
    ///     <paramref name="gap" /> (a single arc: the whole ring, no gap); none for zero.
    /// </summary>
    public static IReadOnlyList<RingArc> Segments(int count, double circumference, double gap)
    {
        if (count <= 0 || circumference <= 0)
            return [];
        if (count == 1)
            return [new RingArc(circumference, 0, 0)];
        var step = circumference / count;
        var length = Math.Max(step - gap, step / 2);
        return Enumerable.Range(0, count).Select(i => new RingArc(length, circumference - length, -(i * step + (step - length) / 2))).ToList();
    }

    /// <summary>
    ///     Arc from <paramref name="from" /> to <paramref name="to" /> (fractions 0 to 1 of the turn, from twelve o'clock); empty if the portion is
    ///     zero. A gap of <paramref name="gap" /> is removed at each end when the arc is not a full turn.
    /// </summary>
    public static RingArc? Arc(double from, double to, double circumference, double gap)
    {
        var start = Math.Clamp(from, 0, 1);
        var end = Math.Clamp(to, 0, 1);
        if (end <= start || circumference <= 0)
            return null;
        if (start == 0 && end >= 1)
            return new RingArc(circumference, 0, 0);
        var length = Math.Max((end - start) * circumference - gap, Math.Min(gap, (end - start) * circumference));
        return new RingArc(length, circumference - length, -(start * circumference + ((end - start) * circumference - length) / 2));
    }

    /// <summary>
    ///     An OSD is slow when its stable latency (<see cref="Latency" />) reaches the threshold (setting "Latency of a slow OSD"): same reading
    ///     for Health, the Ceph page and the "Restart the OSD" action.
    /// </summary>
    public static bool IsSlow(CephOsdDto osd, double thresholdMs)
    {
        ArgumentNullException.ThrowIfNull(osd);
        return thresholdMs > 0 && Latency(osd) >= thresholdMs;
    }

    /// <summary>Latency read right now (the higher of apply and commit); null if Ceph does not give it.</summary>
    public static double? ReadLatency(CephOsdDto osd)
    {
        ArgumentNullException.ThrowIfNull(osd);
        return osd.ApplyLatencyMs is null && osd.CommitLatencyMs is null ? null : Math.Max(osd.ApplyLatencyMs ?? 0, osd.CommitLatencyMs ?? 0);
    }

    /// <summary>
    ///     Latency compared with the threshold: the stable one (median of the readings) if known, otherwise the one read right now, 0 without a
    ///     value or for a stopped OSD (Ceph keeps its last measurement: it no longer says anything about the disk).
    /// </summary>
    public static double Latency(CephOsdDto osd)
    {
        ArgumentNullException.ThrowIfNull(osd);
        return IsDown(osd) ? 0 : osd.SteadyLatencyMs ?? ReadLatency(osd) ?? 0;
    }

    /// <summary>Stopped OSD ("down"): its latency measurements date from before the stop.</summary>
    private static bool IsDown(CephOsdDto osd) => osd.Status == "down";

    /// <summary>
    ///     Stable latency of an OSD: median of the current reading and the recent ones (an isolated spike no longer makes an OSD slow, a slow
    ///     disk is slow at every reading); null without any value.
    /// </summary>
    public static double? SteadyLatency(double? current, IEnumerable<double>? recent)
    {
        var all = (recent ?? []).ToList();
        if (current is { } now)
            all.Add(now);
        if (all.Count == 0)
            return null;
        all.Sort();
        var mid = all.Count / 2;
        return all.Count % 2 == 1 ? all[mid] : (all[mid - 1] + all[mid]) / 2;
    }

    /// <summary>
    ///     Slow OSDs of all hosts, by OSD number (order stable from one reading to the next: latencies move, two readings can be compared):
    ///     latency at the threshold, and those Ceph names in its slow operation alerts
    ///     (<see cref="IsSlowCheck" />, "osd.3 …"); a single figure for the translated alert and the OSD card.
    /// </summary>
    public static IReadOnlyList<CephOsdDto> SlowOsds(IEnumerable<CephOsdHostDto> hosts, double thresholdMs, IEnumerable<CephCheckDto>? checks = null)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        var named = (checks ?? []).Where(c => IsSlowCheck(c.Code)).SelectMany(c => c.Details.Prepend(c.Message))
            .SelectMany(line => OsdName().Matches(line).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))).ToHashSet();
        return hosts.SelectMany(h => h.Osds).Where(o => IsSlow(o, thresholdMs) || named.Contains(o.Id))
            .OrderBy(o => o.Id).ToList();
    }

    /// <summary>
    ///     Slow OSDs by name, in OSD number order (<see cref="SlowOsds" />): "osd.4 slow (pve-demo2, 182 ms)", "osd.7 slow (pve-demo3)"
    ///     without a latency above the threshold (slow for Ceph, SLOW_OPS, but low latency when read); at most <paramref name="max" />, then "+N".
    /// </summary>
    public static IReadOnlyList<string> SlowOsdLabels(IEnumerable<CephOsdHostDto> hosts, double thresholdMs, IEnumerable<CephCheckDto>? checks = null,
        int max = 5)
    {
        var list = hosts.ToList();
        var slow = SlowOsds(list, thresholdMs, checks);
        var labels = slow.Take(Math.Max(1, max)).Select(osd =>
        {
            var host = osd.Host ?? list.FirstOrDefault(h => h.Osds.Any(o => o.Id == osd.Id))?.Name;
            var latency = Latency(osd);
            var where = string.Join(", ", new[] { host, latency >= thresholdMs && latency > 0 ? $"{latency.ToString("0", CultureInfo.CurrentCulture)} ms" : null }.OfType<string>());
            return string.Format(CultureInfo.CurrentCulture, where.Length > 0 ? Messages.Ceph_SlowOsd_At : Messages.Ceph_SlowOsd, osd.Name, where);
        }).ToList();
        if (slow.Count > labels.Count)
            labels.Add($"+{(slow.Count - labels.Count).ToString(CultureInfo.CurrentCulture)}");
        return labels;
    }

    /// <summary>
    ///     After an action on an OSD: keep re-reading Ceph (PGs come back after the job ends) as long as it is not healthy and the
    ///     duration "Ceph page: re-read duration after an action" has not elapsed.
    /// </summary>
    public static bool KeepRereading(CephLevel level, DateTimeOffset since, DateTimeOffset now, long maxMinutes) =>
        level != CephLevel.Ok && now - since < TimeSpan.FromMinutes(Math.Max(1, maxMinutes));

    /// <summary>
    ///     Latency of an OSD, apply / commit ("12 / 15 ms", "—" if Ceph does not give it or if the OSD is stopped), followed by the median of the
    ///     readings when it differs ("23 / 23 ms (median 55 ms)"): same text on the Ceph page, the node page and Health.
    /// </summary>
    public static string LatencyText(CephOsdDto osd)
    {
        ArgumentNullException.ThrowIfNull(osd);
        if (IsDown(osd) || (osd.ApplyLatencyMs is null && osd.CommitLatencyMs is null))
            return "—";
        var read = string.Create(CultureInfo.CurrentCulture, $"{osd.ApplyLatencyMs ?? 0:0.#} / {osd.CommitLatencyMs ?? 0:0.#} ms");
        // Median of the readings shown when it differs from the current one: it is what makes an OSD slow (same figure as Health).
        return osd.SteadyLatencyMs is { } steady && Math.Round(steady) != Math.Round(ReadLatency(osd) ?? 0)
            ? string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Latency_Steady, read, steady.ToString("0", CultureInfo.CurrentCulture))
            : read;
    }

    /// <summary>Slow operation alert on OSDs (BLUESTORE_SLOW_OP_ALERT, SLOW_OPS): its figure is that of the OSD card.</summary>
    public static bool IsSlowCheck(string? code) => code is "BLUESTORE_SLOW_OP_ALERT" or "SLOW_OPS";

    /// <summary>
    ///     Figure of an alert on the Ceph page: for a slow OSD alert, that of the OSD card (if there are any); for flags, the number
    ///     of flags set (Ceph's counter is not that number); otherwise Ceph's own.
    /// </summary>
    public static int AlertCount(CephCheckDto check, int slowOsds, int flags = 0) =>
        IsSlowCheck(check?.Code) && slowOsds > 0 ? slowOsds
        : check?.Code == "OSDMAP_FLAGS" && flags > 0 ? flags
        : AlertCount(check!);

    [GeneratedRegex(@"\bosd\.(\d{1,5})\b", RegexOptions.CultureInvariant)]
    private static partial Regex OsdName();

    /// <summary>Most recent version among those of the hosts ("19.2.3" before "19.2.2", numeric), null if there is none.</summary>
    public static string? NewestVersion(IReadOnlyList<string> versions)
    {
        ArgumentNullException.ThrowIfNull(versions);
        return versions.OrderByDescending(VersionKey, Comparer<IReadOnlyList<int>>.Create(CompareKeys)).ThenByDescending(v => v, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    /// <summary>
    ///     Host versions to display (Ceph and PG report, Ceph page header): all of them, from oldest to most recent
    ///     ("19.2.2 / 19.2.3" during an update), null if there are none.
    /// </summary>
    public static string? VersionsText(IReadOnlyList<string> versions)
    {
        ArgumentNullException.ThrowIfNull(versions);
        return versions.Count == 0
            ? null
            : string.Join(" / ", versions.Distinct(StringComparer.Ordinal).OrderBy(VersionKey, Comparer<IReadOnlyList<int>>.Create(CompareKeys))
                .ThenBy(v => v, StringComparer.Ordinal));
    }

    /// <summary>Alert type, from its code.</summary>
    public static CephAlertKind AlertKind(string code) => code switch
    {
        "OSDMAP_FLAGS" => CephAlertKind.Flags,
        "POOL_TOO_FEW_PGS" or "POOL_TOO_MANY_PGS" or "TOO_FEW_PGS" or "TOO_MANY_PGS" => CephAlertKind.PoolPgs,
        _ => CephAlertKind.Other
    };

    /// <summary>The figure of an alert card: the affected items when Ceph counts them, otherwise 1.</summary>
    public static int AlertCount(CephCheckDto check)
    {
        ArgumentNullException.ThrowIfNull(check);
        return check.Count is > 0 and var count ? count : 1;
    }

    /// <summary>
    ///     Mixed versions across hosts: the most recent one, the hosts behind (and their version) and those that have it;
    ///     null when all hosts read have the same one. Version of a host: its own, otherwise the most recent among its OSDs.
    /// </summary>
    public static CephMixedVersions? Mixed(IEnumerable<CephOsdHostDto> hosts)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        var read = hosts.Select(h => (h.Name, Version: h.Version ?? NewestVersion([.. h.Osds.Select(o => o.Version).OfType<string>()])))
            .Where(h => !string.IsNullOrWhiteSpace(h.Version)).Select(h => (h.Name, Version: h.Version!)).ToList();
        if (read.Select(h => h.Version).Distinct(StringComparer.Ordinal).Count() < 2)
            return null;
        var newest = NewestVersion([.. read.Select(h => h.Version)])!;
        return new CephMixedVersions(newest,
            [.. read.Where(h => h.Version != newest).OrderBy(h => h.Name, StringComparer.Ordinal).Select(h => new CephHostVersion(h.Name, h.Version))],
            [.. read.Where(h => h.Version == newest).Select(h => h.Name).Order(StringComparer.Ordinal)]);
    }

    private static IReadOnlyList<int> VersionKey(string version) =>
        version.Split('.', '-').Select(part => int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : -1).ToList();

    private static int CompareKeys(IReadOnlyList<int>? left, IReadOnlyList<int>? right)
    {
        left ??= [];
        right ??= [];
        for (var i = 0; i < Math.Max(left.Count, right.Count); i++)
        {
            var compared = (i < left.Count ? left[i] : -1).CompareTo(i < right.Count ? right[i] : -1);
            if (compared != 0)
                return compared;
        }

        return 0;
    }
}

/// <summary>A host and its Ceph version.</summary>
public sealed record CephHostVersion(string Host, string Version);

/// <summary>Mixed Ceph versions: the most recent one, the hosts behind, those that already have it.</summary>
public sealed record CephMixedVersions(string Newest, IReadOnlyList<CephHostVersion> Behind, IReadOnlyList<string> UpToDate);
