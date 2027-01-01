using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Executions of the health checks in PostgreSQL. The HealthService memory remains the reference; the database survives restarts.</summary>
public interface IHealthRunRepository
{
    /// <summary>Writes a finished execution and its blocks; returns its identifier.</summary>
    Task<long> AddAsync(HealthRunDto run, IReadOnlyList<HealthSectionDto> sections, CancellationToken ct);

    /// <summary>
    ///     What is needed to rebuild the last result: the last complete execution and those after it (blocks run again alone), from the
    ///     oldest to the most recent; without a complete execution, all those kept.
    /// </summary>
    Task<IReadOnlyList<(HealthRunDto Run, IReadOnlyList<HealthSectionDto> Sections)>> LoadLatestAsync(CancellationToken ct);

    /// <summary>Most recent executions first, without their blocks.</summary>
    Task<IReadOnlyList<HealthRunDto>> GetHistoryAsync(int count, CancellationToken ct);

    /// <summary>Most recent executions first, with their blocks (history reduced to the scope of a restricted caller).</summary>
    Task<IReadOnlyList<(HealthRunDto Run, IReadOnlyList<HealthSectionDto> Sections)>> GetHistoryWithSectionsAsync(int count, CancellationToken ct);

    /// <summary>
    ///     Keeps only the <paramref name="keep" /> most recent executions, and in any case the last complete one and those after it
    ///     (the last result must remain rebuildable); returns the number deleted.
    /// </summary>
    Task<int> PurgeAsync(int keep, CancellationToken ct);
}

internal sealed class HealthRunRepository(IDbContextFactory<WilcoDbContext> contexts) : IHealthRunRepository
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web) { Converters = { new StorableTextConverter() } };

    public async Task<long> AddAsync(HealthRunDto run, IReadOnlyList<HealthSectionDto> sections, CancellationToken ct)
    {
        var row = new HealthRunRow
        {
            StartedAt = run.StartedAt,
            FinishedAt = run.FinishedAt ?? run.StartedAt,
            Trigger = run.Trigger,
            RequestedBy = Truncate(run.RequestedBy, 200),
            IsFull = run.IsFull,
            TargetsJson = run.Targets is null ? null : JsonSerializer.Serialize(run.Targets, _Json),
            Total = run.Total,
            Critical = run.Critical,
            Warnings = run.Warnings,
            Infos = run.Infos,
            Errors = run.Errors,
            SectionsJson = JsonSerializer.Serialize(sections, _Json)
        };
        await using var db = await contexts.CreateDbContextAsync(ct);
        db.HealthRuns.Add(row);
        await db.SaveChangesAsync(ct);
        return row.Id;
    }

    public async Task<IReadOnlyList<(HealthRunDto Run, IReadOnlyList<HealthSectionDto> Sections)>> LoadLatestAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var lastFull = await db.HealthRuns.AsNoTracking().Where(r => r.IsFull).OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id)
            .Select(r => (DateTimeOffset?)r.StartedAt).FirstOrDefaultAsync(ct);
        var query = db.HealthRuns.AsNoTracking();
        if (lastFull is { } since)
            query = query.Where(r => r.StartedAt >= since);
        var rows = await query.OrderBy(r => r.StartedAt).ThenBy(r => r.Id).ToListAsync(ct);
        return rows.Select(r => (ToDto(r), Sections(r.SectionsJson))).ToList();
    }

    public async Task<IReadOnlyList<HealthRunDto>> GetHistoryAsync(int count, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Without the blocks (heavy column): only the header of each execution.
        var rows = await db.HealthRuns.AsNoTracking().OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Take(Math.Max(1, count))
            .Select(r => new HealthRunRow
            {
                Id = r.Id, StartedAt = r.StartedAt, FinishedAt = r.FinishedAt, Trigger = r.Trigger, RequestedBy = r.RequestedBy, IsFull = r.IsFull,
                TargetsJson = r.TargetsJson, Total = r.Total, Critical = r.Critical, Warnings = r.Warnings, Infos = r.Infos, Errors = r.Errors
            })
            .ToListAsync(ct);
        return rows.Select(ToDto).ToList();
    }

    public async Task<IReadOnlyList<(HealthRunDto Run, IReadOnlyList<HealthSectionDto> Sections)>> GetHistoryWithSectionsAsync(int count, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.HealthRuns.AsNoTracking().OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Take(Math.Max(1, count)).ToListAsync(ct);
        return rows.Select(r => (ToDto(r), Sections(r.SectionsJson))).ToList();
    }

    public async Task<int> PurgeAsync(int keep, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var lastFull = await db.HealthRuns.Where(r => r.IsFull).OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id)
            .Select(r => (DateTimeOffset?)r.StartedAt).FirstOrDefaultAsync(ct);
        var old = db.HealthRuns.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Skip(Math.Max(1, keep));
        if (lastFull is { } full)
            old = old.Where(r => r.StartedAt < full);
        var ids = await old.Select(r => r.Id).ToListAsync(ct);
        return ids.Count == 0 ? 0 : await db.HealthRuns.Where(r => ids.Contains(r.Id)).ExecuteDeleteAsync(ct);
    }

    private static HealthRunDto ToDto(HealthRunRow row) => new()
    {
        Id = row.Id,
        StartedAt = row.StartedAt,
        FinishedAt = row.FinishedAt,
        Trigger = row.Trigger,
        RequestedBy = row.RequestedBy,
        Targets = row.IsFull ? null : Deserialize<List<HealthTargetDto>>(row.TargetsJson) ?? [],
        Total = row.Total,
        Done = row.Total,
        Critical = row.Critical,
        Warnings = row.Warnings,
        Infos = row.Infos,
        Errors = row.Errors
    };

    private static IReadOnlyList<HealthSectionDto> Sections(string json) => Deserialize<List<HealthSectionDto>>(json) ?? [];

    // An unreadable row (written by another version) must not prevent the API from starting: it is ignored.
    private static T? Deserialize<T>(string? json) where T : class
    {
        if (string.IsNullOrEmpty(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<T>(json, _Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Truncate(string? value, int max) => TextRules.CutOrNull(TextRules.Storable(value), max);
}
