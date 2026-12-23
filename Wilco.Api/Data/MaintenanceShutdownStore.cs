using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>VM shut down by a maintenance and not started again yet: its node, its name, the job that shut it down.</summary>
public sealed record MaintenanceShutdownRecord(string DatacenterId, string Node, int VmId, string Name, string JobId, DateTimeOffset CreatedAt);

/// <summary>VMs shut down by a maintenance, noted on their node (like evacuations): an interrupted job no longer forgets them.</summary>
public interface IMaintenanceShutdownStore
{
    /// <summary>VM shut down by this job on this node; already noted and not started again: nothing more.</summary>
    Task AddAsync(string datacenterId, string node, int vmId, string name, string jobId, CancellationToken ct);

    /// <summary>VMs shut down on this node and not started again yet (one row per VM).</summary>
    Task<IReadOnlyList<MaintenanceShutdownRecord>> PendingAsync(string datacenterId, string node, CancellationToken ct);

    /// <summary>VM started again (or found running): nothing left to do for it.</summary>
    Task MarkRestartedAsync(string datacenterId, int vmId, CancellationToken ct);
}

internal sealed class MaintenanceShutdownStore(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time) : IMaintenanceShutdownStore
{
    public async Task AddAsync(string datacenterId, string node, int vmId, string name, string jobId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.MaintenanceShutdowns.AnyAsync(s => s.DatacenterId == datacenterId && s.VmId == vmId && s.RestartedAt == null, ct))
            return;
        db.MaintenanceShutdowns.Add(new MaintenanceShutdownRow
        {
            DatacenterId = datacenterId, Node = node, VmId = vmId, Name = name, JobId = jobId, CreatedAt = time.GetUtcNow()
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<MaintenanceShutdownRecord>> PendingAsync(string datacenterId, string node, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.MaintenanceShutdowns.AsNoTracking()
            .Where(s => s.DatacenterId == datacenterId && s.Node == node && s.RestartedAt == null).OrderBy(s => s.VmId).ThenByDescending(s => s.Id).ToListAsync(ct);
        return [.. rows.DistinctBy(s => s.VmId).Select(s => new MaintenanceShutdownRecord(s.DatacenterId, s.Node, s.VmId, s.Name, s.JobId, s.CreatedAt))];
    }

    public async Task MarkRestartedAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var now = time.GetUtcNow();
        await db.MaintenanceShutdowns.Where(s => s.DatacenterId == datacenterId && s.VmId == vmId && s.RestartedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.RestartedAt, now), ct);
    }
}
