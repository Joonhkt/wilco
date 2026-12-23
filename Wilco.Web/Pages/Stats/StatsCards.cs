using System.Globalization;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Pages.Stats;

/// <summary>Building blocks of the stats cards, common to the page of a VM, that of a host and the panel of the pages: periods, % card, rate card.</summary>
public static class StatsCards
{
    /// <summary>Labels read at display time ("7 j" becomes "7 d" in English), never frozen in a static field.</summary>
    public static (string Timeframe, string Label)[] Periods =>
        [("hour", "1 h"), ("day", "24 h"), ("week", T("{0} j", 7)), ("month", T("{0} j", 30)), ("year", T("1 an"))];

    /// <summary>% card: scale from 0 to 100 %, big figure according to the metric.</summary>
    public static StatsCard Percent(StatsCardSlot slot, string title, string subtitle, string icon, double? now, IReadOnlyList<StatsSeries> series) =>
        new(slot, title, subtitle, icon, now is { } v ? StatsRules.Headline(slot.Metric, v) : "—", series, 1, DisplayFormat.CompactPercent, DisplayFormat.CompactPercent);

    /// <summary>Card of two rates ("↓ incoming ↑ outgoing") on a round scale in the displayed unit.</summary>
    public static StatsCard Rates(StatsCardSlot slot, string title, string subtitle, string icon, IReadOnlyList<double?> first, string firstLabel,
        IReadOnlyList<double?> second, string secondLabel)
    {
        var top = StatsRules.NiceRateTop(first.Concat(second).OfType<double>().DefaultIfEmpty(0).Max());
        return new StatsCard(slot, title, subtitle, icon,
            $"↓ {(Last(first) is { } a ? LiveFormat.Rate(a) : "—")} ↑ {(Last(second) is { } b ? LiveFormat.Rate(b) : "—")}",
            [new StatsSeries(firstLabel, first), new StatsSeries(secondLabel, second, 1)], top, LiveFormat.Rate, v => LiveFormat.RateTick(v, top)) { Paired = true };
    }

    /// <summary>Last value read of a curve.</summary>
    public static double? Last(IReadOnlyList<double?> values) => values.LastOrDefault(v => v is not null);

    /// <summary>Used share, from 0 to 1; nothing without a total.</summary>
    /// <summary>Readable step of a series: "1 d", "2 h", "5 min".</summary>
    public static string StepLabel(TimeSpan step) => step.TotalHours >= 24
        ? T("{0} j", step.TotalDays.ToString("0.#", CultureInfo.CurrentCulture))
        : step.TotalMinutes >= 60
            ? $"{step.TotalHours.ToString("0.#", CultureInfo.CurrentCulture)} h"
            : T("{0} min", step.TotalMinutes.ToString("0", CultureInfo.CurrentCulture));

    public static double? Ratio(double? used, double? total) => used is { } u && total is { } t && t > 0 ? Math.Clamp(u / t, 0, 1) : null;
}
