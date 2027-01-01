using System.Globalization;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>
///     Next occurrence of a Proxmox schedule ("calendar event" format: <c>[JOURS] [[ANNÉES-]MOIS-JOURS] [HEURES:MINUTES[:SECONDES]]</c>),
///     when GET /cluster/backup does not give "next-run" (pure core, tested). Days "mon..fri", "sat,sun"; values "*", "5",
///     "8..17", "0/15", "*/5", lists "12,14:5"; hours omitted: all; time omitted: 00:00; aliases "daily", "weekly",
///     "monthly"… Seconds are ignored. An unreadable schedule has no occurrence.
/// </summary>
public static partial class ProxmoxCalendar
{
    private static readonly string[] _Days = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];

    private static readonly Dictionary<string, string> _Aliases = new(StringComparer.Ordinal)
    {
        ["minutely"] = "*:*",
        ["hourly"] = "*:00",
        ["daily"] = "00:00",
        ["weekly"] = "mon 00:00",
        ["monthly"] = "*-01 00:00",
        ["yearly"] = "*-01-01 00:00",
        ["annually"] = "*-01-01 00:00",
        ["quarterly"] = "*-01,04,07,10-01 00:00",
        ["semiannually"] = "*-01,07-01 00:00"
    };

    /// <summary>Same schedule in the short words read here: Proxmox also accepts "monday 02:00" and "semi-annually".</summary>
    public static string Short(string? schedule) =>
        LongDay().Replace((schedule ?? "").Trim().ToLowerInvariant(), m => m.Value[..3]).Replace("semi-annually", "semiannually", StringComparison.Ordinal);

    [GeneratedRegex(@"\b(?:mon|tues|wednes|thurs|fri|satur|sun)day\b", RegexOptions.CultureInvariant)]
    private static partial Regex LongDay();

    /// <summary>
    ///     First occurrence strictly after <paramref name="after" />, in the local time of <paramref name="zone" />, searched over
    ///     <paramref name="maxDays" /> days; null if the schedule is unreadable or does not fall within the period.
    /// </summary>
    public static DateTimeOffset? Next(string? schedule, DateTimeOffset after, TimeZoneInfo zone, int maxDays)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (Parse(schedule) is not { } spec)
            return null;
        var start = TimeZoneInfo.ConvertTime(after, zone).DateTime.Date;
        for (var d = 0; d <= Math.Max(0, maxDays); d++)
        {
            var day = start.AddDays(d);
            if (!spec.Matches(day))
                continue;
            for (var hour = 0; hour < 24; hour++)
            {
                if (!spec.Hours[hour])
                    continue;
                for (var minute = 0; minute < 60; minute++)
                {
                    if (!spec.Minutes[minute])
                        continue;
                    var local = day.AddHours(hour).AddMinutes(minute);
                    if (zone.IsInvalidTime(local))
                        continue;
                    var at = new DateTimeOffset(local, zone.GetUtcOffset(local));
                    if (at > after)
                        return at;
                }
            }
        }

        return null;
    }

    private sealed record Spec(bool[] WeekDays, bool[]? Years, bool[] Months, bool[] MonthDays, bool[] Hours, bool[] Minutes)
    {
        public bool Matches(DateTime day) =>
            WeekDays[(int)day.DayOfWeek] && (Years is null || (day.Year < Years.Length && Years[day.Year])) && Months[day.Month] && MonthDays[day.Day];
    }

    private static Spec? Parse(string? schedule)
    {
        if (string.IsNullOrWhiteSpace(schedule))
            return null;
        var text = Short(schedule);
        if (_Aliases.TryGetValue(text, out var alias))
            text = alias;
        var tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var index = 0;
        var weekDays = All(7);
        if (tokens.Length > 0 && char.IsAsciiLetter(tokens[0][0]))
        {
            if (WeekDays(tokens[0]) is not { } parsed)
                return null;
            weekDays = parsed;
            index++;
        }

        bool[]? years = null;
        var months = All(13);
        var monthDays = All(32);
        if (index < tokens.Length && tokens[index].Contains('-', StringComparison.Ordinal))
        {
            var parts = tokens[index].Split('-');
            if (parts.Length is < 2 or > 3)
                return null;
            if (parts.Length == 3 && (years = Values(parts[0], 1970, 9999)) is null)
                return null;
            if (Values(parts[^2], 1, 12) is not { } m || Values(parts[^1], 1, 31) is not { } md)
                return null;
            months = m;
            monthDays = md;
            index++;
        }

        bool[] hours, minutes;
        if (index < tokens.Length)
        {
            var parts = tokens[index].Split(':');
            if (parts.Length > 3)
                return null;
            var parsedHours = parts.Length == 1 ? All(24) : Values(parts[0], 0, 23);
            var parsedMinutes = Values(parts.Length == 1 ? parts[0] : parts[1], 0, 59);
            if (parsedHours is null || parsedMinutes is null || (parts.Length == 3 && Values(parts[2], 0, 59) is null))
                return null;
            hours = parsedHours;
            minutes = parsedMinutes;
            index++;
        }
        else
        {
            hours = new bool[24];
            minutes = new bool[60];
            hours[0] = minutes[0] = true;
        }

        return index == tokens.Length ? new Spec(weekDays, years, months, monthDays, hours, minutes) : null;
    }

    /// <summary>"mon..fri", "sat,sun", "sat..mon" (wrapping around the week); null if a day is unknown.</summary>
    private static bool[]? WeekDays(string text)
    {
        var days = new bool[7];
        foreach (var item in text.Split(','))
        {
            var range = item.Split("..");
            if (range.Length > 2)
                return null;
            var first = Array.IndexOf(_Days, range[0]);
            var last = Array.IndexOf(_Days, range[^1]);
            if (first < 0 || last < 0)
                return null;
            for (var d = first; ; d = (d + 1) % 7)
            {
                days[d] = true;
                if (d == last)
                    break;
            }
        }

        return days;
    }

    /// <summary>"*", "*/5", "5", "0/15", "8..17", "8..17/2", comma separated; null if a value is out of bounds.</summary>
    private static bool[]? Values(string text, int min, int max)
    {
        var values = new bool[max + 1];
        foreach (var item in text.Split(','))
        {
            var slash = item.Split('/');
            if (slash.Length > 2)
                return null;
            var step = 1;
            if (slash.Length == 2 && (!int.TryParse(slash[1], NumberStyles.None, CultureInfo.InvariantCulture, out step) || step < 1))
                return null;
            int from, to;
            if (slash[0] == "*")
                (from, to) = (min, max);
            else
            {
                var range = slash[0].Split("..");
                if (range.Length > 2 || !int.TryParse(range[0], NumberStyles.None, CultureInfo.InvariantCulture, out from))
                    return null;
                to = range.Length == 2
                    ? int.TryParse(range[1], NumberStyles.None, CultureInfo.InvariantCulture, out var end) ? end : -1
                    : slash.Length == 2 ? max : from;
            }

            if (from < min || to > max || to < from)
                return null;
            for (var v = from; v <= to; v += step)
                values[v] = true;
        }

        return values;
    }

    private static bool[] All(int length)
    {
        var values = new bool[length];
        Array.Fill(values, true);
        return values;
    }
}
