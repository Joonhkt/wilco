using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Pattern alerts of the Logs, pure core: validation, text pattern ("*" = any text) or regular expression
///     (bounded evaluation time), triggering (N lines in M minutes, not twice within the same window) and simulation over a period.
/// </summary>
public static class LogAlertRules
{
    public const int MaxPattern = 500;
    public const int MaxThreshold = 1000;
    public const int MaxMinutes = 1440;

    /// <summary>What prevents saving the alert; null if it is fine. An alert reads the nodes only (background reading, without arming).</summary>
    public static string? Problem(LogAlertRequest request, TimeSpan regexTimeout)
    {
        ArgumentNullException.ThrowIfNull(request);
        var pattern = request.Pattern?.Trim() ?? "";
        if (pattern.Length == 0 || pattern.Length > MaxPattern)
            return string.Format(CultureInfo.CurrentCulture, Messages.Logs_Problem_Pattern, MaxPattern);
        // Pattern read as is in My alerts, notifications and the audit: same rule as for names (otherwise displayed reversed).
        if (Validation.HiddenCharacters.In(pattern))
            return Messages.Logs_Problem_PatternHidden;
        if (request.IsRegex)
        {
            try
            {
                _ = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, regexTimeout);
            }
            catch (ArgumentException ex)
            {
                return string.Format(CultureInfo.CurrentCulture, Messages.Logs_Problem_Regex, ex.Message);
            }
        }

        if (request.Threshold is < 1 or > MaxThreshold)
            return string.Format(CultureInfo.CurrentCulture, Messages.Logs_Problem_Threshold, MaxThreshold);
        if (request.Minutes is < 1 or > MaxMinutes)
            return string.Format(CultureInfo.CurrentCulture, Messages.Logs_Problem_Minutes, MaxMinutes);
        if (request.Sources.Any(s => LogRules.ParseSourceId(s) is not { Kind: LogSourceKind.Node }))
            return Messages.Logs_Problem_Sources;
        return null;
    }

    /// <summary>Exceeded timeouts after which a too slow expression is no longer tried during the pass.</summary>
    public const int MaxRegexTimeouts = 3;

    /// <summary>
    ///     The test of a line: text (case-insensitive, "*" for any text) or regular expression bounded by
    ///     <paramref name="regexTimeout" /> (beyond: the line does not match). Invalid pattern: nothing matches. After
    ///     <see cref="MaxRegexTimeouts" /> exceeded timeouts, no more lines are tried by this test (a pass does not cost lines × timeout).
    /// </summary>
    public static Func<string, bool> Matcher(string pattern, bool isRegex, TimeSpan regexTimeout)
    {
        pattern = pattern?.Trim() ?? "";
        if (pattern.Length == 0)
            return static _ => false;
        Regex regex;
        try
        {
            var expression = isRegex ? pattern : string.Join(".*?", pattern.Split('*').Select(Regex.Escape));
            regex = new Regex(expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, regexTimeout);
        }
        catch (ArgumentException)
        {
            return static _ => false;
        }

        var timeouts = 0;
        return text =>
        {
            if (Volatile.Read(ref timeouts) >= MaxRegexTimeouts)
                return false;
            try
            {
                return regex.IsMatch(text);
            }
            catch (RegexMatchTimeoutException)
            {
                Interlocked.Increment(ref timeouts);
                return false;
            }
        };
    }

    /// <summary>Lines in the window ending at <paramref name="now" />: enough to notify? Not twice within the same window.</summary>
    public static bool ShouldFire(IEnumerable<DateTimeOffset> matches, int threshold, int minutes, DateTimeOffset? lastFired, DateTimeOffset now)
    {
        var window = TimeSpan.FromMinutes(Math.Max(1, minutes));
        if (lastFired is { } last && now - last < window)
            return false;
        return matches.Count(at => at > now - window && at <= now) >= Math.Max(1, threshold);
    }

    /// <summary>
    ///     The moments when the alert would have notified on the given lines (preview "would have notified you 2 times"): as soon as N lines fit
    ///     within M minutes, then nothing more for M minutes.
    /// </summary>
    public static IReadOnlyList<DateTimeOffset> Simulate(IEnumerable<DateTimeOffset> matches, int threshold, int minutes)
    {
        var window = TimeSpan.FromMinutes(Math.Max(1, minutes));
        var times = matches.Order().ToList();
        var fired = new List<DateTimeOffset>();
        var start = 0;
        DateTimeOffset? last = null;
        for (var i = 0; i < times.Count; i++)
        {
            while (times[i] - times[start] >= window)
                start++;
            if (i - start + 1 < Math.Max(1, threshold) || (last is { } l && times[i] - l < window))
                continue;
            fired.Add(times[i]);
            last = times[i];
        }

        return fired;
    }
}
