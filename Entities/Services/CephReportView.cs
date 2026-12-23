using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Ceph and PG report (pure core, tested): pg_num value that "Apply" writes (the recommendation, or the first step of a large
///     increase on a pool that has data), and what makes a cluster "needs attention".
/// </summary>
public static partial class CephReportView
{
    /// <summary>
    ///     pg_num to write in one click; null if the pool is fine, if Ceph's autoscaler already adjusts it ("on"), or without a recommendation. A
    ///     large increase on a pool that contains data goes in steps: only the first one is offered.
    /// </summary>
    public static int? PgTarget(CephPoolDto pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        if (pool.Advice is not (CephPgAdvice.Increase or CephPgAdvice.StrongIncrease or CephPgAdvice.Decrease) || pool.Autoscale == "on" || pool.RecommendedPg <= 0)
            return null;
        var stepwise = pool.Advice == CephPgAdvice.StrongIncrease && pool.BackfillBytes > 0 && pool.PgSteps.Count > 0;
        var target = stepwise ? pool.PgSteps[0] : pool.RecommendedPg;
        return target == pool.PgNum ? null : target;
    }

    /// <summary>
    ///     Reasons to refuse "Apply" (changing pg_num moves data): Ceph unreadable (its error), in error, PGs not healthy, OSDs
    ///     down, flags that suspend recovery. Empty: possible (without Ceph, no pool: the caller says "not found").
    /// </summary>
    public static IReadOnlyList<string> ApplyRefusals(CephOverviewDto overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        if (overview.Available)
            return CephSiteRules.HealthReasons(overview);
        return overview.Error is { } error ? [error] : [];
    }

    /// <summary>Pools whose number of PGs can be adjusted in one click.</summary>
    public static int PoolsToAdjust(CephReportDto report) => report.Pools.Count(p => PgTarget(p) is not null);

    /// <summary>Raw space used (0 to 1), null if it was not read.</summary>
    public static double? Used(CephReportDto report) => report.Capacity is { Total: > 0 } capacity ? capacity.UsedRatio : null;

    /// <summary>
    ///     Needs attention: Ceph unreadable, health other than HEALTH_OK, OSD stopped or out, space above the warning threshold, or pool to
    ///     adjust ("Only items to handle" filter, section sorting).
    /// </summary>
    public static bool ToTreat(CephReportDto report, CephCapacityThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(thresholds);
        if (!report.Available)
            return report.Error is not null;
        return report.Health != CephHealth.Ok || report.OsdsInFault.Count > 0 || Used(report) >= thresholds.Warning || PoolsToAdjust(report) > 0;
    }

    /// <summary>
    ///     Ceph's "CODE : message" alert in short French ("Flags set: noout", "1 pool with too few PGs"); an unknown code
    ///     is left as is (the original text goes in a tooltip).
    /// </summary>
    public static string CheckLabel(string check)
    {
        ArgumentNullException.ThrowIfNull(check);
        var cut = check.IndexOf(" : ", StringComparison.Ordinal);
        var (code, message) = cut > 0 ? (check[..cut].Trim(), check[(cut + 3)..].Trim()) : (check.Trim(), "");
        var count = LeadingNumber().Match(message) is { Success: true } m ? m.Groups[1].Value : "1";
        return code switch
        {
            "OSDMAP_FLAGS" => F(Messages.Ceph_Check_Flags, FlagsPart().Match(message) is { Success: true } f ? f.Groups[1].Value.Replace(",", ", ", StringComparison.Ordinal) : message),
            // The number comes first: "Pools with too few PGs: 1" was cut off before the number in Health.
            "POOL_TOO_FEW_PGS" or "TOO_FEW_PGS" => count == "1" ? Messages.Ceph_Check_TooFewPgs_One : F(Messages.Ceph_Check_TooFewPgs, count),
            "POOL_TOO_MANY_PGS" or "TOO_MANY_PGS" => count == "1" ? Messages.Ceph_Check_TooManyPgs_One : F(Messages.Ceph_Check_TooManyPgs, count),
            "OSD_DOWN" => F(Messages.Ceph_Check_OsdDown, count),
            "OSD_HOST_DOWN" => F(Messages.Ceph_Check_HostDown, count),
            "MON_DOWN" => F(Messages.Ceph_Check_MonDown, count),
            "PG_DEGRADED" => Messages.Ceph_Check_Degraded,
            "PG_AVAILABILITY" => Messages.Ceph_Check_Inactive,
            "OBJECT_MISPLACED" => Messages.Ceph_Check_Misplaced,
            "OBJECT_UNFOUND" => Messages.Ceph_Check_Unfound,
            "RECENT_CRASH" => Messages.Ceph_Check_Crash,
            // Other codes: short label of the Ceph page ("Slow disk (5)"), the raw code if it is unknown.
            _ when CephWords.Check(code) is var label && label != code => message.Length > 0 && LeadingNumber().IsMatch(message) ? $"{Text.T(label)} ({count})" : Text.T(label),
            _ => check
        };
    }

    [GeneratedRegex(@"^(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingNumber();

    [GeneratedRegex(@"^([\w,-]+) flag\(s\) set", RegexOptions.CultureInvariant)]
    private static partial Regex FlagsPart();
}
