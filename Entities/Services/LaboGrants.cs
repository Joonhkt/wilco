using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Effect of an approval on an extension request: today's dates (expiry, automatic deletion) and dates after approval,
///     with their position on the timeline (in % of its width, "today" at 0), and whether the current expiry is within the reminder delay.
/// </summary>
public sealed record LaboGrantEffect(
    DateTimeOffset ExpiresAt,
    DateTimeOffset DeleteAt,
    DateTimeOffset NewExpiresAt,
    DateTimeOffset NewDeleteAt,
    int Days,
    DateTimeOffset From,
    double ExpiresPercent,
    double DeletePercent,
    double NewExpiresPercent,
    double NewDeletePercent,
    bool ExpiresSoon)
{
    /// <summary>Text of the timeline for a screen reader.</summary>
    public string Description =>
        string.Format(CultureInfo.CurrentCulture, Messages.Labo_Grant_Description, ExpiresAt.ToLocalTime(), DeleteAt.ToLocalTime(), NewExpiresAt.ToLocalTime(),
            NewDeleteAt.ToLocalTime());
}

/// <summary>Extension requests (pure core): effect of an approval on the timeline, age of a request, history.</summary>
public static class LaboGrants
{
    /// <summary>Width of the timeline taken by the dates (the rest leaves room for the last date).</summary>
    public const double TimelineWidth = 90;

    /// <summary>
    ///     Effect of an approval now: an extension of the configured duration, from the current expiry (from now if it has
    ///     passed), the automatic deletion keeping the same grace period. Null if the environment no longer exists or if the request
    ///     does not have its dates.
    /// </summary>
    public static LaboGrantEffect? Effect(DateTimeOffset now, LaboExtensionRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.EnvironmentExists || request.ExpiresAt is not { } expires || request.DeleteAt is not { } deleteAt || request.ExtensionDays <= 0)
            return null;
        var grace = deleteAt > expires ? deleteAt - expires : TimeSpan.Zero;
        var newExpires = LaboLifetime.Extended(now, expires, request.ExtensionDays);
        var newDelete = newExpires + grace;
        var span = (newDelete - now).TotalSeconds;
        double Percent(DateTimeOffset at) => span <= 0 ? 0 : Math.Round(Math.Clamp((at - now).TotalSeconds / span, 0, 1) * TimelineWidth, 1);
        return new LaboGrantEffect(expires, deleteAt, newExpires, newDelete, request.ExtensionDays, expires > now ? expires : now, Percent(expires),
            Percent(deleteAt), Percent(newExpires), Percent(newDelete), expires <= now || LaboRules.DaysLeft(now, expires) <= request.ReminderDays);
    }

    /// <summary>Age of a request: "today", "yesterday", "6 d ago" (days of the local calendar).</summary>
    public static string Ago(DateTimeOffset now, DateTimeOffset at)
    {
        var days = RelativeTime.CalendarDays(at, now);
        return days switch
        {
            <= 0 => Messages.Labo_Grant_Today,
            1 => Messages.Labo_Grant_Yesterday,
            _ => string.Format(CultureInfo.CurrentCulture, Messages.Labo_Grant_DaysAgo, days)
        };
    }

    /// <summary>History: the decided requests (granted, refused), the last decision first; a pending request is not there, it is in "Requests".</summary>
    public static IReadOnlyList<LaboExtensionRequestDto> History(IEnumerable<LaboExtensionRequestDto> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        return requests.Where(r => r.State != LaboExtensionState.Pending).OrderByDescending(r => r.DecidedAt ?? r.CreatedAt).ThenByDescending(r => r.Id).ToList();
    }

    /// <summary>Author of a decision, short: the part of an address before "@" (the planner keeps its name).</summary>
    public static string ShortAuthor(string? author)
    {
        if (string.IsNullOrWhiteSpace(author))
            return "";
        var at = author.IndexOf('@', StringComparison.Ordinal);
        return at > 0 ? author[..at] : author;
    }
}
