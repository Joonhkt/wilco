using System.Globalization;

namespace Entities.Services;

/// <summary>Color of an agenda item: normal (that of the item), orange (overlaps) or grey (unknown duration).</summary>
public enum PlanningTone
{
    Normal,
    Warning,
    Unknown
}

/// <summary>View of the common agenda: a week (rows of hours) or a month (Monday → Sunday grid).</summary>
public enum PlanningView
{
    Week,
    Month
}

/// <summary>Period asked from the parent: from the first day displayed to the last (included), whole days.</summary>
public sealed record PlanningRange(DateOnly From, DateOnly To)
{
    /// <summary>First instant (local time) that is no longer part of the period.</summary>
    public DateTime End => To.AddDays(1).ToDateTime(TimeOnly.MinValue);
}

/// <summary>
///     An item of the common agenda (backup and action schedulers): the parent describes it, the component displays it.
/// </summary>
/// <param name="Key">Identity of the schedule: its runs move together when one of them is dragged.</param>
/// <param name="Start">Start of the run, local time.</param>
/// <param name="Minutes">Duration (at least 1).</param>
/// <param name="Title">Short title, after the time in the month view ("MAJ · 12 VM").</param>
public sealed record PlanningAgendaItem(string Key, DateTime Start, int Minutes, string Title)
{
    public DateTime End => Start.AddMinutes(Math.Max(1, Minutes));

    /// <summary>Full text on hover and for screen readers.</summary>
    public string? Tooltip { get; init; }

    /// <summary>Background color of the item (datacenter); null: the theme color.</summary>
    public string? Color { get; init; }

    public PlanningTone Tone { get; init; }

    /// <summary>Greyed item, in the background (the backups in the action agenda): never clickable or movable.</summary>
    public bool Background { get; init; }

    /// <summary>Lightened color (unknown duration): the text takes <c>--planning-soft-text</c> to remain readable (contrast ≥ 4.5).</summary>
    public bool Soft { get; init; }

    public bool Draggable { get; init; }

    /// <summary>Page opened by a click; otherwise the parent is notified (<c>OnItemClick</c>).</summary>
    public string? Href { get; init; }
}

/// <summary>Move of an item (drag, week view): minutes since the start of the row, before and after.</summary>
public sealed record PlanningMove(PlanningAgendaItem Item, int FromMinute, int ToMinute);

/// <summary>An item placed on the week: its row (0 = Monday), its start in minutes since the start of the row and its sub-row.</summary>
public sealed record PlanningPlaced(PlanningAgendaItem Item, int Row, int Start, int Lane)
{
    public int End => Start + Math.Max(1, Item.Minutes);
}

/// <summary>A day of the month grid.</summary>
public sealed record PlanningMonthDay(DateOnly Date, bool InMonth, bool IsToday);

/// <summary>Items of a day of the month: the first ones, the number of the following ones ("+2") and the background ones.</summary>
public sealed record PlanningDayItems(IReadOnlyList<PlanningAgendaItem> Shown, int More, IReadOnlyList<PlanningAgendaItem> Background);

/// <summary>
///     Agenda common to the schedulers (pure core, tested): period of a week or a month, month grid (Monday → Sunday, 5 or 6 weeks),
///     placement of the items on the rows of the week (sub-rows without overlap), items of a day of the month. The hours and
///     ranges displayed are those of <see cref="BackupPlannerRules" />.
/// </summary>
public static class PlanningAgendaRules
{
    private const int Day = 24 * 60;

    /// <summary>Monday of the week that contains <paramref name="day" />.</summary>
    public static DateOnly Monday(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <summary>First day of the month that contains <paramref name="day" />.</summary>
    public static DateOnly FirstOfMonth(DateOnly day) => new(day.Year, day.Month, 1);

    /// <summary>Displayed period: Monday → Sunday, or all the weeks (5 or 6) that touch the month.</summary>
    public static PlanningRange RangeOf(PlanningView view, DateOnly anchor)
    {
        if (view == PlanningView.Week)
        {
            var monday = Monday(anchor);
            return new PlanningRange(monday, monday.AddDays(6));
        }

        var first = FirstOfMonth(anchor);
        var last = first.AddMonths(1).AddDays(-1);
        return new PlanningRange(Monday(first), Monday(last).AddDays(6));
    }

    /// <summary>Anchor day after a click on ‹ (-1) or › (+1): a week, or a month (the 1st of the neighbouring month).</summary>
    public static DateOnly Step(PlanningView view, DateOnly anchor, int direction) =>
        view == PlanningView.Week ? anchor.AddDays(7 * Math.Sign(direction)) : FirstOfMonth(anchor).AddMonths(Math.Sign(direction));

    /// <summary>Month grid: a list of 7 days (Monday → Sunday) per week; <paramref name="today" /> is marked.</summary>
    public static IReadOnlyList<IReadOnlyList<PlanningMonthDay>> MonthGrid(DateOnly anchor, DateOnly today)
    {
        var range = RangeOf(PlanningView.Month, anchor);
        var weeks = new List<IReadOnlyList<PlanningMonthDay>>();
        for (var monday = range.From; monday <= range.To; monday = monday.AddDays(7))
            weeks.Add([.. Enumerable.Range(0, 7).Select(i => monday.AddDays(i)).Select(d => new PlanningMonthDay(d, d.Month == anchor.Month && d.Year == anchor.Year, d == today))]);
        return weeks;
    }

    /// <summary>
    ///     Items of the week of Monday <paramref name="monday" />, each on the row of its "night" (a row starts at
    ///     <paramref name="dayStartHour" />), with its sub-row: the lowest free one, in start order; an item counts for at least
    ///     <paramref name="minMinutes" /> (its minimum width on screen). Items outside the week are left out.
    /// </summary>
    public static IReadOnlyList<PlanningPlaced> Place(IEnumerable<PlanningAgendaItem> items, DateOnly monday, int dayStartHour, int minMinutes = 0)
    {
        ArgumentNullException.ThrowIfNull(items);
        var origin = monday.ToDateTime(new TimeOnly(Math.Clamp(dayStartHour, 0, 23), 0));
        var inRows = items
            .Select(i => (Item: i, Offset: (int)Math.Round((i.Start - origin).TotalMinutes)))
            .Where(x => x.Offset >= 0 && x.Offset < 7 * Day)
            .Select(x => (x.Item, Row: x.Offset / Day, Start: x.Offset % Day));
        var placed = new List<PlanningPlaced>();
        foreach (var row in inRows.GroupBy(x => x.Row).OrderBy(g => g.Key))
        {
            var laneEnds = new List<int>();
            foreach (var (item, _, start) in row.OrderBy(x => x.Start).ThenBy(x => x.Item.Key, StringComparer.Ordinal))
            {
                var lane = laneEnds.FindIndex(e => e <= start);
                if (lane < 0)
                {
                    lane = laneEnds.Count;
                    laneEnds.Add(0);
                }

                laneEnds[lane] = start + Math.Max(Math.Max(1, item.Minutes), minMinutes);
                placed.Add(new PlanningPlaced(item, row.Key, start, lane));
            }
        }

        return placed;
    }

    /// <summary>Range of hours that have runs (from the first start to the last end), to the nearest even hour.</summary>
    public static PlannerWindow AutoWindow(IReadOnlyCollection<PlanningPlaced> placed, int dayStartHour)
    {
        ArgumentNullException.ThrowIfNull(placed);
        return BackupPlannerRules.SpanWindow([.. placed.Select(p => (p.Start, p.End))], dayStartHour);
    }

    /// <summary>Items of a day of the month (start date): at most <paramref name="max" /> displayed in time order, the rest as "+N"; the background
    /// items apart.</summary>
    public static PlanningDayItems DayItems(IEnumerable<PlanningAgendaItem> items, DateOnly day, int max = 3, bool showBackground = true)
    {
        ArgumentNullException.ThrowIfNull(items);
        var ofDay = items.Where(i => DateOnly.FromDateTime(i.Start) == day).OrderBy(i => i.Start).ThenBy(i => i.Key, StringComparer.Ordinal).ToList();
        var front = ofDay.Where(i => !i.Background).ToList();
        return new PlanningDayItems([.. front.Take(max)], Math.Max(0, front.Count - max), showBackground ? [.. ofDay.Where(i => i.Background)] : []);
    }

    /// <summary>Step of the clickable cells of the week, in minutes: the half hour, or the grid step if it is larger.</summary>
    public static int ClickStep(int snapMinutes) => Math.Max(30, snapMinutes);

    /// <summary>
    ///     Start of the clicked cell: <paramref name="minute" /> is the minute of the row (0: <paramref name="dayStartHour" /> of day
    ///     <paramref name="rowDate" />), rounded to the cell (<paramref name="stepMinutes" />); a cell after midnight falls on the next day.
    /// </summary>
    public static DateTime SlotStart(DateOnly rowDate, int dayStartHour, int minute, int stepMinutes)
    {
        var step = Math.Max(1, stepMinutes);
        var origin = rowDate.ToDateTime(new TimeOnly(Math.Clamp(dayStartHour, 0, 23), 0));
        return origin.AddMinutes(Math.Max(0, minute) / step * step);
    }

    /// <summary>Day and time of an address "?day=2026-10-27&amp;heure=14:30"; null without a valid day, the time is optional.</summary>
    public static PlanningSlot? ParseSlot(string? day, string? time)
    {
        if (!DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return null;
        return new PlanningSlot(date, TimeOnly.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null);
    }

    /// <summary>Schedule of a weekly backup on that day and time, in vzdump format ("tue 14:30").</summary>
    public static string BackupSchedule(DayOfWeek day, TimeOnly time) =>
        string.Create(CultureInfo.InvariantCulture, $"{day.ToString()[..3].ToLowerInvariant()} {time:HH:mm}");
}

/// <summary>Day (and time, if given) chosen in the agenda for a new schedule.</summary>
public sealed record PlanningSlot(DateOnly Day, TimeOnly? Time);
