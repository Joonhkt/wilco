using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Notification log: a same notification sent on several channels (same subject, less than a minute apart) fits on one line.
///     Pure core, tested.
/// </summary>
public static class NotificationGrouping
{
    /// <summary>Grouped sendings, in the order received; within a group, the channels are always in the same order (Mail, Teams, Odoo, Webhook).</summary>
    public static IReadOnlyList<IReadOnlyList<NotificationDto>> Group(IEnumerable<NotificationDto> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var groups = new List<List<NotificationDto>>();
        foreach (var item in items)
        {
            var last = groups.Count > 0 ? groups[^1] : null;
            if (last is not null && last[0].Subject == item.Subject && (last[0].CreatedAt - item.CreatedAt).Duration() <= TimeSpan.FromMinutes(1)
                && last.All(n => n.Channel != item.Channel))
                last.Add(item);
            else
                groups.Add([item]);
        }

        return [.. groups.Select(g => (IReadOnlyList<NotificationDto>)[.. g.OrderBy(n => n.Channel)])];
    }

    /// <summary>State of a group: the worst of its sendings (failure, then pending, then sent).</summary>
    public static NotificationStatus Worst(IReadOnlyList<NotificationDto> group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return group.Select(n => n.Status).OrderByDescending(s => s == NotificationStatus.Failed ? 2 : s == NotificationStatus.Sent ? 0 : 1).First();
    }
}
