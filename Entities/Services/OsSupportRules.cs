using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     End of support of a VM system: "end of life" (Danger tone) when the date has passed, "end of life in N days" (Warning tone)
///     under the adjustable threshold, and the reason added to a failed update. Pure core: Debian 11 as of 31/10/2026 = over
///     (the date comes from endoflife.date, never from here).
/// </summary>
public static class OsSupportRules
{
    /// <summary>State of a system at a date; <paramref name="warnDays" />: days before the end from which to warn (0: never).</summary>
    public static OsSupportDto Of(EndOfLifeStatus? status, DateOnly today, int warnDays)
    {
        if (status is null)
            return new OsSupportDto(OsSupportState.Unknown, null, null);
        if (status.Ended)
            return new OsSupportDto(OsSupportState.Ended, status.Date, null);
        if (status.Date is { } end && warnDays > 0 && end.DayNumber - today.DayNumber is var left and >= 0 && left <= warnDays)
            return new OsSupportDto(OsSupportState.EndingSoon, end, left);
        return new OsSupportDto(OsSupportState.Supported, status.Date, null);
    }

    /// <summary>Badge word: "end of life" or "end of life in N days"; null: nothing to report.</summary>
    public static string? Badge(OsSupportDto? support) => support?.State switch
    {
        OsSupportState.Ended => Messages.OsSupport_Ended,
        OsSupportState.EndingSoon when support.DaysLeft is { } days => string.Format(CultureInfo.CurrentCulture,
            days == 1 ? Messages.OsSupport_EndsInOne : Messages.OsSupport_EndsInMany, days),
        _ => null
    };

    /// <summary>Reason added to a failed update: "Debian 11 (bullseye) has not been supported since 31/08/2026"; null: the system is supported.</summary>
    public static string? FailureReason(string? label, OsSupportDto? support)
    {
        if (support is not { State: OsSupportState.Ended } || string.IsNullOrEmpty(label))
            return null;
        return support.Date is { } date
            ? string.Format(CultureInfo.CurrentCulture, Messages.OsSupport_FailedSince, label, date.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture))
            : string.Format(CultureInfo.CurrentCulture, Messages.OsSupport_Failed, label);
    }
}
