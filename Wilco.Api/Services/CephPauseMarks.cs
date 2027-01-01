using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     Who set noout when Ceph is put into maintenance: wilco (removed without asking on resume) or already there before it (question on
///     resume). Unreadable database: "not set by wilco", so the question is asked (never remove wrongly).
/// </summary>
public interface ICephPauseMarks
{
    /// <summary>noout set by wilco during a maintenance or a single flag.</summary>
    Task<bool> NooutSetByWilcoAsync(string datacenterId, CancellationToken ct);

    /// <summary>When wilco last set noout (or was about to); null: not set by wilco, or unreadable database.</summary>
    Task<DateTimeOffset?> NooutSetByWilcoAtAsync(string datacenterId, CancellationToken ct);

    /// <summary>
    ///     Records a setting of noout: <paramref name="wasSet" /> true (already set before), the existing mark is kept or created "not set by
    ///     wilco"; false, wilco sets it and the mark becomes "set by wilco". Never throws.
    /// </summary>
    Task RecordAsync(string datacenterId, bool wasSet, CancellationToken ct);

    /// <summary>Forgets the mark (noout removed). Never throws.</summary>
    Task ClearAsync(string datacenterId, CancellationToken ct);
}

internal sealed class CephPauseMarks(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time, ILogger<CephPauseMarks> logger) : ICephPauseMarks
{
    public async Task<bool> NooutSetByWilcoAsync(string datacenterId, CancellationToken ct)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            return await db.CephPauseMarks.AsNoTracking().AnyAsync(m => m.DatacenterId == datacenterId && m.NooutSetByWilco, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Ceph : marque du noout de {Datacenter} illisible", datacenterId);
            return false;
        }
    }

    public async Task<DateTimeOffset?> NooutSetByWilcoAtAsync(string datacenterId, CancellationToken ct)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            return await db.CephPauseMarks.AsNoTracking().Where(m => m.DatacenterId == datacenterId && m.NooutSetByWilco)
                .Select(m => (DateTimeOffset?)m.SetAt).FirstOrDefaultAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Ceph : marque du noout de {Datacenter} illisible", datacenterId);
            return null;
        }
    }

    public async Task RecordAsync(string datacenterId, bool wasSet, CancellationToken ct)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var row = await db.CephPauseMarks.FirstOrDefaultAsync(m => m.DatacenterId == datacenterId, ct);
            if (row is null)
                db.CephPauseMarks.Add(row = new CephPauseMarkRow { DatacenterId = datacenterId, NooutSetByWilco = !wasSet, SetAt = time.GetUtcNow() });
            else if (!wasSet)
                (row.NooutSetByWilco, row.SetAt) = (true, time.GetUtcNow());
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Ceph : marque du noout de {Datacenter} non écrite", datacenterId);
        }
    }

    public async Task ClearAsync(string datacenterId, CancellationToken ct)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            await db.CephPauseMarks.Where(m => m.DatacenterId == datacenterId).ExecuteDeleteAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Ceph : marque du noout de {Datacenter} non effacée", datacenterId);
        }
    }
}
