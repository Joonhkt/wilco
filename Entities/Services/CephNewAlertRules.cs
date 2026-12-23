using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "Ceph healthy" step of a maintenance (pure core, tested): Ceph is clean (all OSDs in service, all PGs
///     active+clean) but a NEW alert remains, missing from the starting baseline (except flags), for example MON_DISK_LOW that appeared during
///     the maintenance. Waiting for the timeout changes nothing: the maintenance asks the question at once, with the alert named and explained.
/// </summary>
public static partial class CephNewAlertRules
{
    /// <summary>Identifiers of the choices of the question.</summary>
    public const string Continue = "continue";

    public const string Wait = "wait";
    public const string Stop = "stop";

    private const string FlagsCheck = "OSDMAP_FLAGS";

    /// <summary>
    ///     The new alerts when Ceph is otherwise clean (OSDs all in service, PGs all clean); empty if Ceph is not clean
    ///     yet (the wait continues) or if no new alert remains. A muted alert, a flag or an alert from the starting
    ///     baseline do not count.
    /// </summary>
    public static IReadOnlyList<CephCheckDto> OnlyNewAlertsRemain(IReadOnlyList<CephCheckDto> checks, CephPgSummaryDto pgs, CephOsdCountsDto osds,
        IReadOnlySet<string> baseline)
    {
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(pgs);
        ArgumentNullException.ThrowIfNull(osds);
        ArgumentNullException.ThrowIfNull(baseline);
        if (osds.Up < osds.Total || (pgs.Total > 0 && pgs.Clean < pgs.Total))
            return [];
        return [.. checks.Where(c => !c.Muted && c.Code != FlagsCheck && !baseline.Contains(c.Code)).DistinctBy(c => c.Code, StringComparer.Ordinal)];
    }

    /// <summary>An alert in the person's language: MON_DISK_LOW gives the node (read from its detail) and what is left free; the others, their common name.</summary>
    public static string Explain(CephCheckDto check)
    {
        ArgumentNullException.ThrowIfNull(check);
        var culture = CultureInfo.CurrentCulture;
        if (check.Code == "MON_DISK_LOW")
        {
            if (MonDiskLowMonitors(check) is [var first, ..])
                return first.FreePercent is { } free
                    ? string.Format(culture, Messages.Maintenance_CephNew_MonDiskLowFree, first.Monitor, free)
                    : string.Format(culture, Messages.Maintenance_CephNew_MonDiskLow, first.Monitor);
            return Messages.Maintenance_CephNew_MonDiskLowUnknown;
        }

        return Text.T(CephWords.Check(check.Code));
    }

    /// <summary>
    ///     Monitors mentioned by MON_DISK_LOW and their free space (%): all those in the detail ("mon.pve2 has 28% avail"), otherwise those in the
    ///     summary ("mon pve2 is low on available space", space unknown); no duplicates, in Ceph's order. Other alert or nothing readable: empty.
    /// </summary>
    public static IReadOnlyList<(string Monitor, int? FreePercent)> MonDiskLowMonitors(CephCheckDto check)
    {
        ArgumentNullException.ThrowIfNull(check);
        if (check.Code != "MON_DISK_LOW")
            return [];
        var details = check.Details.Select(d => DiskRegex().Match(d)).Where(m => m.Success)
            .Select(m => (Monitor: m.Groups["node"].Value, FreePercent: int.TryParse(m.Groups["free"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var free) ? free : (int?)null))
            .DistinctBy(m => m.Monitor, StringComparer.Ordinal).ToList();
        if (details.Count > 0)
            return details;
        // "mons pve2,pve3 are low on available space": several monitors in the Ceph summary.
        var summary = SummaryRegex().Match(check.Message);
        return summary.Success
            ? [.. summary.Groups["node"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).Select(m => (m, (int?)null))]
            : [];
    }

    /// <summary>"MON_DISK_LOW: monitor disk almost full on pve2 (28% free)", one per alert, separated by a semicolon.</summary>
    public static string Describe(IEnumerable<CephCheckDto> alerts) =>
        string.Join(Words.Semicolon, alerts.Select(a => $"{a.Code} : {Explain(a)}"));

    /// <summary>Question asked when only new alerts remain.</summary>
    public static string Instruction(IEnumerable<CephCheckDto> alerts) =>
        string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_CephNew_Instruction, Describe(alerts));

    /// <summary>"Continue anyway", "Wait", "Stop the maintenance".</summary>
    public static IReadOnlyList<JobManualChoiceDto> Choices() =>
    [
        new(Continue, Messages.Maintenance_CephNew_Continue, "bi-exclamation-triangle"),
        new(Wait, Messages.Maintenance_CephNew_Wait, "bi-hourglass-split"),
        new(Stop, Messages.Maintenance_CephAsk_Stop, "bi-stop-circle", Danger: true)
    ];

    /// <summary>"mon.pve2 has 28% avail" (Ceph detail).</summary>
    [GeneratedRegex(@"\bmon\.(?<node>\S+) has (?<free>\d+)% avail", RegexOptions.IgnoreCase)]
    private static partial Regex DiskRegex();

    /// <summary>"mon pve2 is low on available space" (Ceph summary).</summary>
    [GeneratedRegex(@"\bmon(?:s|\.)? (?<node>\S+) (?:is|are) low", RegexOptions.IgnoreCase)]
    private static partial Regex SummaryRegex();
}
