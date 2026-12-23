using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Balloon inflated by "Free the RAM" and not given back yet (see <see cref="RamReclaimInflationRow" />).</summary>
public sealed record RamReclaimInflation(string DatacenterId, int VmId, string Name, long MemoryMb, string JobId, string UserEmail, DateTimeOffset CreatedAt);

/// <summary>Inflated balloons kept in the database: written before inflating, erased on giving back.</summary>
public interface IRamReclaimInflationStore
{
    Task SaveAsync(RamReclaimInflation inflation, CancellationToken ct);
    Task<IReadOnlyList<RamReclaimInflation>> ListAsync(string datacenterId, CancellationToken ct);
    Task RemoveAsync(string datacenterId, int vmId, CancellationToken ct);
}

internal sealed class RamReclaimInflationStore(IDbContextFactory<WilcoDbContext> contexts) : IRamReclaimInflationStore
{
    public async Task SaveAsync(RamReclaimInflation inflation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(inflation);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.RamReclaimInflations.FirstOrDefaultAsync(r => r.DatacenterId == inflation.DatacenterId && r.VmId == inflation.VmId, ct);
        if (row is null)
        {
            row = new RamReclaimInflationRow { DatacenterId = inflation.DatacenterId, VmId = inflation.VmId, Name = "", JobId = "", UserEmail = "" };
            db.RamReclaimInflations.Add(row);
        }

        row.Name = inflation.Name.Length > 128 ? inflation.Name[..128] : inflation.Name;
        row.MemoryMb = inflation.MemoryMb;
        row.JobId = inflation.JobId;
        row.UserEmail = inflation.UserEmail;
        row.CreatedAt = inflation.CreatedAt;
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<RamReclaimInflation>> ListAsync(string datacenterId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.RamReclaimInflations.AsNoTracking().Where(r => r.DatacenterId == datacenterId).OrderBy(r => r.VmId).ToListAsync(ct);
        return [.. rows.Select(r => new RamReclaimInflation(r.DatacenterId, r.VmId, r.Name, r.MemoryMb, r.JobId, r.UserEmail, r.CreatedAt))];
    }

    public async Task RemoveAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.RamReclaimInflations.Where(r => r.DatacenterId == datacenterId && r.VmId == vmId).ExecuteDeleteAsync(ct);
    }
}
