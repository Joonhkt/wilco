using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Ceph "Clear past events" (pure core, number 32·92): after an intervention, Ceph keeps transient alerts (slow
///     disk, slow network, reads to retry) that no longer mean anything. Closed allowlist of these codes, muted non-sticky
///     (<c>ceph health mute CODE &lt;heures&gt;h</c>, never <c>--sticky</c>: Ceph lifts it by itself if the alert gets worse). Past crashes
///     are archived separately (<see cref="CephCrashRules" />). A data alert (OSD down or out, PGs degraded, inactive or incomplete, full,
///     HEALTH_ERR) or an ongoing slowness (SLOW_OPS) is never on the list: it is not cleared, it is fixed.
/// </summary>
public static class CephEventRules
{
    /// <summary>Transient alerts that can be cleared, in display order (the same list as the script).</summary>
    public static readonly IReadOnlyList<string> ClearableCodes =
        ["BLUESTORE_SLOW_OP_ALERT", "BLUESTORE_SPURIOUS_READ_ERRORS", "OSD_SLOW_PING_TIME_BACK", "OSD_SLOW_PING_TIME_FRONT"];

    /// <summary>Bounds and default of the mute, in hours (like the setting ceph.evenements.duree-masquage and the script).</summary>
    public const int MinHours = 1;

    public const int MaxHours = 168;

    /// <summary>The code is a transient alert of the allowlist; everything else (null, data alert, ongoing slowness) is refused.</summary>
    public static bool IsClearable(string? code) => code is not null && ClearableCodes.Contains(code, StringComparer.Ordinal);

    /// <summary>Duration of the mute in hours, bounded (a setting out of bounds is brought back within them).</summary>
    public static int Hours(long hours) => (int)Math.Clamp(hours, MinHours, MaxHours);

    /// <summary>Ceph command run to clear a transient alert, as the window shows it before acting.</summary>
    public static string MuteCommand(string code, int hours) => string.Create(CultureInfo.InvariantCulture, $"ceph health mute {code} {Hours(hours)}h");

    /// <summary>Ceph command run for a past crash, as the window shows it before acting.</summary>
    public static string CrashCommand(string id) => "ceph crash archive " + id;

    /// <summary>
    ///     Argument of "ceph-events-clear" (a single argument: "hours:CODE,CODE"); null if the list is empty, if a code is not on the
    ///     allowlist or if the duration is out of bounds: nothing else is sent to the node.
    /// </summary>
    public static string? Argument(IEnumerable<string?> codes, int hours)
    {
        ArgumentNullException.ThrowIfNull(codes);
        var list = codes.Distinct(StringComparer.Ordinal).ToList();
        return list.Count > 0 && list.All(IsClearable) && hours is >= MinHours and <= MaxHours
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{string.Join(',', list)}")
            : null;
    }
}
