using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Entities.Services;

namespace Wilco.Api.Data;

/// <summary>"Ignore" decisions of Health in PostgreSQL.</summary>
public interface IHealthDecisionRepository
{
    /// <summary>Running decisions (not finished yet), oldest first.</summary>
    Task<IReadOnlyList<HealthDecisionDto>> GetOpenAsync(CancellationToken ct);

    /// <summary>Running then finished decisions, most recent first: <paramref name="count" /> at most.</summary>
    Task<IReadOnlyList<HealthDecisionDto>> GetRecentAsync(int count, CancellationToken ct);

    /// <summary>Saves a new decision; returns it with its identifier.</summary>
    Task<HealthDecisionDto> AddAsync(HealthDecisionDto decision, CancellationToken ct);

    /// <summary>
    ///     Ends a still running decision (conditional update: a single end, even if two readings observe it at the same
    ///     time); false if it was already finished or does not exist.
    /// </summary>
    Task<bool> EndAsync(long id, HealthDecisionEnd end, string endedBy, string? note, DateTimeOffset at, CancellationToken ct);
}

internal sealed class HealthDecisionRepository(IDbContextFactory<WilcoDbContext> contexts) : IHealthDecisionRepository
{
    public async Task<IReadOnlyList<HealthDecisionDto>> GetOpenAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.HealthDecisions.AsNoTracking().Where(d => d.EndedAt == null).OrderBy(d => d.Id).ToListAsync(ct);
        return rows.Select(ToDto).ToList();
    }

    public async Task<IReadOnlyList<HealthDecisionDto>> GetRecentAsync(int count, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.HealthDecisions.AsNoTracking()
            .OrderBy(d => d.EndedAt == null ? 0 : 1).ThenByDescending(d => d.Id)
            .Take(Math.Max(1, count))
            .ToListAsync(ct);
        return rows.Select(ToDto).ToList();
    }

    public async Task<HealthDecisionDto> AddAsync(HealthDecisionDto decision, CancellationToken ct)
    {
        var row = new HealthDecisionRow
        {
            Scope = decision.Scope,
            CheckId = decision.Check,
            AlertKey = decision.Key,
            SectionId = decision.SectionId,
            SectionName = Text(decision.SectionName, 100),
            Category = Text(decision.Category, 100) ?? "",
            Title = Text(decision.Title, 1000) ?? "",
            Severity = decision.Severity,
            Items = [.. decision.Items.Select(i => TextRules.Storable(i))],
            Reason = decision.Reason,
            Comment = TextRules.Storable(decision.Comment),
            CreatedBy = Text(decision.CreatedBy, 256) ?? "",
            CreatedAt = decision.CreatedAt,
            ExpiresAt = decision.ExpiresAt
        };
        await using var db = await contexts.CreateDbContextAsync(ct);
        db.HealthDecisions.Add(row);
        await db.SaveChangesAsync(ct);
        return ToDto(row);
    }

    public async Task<bool> EndAsync(long id, HealthDecisionEnd end, string endedBy, string? note, DateTimeOffset at, CancellationToken ct)
    {
        var by = Text(endedBy, 256);
        var text = Text(note, 500);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var updated = await db.HealthDecisions.Where(d => d.Id == id && d.EndedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.EndedAt, (DateTimeOffset?)at).SetProperty(d => d.EndedBy, by).SetProperty(d => d.EndReason, (HealthDecisionEnd?)end)
                .SetProperty(d => d.EndNote, text), ct);
        return updated == 1;
    }

    /// <summary>Text the database accepts, at the size of its column.</summary>
    private static string? Text(string? value, int max) => TextRules.CutOrNull(TextRules.Storable(value), max);

    private static HealthDecisionDto ToDto(HealthDecisionRow row) => new()
    {
        Id = row.Id,
        Scope = row.Scope,
        Check = row.CheckId,
        Key = row.AlertKey,
        SectionId = row.SectionId,
        SectionName = row.SectionName,
        Category = row.Category,
        Title = row.Title,
        Severity = row.Severity,
        Items = row.Items,
        Reason = row.Reason,
        Comment = row.Comment,
        CreatedBy = row.CreatedBy,
        CreatedAt = row.CreatedAt,
        ExpiresAt = row.ExpiresAt,
        EndedAt = row.EndedAt,
        EndedBy = row.EndedBy,
        End = row.EndReason,
        EndNote = row.EndNote
    };
}
