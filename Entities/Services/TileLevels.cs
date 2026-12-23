using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Colors of the tiles (<c>StatCard</c>): fill of their bar and border of the tile. An occupancy (CPU, RAM, capacity) is
///     colored according to its thresholds; a measure where full = good (OSDs up, PGs active+clean, monitors in quorum) is green when complete and takes
///     the severity of its shortfall otherwise.
/// </summary>
public static class TileLevels
{
    /// <summary>Fill class of a severity (same convention as <see cref="DisplayFormat.UsageLevel" />): green without severity.</summary>
    public static string Fill(HealthSeverity? severity) => severity switch
    {
        HealthSeverity.Critical => "usage-critical",
        HealthSeverity.Warning => "usage-warning",
        _ => "usage-ok"
    };

    /// <summary>Border class of the tile for a severity (<c>px-stat-alert</c> red, <c>px-stat-warn</c> orange), none otherwise.</summary>
    public static string? Card(HealthSeverity? severity) => severity switch
    {
        HealthSeverity.Critical => "px-stat-alert",
        HealthSeverity.Warning => "px-stat-warn",
        _ => null
    };

    /// <summary>
    ///     Severity of a measure where full = good: none when complete (or with nothing to count), <paramref name="shortfall" /> if some are missing.
    /// </summary>
    public static HealthSeverity? Shortfall(long ok, long total, HealthSeverity shortfall) => ok >= total ? null : shortfall;

    /// <summary>OSD: critical as soon as an OSD is stopped (down) or out of the cluster (out).</summary>
    public static HealthSeverity? Osds(CephOsdCountsDto osds)
    {
        ArgumentNullException.ThrowIfNull(osds);
        return osds.Down > 0 || osds.Out > 0 ? HealthSeverity.Critical : null;
    }

    /// <summary>Non-muted Ceph alerts: critical under HEALTH_ERR, warning otherwise, no severity without an alert.</summary>
    public static HealthSeverity? CephAlerts(int alerts, string? health) =>
        alerts <= 0 ? null
        : health == CephHealth.Err ? HealthSeverity.Critical
        : HealthSeverity.Warning;
}
