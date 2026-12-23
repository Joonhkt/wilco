using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Services;
using Wilco.Api.Integrations;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Notification log: each attempt (sent, failed or channel not configured), append-only.</summary>
public interface INotificationLog
{
    /// <summary>Writes an attempt and returns its identifier. Never throws: a write failure is logged (null).</summary>
    Task<long?> AddAsync(NotificationDto entry);

    Task<NotificationPage> QueryAsync(NotificationQuery query, CancellationToken ct);

    /// <summary>Attempts since <paramref name="from" />, counted per channel and per outcome (summary of the Integrations page).</summary>
    Task<IReadOnlyList<(NotificationChannel Channel, NotificationStatus Status, int Count)>> CountAsync(DateTimeOffset from, CancellationToken ct);
}

internal sealed class NotificationLog(IDbContextFactory<WilcoDbContext> contexts, ISettingsService settings, ILogger<NotificationLog> logger)
    : INotificationLog
{
    private int MaxPageSize => (int)Math.Max(1, settings.GetInteger(NotificationsSettings.JournalPageMax));

    /// <summary>Body kept in the log (a longer message is truncated).</summary>
    internal const int MaxBodyLength = 20_000;

    public async Task<long?> AddAsync(NotificationDto entry)
    {
        var row = new NotificationRow
        {
            CreatedAt = entry.CreatedAt.ToUniversalTime(),
            Channel = entry.Channel,
            Recipient = Truncate(entry.Recipient, 1000) ?? "",
            Subject = Truncate(entry.Subject, 300) ?? "",
            Body = Truncate(entry.Body, MaxBodyLength) ?? "",
            Status = entry.Status,
            Error = Truncate(entry.Error, 2000),
            Reference = Truncate(entry.Reference, 100),
            ReferenceUrl = Truncate(entry.ReferenceUrl, 1000),
            EntityType = Truncate(entry.EntityType, 40),
            EntityId = Truncate(entry.EntityId, 100),
            Link = Truncate(entry.Link, 1000),
            AuthorId = Truncate(entry.AuthorId, 200) ?? "",
            AuthorName = Truncate(entry.AuthorName, 200) ?? "",
            DurationMs = entry.DurationMs
        };

        try
        {
            // No cancellation: the attempt must be written even if the caller has given up.
            await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
            db.Notifications.Add(row);
            await db.SaveChangesAsync(CancellationToken.None);
            return row.Id;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Écriture du journal des notifications impossible ({Channel} vers {Recipient} : {Status})", entry.Channel, entry.Recipient,
                entry.Status);
            return null;
        }
    }

    public async Task<NotificationPage> QueryAsync(NotificationQuery query, CancellationToken ct)
    {
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = db.Notifications.AsNoTracking();

        // Multiple-choice filters: the old single-value parameter and the list add up; a row passes if it carries one of the values.
        var channels = FilterValues.Merge(query.Channel, query.Channels);
        if (channels.Count > 0)
            rows = rows.Where(n => channels.Contains(n.Channel));
        var statuses = FilterValues.Merge(query.Status, query.Statuses);
        if (statuses.Count > 0)
            rows = rows.Where(n => statuses.Contains(n.Status));
        if (query.From is { } from)
        {
            var fromUtc = from.ToUniversalTime();
            rows = rows.Where(n => n.CreatedAt >= fromUtc);
        }

        if (query.To is { } to)
        {
            var toUtc = to.ToUniversalTime();
            rows = rows.Where(n => n.CreatedAt < toUtc);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = SqlLike.Contains(query.Search);
            rows = rows.Where(n => EF.Functions.ILike(n.Recipient, pattern, "\\") || EF.Functions.ILike(n.Subject, pattern, "\\")
                                   || EF.Functions.ILike(n.AuthorName, pattern, "\\")
                                   || (n.Reference != null && EF.Functions.ILike(n.Reference, pattern, "\\")));
        }

        if (query.Before is { } before)
            rows = rows.Where(n => n.Id < before);

        // One row more than the page: its presence says whether there are any left, without COUNT(*).
        var items = await rows.OrderByDescending(n => n.Id).Take(pageSize + 1).Select(n => new NotificationDto
        {
            Id = n.Id,
            CreatedAt = n.CreatedAt,
            Channel = n.Channel,
            Recipient = n.Recipient,
            Subject = n.Subject,
            Body = n.Body,
            Status = n.Status,
            Error = n.Error,
            Reference = n.Reference,
            ReferenceUrl = n.ReferenceUrl,
            EntityType = n.EntityType,
            EntityId = n.EntityId,
            Link = n.Link,
            AuthorId = n.AuthorId,
            AuthorName = n.AuthorName,
            DurationMs = n.DurationMs
        }).ToListAsync(ct);

        var hasMore = items.Count > pageSize;
        if (hasMore)
            items.RemoveAt(items.Count - 1);
        return new NotificationPage { Items = items, NextCursor = hasMore ? items[^1].Id : null };
    }

    public async Task<IReadOnlyList<(NotificationChannel Channel, NotificationStatus Status, int Count)>> CountAsync(DateTimeOffset from,
        CancellationToken ct)
    {
        var fromUtc = from.ToUniversalTime();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.Notifications.AsNoTracking().Where(n => n.CreatedAt >= fromUtc)
            .Where(n => n.EntityType == null || n.EntityType != NotificationSummary.TestEntityType)
            .GroupBy(n => new { n.Channel, n.Status })
            .Select(g => new { g.Key.Channel, g.Key.Status, Count = g.Count() })
            .ToListAsync(ct);
        return rows.Select(r => (r.Channel, r.Status, r.Count)).ToList();
    }

    private static string? Truncate(string? value, int max) => value is null || value.Length <= max ? value : value[..(max - 1)] + "…";
}
