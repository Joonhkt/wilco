using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Health, actions on a datacenter: ZFS replication and rerun of a failed migration.</summary>
public interface IHealthGestures2Service
{
    /// <summary>Replication dialog: eligible VMs (ZFS only) of the source node, targets with their free space. Empty source: the node that carries
    /// the most eligible VMs.</summary>
    Task<ReplicationPlanDto> ReplicationPlanAsync(string datacenterId, IReadOnlyList<int> vmIds, string? source, CancellationToken ct);

    /// <summary>Creates a replication per VM (read again at the time of the action: eligibility and target space), one failure does not stop the
    /// others.</summary>
    Task<OperationResult> ReplicateAsync(ReplicationRequest request, AppUser user, CancellationToken ct);

    /// <summary>Failed migrations that can be rerun (one per VM, the most recent, unless the VM has migrated since).</summary>
    Task<IReadOnlyList<FailedMigrationDto>> FailedMigrationsAsync(string datacenterId, CancellationToken ct);

    /// <summary>Plan of a rerun: task log, target and mode read in it, four checks.</summary>
    Task<MigrationRerunPlanDto> MigrationPlanAsync(string datacenterId, string upid, string? target, CancellationToken ct);

    /// <summary>Reruns the migration through the existing action (<c>MigrateAsync</c>: veto, audit, task), after the blocking checks read again.</summary>
    Task<OperationResult> RerunMigrationAsync(MigrationRerunRequest request, AppUser user, CancellationToken ct);
}

internal sealed class HealthGestures2Service(IInventoryService inventory, IProxmoxClientFactory clients, IGuestOperationsService guests, ISettingsService settings,
    TimeProvider time, HealthAfterChange afterChange) : IHealthGestures2Service
{
    // --- Replication ---

    public async Task<ReplicationPlanDto> ReplicationPlanAsync(string datacenterId, IReadOnlyList<int> vmIds, string? source, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var reader = clients.CreateReader(datacenter);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        var wanted = vmIds.ToHashSet();
        var chosen = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => wanted.Contains(g.VmId) && !g.IsTemplate).OrderBy(g => g.VmId).ToList();
        var replication = await ClusterFacts.ReadReplicationAsync(reader, nodes, ct);
        var locality = await ClusterFacts.ReadLocalityAsync(reader, chosen, storages, replication, ct);
        string? TypeOf(string node, string storage) => storages.FirstOrDefault(s => s.Storage == storage && s.Node == node)?.Type;
        // Replications not read: the one of a VM may be among them, a second one is never created blindly.
        string? Reason(GuestSummary g, string on) => replication.Error is { } unread
            ? string.Format(CultureInfo.CurrentCulture, Messages.Sante_Gestes2_Repl_Unreadable, unread)
            : ReplicationPlanRules.Reason(locality[g.VmId], s => TypeOf(g.Node, s), g.Node, on, Already(g.VmId));
        string? Already(int vmId) => replication.Jobs.FirstOrDefault(j => j.Guest == vmId && j.Disabled != 1 && !string.IsNullOrEmpty(j.Target))?.Target;

        // Source: the requested one, otherwise the node that carries the most replicable VMs.
        var eligibleOn = chosen.Where(g => Reason(g, g.Node) is null)
            .GroupBy(g => g.Node, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).FirstOrDefault()?.Key;
        var from = string.IsNullOrEmpty(source) ? eligibleOn ?? chosen.FirstOrDefault()?.Node ?? "" : source;
        var rows = chosen.Select(g =>
        {
            var reason = Reason(g, from);
            return new ReplicationVmDto(g.VmId, g.Name, g.Node, g.DiskTotal, reason is null, reason);
        }).ToList();

        // Targets: online nodes, other than the source, that have each of the VM's active ZFS storages (same identifier, the pvesr rule).
        var needed = chosen.Where(g => rows.First(r => r.VmId == g.VmId).Eligible).SelectMany(g => locality[g.VmId].LocalStorages).Distinct(StringComparer.Ordinal).ToList();
        var bytes = rows.Where(r => r.Eligible).Sum(r => r.Size);
        var targets = new List<ReplicationTargetDto>();
        foreach (var node in nodes.Where(n => n.Online && n.Name != from).OrderBy(n => n.Name, StringComparer.Ordinal))
        {
            var found = needed.Select(n => storages.FirstOrDefault(s => s.Storage == n && s.Node == node.Name && s.Active && s.Type == "zfspool")).ToList();
            if (needed.Count == 0 || found.Any(s => s is null))
                continue;
            var free = found.Min(s => s!.Total - s.Used);
            targets.Add(new ReplicationTargetDto(node.Name, string.Join(", ", needed), free, free >= bytes));
        }

        return new ReplicationPlanDto(from, rows, targets, ReplicationPlanRules.Intervals, ReplicationPlanRules.DefaultInterval);
    }

    public async Task<OperationResult> ReplicateAsync(ReplicationRequest request, AppUser user, CancellationToken ct)
    {
        var schedule = ReplicationPlanRules.Schedule(request.IntervalMinutes) ?? throw ApiException.Validation(Messages.Sante_Gestes2_Repl_Interval);
        if (request.VmIds.Count == 0)
            throw ApiException.Validation(Messages.Sante_Gestes2_Repl_NoVm);
        var plan = await ReplicationPlanAsync(request.DatacenterId, request.VmIds, null, ct);
        var target = plan.Targets.FirstOrDefault(t => t.Node == request.Target) ?? throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Gestes2_Repl_BadTarget, request.Target));
        var rows = plan.Vms.Where(v => v.Eligible && request.VmIds.Contains(v.VmId)).ToList();
        if (rows.Count == 0)
            throw ApiException.InvalidState(Messages.Sante_Gestes2_Repl_NoneEligible);
        if (target.Free < rows.Sum(r => r.Size))
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Gestes2_Repl_NoRoom, target.Node, DisplayFormat.Bytes(target.Free), DisplayFormat.Bytes(rows.Sum(r => r.Size))));
        var datacenter = await inventory.GetDatacenterAsync(request.DatacenterId, ct);
        var replication = await ClusterFacts.ReadReplicationAsync(clients.CreateReader(datacenter), await inventory.GetNodesAsync(datacenter, ct), ct);
        if (replication.Error is { } unread)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Gestes2_Repl_Unreadable, unread));
        var existing = replication.Jobs.Select(j => j.Id).ToList();
        try
        {
            var result = await HealthFixRuns.EachAsync(rows, r => r.Name, async r =>
            {
                var id = ReplicationPlanRules.NextJobId(r.VmId, existing);
                existing.Add(id);
                return await guests.CreateReplicationAsync(request.DatacenterId, r.VmId, id, target.Node, schedule, user, ct);
            });
            // Asked for and not made (no longer eligible since the window was opened): said, never a plain success.
            return ReplicationPlanRules.NotDone(request.VmIds, plan.Vms) is { } left ? result with { Warning = left } : result;
        }
        finally
        {
            afterChange.Request(request.DatacenterId);
        }
    }

    // --- Rerun of a migration ---

    private async Task<(IReadOnlyList<PveTaskListItem> All, IReadOnlyList<PveTaskListItem> Failed)> ReadTasksAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var since = time.GetUtcNow().AddHours(-(int)settings.GetInteger(HealthSettings.FailedTasksHours)).ToUnixTimeSeconds();
        var tasks = await clients.CreateReader(datacenter).GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: ct);
        var failed = tasks.Where(t => t.EndTime > since && t.Upid is not null && MigrationRerunRules.IsMigration(t.Type) && !string.IsNullOrEmpty(t.Status)
                && TaskStateMapper.From("stopped", t.Status) == TaskState.Error)
            .OrderByDescending(t => t.EndTime).DistinctBy(t => t.Id)
            // Redone successfully since: nothing to rerun.
            .Where(t => !tasks.Any(o => o.Type == t.Type && o.Id == t.Id && o.EndTime > t.EndTime && TaskStateMapper.From("stopped", o.Status ?? "") != TaskState.Error))
            .ToList();
        return (tasks, failed);
    }

    public async Task<IReadOnlyList<FailedMigrationDto>> FailedMigrationsAsync(string datacenterId, CancellationToken ct)
    {
        var (_, failed) = await ReadTasksAsync(datacenterId, ct);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var names = (await inventory.GetGuestsAsync(datacenter, ct)).ToDictionary(g => g.VmId, g => g.Name);
        return [.. failed.Where(t => int.TryParse(t.Id, NumberStyles.None, CultureInfo.InvariantCulture, out _)).Select(t =>
        {
            var vm = int.Parse(t.Id!, CultureInfo.InvariantCulture);
            return new FailedMigrationDto(t.Upid!, vm, names.GetValueOrDefault(vm, t.Id!), t.Node ?? "", DateTimeOffset.FromUnixTimeSeconds(t.EndTime ?? 0), t.Status);
        })];
    }

    public async Task<MigrationRerunPlanDto> MigrationPlanAsync(string datacenterId, string upid, string? target, CancellationToken ct)
    {
        var task = (await FailedMigrationsAsync(datacenterId, ct)).FirstOrDefault(t => t.Upid == upid)
            ?? throw ApiException.InvalidState(Messages.Sante_Gestes2_Mig_Gone);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var log = await clients.CreateReader(datacenter).GetAsync<List<PveTaskLogLine>>($"nodes/{Uri.EscapeDataString(task.Source)}/tasks/{Uri.EscapeDataString(upid)}/log",
            new Dictionary<string, string?> { ["start"] = "0", ["limit"] = "200" }, ct);
        var lines = log.OrderBy(l => l.N).Select(l => l.T ?? "").ToList();
        var read = MigrationRerunRules.ReadLog(lines);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var chosen = string.IsNullOrEmpty(target) ? read.Target : target;
        var found = await inventory.FindGuestAsync(datacenterId, task.VmId, ct);
        var node = nodes.FirstOrDefault(n => n.Name == chosen);
        var checks = MigrationRerunRules.Checks(task.VmName, found.Guest.Node, task.Source, found.Guest.Lock, chosen ?? "?", node is null ? 0 : node.MemTotal - node.MemUsed,
            found.Guest.MemTotal, read.NeedsLocalDisks);
        // Target outside the list (node gone since): the rerun is refused, the dialog says so.
        if (node is null || !node.Online)
            checks = [.. checks, new MigrationCheckDto("block", string.Format(CultureInfo.CurrentCulture, Messages.Sante_Gestes2_Mig_TargetDown, chosen ?? "?"))];
        return new MigrationRerunPlanDto(task, lines, chosen, read.Online, read.LocalDisks, [.. nodes.Where(n => n.Online && n.Name != found.Guest.Node).Select(n => n.Name).Order(StringComparer.Ordinal)],
            checks, checks.Any(c => c.Kind == "block"), found.Guest.Node);
    }

    public async Task<OperationResult> RerunMigrationAsync(MigrationRerunRequest request, AppUser user, CancellationToken ct)
    {
        var plan = await MigrationPlanAsync(request.DatacenterId, request.Upid, request.Target, ct);
        if (plan.Blocked)
            throw ApiException.InvalidState(string.Join(" ", plan.Checks.Where(c => c.Kind == "block").Select(c => c.Text)));
        var result = await guests.MigrateAsync(request.DatacenterId, plan.Task.VmId,
            // The checked target (the requested one, otherwise the one read in the log), never another.
            new MigrateRequest
            {
                TargetNode = plan.Target ?? throw ApiException.Validation(Messages.Placement_NoTarget), Online = request.Online,
                WithLocalDisks = request.WithLocalDisks
            }, user, ct);
        afterChange.Request(request.DatacenterId);
        return result;
    }
}
