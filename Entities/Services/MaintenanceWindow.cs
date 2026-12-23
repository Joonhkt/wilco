using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Resources;

namespace Entities.Services;

/// <summary>A slot of a maintenance window: start days and hours (end before the start: until the next day).</summary>
public sealed record MaintenanceSlot(IReadOnlySet<DayOfWeek> Days, TimeOnly Start, TimeOnly End)
{
    public bool CrossesMidnight => End <= Start;
}

/// <summary>
///     Pure core of a client's maintenance window, entered on its page or read from its Semaphore environment:
///     "mar,jeu 20:00-23:00", "lun-ven 19h-7h" (until the next day), "tous 22:00-06:00", several slots separated by
///     semicolons. Days in French ("lun" or "lundi", ignoring case and accents), ranges "lun-ven".
/// </summary>
public static partial class MaintenanceWindow
{
    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    private static readonly (string Prefix, DayOfWeek Day)[] _Days =
    [
        ("lun", DayOfWeek.Monday), ("mar", DayOfWeek.Tuesday), ("mer", DayOfWeek.Wednesday), ("jeu", DayOfWeek.Thursday),
        ("ven", DayOfWeek.Friday), ("sam", DayOfWeek.Saturday), ("dim", DayOfWeek.Sunday)
    ];

    /// <summary>Slots of the window; null if the text is empty or if a slot is unreadable.</summary>
    public static IReadOnlyList<MaintenanceSlot>? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var slots = new List<MaintenanceSlot>();
        foreach (var part in text.Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (SlotRegex().Match(part) is not { Success: true } match || Days(match.Groups["days"].Value) is not { Count: > 0 } days
                || Time(match.Groups["start"].Value) is not { } start || Time(match.Groups["end"].Value) is not { } end)
                return null;
            slots.Add(new MaintenanceSlot(days, start, end));
        }

        return slots.Count == 0 ? null : slots;
    }

    /// <summary>Is the instant (local time) within one of the slots? A slot that passes midnight spills over into the next morning.</summary>
    public static bool IsOpen(IReadOnlyList<MaintenanceSlot> slots, DateTime local)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var time = TimeOnly.FromDateTime(local);
        return slots.Any(slot => slot.CrossesMidnight
            ? (slot.Days.Contains(local.DayOfWeek) && time >= slot.Start) || (slot.Days.Contains(local.AddDays(-1).DayOfWeek) && time < slot.End)
            : slot.Days.Contains(local.DayOfWeek) && time >= slot.Start && time < slot.End);
    }

    /// <summary>Readable window: "Tuesday and Thursday, 20:00 – 23:00"; "every day, 22:00 – 06:00".</summary>
    public static string Describe(IReadOnlyList<MaintenanceSlot> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        return string.Join(Words.Semicolon, slots.Select(slot => string.Format(_Culture, Messages.ClientChecks_Window_Slot, DayList(slot.Days),
            slot.Start.ToString("HH:mm", _Culture), slot.End.ToString("HH:mm", _Culture))));
    }

    private static string DayList(IReadOnlySet<DayOfWeek> days)
    {
        if (days.Count == 7)
            return Messages.ClientChecks_Window_EveryDay;
        // Three or more days in a row: "Mon–Fri".
        var indexes = _Days.Select((d, i) => (d.Day, Index: i)).Where(d => days.Contains(d.Day)).Select(d => d.Index).ToList();
        if (indexes.Count >= 3 && indexes[^1] - indexes[0] == indexes.Count - 1)
            return _Culture.DateTimeFormat.GetAbbreviatedDayName(_Days[indexes[0]].Day) + "–" + _Culture.DateTimeFormat.GetAbbreviatedDayName(_Days[indexes[^1]].Day);
        var names = _Days.Where(d => days.Contains(d.Day)).Select(d => _Culture.DateTimeFormat.GetDayName(d.Day)).ToList();
        return names.Count == 1 ? names[0] : string.Join(", ", names[..^1]) + Messages.ClientChecks_Window_And + names[^1];
    }

    private static HashSet<DayOfWeek>? Days(string text)
    {
        var days = new HashSet<DayOfWeek>();
        foreach (var token in text.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            var word = Plain(token);
            if (word is "tous" or "*" or "tlj")
            {
                days.UnionWith(Enum.GetValues<DayOfWeek>());
                continue;
            }

            var range = word.Split('-');
            if (range.Length == 2 && Day(range[0]) is { } from && Day(range[1]) is { } to)
            {
                var index = Array.FindIndex(_Days, d => d.Day == from);
                for (var i = 0; i < 7; i++)
                {
                    var day = _Days[(index + i) % 7].Day;
                    days.Add(day);
                    if (day == to)
                        break;
                }

                continue;
            }

            if (range.Length != 1 || Day(word) is not { } single)
                return null;
            days.Add(single);
        }

        return days;
    }

    private static DayOfWeek? Day(string word) =>
        word.Length >= 3 && _Days.FirstOrDefault(d => word.StartsWith(d.Prefix, StringComparison.Ordinal)) is { Prefix: not null } found ? found.Day : null;

    private static TimeOnly? Time(string text)
    {
        var parts = text.ToLowerInvariant().Replace('h', ':').Split(':', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours) || hours > 24)
            return null;
        var minutes = 0;
        if (parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minutes) || minutes > 59))
            return null;
        return hours == 24 ? (minutes == 0 ? TimeOnly.MinValue : null) : new TimeOnly(hours, minutes);
    }

    // Lowercase without accents: "Mercredi" → "mercredi", "Mér" → "mer".
    private static string Plain(string token) => TextFold.Fold(token.Trim());

    // "mar,jeu 20:00-23:00", "lun-ven 19h-7h", "tous 22h30 - 6h"
    [GeneratedRegex(@"^(?<days>.+?)\s+(?<start>\d{1,2}(?:[:h]\d{2})?h?)\s*[-–à]+\s*(?<end>\d{1,2}(?:[:h]\d{2})?h?)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SlotRegex();
}
