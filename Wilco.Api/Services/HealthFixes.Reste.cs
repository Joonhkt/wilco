using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

// Health, last actions: old snapshots, failed service, Ceph pool quota, cut corosync link; the items
// for which no action is possible say why (HealthExplainOnlyFix). None runs on its own.

/// <summary>
///     snapshot-old: "Delete the snapshots" that are old on the VMs of the item. The oldest snapshot of each shown VM is read again at the time of
///     the action (Health threshold); the list sent back with the action must be the one read again, otherwise 409 refusal. Each deletion goes
///     through <c>GuestOperationsService.DeleteSnapshotAsync</c> (arming veto, audit, task tracking). Deletion: never done on its own.
/// </summary>
internal sealed class SnapshotOldFix(IGuestOperationsService guests, IInventoryService inventory, ISettingsService settings, TimeProvider time) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.SnapshotOld];
    public bool IsSafeAuto => false;
    public bool IsDeletion => true;

    /// <summary>Right of "Delete a snapshot" on the VM page.</summary>
    public HealthFixRight Right { get; } = new(UserRoles.DeleteSnapshotVm, Capabilities.VmSnapshotsDelete);

    private async Task<IReadOnlyList<(int VmId, string Vm, string Name, int Days)>> ReadAsync(HealthFixContext context, CancellationToken ct)
    {
        var days = (int)settings.GetInteger(Entities.Settings.HealthSettings.SnapshotMaxDays);
        var rows = new List<(int, string, string, int)>();
        foreach (var vmId in BackupFixRules.VmIdsOf(context.Finding.Items))
        {
            try
            {
                var found = await inventory.FindGuestAsync(context.TargetId, vmId, ct);
                var snapshots = await guests.GetSnapshotsAsync(context.TargetId, vmId, ct);
                if (SnapshotAgeRules.Oldest(snapshots.Select(s => (s.Name, s.Created is { } c ? (long?)c.ToUnixTimeSeconds() : null)), time.GetUtcNow(), days) is { } oldest)
                    rows.Add((vmId, found.Guest.Name, oldest.Name, oldest.Days));
            }
            catch (ApiException)
            {
                // VM gone or unreadable: nothing is deleted on it.
            }
        }

        return rows;
    }

    private static string Shown(IReadOnlyList<(int VmId, string Vm, string Name, int Days)> rows) => HealthFixRestRules.SnapshotsShown(rows.Select(r => (r.VmId, r.Name)));

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var rows = await ReadAsync(context, ct);
        if (rows.Count == 0)
            return new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Blocker: Messages.Sante_Fix_Snapshots_Gone);
        var names = ObjectList.Block(rows.Select(r => string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Snapshots_Line, r.Name, r.Vm, r.VmId, r.Days)));
        return new HealthFixDiagnosis(string.Format(CultureInfo.CurrentCulture, Words.Of(rows.Count, Messages.Sante_Fix_Snapshots_CauseOne, Messages.Sante_Fix_Snapshots_Cause), rows.Count, names),
            Messages.Sante_Fix_Snapshots_Gesture, "bi-trash", ObjectList.Lines(rows.Select(r => $"{r.Name} ({r.Vm})")), Shown: Shown(rows), Deletion: true);
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var rows = await ReadAsync(context, ct);
        if (rows.Count == 0)
            throw ApiException.InvalidState(Messages.Sante_Fix_Snapshots_Gone);
        // Only the snapshots the person has seen go away: a list changed since the dialog was opened is refused.
        if (!string.Equals(context.Shown, Shown(rows), StringComparison.Ordinal))
            throw ApiException.Conflict(Messages.Sante_Fix_Changed);
        return await HealthFixRuns.EachAsync(rows, r => $"{r.Vm} {r.Name}", r => guests.DeleteSnapshotAsync(context.TargetId, r.VmId, r.Name, r.Vm, context.User, ct));
    }
}

/// <summary>
///     service-failed: "Restart the service" of a node by <c>POST nodes/{node}/services/{service}/restart</c> (write under the arming
///     veto), audited under "NodeServiceRestart" on success as well as failure. The service state is read again first: a service that came
///     back on its own is not restarted. Never done on its own.
/// </summary>
internal sealed class NodeServiceRestartFix(IInventoryService inventory, IProxmoxClientFactory clients, IAuditService audit) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.ServiceFailed];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    public Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Task.FromResult(HealthFixRestRules.ServiceOf(context.Subject) is { } target
            ? new HealthFixDiagnosis(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Service_Cause, target.Service, target.Node),
                Messages.Sante_Fix_Service_Gesture, "bi-arrow-repeat", $"{target.Service} ({target.Node})")
            : new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Blocker: Messages.Sante_Fix_Service_Gone));
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (node, service) = HealthFixRestRules.ServiceOf(context.Subject) ?? throw ApiException.InvalidState(Messages.Sante_Fix_Service_Gone);
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        var detail = new AuditContext { Datacenter = datacenter, EntityName = node, Detail = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Service_Audit, service, node) };
        // State read again before writing: a service that came back on its own (no more severity, or absent from the list) is not restarted.
        // clustered = true: the item only exists if corosync counts.
        var services = await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node)}/services", ct: ct);
        if (NodeParsers.Services(services, true).FirstOrDefault(s => s.Name == service)?.Severity is null)
            throw ApiException.InvalidState(Messages.Sante_Fix_Service_Back);
        try
        {
            // Write through SendAsync: the datacenter arming veto applies.
            await clients.CreateWriter(datacenter, context.User).PostAsync($"nodes/{Uri.EscapeDataString(node)}/services/{Uri.EscapeDataString(service)}/restart", ct: ct);
            await audit.LogAsync(context.User, AuditActions.NodeServiceRestart, AuditEntityTypes.Node, node, detail);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(context.User, AuditActions.NodeServiceRestart, AuditEntityTypes.Node, node, detail.Failed(ex.Message));
            throw;
        }

        return new OperationResult();
    }
}

/// <summary>
///     ceph-pool-quota: "Raise the quota" of the pool (existing <c>ceph-pool-quota</c> verb, <c>CephSetupService.SetQuotaAsync</c>: arming,
///     audit). New quota = current usage brought to 75 % of the configured alert threshold (60 % for 80 %), rounded up to the GiB; the value
///     shown must be the one recomputed at the action, otherwise 409.
///     Reversible (the quota can be lowered again); never done on its own: it allocates space.
/// </summary>
internal sealed class CephPoolQuotaFix(ICephService ceph, ICephSetupService setup, ISettingsService settings) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.CephPoolQuota];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    /// <summary>Right of the Ceph page: manage Ceph on the datacenter.</summary>
    public HealthFixRight Right { get; } = new(UserRoles.ManageCeph, Capabilities.NodesMaintenance);

    private double Warning => settings.GetInteger(CephSettings.PoolQuotaWarningPercent) / 100.0;

    private async Task<(CephPoolDto Pool, long Raised)?> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        var overview = await ceph.GetOverviewAsync(context.TargetId, true, ct);
        if (overview.Pools.FirstOrDefault(p => p.Name == context.Subject) is not { QuotaBytes: > 0 } pool || CephPoolRules.QuotaFraction(pool) is not { } used)
            return null;
        return HealthFixRestRules.RaisedQuota(used * pool.QuotaBytes.Value, pool.QuotaBytes.Value, NodeSshRules.CephPoolQuotaMaxBytes, Warning) is { } raised ? (pool, raised) : null;
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (await PlanAsync(context, ct) is not var (pool, raised))
            return new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Blocker: Messages.Sante_Fix_Quota_Gone);
        return new HealthFixDiagnosis(
            string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Quota_Cause, pool.Name, DisplayFormat.Bytes(pool.QuotaBytes!.Value), DisplayFormat.Bytes(raised),
                Math.Round(HealthFixRestRules.QuotaTarget(Warning) * 100)),
            Messages.Sante_Fix_Quota_Gesture, "bi-arrows-angle-expand", pool.Name, Shown: raised.ToString(CultureInfo.InvariantCulture));
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (await PlanAsync(context, ct) is not var (pool, raised))
            throw ApiException.InvalidState(Messages.Sante_Fix_Quota_Gone);
        if (!string.Equals(context.Shown, raised.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
            throw ApiException.Conflict(Messages.Sante_Fix_Changed);
        return await setup.SetQuotaAsync(context.TargetId, pool.Name, new CephQuotaRequest { Bytes = raised }, context.User, ct);
    }
}

/// <summary>
///     ceph-noout-old: "Remove" a noout left set, through the existing action of the Ceph flags
///     (<c>CephService.SetPauseAsync</c>, flag only: arming veto, "CephFlag" audit, refusal during a Ceph operation). Never alone.
/// </summary>
internal sealed class CephNooutOldFix(ICephService ceph) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.CephNooutOld];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    /// <summary>Right of the Ceph page: manage Ceph on the datacenter.</summary>
    public HealthFixRight Right { get; } = new(UserRoles.ManageCeph, Capabilities.NodesMaintenance);

    public Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Task.FromResult(new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Messages.Sante_Fix_Noout_Gesture, "bi-flag", "noout"));
    }

    public Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ceph.SetPauseAsync(context.TargetId, new CephPauseRequest { Pause = false, Flag = "noout" }, context.User, ct);
    }
}

/// <summary>
///     corosync-link-down: "Restart corosync" on the node whose link is cut, through the <c>corosync-restart</c> verb of the SSH key
///     (arming, audit 2254, same action as "Restart corosync" of a lost quorum). A single node, never <c>pvecm expected</c>. Never alone.
/// </summary>
internal sealed class CorosyncLinkDownFix(IInventoryService inventory, NodeSshService ssh) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.CorosyncLinkDown];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    public Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cause = HealthFixService.CauseOf(context.Finding);
        return Task.FromResult(HealthFixRestRules.LinkNodeOf(context.Subject) is { } node
            ? new HealthFixDiagnosis(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_LinkDown_Cause, node), Messages.Sante_Fix_LinkDown_Gesture, "bi-arrow-repeat", node)
            : new HealthFixDiagnosis(cause, Blocker: Messages.Sante_Fix_Service_Gone));
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var node = HealthFixRestRules.LinkNodeOf(context.Subject) ?? throw ApiException.InvalidState(Messages.Sante_Fix_Service_Gone);
        return await HealthFixScript.EachAsync(ssh, await inventory.GetDatacenterAsync(context.TargetId, ct), [node], NodeSshCommand.CorosyncRestart, context.User, ct);
    }
}

/// <summary>
///     Items for which no action is possible: the dialog only has "Explain" and says WHY (reason in <c>Blocker</c>, never an
///     instruction). An action added later for one of them leaves here for its own class.
/// </summary>
internal sealed class HealthExplainOnlyFix : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } =
        [HealthCheckIds.HostSubscription, HealthCheckIds.ManagementCard, HealthCheckIds.PbsSizeDrop, HealthCheckIds.TokenExpiry,
            HealthCheckIds.PbsUnreachable];

    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    public Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Task.FromResult(new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Blocker: ReasonOf(context.Check)));
    }

    /// <summary>Why {app} does not do the action itself (one sentence, translated text).</summary>
    internal static string ReasonOf(string check) => check switch
    {
        HealthCheckIds.HostSubscription => Messages.Sante_Fix_Why_Subscription,
        HealthCheckIds.ManagementCard => Messages.Sante_Fix_Why_Card,
        HealthCheckIds.PbsSizeDrop => Messages.Sante_Fix_Why_SizeDrop,
        HealthCheckIds.TokenExpiry => Messages.Sante_Fix_Why_Token,
        _ => Messages.Sante_Fix_Why_Pbs
    };

    public Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct) =>
        throw ApiException.InvalidState(ReasonOf(context.Check));
}

/// <summary>
///     tasks-failed: "Retry" the failed tasks that can be redone (backup of a VM, start, replication; not
///     migration: "Rerun the migration" dialog). The list is read again at the time of the action, over the same window as Health; a task
///     that has succeeded since is set aside. Each rerun goes through <c>GuestOperationsService</c> (arming veto, audit), with the right of
///     the action (backup or power); never done on its own.
/// </summary>
internal sealed class TasksFailedRerunFix(IProxmoxClientFactory clients, IInventoryService inventory, IGuestOperationsService guests, ISettingsService settings,
    TimeProvider time, IAccessContext access) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.TasksFailed];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    private async Task<(IReadOnlyList<TaskRerun> Ready, IReadOnlyDictionary<int, string> Names, int Migrations)> ReadAsync(HealthFixContext context, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        var since = time.GetUtcNow().AddHours(-(int)settings.GetInteger(HealthSettings.FailedTasksHours)).ToUnixTimeSeconds();
        var tasks = await clients.CreateReader(datacenter).GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: ct);
        var ready = new List<TaskRerun>();
        foreach (var task in tasks.Where(t => t.EndTime > since && !string.IsNullOrEmpty(t.Status) && TaskStateMapper.From("stopped", t.Status) == TaskState.Error))
        {
            if (TaskRerunRules.Of(task.Type, task.Id) is not { } rerun || ready.Contains(rerun))
                continue;
            // Already redone successfully since: nothing to rerun.
            if (tasks.Any(t => t.Type == task.Type && t.Id == task.Id && t.EndTime > task.EndTime && TaskStateMapper.From("stopped", t.Status ?? "") != TaskState.Error))
                continue;
            ready.Add(rerun);
        }

        var names = (await inventory.GetGuestsAsync(datacenter, ct)).ToDictionary(g => g.VmId, g => g.Name);
        // Failed migrations (rerun through their own dialog): counted so that the page offers "Rerun the migration".
        var migrations = tasks.Where(t => t.EndTime > since && MigrationRerunRules.IsMigration(t.Type) && !string.IsNullOrEmpty(t.Status)
                && TaskStateMapper.From("stopped", t.Status) == TaskState.Error)
            .DistinctBy(t => t.Id)
            .Count(t => !tasks.Any(o => o.Type == t.Type && o.Id == t.Id && o.EndTime > t.EndTime && TaskStateMapper.From("stopped", o.Status ?? "") != TaskState.Error));
        return (ready, names, migrations);
    }

    private static string Label(TaskRerun rerun, IReadOnlyDictionary<int, string> names)
    {
        var vm = names.TryGetValue(rerun.VmId, out var name) ? $"{name} ({rerun.VmId})" : rerun.VmId.ToString(CultureInfo.InvariantCulture);
        return string.Format(CultureInfo.CurrentCulture, rerun.Kind switch
        {
            TaskRerunKind.Backup => Messages.Sante_Fix_Tasks_Backup,
            TaskRerunKind.Start => Messages.Sante_Fix_Tasks_Start,
            _ => Messages.Sante_Fix_Tasks_Replication
        }, vm);
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (ready, names, migrations) = await ReadAsync(context, ct);
        if (ready.Count == 0)
            return new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Blocker: Messages.Sante_Fix_Why_Tasks, Migrations: migrations);
        var list = ObjectList.Lines(ready.Select(r => Label(r, names)));
        return new HealthFixDiagnosis(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Tasks_Cause, ObjectList.Block(list)), Messages.Sante_Fix_Tasks_Gesture,
            "bi-arrow-repeat", list, Shown: Shown(ready), Migrations: migrations);
    }

    /// <summary>Tasks to redo, as shown: one that failed since the dialog was opened is not redone without having been seen.</summary>
    private static string Shown(IEnumerable<TaskRerun> ready) => string.Join(',', ready.Select(r => $"{r.Kind}:{r.JobId ?? HealthFixShown.Guests([r.VmId])}").Order(StringComparer.Ordinal));

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (ready, names, _) = await ReadAsync(context, ct);
        if (ready.Count == 0)
            throw ApiException.InvalidState(Messages.Sante_Fix_Why_Tasks);
        HealthFixShown.Ensure(context, new HealthFixDiagnosis(Messages.Sante_Fix_Tasks_Gesture, Shown: Shown(ready)));
        return await HealthFixRuns.EachAsync(ready, r => Label(r, names), r =>
        {
            if (!Allowed(context.User, access, context.TargetId, r.Kind))
                throw ApiException.Forbidden(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Tasks_Denied, Label(r, names)));
            return r.Kind switch
            {
                TaskRerunKind.Backup => guests.BackupAsync(context.TargetId, r.VmId, new BackupRequest(), context.User, ct),
                TaskRerunKind.Start => guests.PowerAsync(context.TargetId, r.VmId, PowerAction.Start, context.User, ct),
                _ => guests.ReplicateNowAsync(context.TargetId, r.VmId, r.JobId!, context.User, ct)
            };
        });
    }

    /// <summary>
    ///     Right of the redone action, role and function on THIS datacenter, like the other actions: backup and
    ///     replication (Back up, "Backups"), start (Power).
    /// </summary>
    internal static bool Allowed(AppUser user, IAccessContext access, string datacenterId, TaskRerunKind kind) =>
        HealthFixService.Covers(user, access, kind == TaskRerunKind.Start
            ? new HealthFixRight(UserRoles.PowerVm, Capabilities.VmPower)
            : new HealthFixRight(UserRoles.BackupVm, Capabilities.VmBackups), datacenterId);
}
