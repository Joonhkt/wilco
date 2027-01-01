using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>VM stopped by wilco during an operation and not started again yet: its name, its node, the job that stopped it.</summary>
public sealed record GuestStopRecord(string DatacenterId, int VmId, string Name, string Node, string? JobId, DateTimeOffset CreatedAt);

/// <summary>VMs stopped by an operation of wilco: noted before the stop, a restart of wilco no longer forgets them.</summary>
public interface IGuestStopStore
{
    /// <summary>About to stop this VM (already noted: the latest job counts).</summary>
    Task AddAsync(GuestStopRecord stop, CancellationToken ct);

    /// <summary>VMs still noted, the oldest first; some may have been started again outside wilco.</summary>
    Task<IReadOnlyList<GuestStopRecord>> PendingAsync(CancellationToken ct);

    /// <summary>VM started again, or left off on purpose: nothing left to do for it.</summary>
    Task CloseAsync(string datacenterId, int vmId, CancellationToken ct);
}

internal sealed class GuestStopStore(IDbContextFactory<WilcoDbContext> contexts) : IGuestStopStore
{
    public async Task AddAsync(GuestStopRecord stop, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stop);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.GuestStops.FirstOrDefaultAsync(s => s.DatacenterId == stop.DatacenterId && s.VmId == stop.VmId, ct);
        if (row is null)
            db.GuestStops.Add(row = new GuestStopRow { DatacenterId = stop.DatacenterId, VmId = stop.VmId, Name = stop.Name, Node = stop.Node });
        (row.Name, row.Node, row.JobId, row.CreatedAt) = (stop.Name, stop.Node, stop.JobId, stop.CreatedAt);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<GuestStopRecord>> PendingAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.GuestStops.AsNoTracking().OrderBy(s => s.CreatedAt)
            .Select(s => new GuestStopRecord(s.DatacenterId, s.VmId, s.Name, s.Node, s.JobId, s.CreatedAt)).ToListAsync(ct);
    }

    public async Task CloseAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.GuestStops.Where(s => s.DatacenterId == datacenterId && s.VmId == vmId).ExecuteDeleteAsync(ct);
    }
}
