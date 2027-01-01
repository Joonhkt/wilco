using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>VM moved by the "Drain a node" tool, to bring back afterwards.</summary>
public sealed record EvacuationRecord(long Id, string DatacenterId, string SourceNode, int VmId, string TargetNode, DateTimeOffset CreatedAt,
    string CreatedBy)
{
    /// <summary>Local disks copied elsewhere at evacuation, with their original storage (empty: none).</summary>
    public IReadOnlyList<EvacuatedDisk> Disks { get; init; } = [];

    /// <summary>Name of the VM at evacuation (null: old note), checked before the return (<see cref="Entities.Services.EvacuationIdentityRules" />).</summary>
    public string? VmName { get; init; }

    /// <summary>Creation of the VM ("meta: ctime") at evacuation; null: unknown.</summary>
    public DateTimeOffset? VmCreatedAt { get; init; }

    /// <summary>The VM that carries the number today really is the evacuated one.</summary>
    public bool SameVm(string currentName, DateTimeOffset? currentCreatedAt) =>
        Entities.Services.EvacuationIdentityRules.Same(VmName, VmCreatedAt, CreatedAt, currentName, currentCreatedAt);

    /// <summary>Proof that the number carries another VM today (<see cref="Entities.Services.EvacuationIdentityRules.ProvedOther" />).</summary>
    public bool ProvedOther(DateTimeOffset? currentCreatedAt) =>
        Entities.Services.EvacuationIdentityRules.ProvedOther(VmCreatedAt, CreatedAt, currentCreatedAt);
}

/// <summary>Identity of the VM noted at evacuation: name and creation ("meta: ctime").</summary>
public sealed record EvacuatedIdentity(string Name, DateTimeOffset? CreatedAt);

public interface IEvacuationRepository
{
    /// <summary>VM that left this node, with the local disks copied elsewhere (original storage), to send back on return.</summary>
    Task AddAsync(string datacenterId, string sourceNode, int vmId, string targetNode, string createdBy, CancellationToken ct,
        IReadOnlyList<EvacuatedDisk>? disks = null, EvacuatedIdentity? identity = null);

    /// <summary>VMs that left this node and have not been brought back yet (the most recent per VM).</summary>
    Task<IReadOnlyList<EvacuationRecord>> PendingAsync(string datacenterId, string sourceNode, CancellationToken ct);

    /// <summary>All the VMs that left one of its nodes and have not been brought back yet, in this datacenter (the most recent per VM), without their disks.</summary>
    Task<IReadOnlyList<EvacuationRecord>> PendingAllAsync(string datacenterId, CancellationToken ct);

    Task MarkReturnedAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>
    ///     Number that no longer awaits a return: VM deleted (in wilco or outside wilco), or number taken by another VM. Only the notes from before
    ///     <paramref name="before" /> (null: all) and up to the note <paramref name="throughId" /> (null: all) are forgotten: an
    ///     evacuation noted afterwards stays.
    /// </summary>
    Task ForgetAsync(string datacenterId, int vmId, CancellationToken ct, DateTimeOffset? before = null, long? throughId = null);

    /// <summary>Return ignored: the VMs that left this node no longer await their return (they stay where they are); returns those marked.</summary>
    Task<IReadOnlyList<int>> DismissAsync(string datacenterId, string sourceNode, CancellationToken ct);
}

internal sealed class EvacuationRepository(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time) : IEvacuationRepository
{
    public async Task AddAsync(string datacenterId, string sourceNode, int vmId, string targetNode, string createdBy, CancellationToken ct,
        IReadOnlyList<EvacuatedDisk>? disks = null, EvacuatedIdentity? identity = null)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // The note and its disks together or nothing: a note without disks would never bring back the disk copied elsewhere.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var row = new EvacuationRow
        {
            DatacenterId = datacenterId, SourceNode = TextRules.Storable(sourceNode), VmId = vmId, TargetNode = TextRules.Storable(targetNode), CreatedAt = time.GetUtcNow(),
            CreatedBy = TextRules.Storable(createdBy), VmName = TextRules.Storable(identity?.Name), VmCreatedAt = identity?.CreatedAt
        };
        db.Evacuations.Add(row);
        await db.SaveChangesAsync(ct);
        if (disks is { Count: > 0 })
        {
            db.EvacuationDisks.AddRange(disks.Select(d => new EvacuationDiskRow { EvacuationId = row.Id, Disk = TextRules.Storable(d.Disk), Storage = TextRules.Storable(d.Storage) }));
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<EvacuationRecord>> PendingAsync(string datacenterId, string sourceNode, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.Evacuations.AsNoTracking()
            .Where(e => e.DatacenterId == datacenterId && e.SourceNode == sourceNode && e.ReturnedAt == null)
            .OrderByDescending(e => e.Id)
            .ToListAsync(ct);
        var latest = rows.DistinctBy(e => e.VmId).ToList();
        var ids = latest.Select(e => e.Id).ToList();
        var disks = (await db.EvacuationDisks.AsNoTracking().Where(d => ids.Contains(d.EvacuationId)).OrderBy(d => d.Id).ToListAsync(ct))
            .ToLookup(d => d.EvacuationId);
        return latest
            .Select(e => new EvacuationRecord(e.Id, e.DatacenterId, e.SourceNode, e.VmId, e.TargetNode, e.CreatedAt, e.CreatedBy)
            {
                Disks = disks[e.Id].Select(d => new EvacuatedDisk(d.Disk, d.Storage)).ToList(), VmName = e.VmName, VmCreatedAt = e.VmCreatedAt
            })
            .ToList();
    }

    public async Task<IReadOnlyList<EvacuationRecord>> PendingAllAsync(string datacenterId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.Evacuations.AsNoTracking().Where(e => e.DatacenterId == datacenterId && e.ReturnedAt == null).OrderByDescending(e => e.Id).ToListAsync(ct);
        return [.. rows.DistinctBy(e => e.VmId).Select(e => new EvacuationRecord(e.Id, e.DatacenterId, e.SourceNode, e.VmId, e.TargetNode, e.CreatedAt, e.CreatedBy)
        {
            VmName = e.VmName, VmCreatedAt = e.VmCreatedAt
        })];
    }

    public async Task MarkReturnedAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.Evacuations.Where(e => e.DatacenterId == datacenterId && e.VmId == vmId && e.ReturnedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.ReturnedAt, now), ct);
    }

    public async Task ForgetAsync(string datacenterId, int vmId, CancellationToken ct, DateTimeOffset? before = null, long? throughId = null)
    {
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.Evacuations.Where(e => e.DatacenterId == datacenterId && e.VmId == vmId && e.ReturnedAt == null && (before == null || e.CreatedAt < before)
                                        && (throughId == null || e.Id <= throughId))
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.ReturnedAt, now), ct);
    }

    public async Task<IReadOnlyList<int>> DismissAsync(string datacenterId, string sourceNode, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Only the rows read are marked: a VM evacuated between the read and the write is still to be brought back (and is not counted).
        var pending = await db.Evacuations.Where(e => e.DatacenterId == datacenterId && e.SourceNode == sourceNode && e.ReturnedAt == null)
            .Select(e => new { e.Id, e.VmId }).ToListAsync(ct);
        var ids = pending.Select(e => e.Id).ToList();
        await db.Evacuations.Where(e => ids.Contains(e.Id) && e.ReturnedAt == null).ExecuteUpdateAsync(s => s.SetProperty(e => e.ReturnedAt, now), ct);
        return [.. pending.Select(e => e.VmId).Distinct()];
    }
}
