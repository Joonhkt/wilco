using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Relocations kept in the database: start, progress, end, kept VM and reminder.</summary>
internal interface IRelocationStore
{
    Task<IReadOnlyList<RelocationRow>> AddAsync(IReadOnlyList<RelocationRow> rows, CancellationToken ct);
    Task<RelocationRow?> GetAsync(long id, CancellationToken ct);
    Task<IReadOnlyList<RelocationRow>> GetManyAsync(IReadOnlyCollection<long> ids, CancellationToken ct);
    Task<IReadOnlyList<RelocationRow>> ByJobAsync(string jobId, CancellationToken ct);

    /// <summary>Relocations of which a VM is still kept stopped (original, or copy after a way back).</summary>
    Task<IReadOnlyList<RelocationRow>> KeptAsync(CancellationToken ct);

    /// <summary>Moves waiting or running; whether their job still runs is for the caller to see.</summary>
    Task<IReadOnlyList<RelocationRow>> OpenAsync(CancellationToken ct);

    /// <summary>Moves of these VMs (original or copy in this datacenter) that have not arrived; whether their job still runs is for the caller to see.</summary>
    Task<IReadOnlyList<RelocationRow>> UnfinishedAsync(string datacenterId, IReadOnlyCollection<int> vmIds, CancellationToken ct);

    /// <summary>Numbers of the VMs of this datacenter relocated elsewhere (arrival done): the original is no longer "deleted" there when it disappears.</summary>
    Task<IReadOnlySet<int>> MovedAwayAsync(string sourceId, CancellationToken ct);

    /// <summary>Edits a row (null if it no longer exists).</summary>
    Task<RelocationRow?> UpdateAsync(long id, Action<RelocationRow> change, CancellationToken ct);
}

internal sealed class RelocationStore(IDbContextFactory<WilcoDbContext> contexts) : IRelocationStore, Wilco.Api.Services.IGuestStateKeeper
{
    /// <summary>
    ///     Kept VM ended under its number (deleted, number taken again): the row becomes "deleted", so that no action ("Delete the kept VM",
    ///     "Back", reminder) targets the new VM of the number. Only the rows closed before this end: a VM kept since is the new one.
    /// </summary>
    public async Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        if (vmIds.Count == 0)
            return;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var kept = await db.Relocations.Where(x => (x.State == RelocationState.Done || x.State == RelocationState.Returned
                                                       || (x.State == RelocationState.Failed && x.ReminderAt != null))
                                                   && (x.SourceId == datacenterId || x.DestinationId == datacenterId)).ToListAsync(ct);
        var ended = kept.Where(r => RelocationRules.KeptEnded(r.KeptOnSource ? r.SourceId : r.DestinationId, r.KeptVmId, r.FinishedAt ?? r.StartedAt,
            datacenterId, vmIds, before)).ToList();
        if (ended.Count == 0)
            return;
        ended.ForEach(r => r.State = RelocationState.Deleted);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Nothing here: a gone kept VM is already seen when the lists are read (<c>StillKeptAsync</c>).</summary>
    public Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct) => Task.CompletedTask;

    public async Task<IReadOnlyList<RelocationRow>> AddAsync(IReadOnlyList<RelocationRow> rows, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        db.Relocations.AddRange(rows);
        await db.SaveChangesAsync(ct);
        return rows;
    }

    public async Task<RelocationRow?> GetAsync(long id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Relocations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
    }

    public async Task<IReadOnlyList<RelocationRow>> GetManyAsync(IReadOnlyCollection<long> ids, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Relocations.AsNoTracking().Where(x => ids.Contains(x.Id)).OrderBy(x => x.Id).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<RelocationRow>> OpenAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Relocations.AsNoTracking()
            .Where(x => x.State == RelocationState.Pending || x.State == RelocationState.Running)
            .OrderBy(x => x.Id).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<RelocationRow>> UnfinishedAsync(string datacenterId, IReadOnlyCollection<int> vmIds, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Relocations.AsNoTracking()
            .Where(x => x.State == RelocationState.Pending || x.State == RelocationState.Running || x.State == RelocationState.Failed)
            .Where(x => (x.SourceId == datacenterId && vmIds.Contains(x.VmId)) || (x.DestinationId == datacenterId && vmIds.Contains(x.TargetVmId ?? x.VmId)))
            .OrderByDescending(x => x.Id).ToListAsync(ct);
    }

    public async Task<IReadOnlySet<int>> MovedAwayAsync(string sourceId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var ids = await db.Relocations.AsNoTracking().Where(x => x.SourceId == sourceId && (x.State == RelocationState.Done || x.State == RelocationState.Deleted))
            .Select(x => x.VmId).Distinct().ToListAsync(ct);
        return ids.ToHashSet();
    }

    public async Task<IReadOnlyList<RelocationRow>> ByJobAsync(string jobId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Relocations.AsNoTracking().Where(x => x.JobId == jobId).OrderBy(x => x.Id).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<RelocationRow>> KeptAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Relocations.AsNoTracking().Where(x => x.State == RelocationState.Done || x.State == RelocationState.Returned
                                                                    || (x.State == RelocationState.Failed && x.ReminderAt != null))
            .OrderBy(x => x.Id).ToListAsync(ct);
    }

    public async Task<RelocationRow?> UpdateAsync(long id, Action<RelocationRow> change, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Relocations.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null)
            return null;
        change(row);
        await db.SaveChangesAsync(ct);
        return row;
    }
}
