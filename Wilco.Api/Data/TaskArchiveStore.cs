using System.Globalization;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Archive tasks to read: of these datacenters or PBS, older than the marker, at most <see cref="Limit" />.</summary>
public sealed record TaskArchiveQuery(IReadOnlyList<DatacenterRecord> Endpoints, TaskCursor? Older, int Limit)
{
    /// <summary>Targeted VM (Tasks tab of a VM), null: all.</summary>
    public int? VmId { get; init; }

    /// <summary>Tasks started after this moment (excluded).</summary>
    public DateTimeOffset? After { get; init; }

    /// <summary>Tasks started up to this moment (included).</summary>
    public DateTimeOffset? UpTo { get; init; }

    /// <summary>Retained state (Health: failed tasks), null: all.</summary>
    public TaskState? State { get; init; }
}

/// <summary>Archive of the Proxmox tasks (<see cref="TaskArchiveRules" />): kept finished tasks, and collection of each node.</summary>
public interface ITaskArchiveStore
{
    Task<TaskArchiveCursor> GetCursorAsync(string endpointId, string node, CancellationToken ct);
    Task SaveCursorAsync(string endpointId, string node, TaskArchiveCursor cursor, CancellationToken ct);

    /// <summary>Adds the finished tasks not kept yet; returns the number added.</summary>
    Task<int> AddAsync(string endpointId, IReadOnlyList<TaskDto> tasks, CancellationToken ct);

    /// <summary>Kept tasks, most recent first (start, then UPID).</summary>
    Task<IReadOnlyList<TaskDto>> PageAsync(TaskArchiveQuery query, CancellationToken ct);

    /// <summary>Successful "Deletion" tasks kept for a VM, most recent first.</summary>
    Task<IReadOnlyList<TaskDto>> DestroysAsync(DatacenterRecord datacenter, int vmId, int count, CancellationToken ct);

    /// <summary>Last successful "Deletion" kept for each VMID of a datacenter.</summary>
    Task<IReadOnlyList<TaskDto>> LastDestroysAsync(DatacenterRecord datacenter, CancellationToken ct);

    /// <summary>Removes the tasks started before this date; returns the number removed.</summary>
    Task<int> PurgeAsync(DateTimeOffset before, CancellationToken ct);
}

internal sealed class TaskArchiveStore(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time, ILogger<TaskArchiveStore> logger) : ITaskArchiveStore
{
    public async Task<TaskArchiveCursor> GetCursorAsync(string endpointId, string node, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.TaskArchiveCursors.AsNoTracking().FirstOrDefaultAsync(x => x.EndpointId == endpointId && x.Node == node, ct);
        return row is null ? TaskArchiveCursor.Empty : new TaskArchiveCursor(row.Since, row.Oldest, row.BackfillDone);
    }

    public async Task SaveCursorAsync(string endpointId, string node, TaskArchiveCursor cursor, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.TaskArchiveCursors.FindAsync([endpointId, node], ct);
        if (row is null)
        {
            row = new TaskArchiveCursorRow { EndpointId = endpointId, Node = node };
            db.TaskArchiveCursors.Add(row);
        }

        row.Since = cursor.Since;
        row.Oldest = cursor.Oldest;
        row.BackfillDone = cursor.BackfillDone;
        row.UpdatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    public async Task<int> AddAsync(string endpointId, IReadOnlyList<TaskDto> tasks, CancellationToken ct)
    {
        if (tasks.Count == 0)
            return 0;
        try
        {
            return await InsertAsync(endpointId, tasks, ct);
        }
        catch (DbUpdateException ex)
        {
            // Same task added between the reading of the known UPIDs and the write (two collections at once): a second pass leaves them out.
            logger.LogDebug(ex, "Archive des tâches de {Endpoint} : doublon écarté, nouvel essai", endpointId);
            return await InsertAsync(endpointId, tasks, ct);
        }
    }

    private async Task<int> InsertAsync(string endpointId, IReadOnlyList<TaskDto> tasks, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var upids = tasks.Select(t => t.Upid).Distinct(StringComparer.Ordinal).ToList();
        var known = (await db.ArchivedTasks.AsNoTracking().Where(x => x.EndpointId == endpointId && upids.Contains(x.Upid)).Select(x => x.Upid).ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);
        var fresh = TaskArchiveRules.Fresh(tasks, known);
        db.ArchivedTasks.AddRange(fresh.Select(t => ToRow(endpointId, t)));
        await db.SaveChangesAsync(ct);
        return fresh.Count;
    }

    public async Task<IReadOnlyList<TaskDto>> PageAsync(TaskArchiveQuery query, CancellationToken ct)
    {
        if (query.Endpoints.Count == 0 || query.Limit <= 0)
            return [];
        var endpoints = query.Endpoints.GroupBy(e => e.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var ids = endpoints.Keys.ToList();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = db.ArchivedTasks.AsNoTracking().Where(x => ids.Contains(x.EndpointId));
        if (query.VmId is { } vmId)
            rows = rows.Where(x => x.VmId == vmId);
        if (query.After is { } after)
            rows = rows.Where(x => x.StartedAt > after);
        if (query.UpTo is { } upTo)
            rows = rows.Where(x => x.StartedAt <= upTo);
        if (query.State is { } state)
            rows = rows.Where(x => x.State == state);
        if (query.Older is { } older)
        {
            var before = DateTimeOffset.FromUnixTimeSeconds(older.Before);
            // Comparison translated into SQL; the column has "C" collation: ordinal, like TaskArchiveRules.IsOlder.
#pragma warning disable CA1309
            rows = rows.Where(x => x.StartedAt < before || (x.StartedAt == before && string.Compare(x.Upid, older.Upid) < 0));
#pragma warning restore CA1309
        }

        var list = await rows.OrderByDescending(x => x.StartedAt).ThenByDescending(x => x.Upid).Take(query.Limit).ToListAsync(ct);
        return [.. list.Select(r => ToDto(endpoints[r.EndpointId], r))];
    }

    public async Task<IReadOnlyList<TaskDto>> DestroysAsync(DatacenterRecord datacenter, int vmId, int count, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await Destroys(db, datacenter.Id).Where(x => x.VmId == vmId).OrderByDescending(x => x.StartedAt).Take(count).ToListAsync(ct);
        return [.. rows.Select(r => ToDto(datacenter, r))];
    }

    public async Task<IReadOnlyList<TaskDto>> LastDestroysAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await Destroys(db, datacenter.Id).Where(x => x.VmId != null).ToListAsync(ct);
        return [.. rows.GroupBy(r => r.VmId).Select(g => g.MaxBy(r => r.StartedAt)!).Select(r => ToDto(datacenter, r))];
    }

    public async Task<int> PurgeAsync(DateTimeOffset before, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.ArchivedTasks.Where(x => x.StartedAt < before).ExecuteDeleteAsync(ct);
    }

    private static IQueryable<ArchivedTaskRow> Destroys(WilcoDbContext db, string endpointId)
    {
        var types = GuestTaskHistory.DestroyTypes.ToList();
        return db.ArchivedTasks.AsNoTracking()
            .Where(x => x.EndpointId == endpointId && types.Contains(x.Type) && (x.State == TaskState.Ok
                || (x.State == TaskState.Warning && (x.ExitStatus == null || !x.ExitStatus.Contains(TaskExitRules.InterruptedBySignal)))));
    }

    private static ArchivedTaskRow ToRow(string endpointId, TaskDto task) => new()
    {
        EndpointId = endpointId,
        Upid = TextRules.Storable(task.Upid),
        Node = Text(task.Node, 128),
        Type = Text(task.Type, 64),
        TargetId = Text(task.TargetId, 256),
        VmId = task.EndpointKind == EndpointKind.Pve && int.TryParse(task.TargetId, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId) ? vmId : null,
        TargetName = Text(task.TargetName, 256),
        ProxmoxUser = Text(task.ProxmoxUser, 256),
        StartedAt = task.StartedAt,
        EndedAt = task.EndedAt,
        State = task.State,
        ExitStatus = Text(task.ExitStatus, 1024)
    };

    /// <summary>Text the database accepts, at the size of its column: a single refused task would lose the whole batch.</summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    private static string? Text(string? value, int max) => TextRules.CutOrNull(TextRules.Storable(value), max);

    private static TaskDto ToDto(DatacenterRecord endpoint, ArchivedTaskRow row) => new()
    {
        Upid = row.Upid,
        DatacenterId = endpoint.Id,
        DatacenterName = endpoint.Name,
        EndpointKind = endpoint.Kind,
        Node = row.Node,
        Type = row.Type,
        TargetId = row.TargetId,
        TargetName = row.TargetName,
        ProxmoxUser = row.ProxmoxUser,
        StartedAt = row.StartedAt,
        EndedAt = row.EndedAt,
        State = row.State,
        ExitStatus = row.ExitStatus
    };
}
