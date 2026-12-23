using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     "Past" Ceph alerts (pure core): besides crashes (<see cref="CephCrashRules" />), "Clean up alerts" hides
///     past BlueStore slowness (BLUESTORE_SLOW_OP_ALERT): Ceph keeps it for <c>bluestore_slow_ops_warn_lifetime</c> (24 h) after the last
///     slow operation of an OSD. It is only "past" if no slowness alert is active (SLOW_OPS, REQUEST_SLOW, BLOCKED_OPS absent or
///     muted): otherwise the slowness may still be going on, and nothing is hidden. The action is a non-sticky mute (<c>ceph health mute</c>
///     without <c>--sticky</c>) for the lifetime of the alert: Ceph shows it again by itself if it gets worse.
/// </summary>
public static partial class CephPastAlertRules
{
    /// <summary>Alert for past BlueStore slowness, the only code "ceph-mute" accepts.</summary>
    public const string SlowOpAlert = "BLUESTORE_SLOW_OP_ALERT";

    /// <summary>Ceph key that says how long the alert stays after the last slow operation: the only one "ceph-config-get" accepts.</summary>
    public const string SlowOpLifetimeKey = "bluestore_slow_ops_warn_lifetime";

    /// <summary>Ceph's default lifetime for the alert (24 h), used when the key is unreadable.</summary>
    public const int DefaultMuteSeconds = 86_400;

    /// <summary>Shortest and longest mute durations accepted (same as the script): 1 minute, 30 days.</summary>
    public const int MinMuteSeconds = 60;

    public const int MaxMuteSeconds = 2_592_000;

    /// <summary>Alerts that say slowness is going on (blocked or slow operations).</summary>
    public static bool IsActiveSlowCheck(string? code) => code is "SLOW_OPS" or "REQUEST_SLOW" or "BLOCKED_OPS";

    /// <summary>Slowness is going on: a slowness alert is active, meaning not muted.</summary>
    public static bool HasActiveSlowness(IEnumerable<CephCheckDto> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        return checks.Any(c => IsActiveSlowCheck(c.Code) && !c.Muted);
    }

    /// <summary>
    ///     The transient alerts to hide (the whole allowlist of <see cref="CephEventRules" />, slow disk included), not already
    ///     muted, and only if no slowness is going on.
    /// </summary>
    public static IReadOnlyList<CephCheckDto> PastSlow(IEnumerable<CephCheckDto> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var all = checks as IReadOnlyCollection<CephCheckDto> ?? [.. checks];
        return HasActiveSlowness(all) ? [] : [.. all.Where(c => CephEventRules.IsClearable(c.Code) && !c.Muted)];
    }

    /// <summary>There is something to clean up: a past crash, or past BlueStore slowness (neither already muted).</summary>
    public static bool AnyToClean(IEnumerable<CephCheckDto> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var all = checks as IReadOnlyCollection<CephCheckDto> ?? [.. checks];
        return all.Any(c => CephCrashRules.IsPastCheck(c.Code) && !c.Muted) || PastSlow(all).Count > 0;
    }

    /// <summary>
    ///     The alerts the cleanup does not touch, in Ceph's order: everything except past crashes and past slowness; slowness
    ///     still active keeps BLUESTORE_SLOW_OP_ALERT in the list, and a mute already set stays in it, marked "muted".
    /// </summary>
    public static IReadOnlyList<CephCheckDto> Remaining(IEnumerable<CephCheckDto> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var all = checks as IReadOnlyCollection<CephCheckDto> ?? [.. checks];
        var past = PastSlow(all);
        return [.. CephCrashRules.Remaining(all).Where(c => !past.Contains(c))];
    }

    /// <summary>OSDs mentioned in the detail lines ("osd.3 observed slow operation…"), in number order, without duplicates.</summary>
    public static IReadOnlyList<string> Osds(CephCheckDto check)
    {
        ArgumentNullException.ThrowIfNull(check);
        return [.. check.Details
            .Select(line => OsdRegex().Match(line))
            .Where(m => m.Success)
            .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
            .Distinct()
            .Order()
            .Select(n => "osd." + n.ToString(CultureInfo.InvariantCulture))];
    }

    /// <summary>
    ///     Mute duration, in seconds, read from the "ceph-config-get" response ("value=86400"): the lifetime of the alert; 24 h if the
    ///     output is unreadable, zero or negative, clamped between <see cref="MinMuteSeconds" /> and <see cref="MaxMuteSeconds" />.
    /// </summary>
    public static int MuteSeconds(string? output)
    {
        var line = (output ?? "").Replace("\r", "", StringComparison.Ordinal).Split('\n')
            .Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("value=", StringComparison.Ordinal));
        return line is not null && long.TryParse(line["value=".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? (int)Math.Clamp(seconds, MinMuteSeconds, MaxMuteSeconds)
            : DefaultMuteSeconds;
    }

    /// <summary>Human-readable duration for the dialog and the audit ("1d", "1h30", "5 min"), at least one minute.</summary>
    public static string Duration(int seconds) => Durations.Format(Math.Max(60, seconds));

    [GeneratedRegex(@"^\s*osd\.([0-9]{1,5})\b", RegexOptions.CultureInvariant)]
    private static partial Regex OsdRegex();
}
