using Entities.Models;

namespace Wilco.Api.Integrations;

/// <summary>Summary of the notification log (Integrations page): counters per channel and per outcome, over a sliding period.</summary>
internal static class NotificationSummary
{
    /// <summary>
    ///     Summary from the grouped counts (channel, outcome, number): the three channels, always, in the order of the enumeration (zero
    ///     for a channel that attempted nothing); several rows of the same pair add up, a negative number is ignored.
    /// </summary>
    public static NotificationSummaryDto Build(int days, DateTimeOffset from, IEnumerable<(NotificationChannel Channel, NotificationStatus Status, int Count)> counts)
    {
        var grouped = counts.Where(c => c.Count > 0).ToLookup(c => c.Channel);
        return new NotificationSummaryDto
        {
            Days = days,
            From = from,
            Channels = Enum.GetValues<NotificationChannel>().Select(channel => new NotificationChannelCountDto
            {
                Channel = channel,
                Sent = grouped[channel].Where(c => c.Status == NotificationStatus.Sent).Sum(c => c.Count),
                Failed = grouped[channel].Where(c => c.Status == NotificationStatus.Failed).Sum(c => c.Count),
                Disabled = grouped[channel].Where(c => c.Status == NotificationStatus.Disabled).Sum(c => c.Count)
            }).ToList()
        };
    }

    /// <summary>Subject of the tests ("Send a test" of each channel, webhooks included): kept in the log, never counted in the summary.</summary>
    public const string TestEntityType = AuditEntityTypes.Integration;

    /// <summary>A test row? It stays in the log but counts neither in "sent" nor in "failures".</summary>
    public static bool IsTest(string? entityType) => entityType == TestEntityType;

    /// <summary>Start of the period: now minus the number of days (at least one).</summary>
    public static DateTimeOffset Start(DateTimeOffset now, int days) => now.AddDays(-Math.Max(1, days));
}
