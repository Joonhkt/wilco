using System.Collections.Concurrent;
using System.Text.Json;
using Entities.Models;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Pending put-back under HA, read again from the database.</summary>
public sealed record HaPutBack(string DatacenterId, int VmId, HaResourceOptions Options, string Origin, string UserEmail, DateTimeOffset CreatedAt);

/// <summary>
///     Register of the VMs taken out of HA by wilco: written before the removal, erased after the put-back. A put-back in
///     progress in this process is "held" (<see cref="Hold" />): neither Health nor the resume at startup touches it.
/// </summary>
public interface IHaPutBackStore
{
    /// <summary>Origin of a removal from HA: repair (VM page, Health, step) or maintenance (taken out for the time of a migration).</summary>
    const string Repair = "repair";

    const string Maintenance = "maintenance";

    Task SaveAsync(string datacenterId, int vmId, HaResourceOptions options, string origin, string userEmail, CancellationToken ct);
    Task<HaPutBack?> GetAsync(string datacenterId, int vmId, CancellationToken ct);
    Task<IReadOnlyList<HaPutBack>> ListAsync(string? datacenterId, CancellationToken ct);
    Task RemoveAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Put-back in progress in this process (removal and put-back, maintenance migration); null: already held elsewhere.</summary>
    IDisposable? Hold(string datacenterId, int vmId);

    bool Held(string datacenterId, int vmId);
}

internal sealed class HaPutBackStore(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time) : IHaPutBackStore
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<(string, int), byte> _Held = new();

    public async Task SaveAsync(string datacenterId, int vmId, HaResourceOptions options, string origin, string userEmail, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.HaPutBacks.FirstOrDefaultAsync(r => r.DatacenterId == datacenterId && r.VmId == vmId, ct);
        if (row is null)
        {
            row = new HaPutBackRow { DatacenterId = datacenterId, VmId = vmId, OptionsJson = "", Origin = origin, UserEmail = userEmail };
            db.HaPutBacks.Add(row);
        }

        row.OptionsJson = JsonSerializer.Serialize(options, _Json);
        row.Origin = origin;
        row.UserEmail = userEmail;
        row.CreatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    public async Task<HaPutBack?> GetAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.HaPutBacks.AsNoTracking().FirstOrDefaultAsync(r => r.DatacenterId == datacenterId && r.VmId == vmId, ct);
        return row is null ? null : ToModel(row);
    }

    public async Task<IReadOnlyList<HaPutBack>> ListAsync(string? datacenterId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.HaPutBacks.AsNoTracking().Where(r => datacenterId == null || r.DatacenterId == datacenterId).OrderBy(r => r.Id).ToListAsync(ct);
        return [.. rows.Select(ToModel)];
    }

    public async Task RemoveAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.HaPutBacks.Where(r => r.DatacenterId == datacenterId && r.VmId == vmId).ExecuteDeleteAsync(ct);
    }

    public IDisposable? Hold(string datacenterId, int vmId) =>
        _Held.TryAdd((datacenterId, vmId), 0) ? new Release(() => _Held.TryRemove((datacenterId, vmId), out _)) : null;

    public bool Held(string datacenterId, int vmId) => _Held.ContainsKey((datacenterId, vmId));

    private static HaPutBack ToModel(HaPutBackRow row) => new(row.DatacenterId, row.VmId,
        JsonSerializer.Deserialize<HaResourceOptions>(row.OptionsJson, _Json) ?? throw new InvalidOperationException($"HA put-back {row.Id}: unreadable options"),
        row.Origin, row.UserEmail, row.CreatedAt);

    private sealed class Release(Action release) : IDisposable
    {
        private int _Done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Done, 1) == 0)
                release();
        }
    }
}
