using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Port seen in a VM: first and last reading that saw it, first one that saw it absent (null as long as it listens).</summary>
public sealed record GuestServicePortSeen(int Port, string Name, DateTimeOffset FirstSeen, DateTimeOffset LastSeen, DateTimeOffset? GoneAt = null);

/// <summary>Ports seen in the VMs ("new", "gone" of the Services page).</summary>
public interface IGuestServicePortRepository
{
    /// <summary>
    ///     Notes a successful reading of a VM: present ports (seen now, first time kept), absent ports left at their last
    ///     reading (the first reading that sees them absent noted), never forgotten (no purge); returns all the known ports of the VM.
    /// </summary>
    Task<IReadOnlyList<GuestServicePortSeen>> RecordAsync(string datacenterId, int vmId, IReadOnlyList<(int Port, string Name)> present, DateTimeOffset now,
        CancellationToken ct);
}

internal sealed class GuestServicePortRepository(IDbContextFactory<WilcoDbContext> contexts) : IGuestServicePortRepository
{
    public async Task<IReadOnlyList<GuestServicePortSeen>> RecordAsync(string datacenterId, int vmId, IReadOnlyList<(int Port, string Name)> present,
        DateTimeOffset now, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.GuestServicePorts.Where(r => r.DatacenterId == datacenterId && r.VmId == vmId).ToListAsync(ct);
        foreach (var (port, name) in present)
        {
            if (rows.FirstOrDefault(r => r.Port == port) is { } row)
            {
                row.Name = name;
                row.LastSeen = now;
                row.GoneAt = null;
            }
            else
            {
                var added = new GuestServicePortRow { DatacenterId = datacenterId, VmId = vmId, Port = port, Name = name, FirstSeen = now, LastSeen = now };
                db.GuestServicePorts.Add(added);
                rows.Add(added);
            }
        }

        foreach (var row in rows.Where(r => r.LastSeen < now && r.GoneAt is null))
            row.GoneAt = now;
        await db.SaveChangesAsync(ct);
        return rows.Select(r => new GuestServicePortSeen(r.Port, r.Name, r.FirstSeen, r.LastSeen, r.GoneAt)).ToList();
    }
}
