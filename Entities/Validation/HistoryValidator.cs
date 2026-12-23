using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Validation;

/// <summary>
///     Filters of the job history, the audit log and the notification log, shared by the UI and the API (which
///     always revalidates).
/// </summary>
public static class HistoryValidator
{
    /// <summary>Maximum length of a text filter (title, requester, user, search).</summary>
    public const int MaxTextLength = 200;

    /// <summary>Maximum length of a correlation ID (the API accepts an X-Correlation-ID of 64 characters).</summary>
    public const int MaxCorrelationLength = 100;

    /// <summary>
    ///     Values at most in a multiple-choice filter (tools, states, datacenters, modules, actions, types): far more than the
    ///     known values of each, few enough to keep a reasonable request address.
    /// </summary>
    public const int MaxFilterValues = 200;

    public static string? Jobs(JobQuery query) =>
        Period(query.From, query.To)
        ?? Values(query.Tools?.Count, query.States?.Count, query.DatacenterIds?.Count)
        ?? (TooLong(query.Search) || TooLong(query.RequestedBy) || TooLong(query.Tool) || TooLong(query.DatacenterId) || AnyTooLong(query.Tools) ||
            AnyTooLong(query.DatacenterIds)
            ? Messages.Jobs_Validation_Text
            : null);

    public static string? Audit(AuditQuery query) =>
        Period(query.From, query.To)
        ?? (query.CorrelationId is { Length: > MaxCorrelationLength } ? Messages.Jobs_Validation_Correlation : null)
        ?? Values(query.Modules?.Count, query.Actions?.Count, query.EntityTypes?.Count, query.DatacenterIds?.Count, query.Roles?.Count)
        ?? (TooLong(query.User) || TooLong(query.EntityId) || TooLong(query.Search) || TooLong(query.Module) || TooLong(query.Action) || TooLong(query.EntityType) ||
            TooLong(query.DatacenterId) || AnyTooLong(query.Modules) || AnyTooLong(query.Actions) || AnyTooLong(query.EntityTypes) ||
            AnyTooLong(query.DatacenterIds) || AnyTooLong(query.Roles)
            ? Messages.Jobs_Validation_Text
            : null);

    /// <summary>Notification log: period in order, not too many channels or statuses checked, search of 200 characters at most.</summary>
    public static string? Notifications(NotificationQuery query) =>
        Period(query.From, query.To)
        ?? Values(query.Channels?.Count, query.Statuses?.Count)
        ?? (TooLong(query.Search) ? Messages.Notifications_Validation_Text : null);

    private static string? Period(DateTimeOffset? from, DateTimeOffset? to) =>
        from is { } start && to is { } end && start >= end ? Messages.Jobs_Validation_Period : null;

    // Too many values checked in one of the multiple-choice filters.
    private static string? Values(params ReadOnlySpan<int?> counts)
    {
        foreach (var count in counts)
            if (count > MaxFilterValues)
                return string.Format(CultureInfo.CurrentCulture, Messages.Listes_Validation_TooManyValues, MaxFilterValues);
        return null;
    }

    private static bool TooLong(string? value) => value is { Length: > MaxTextLength };

    private static bool AnyTooLong(IEnumerable<string>? values) => values is not null && values.Any(TooLong);
}
