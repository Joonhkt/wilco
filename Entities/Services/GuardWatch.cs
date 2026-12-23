using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Severity of the cluster state as seen by the guard of a maintenance (quorum and Ceph just before the update or reboot of a node).
///     Two measurements are compared in the <b>lexicographic order</b> of their components, from the most serious to the least: the first
///     one that differs decides. An unfound object therefore weighs more than any number of degraded objects, a down OSD more than an OSD
///     merely out, and a move to HEALTH_ERR more than everything, except quorum.
/// </summary>
/// <param name="QuorumLost">Quorum would not hold without the node (another node is down).</param>
/// <param name="Health">Ceph health: 0 HEALTH_OK, 1 HEALTH_WARN (or unknown), 2 HEALTH_ERR.</param>
/// <param name="UnfoundObjects">Unfound objects (no up-to-date copy reachable: their writes are blocked).</param>
/// <param name="InactivePgs">Inactive PGs (neither read nor write).</param>
/// <param name="OsdsDown">OSDs down.</param>
/// <param name="OsdsOut">OSDs out of the cluster (their data is copied elsewhere).</param>
/// <param name="UncleanPgs">PGs not "active+clean".</param>
/// <param name="DegradedObjects">Degraded objects (they are missing a copy).</param>
/// <param name="MisplacedObjects">Misplaced objects (all their copies exist, Ceph is moving them).</param>
public sealed record ClusterSeverity(
    bool QuorumLost,
    int Health,
    long UnfoundObjects,
    int InactivePgs,
    int OsdsDown,
    int OsdsOut,
    int UncleanPgs,
    long DegradedObjects,
    long MisplacedObjects) : IComparable<ClusterSeverity>
{
    /// <summary>Components in comparison order, with their label and displayed value.</summary>
    internal IReadOnlyList<(string Label, long Value, string Shown)> Parts =>
    [
        (Messages.GuardWatch_Part_Quorum, QuorumLost ? 1 : 0, QuorumLost ? Messages.GuardWatch_QuorumAtRisk : Messages.GuardWatch_QuorumKept),
        (Messages.GuardWatch_Part_Health, Health, GuardWatch.HealthName(Health)),
        (Messages.GuardWatch_Part_Unfound, UnfoundObjects, GuardWatch.Number(UnfoundObjects)),
        (Messages.GuardWatch_Part_Inactive, InactivePgs, GuardWatch.Number(InactivePgs)),
        (Messages.GuardWatch_Part_OsdDown, OsdsDown, GuardWatch.Number(OsdsDown)),
        (Messages.GuardWatch_Part_OsdOut, OsdsOut, GuardWatch.Number(OsdsOut)),
        (Messages.GuardWatch_Part_Unclean, UncleanPgs, GuardWatch.Number(UncleanPgs)),
        (Messages.GuardWatch_Part_Degraded, DegradedObjects, GuardWatch.Number(DegradedObjects)),
        (Messages.GuardWatch_Part_Misplaced, MisplacedObjects, GuardWatch.Number(MisplacedObjects))
    ];

    public int CompareTo(ClusterSeverity? other)
    {
        if (other is null)
            return 1;
        foreach (var (mine, theirs) in Parts.Zip(other.Parts))
        {
            var order = mine.Value.CompareTo(theirs.Value);
            if (order != 0)
                return order;
        }

        return 0;
    }

    public static bool operator <(ClusterSeverity left, ClusterSeverity right) => left.CompareTo(right) < 0;
    public static bool operator >(ClusterSeverity left, ClusterSeverity right) => left.CompareTo(right) > 0;
    public static bool operator <=(ClusterSeverity left, ClusterSeverity right) => left.CompareTo(right) <= 0;
    public static bool operator >=(ClusterSeverity left, ClusterSeverity right) => left.CompareTo(right) >= 0;
}

/// <summary>What the wait does after a check.</summary>
public enum GuardVerdict
{
    /// <summary>Conditions are good: the step succeeds, the maintenance continues.</summary>
    Passed,

    /// <summary>Not yet, with no reason to worry: check again at the next interval.</summary>
    Wait,

    /// <summary>Quorum would not hold: warn and ask, without waiting.</summary>
    AskQuorumLost,

    /// <summary>It got worse too many times: warn and ask.</summary>
    AskWorsened,

    /// <summary>Maximum wait exceeded without returning to normal: warn and ask.</summary>
    AskTimeout
}

/// <summary>What a check read: does the guard pass, and the measured severity (null: Ceph unreadable, nothing to compare).</summary>
public sealed record GuardReading(bool Passed, bool QuorumLost, ClusterSeverity? Severity);

/// <summary>State of the wait: last measurement, trend, worsenings observed (and what got worse), deadline.</summary>
public sealed record GuardWatchState
{
    public ClusterSeverity? Last { get; init; }
    public WatchTrend Trend { get; init; } = WatchTrend.First;
    public int Worsened { get; init; }

    /// <summary>One line per worsening: what got worse, with the figures ("OSDs down: 1 → 2").</summary>
    public IReadOnlyList<string> Worsenings { get; init; } = [];

    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset Deadline { get; init; }
}

/// <summary>
///     Wait of the quorum / Ceph guard of a maintenance (pure core, tested): when the guard fails, it checks again at regular intervals and
///     compares each measurement with the previous one (<see cref="ClusterSeverity" />, lexicographic order). Improving or stable: it keeps
///     waiting; good conditions: it succeeds; worsening: counted, and at the N-th one it warns and asks; same at the deadline, or
///     immediately if quorum would not hold. An unreadable Ceph reading counts neither for nor against (only the deadline applies).
/// </summary>
public static class GuardWatch
{
    /// <summary>Start of the wait; a maximum wait of zero asks the question at the first failed check.</summary>
    public static GuardWatchState Start(DateTimeOffset now, TimeSpan maxWait) =>
        new() { StartedAt = now, Deadline = now + (maxWait < TimeSpan.Zero ? TimeSpan.Zero : maxWait) };

    /// <summary>Severity read: quorum, health, OSDs (down, out), PGs (inactive, not clean), objects (degraded, misplaced, unfound).</summary>
    public static ClusterSeverity Measure(bool quorumLost, string? health, CephOsdCountsDto osds, CephPgSummaryDto pgs) => new(
        quorumLost,
        HealthLevel(health),
        Math.Max(0, pgs.UnfoundObjects),
        pgs.States.Where(s => !IsActive(s.State)).Sum(s => s.Count),
        osds.Down,
        osds.Out,
        Math.Max(0, pgs.Total - pgs.Clean),
        Math.Max(0, pgs.DegradedObjects),
        Math.Max(0, pgs.MisplacedObjects));

    /// <summary>Change of a measurement compared with the previous one (null: first measurement).</summary>
    public static WatchTrend Compare(ClusterSeverity? previous, ClusterSeverity current) => previous is null
        ? WatchTrend.First
        : current.CompareTo(previous) switch
        {
            > 0 => WatchTrend.Worse,
            < 0 => WatchTrend.Better,
            _ => WatchTrend.Stable
        };

    /// <summary>Components that increased, with the figures: "OSDs down: 1 → 2; degraded objects: 1 873 → 5 210".</summary>
    public static string Worsening(ClusterSeverity previous, ClusterSeverity current) =>
        string.Join(Words.Semicolon, previous.Parts.Zip(current.Parts).Where(p => p.Second.Value > p.First.Value)
            .Select(p => $"{p.First.Label} : {p.First.Shown} → {p.Second.Shown}"));

    /// <summary>One more check: new state of the wait, and what to do next.</summary>
    /// <param name="state">Current wait.</param>
    /// <param name="reading">What the check read.</param>
    /// <param name="now">Time of the check.</param>
    /// <param name="maxWorsened">Number of worsenings beyond which we warn and ask (at least 1).</param>
    public static (GuardWatchState State, GuardVerdict Verdict) Observe(GuardWatchState state, GuardReading reading, DateTimeOffset now, int maxWorsened)
    {
        if (reading.Passed)
            return (state with { Last = reading.Severity ?? state.Last }, GuardVerdict.Passed);

        var next = state;
        if (reading.Severity is { } current)
        {
            var trend = Compare(state.Last, current);
            next = state with { Last = current, Trend = trend };
            if (trend == WatchTrend.Worse)
                next = next with { Worsened = state.Worsened + 1, Worsenings = [.. state.Worsenings, Worsening(state.Last!, current)] };
        }

        if (reading.QuorumLost)
            return (next, GuardVerdict.AskQuorumLost);
        if (next.Worsened >= Math.Max(1, maxWorsened))
            return (next, GuardVerdict.AskWorsened);
        return (next, now >= next.Deadline ? GuardVerdict.AskTimeout : GuardVerdict.Wait);
    }

    /// <summary>Readable measurement: "HEALTH_WARN; OSDs: 1 down, 0 out; PGs: 0 inactive, 13 not active+clean; objects: …".</summary>
    public static string Describe(ClusterSeverity severity) =>
        (severity.QuorumLost ? Messages.GuardWatch_QuorumAtRisk + Words.Semicolon : "")
        + string.Format(CultureInfo.CurrentCulture, Messages.GuardWatch_Measure, HealthName(severity.Health), Number(severity.OsdsDown), Number(severity.OsdsOut),
            Number(severity.InactivePgs), Number(severity.UncleanPgs), Number(severity.DegradedObjects), Number(severity.MisplacedObjects),
            Number(severity.UnfoundObjects));

    /// <summary>Readable trend ("improving", "stable", "getting worse").</summary>
    public static string TrendLabel(WatchTrend trend) => trend switch
    {
        WatchTrend.Better => Messages.GuardWatch_Trend_Better,
        WatchTrend.Stable => Messages.GuardWatch_Trend_Stable,
        WatchTrend.Worse => Messages.GuardWatch_Trend_Worse,
        _ => Messages.GuardWatch_Trend_First
    };

    /// <summary>0 HEALTH_OK, 2 HEALTH_ERR, 1 otherwise (HEALTH_WARN, or unknown health: neither good nor the worst).</summary>
    public static int HealthLevel(string? health) => health switch
    {
        CephHealth.Ok => 0,
        CephHealth.Err => 2,
        _ => 1
    };

    internal static string HealthName(int level) => level switch
    {
        0 => CephHealth.Ok,
        2 => CephHealth.Err,
        _ => CephHealth.Warn
    };

    internal static string Number(long value) => value.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>A PG is active if "active" appears in its state ("active+undersized+degraded"); "undersized+degraded+peered" is not.</summary>
    private static bool IsActive(string state) => state.Split('+').Contains("active", StringComparer.Ordinal);
}
