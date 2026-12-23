using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Estimated time when a locked VM will be released (the requested operation waits, in yellow, with a deadline).
///     First the progress of the task holding it (last "45%" of its log: backup, migration, clone, disk move), otherwise the usual duration
///     of the same tasks on this VM (median of the latest ones), otherwise nothing. Pure core, tested.
/// </summary>
public static partial class GuestLockEta
{
    /// <summary>
    ///     Last progress percentage read from the log lines ("INFO:  45% (4.5 GiB of 10.0 GiB)", "… of 10.0 GiB (12.34%)", "progress 45%"), as
    ///     a fraction; not the other percentages ("backup is sparse: 2.00 GiB (20%)", "reused 9.8 GiB (98%)"). Backup job of several VMs: the
    ///     progress starts again from zero at each VM ("Starting Backup of VM").
    /// </summary>
    public static double? Progress(IEnumerable<string?> lines)
    {
        double? last = null;
        foreach (var line in lines)
        {
            if (string.IsNullOrEmpty(line))
                continue;
            if (line.Contains("Starting Backup of VM", StringComparison.Ordinal))
                last = null;
            var matches = Percent().Matches(line);
            if (matches.Count > 0 && double.TryParse(matches[^1].Groups["p"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                last = Math.Clamp(value / 100, 0, 1);
        }

        return last;
    }

    /// <summary>
    ///     Deadline: known progress (between 1 % and 100 %) → start + elapsed / progress; otherwise start + median of past durations; null
    ///     without either. Never before now.
    /// </summary>
    public static DateTimeOffset? Estimate(DateTimeOffset startedAt, DateTimeOffset now, double? progress, IReadOnlyList<TimeSpan> history)
    {
        var elapsed = now - startedAt;
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;
        DateTimeOffset? eta = progress is >= 0.01 and <= 1
            ? startedAt + TimeSpan.FromTicks((long)(elapsed.Ticks / progress.Value))
            : history.Count > 0
                ? startedAt + Median(history)
                : null;
        return eta is { } e && e < now ? now : eta;
    }

    /// <summary>"free around 14:35", "free within a minute", or "end unknown" (local time of the application).</summary>
    public static string Text(DateTimeOffset? eta, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (eta is not { } e)
            return Messages.Lock_EtaUnknown;
        if (e - now <= TimeSpan.FromMinutes(1))
            return Messages.Lock_EtaSoon;
        var local = TimeZoneInfo.ConvertTime(e, zone);
        var time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        // Day of the deadline in the zone: "tomorrow" or the date when it is not today.
        var days = (local.Date - TimeZoneInfo.ConvertTime(now, zone).Date).Days;
        return days switch
        {
            <= 0 => string.Format(CultureInfo.CurrentCulture, Messages.Lock_EtaAt, time),
            1 => string.Format(CultureInfo.CurrentCulture, Messages.Lock_EtaTomorrow, time),
            _ => string.Format(CultureInfo.CurrentCulture, Messages.Lock_EtaOnDay, local.ToString("m", CultureInfo.CurrentCulture), time)
        };
    }

    private static TimeSpan Median(IReadOnlyList<TimeSpan> values)
    {
        var sorted = values.Order().ToList();
        return sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
    }

    [GeneratedRegex(@"^\s*(?:INFO:\s*)?(?<p>\d{1,3}(?:\.\d+)?)%\s\(|\bof\s\S+\s?\S*\s\((?<p>\d{1,3}(?:\.\d+)?)%\)|\bprogress\s(?<p>\d{1,3}(?:\.\d+)?)%")]
    private static partial Regex Percent();
}
