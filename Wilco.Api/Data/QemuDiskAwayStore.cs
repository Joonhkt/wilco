using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Disk gone to a temporary storage, to put back on <see cref="Storage" />.</summary>
public sealed record QemuDiskAway(string DatacenterId, int VmId, string Disk, string Storage, string Temporary, DateTimeOffset CreatedAt);

/// <summary>
///     Register of the small Ceph disks moved then put back by "Relaunch by migration": written before they leave, erased after they return.
///     A remaining row survives an API restart: the tool's preview offers to "Put back in place" it.
/// </summary>
public interface IQemuDiskAwayStore
{
    Task SaveAsync(string datacenterId, int vmId, string disk, string storage, string temporary, CancellationToken ct);
    Task<IReadOnlyList<QemuDiskAway>> ListAsync(string datacenterId, CancellationToken ct);
    Task RemoveAsync(string datacenterId, int vmId, string disk, CancellationToken ct);
}

internal sealed class QemuDiskAwayStore(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time) : IQemuDiskAwayStore
{
    public async Task SaveAsync(string datacenterId, int vmId, string disk, string storage, string temporary, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.QemuDisksAway.FirstOrDefaultAsync(r => r.DatacenterId == datacenterId && r.VmId == vmId && r.Disk == disk, ct);
        if (row is null)
        {
            row = new QemuDiskAwayRow { DatacenterId = datacenterId, VmId = vmId, Disk = disk, Storage = storage, Temporary = temporary };
            db.QemuDisksAway.Add(row);
        }

        row.Storage = storage;
        row.Temporary = temporary;
        row.CreatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<QemuDiskAway>> ListAsync(string datacenterId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.QemuDisksAway.AsNoTracking().Where(r => r.DatacenterId == datacenterId).OrderBy(r => r.VmId).ThenBy(r => r.Disk).ToListAsync(ct);
        return [.. rows.Select(r => new QemuDiskAway(r.DatacenterId, r.VmId, r.Disk, r.Storage, r.Temporary, r.CreatedAt))];
    }

    public async Task RemoveAsync(string datacenterId, int vmId, string disk, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.QemuDisksAway.Where(r => r.DatacenterId == datacenterId && r.VmId == vmId && r.Disk == disk).ExecuteDeleteAsync(ct);
    }
}
