using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Load report, capacity: target CPU per node and "before / after" reference of a datacenter, wilco data (nothing is written to
/// Proxmox).</summary>
public interface ILoadCapacityPlanStore
{
    /// <summary>Sets target CPUs, projection and active reference on each block of the report.</summary>
    Task<LoadReportDto> ApplyAsync(LoadReportDto report, CancellationToken ct);

    Task<LoadCpuTargetDto> SaveTargetAsync(string datacenterId, string node, LoadCpuTargetRequest request, AppUser user, CancellationToken ct);
    Task RemoveTargetAsync(string datacenterId, string node, AppUser user, CancellationToken ct);

    /// <summary>Saves the capacity of a block as the active reference; the former one goes to the history (setting "références gardées").</summary>
    Task SaveReferenceAsync(LoadDatacenterDto dc, string timeframe, string cf, AppUser user, CancellationToken ct);

    /// <summary>Removes the active reference (it stays in the history); 404 without a reference.</summary>
    Task RemoveReferenceAsync(string datacenterId, AppUser user, CancellationToken ct);
}

internal sealed class LoadCapacityPlanStore(
    IDbContextFactory<WilcoDbContext> contexts,
    IInventoryService inventory,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time) : ILoadCapacityPlanStore
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    public async Task<LoadReportDto> ApplyAsync(LoadReportDto report, CancellationToken ct)
    {
        var ids = report.Datacenters.Where(d => d.Capacity is not null).Select(d => d.DatacenterId).ToList();
        if (ids.Count == 0)
            return report;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var targets = (await db.LoadCpuTargets.AsNoTracking().Where(t => ids.Contains(t.DatacenterId)).ToListAsync(ct)).ToLookup(t => t.DatacenterId);
        var references = (await db.LoadReferences.AsNoTracking().Where(r => ids.Contains(r.DatacenterId) && r.Active).ToListAsync(ct))
            .GroupBy(r => r.DatacenterId).ToDictionary(g => g.Key, g => g.MaxBy(r => r.SavedAt)!);
        return report with
        {
            Datacenters = [.. report.Datacenters.Select(d => LoadCapacityPlanRules.Apply(d, [.. targets[d.DatacenterId].Select(Dto)],
                references.TryGetValue(d.DatacenterId, out var r) ? Stored(r) : null))]
        };
    }

    public async Task<LoadCpuTargetDto> SaveTargetAsync(string datacenterId, string node, LoadCpuTargetRequest request, AppUser user, CancellationToken ct)
    {
        if (NodeValidator.Name(node) is { } invalid)
            throw ApiException.Validation(invalid);
        if (LoadCpuTargetValidator.Check(request) is { } refused)
            throw ApiException.Validation(refused);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        if ((await inventory.GetNodesAsync(datacenter, ct)).All(n => n.Name != node))
            throw ApiException.NotFound(F(Messages.Load_CpuTarget_UnknownNode, node));
        LoadCpuTargetRow row;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            row = await db.LoadCpuTargets.SingleOrDefaultAsync(t => t.DatacenterId == datacenter.Id && t.Node == node, ct)
                ?? db.LoadCpuTargets.Add(new LoadCpuTargetRow { DatacenterId = datacenter.Id, Node = node, Model = "" }).Entity;
            (row.Model, row.Cores, row.Threads, row.UpdatedAt, row.UpdatedBy) = (request.Model.Trim(), request.Cores, request.Threads, time.GetUtcNow(), user.Email);
            await db.SaveChangesAsync(ct);
        }

        await audit.LogAsync(user, AuditActions.LoadCpuTarget, AuditEntityTypes.Node, node, new AuditContext
        {
            EntityName = node, Datacenter = datacenter,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_LoadCpuTarget_Saved), row.Model, row.Cores.ToString(CultureInfo.InvariantCulture),
                row.Threads.ToString(CultureInfo.InvariantCulture))
        });
        return Dto(row);
    }

    public async Task RemoveTargetAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        int removed;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            removed = await db.LoadCpuTargets.Where(t => t.DatacenterId == datacenter.Id && t.Node == node).ExecuteDeleteAsync(ct);
        if (removed == 0)
            throw ApiException.NotFound(Messages.Load_CpuTarget_None);
        await audit.LogAsync(user, AuditActions.LoadCpuTarget, AuditEntityTypes.Node, node, new AuditContext
        {
            EntityName = node, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_LoadCpuTarget_Removed))
        });
    }

    public async Task SaveReferenceAsync(LoadDatacenterDto dc, string timeframe, string cf, AppUser user, CancellationToken ct)
    {
        if (dc.Capacity is null)
            throw ApiException.InvalidState(Messages.Load_Reference_NoCapacity);
        var datacenter = await inventory.GetDatacenterAsync(dc.DatacenterId, ct);
        var keep = (int)Math.Clamp(settings.GetInteger(ChargeSettings.CapacityReferenceHistory), 1, 50);
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var rows = await db.LoadReferences.Where(r => r.DatacenterId == datacenter.Id).OrderByDescending(r => r.SavedAt).ToListAsync(ct);
            foreach (var old in rows)
                old.Active = false;
            db.LoadReferences.RemoveRange(rows.Skip(keep - 1));
            db.LoadReferences.Add(new LoadReferenceRow
            {
                Id = Guid.NewGuid(), DatacenterId = datacenter.Id, SavedAt = time.GetUtcNow(), SavedBy = user.Email, Timeframe = timeframe, Cf = cf, Active = true,
                Snapshot = JsonSerializer.Serialize(LoadCapacityPlanRules.Snapshot(dc), _Json)
            });
            await db.SaveChangesAsync(ct);
        }

        await audit.LogAsync(user, AuditActions.LoadReference, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
        {
            EntityName = datacenter.Name, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_LoadReference_Saved), timeframe, cf)
        });
    }

    public async Task RemoveReferenceAsync(string datacenterId, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        int removed;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            removed = await db.LoadReferences.Where(r => r.DatacenterId == datacenter.Id && r.Active).ExecuteUpdateAsync(s => s.SetProperty(r => r.Active, false), ct);
        if (removed == 0)
            throw ApiException.NotFound(Messages.Load_Reference_None);
        await audit.LogAsync(user, AuditActions.LoadReference, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
        {
            EntityName = datacenter.Name, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_LoadReference_Removed))
        });
    }

    private static LoadCpuTargetDto Dto(LoadCpuTargetRow row) => new() { Node = row.Node, Model = row.Model, Cores = row.Cores, Threads = row.Threads };

    private static LoadStoredReference? Stored(LoadReferenceRow row) =>
        JsonSerializer.Deserialize<LoadCapacitySnapshot>(row.Snapshot, _Json) is { } snapshot
            ? new LoadStoredReference(row.SavedAt, row.SavedBy, row.Timeframe, row.Cf, snapshot)
            : null;
}
