using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

// Health, actions of the "backups, replication, HA" family. Only the rerun of a replication
// runs on its own (safe and reversible); a backup loads the storage, a restarted HA service restarts the VM, a fleecing changes a job.

/// <summary>Pure core of the "backups, replication, HA" actions: VM of an item, causes read in an error message, fleecing storage.</summary>
public static partial class BackupFixRules
{
    /// <summary>Choice "Add the node to the storage": the row opens the dialog with this word, the action comes back with what it showed.</summary>
    public const string AddNodeChoice = "add-node";

    /// <summary>What the "Add the node" dialog showed: "add-node:storage:node1,node2" (list after the action).</summary>
    public static string AddNodeShown(string storage, IEnumerable<string> after) => $"{AddNodeChoice}:{storage}:{string.Join(',', after)}";

    /// <summary>
    ///     List of nodes after the action: that of the storage ("nodes" of storage.cfg) plus the hosts where it is missing, sorted; null if the
    ///     storage already applies to all nodes (empty "nodes": adding a node would change nothing).
    /// </summary>
    public static IReadOnlyList<string>? NodesAfter(string? nodes, IEnumerable<string> missing)
    {
        var before = Split(nodes);
        return before.Count == 0 ? null : [.. before.Union(missing, StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    /// <summary>"pve1,pve2" from storage.cfg as a list (empty: all nodes).</summary>
    public static IReadOnlyList<string> Split(string? nodes) =>
        [.. (nodes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>What prevents rerunning: nothing, VM locked, storage (or target) full, extra replication snapshot on the target.</summary>
    public enum Block
    {
        None,
        Locked,
        Full,
        StaleSnapshot
    }

    /// <summary>VMs cited by the badges of an item ("web1 (101)"); without duplicates, in order.</summary>
    public static IReadOnlyList<int> VmIdsOf(IEnumerable<HealthItemDto>? items) =>
    [
        .. (items ?? []).Select(i => VmIdInLabel().Match(i.Label ?? "")).Where(m => m.Success)
            .Select(m => int.Parse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture)).Distinct()
    ];

    /// <summary>VMID of an HA resource ("vm:100", "ct:101"); null otherwise.</summary>
    public static int? VmIdOfSid(string? sid) =>
        sid is not null && HaSid().Match(sid) is { Success: true } m && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;

    /// <summary>Error message of a full storage (vzdump, ZFS, LVM).</summary>
    public static bool IsFull(string? error) => error is not null && FullPattern().IsMatch(error);

    /// <summary>Late backup: VM locked (a backup would fail), last failure "full", otherwise nothing.</summary>
    public static Block BackupBlock(GuestSummary guest, string? lastFailure)
    {
        ArgumentNullException.ThrowIfNull(guest);
        if (!string.IsNullOrEmpty(guest.Lock))
            return Block.Locked;
        return IsFull(lastFailure) ? Block.Full : Block.None;
    }

    /// <summary>Failed replication: extra <c>__replicate_</c> snapshot on the target, full target, otherwise can be rerun as is.</summary>
    public static Block ReplicationBlock(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
            return Block.None;
        if (error.Contains("__replicate_", StringComparison.Ordinal) && error.Contains("exist", StringComparison.OrdinalIgnoreCase))
            return Block.StaleSnapshot;
        return IsFull(error) ? Block.Full : Block.None;
    }

    /// <summary>
    ///     Extra <c>__replicate_</c> snapshot cited by a replication error ("dataset@__replicate_&lt;job&gt;_&lt;timestamp&gt;__"):
    ///     argument of "replicate-snap-del", only if it belongs to THIS job (<paramref name="jobId" /> "100-0") and to the volume of its VM;
    ///     null otherwise (nothing else is ever deleted).
    /// </summary>
    public static string? StaleSnapshotOf(string? error, string jobId, int vmId)
    {
        if (ReplicationBlock(error) != Block.StaleSnapshot)
            return null;
        foreach (Match m in ReplicateSnapshotName().Matches(error!))
        {
            if (m.Groups[2].Value.StartsWith($"{NodeSshRules.ReplicateSnapPrefix}{jobId}_", StringComparison.Ordinal)
                && NodeSshRules.ReplicateSnapArgument(m.Groups[1].Value, m.Groups[2].Value, vmId) is { } argument)
                return argument;
        }

        return null;
    }

    /// <summary>
    ///     Fleecing storage present and active on all hosts of the job, other than the current one: local first (Proxmox advises against a
    ///     shared one); null: none.
    /// </summary>
    public static string? FleecingChoice(BackupJobDto job, IEnumerable<GuestSummary> guests, IReadOnlyCollection<NodeSummary> nodes, IEnumerable<StorageSummary> storages)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(nodes);
        var hosts = FleecingRules.Hosts(job.Selection, job.VmIds, job.Pool, job.Node, guests, nodes.Select(n => n.Name));
        return FleecingRules.Choices(FleecingRules.Storages(storages), hosts)
            .FirstOrDefault(s => !string.Equals(s.Storage, job.FleecingStorage, StringComparison.Ordinal))?.Storage;
    }

    [GeneratedRegex(@"\((\d+)\)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex VmIdInLabel();

    [GeneratedRegex(@"([A-Za-z0-9_.:/-]+)@(__replicate_[0-9]+-[0-9]+_[0-9]+__)", RegexOptions.CultureInvariant)]
    private static partial Regex ReplicateSnapshotName();

    [GeneratedRegex(@"^(?:vm|ct):(\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex HaSid();

    [GeneratedRegex(@"no space left|out of space|not enough space|quota exceeded|insufficient free space", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex FullPattern();
}

/// <summary>
///     backups-late: backup started right away for each late VM (<c>GuestOperationsService.BackupAsync</c>: storage of the scheduled
///     job, code 1131, exempt from arming outside stop mode). Diagnosis: VM locked or last failure "storage full", set aside and said.
/// </summary>
internal sealed class BackupsLateFix(IInventoryService inventory, IGuestOperationsService guests, IPbsWriterService writers) : IHealthFix
{
    /// <summary>Right of "Back up" on the VM page.</summary>
    public HealthFixRight Right { get; } = new(UserRoles.BackupVm, Capabilities.VmBackups);

    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.BackupsLate, HealthCheckIds.BackupsToCheck];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    private async Task<(HealthFixDiagnosis Diagnosis, IReadOnlyList<GuestSummary> Ready)> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        var all = (await inventory.GetGuestsAsync(datacenter, ct)).ToDictionary(g => g.VmId);
        var failures = (await writers.GetVzdumpFailuresAsync(false, ct)).Where(f => f.DatacenterId == context.TargetId)
            .GroupBy(f => f.VmId).ToDictionary(g => g.Key, g => g.MaxBy(f => f.Time)!.Message);
        var ready = new List<GuestSummary>();
        var skipped = new List<string>();
        foreach (var vmId in BackupFixRules.VmIdsOf(context.Finding.Items))
        {
            if (!all.TryGetValue(vmId, out var guest))
                continue;
            switch (BackupFixRules.BackupBlock(guest, failures.GetValueOrDefault(vmId)))
            {
                case BackupFixRules.Block.Locked:
                    skipped.Add(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Backup_Locked, guest.Name, guest.Lock));
                    break;
                case BackupFixRules.Block.Full:
                    skipped.Add(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Backup_Full, guest.Name));
                    break;
                default:
                    ready.Add(guest);
                    break;
            }
        }

        // The last failure of a ready VM (other than "storage full" and lock, already said) is quoted with its original sentence.
        foreach (var guest in ready)
        {
            if (failures.TryGetValue(guest.VmId, out var message) && !string.IsNullOrWhiteSpace(message))
                skipped.Add(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Backup_LastFailure, guest.Name, message.Trim()));
        }

        var names = ObjectList.Lines(ready.Select(g => g.Name));
        var cause = ObjectList.Lines(new[] { ready.Count > 0 ? string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Backup_Cause, ObjectList.Block(names)) : null }
            .Concat(skipped).OfType<string>());
        return ready.Count == 0
            ? (new HealthFixDiagnosis(skipped.Count > 0 ? cause : HealthFixService.CauseOf(context.Finding), Blocker: skipped.Count > 0 ? cause : Messages.Sante_Fix_Backup_Nothing), ready)
            : (new HealthFixDiagnosis(cause, Messages.Sante_Fix_Backup_Gesture, "bi-cloud-upload", names, Shown: HealthFixShown.Guests(ready.Select(g => g.VmId))), ready);
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return (await PlanAsync(context, ct)).Diagnosis;
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (diagnosis, ready) = await PlanAsync(context, ct);
        if (ready.Count == 0)
            throw ApiException.InvalidState(diagnosis.Blocker ?? diagnosis.Cause);
        HealthFixShown.Ensure(context, diagnosis);
        return await HealthFixRuns.EachAsync(ready, g => g.Name, g => guests.BackupAsync(context.TargetId, g.VmId, new BackupRequest(), context.User, ct));
    }
}

/// <summary>
///     replication-failed, replication-late: each failed or late replication rerun right away (<c>schedule_now</c>, code 1167);
///     safe and reversible, runs on its own. Diagnosis on the last error: full target set aside and said; extra <c>__replicate_</c> snapshot
///     on the target: separate action "Delete the replication snapshot" ("replicate-snap-del" verb, arming, audit
///     1143 on the VM), the exact name displayed and only that of the failed job, then this job rerun; never done on its own.
/// </summary>
internal sealed class ReplicationRunFix(IGuestOperationsService guests, ISettingsService settings, IInventoryService inventory, NodeSshService ssh)
    : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.ReplicationFailed, HealthCheckIds.ReplicationLate];

    /// <summary>Right of "Back up" on the VM page, function checked again on the datacenter.</summary>
    public HealthFixRight Right { get; } = new(UserRoles.BackupVm, Capabilities.VmBackups);

    public bool IsSafeAuto => true;
    public bool IsDeletion => false;

    /// <summary>Extra snapshot of a job: the argument of "replicate-snap-del" and the target node where it is.</summary>
    private sealed record StaleSnapshot(ReplicationJobState Job, string Argument, string Target);

    private async Task<(HealthFixDiagnosis Diagnosis, IReadOnlyList<ReplicationJobState> Ready, StaleSnapshot? Stale)> PlanAsync(HealthFixContext context,
        CancellationToken ct)
    {
        var failed = context.Check == HealthCheckIds.ReplicationFailed;
        var jobs = (await guests.GetReplicationIssuesAsync(context.TargetId, (int)settings.GetInteger(HealthSettings.ReplicationLateHours), ct))
            .Where(j => j.Failed == failed).ToList();
        var ready = new List<ReplicationJobState>();
        var skipped = new List<string>();
        StaleSnapshot? stale = null;
        foreach (var job in jobs)
        {
            if (job.Removing)
            {
                skipped.Add(string.Format(CultureInfo.CurrentCulture, Messages.Replication_Removing, job.Id));
                continue;
            }

            switch (BackupFixRules.ReplicationBlock(job.Error))
            {
                case BackupFixRules.Block.StaleSnapshot:
                    if (stale is null && job.Target is { Length: > 0 } target && BackupFixRules.StaleSnapshotOf(job.Error, job.Id, job.VmId) is { } argument)
                        stale = new StaleSnapshot(job, argument, target);
                    else
                        skipped.Add(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Replication_Stale, job.Id, job.Target));
                    break;
                case BackupFixRules.Block.Full:
                    skipped.Add(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Replication_Full, job.Id, job.Target));
                    break;
                default:
                    ready.Add(job);
                    break;
            }
        }

        // Action run on its own: the deletion is never part of it, the job stays set aside and said.
        if (stale is not null && context.Auto)
        {
            skipped.Add(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Replication_Stale, stale.Job.Id, stale.Target));
            stale = null;
        }

        if (stale is not null)
        {
            var snapCause = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Replication_SnapCause, stale.Job.Id, stale.Argument, stale.Target);
            return (new HealthFixDiagnosis(snapCause, Messages.Sante_Fix_Replication_SnapGesture, "bi-trash", $"{stale.Argument} ({stale.Target})",
                Shown: stale.Argument, Deletion: true), ready, stale);
        }

        var names = ObjectList.Lines(ready.Select(j => $"{j.Id} → {j.Target}"));
        var cause = ObjectList.Lines(new[] { ready.Count > 0 ? string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Replication_Cause, ObjectList.Block(names)) : null }
            .Concat(skipped).OfType<string>());
        return ready.Count == 0
            ? (new HealthFixDiagnosis(skipped.Count > 0 ? cause : HealthFixService.CauseOf(context.Finding),
                Blocker: skipped.Count > 0 ? cause : Messages.Sante_Fix_Replication_Nothing), ready, null)
            : (new HealthFixDiagnosis(cause, Messages.Sante_Fix_Replication_Gesture, "bi-arrow-repeat", names, Shown: string.Join(',', ready.Select(j => $"{j.Id}>{j.Target}"))),
                ready, null);
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return (await PlanAsync(context, ct)).Diagnosis;
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (diagnosis, ready, stale) = await PlanAsync(context, ct);
        if (stale is not null)
            return await DeleteSnapshotAsync(context, stale, ct);
        if (ready.Count == 0)
            throw ApiException.InvalidState(diagnosis.Blocker ?? diagnosis.Cause);
        HealthFixShown.Ensure(context, diagnosis);
        return await HealthFixRuns.EachAsync(ready, j => j.Id, j => guests.ReplicateNowAsync(context.TargetId, j.VmId, j.Id, context.User, ct));
    }

    /// <summary>The only snapshot shown (refusal if it has changed since), deleted on the target and audited on the VM, then the job rerun.</summary>
    private async Task<OperationResult> DeleteSnapshotAsync(HealthFixContext context, StaleSnapshot stale, CancellationToken ct)
    {
        if (!string.Equals(context.Shown, stale.Argument, StringComparison.Ordinal))
            throw ApiException.Conflict(Messages.Sante_Fix_Changed);
        var found = await inventory.FindGuestAsync(context.TargetId, stale.Job.VmId, ct);
        await HealthFixScript.RunAsync(ssh, found.Datacenter, stale.Target, NodeSshCommand.ReplicateSnapDel, context.User, ct, stale.Argument,
            auditGuest: new NodeSshAuditGuest(found.Guest.VmId, found.Guest.Name, found.Guest.Type));
        return await guests.ReplicateNowAsync(context.TargetId, stale.Job.VmId, stale.Job.Id, context.User, ct);
    }
}

/// <summary>
///     ha-error: HA service in error repaired without stopping the VM (resource removed then put back with the same options, code 1124);
///     fence or recovery on an offline node: the node powered on by its IPMI (<c>NodeHardwareService.PowerOnAsync</c>).
/// </summary>
internal sealed class HaErrorFix(IInventoryService inventory, IGuestOperationsService guests, INodeHardwareService hardware, IProxmoxClientFactory? clients = null) : IHealthFix
{
    /// <summary>"HA" right of the VM page.</summary>
    public HealthFixRight Right { get; } = new(UserRoles.HaVm, Capabilities.VmHa);

    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.HaError];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;
    public bool IsHeavyRead => true;

    private async Task<(HealthFixDiagnosis Diagnosis, GuestSummary? Guest, string? NodeToPowerOn)> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        var sid = context.Subject ?? "";
        var cause = HealthFixService.CauseOf(context.Finding);
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        if (BackupFixRules.VmIdOfSid(sid) is not { } vmId || (await inventory.GetGuestsAsync(datacenter, ct)).FirstOrDefault(g => g.VmId == vmId) is not { } guest)
            return (new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Ha_NoGuest, sid)), null, null);
        var node = (await inventory.GetNodesAsync(datacenter, ct)).FirstOrDefault(n => n.Name == guest.Node);
        if (node is { Online: false })
        {
            // Off because somebody works on it: not offered, as the button would refuse it.
            if (hardware.StartRefusal(context.TargetId, node.Name) is { Length: > 0 } held)
                return (new HealthFixDiagnosis(cause, Blocker: held), guest, null);
            var card = await hardware.GetAsync(context.TargetId, node.Name, ct);
            return card is { Card: not null, Read: true, CanPowerOn: true }
                ? (new HealthFixDiagnosis(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Ha_NodeDown, sid, node.Name), Messages.Sante_Fix_PowerOn_Gesture,
                    "bi-power", node.Name, Shown: $"power-on:{node.Name}"), guest, node.Name)
                : (new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Ha_NodeDownNoCard, sid, node.Name)), guest, null);
        }

        // The cause of the last failed start (storage, memory, node) is said before the action.
        var why = await LastStartFailureAsync(datacenter, guest, ct);
        var text = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Ha_Cause, guest.Name, sid) + await WarningsAsync(datacenter, guest, sid, ct);
        return (new HealthFixDiagnosis(why.Length == 0 ? text : $"{why} {text}", Messages.Sante_Fix_Ha_Gesture,
            "bi-shield-check", $"{guest.Name} ({sid})", Shown: $"repair:{HealthFixShown.Guests([guest.VmId])}:{guest.Name}"), guest, null);
    }

    /// <summary>"The VM starts" (stopped, state started) and "failback active", read on the resource; nothing if it cannot be read.</summary>
    private async Task<string> WarningsAsync(DatacenterRecord datacenter, GuestSummary guest, string sid, CancellationToken ct)
    {
        if (clients is null)
            return "";
        try
        {
            var resource = (await clients.CreateReader(datacenter).GetAsync<List<PveHaResource>>("cluster/ha/resources", ct: ct)).FirstOrDefault(r => r.Sid == sid);
            return resource is null ? "" : string.Concat(HaRepairRules.Warnings(GuestOperationsService.OptionsOf(sid, resource), guest.IsRunning).Select(w => " " + w));
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException)
        {
            return "";
        }
    }

    /// <summary>Log of the last start task (qmstart, vzstart) of the VM if it failed, read in read-only mode; empty if nothing can be read.</summary>
    private async Task<string> LastStartFailureAsync(DatacenterRecord datacenter, GuestSummary guest, CancellationToken ct)
    {
        if (clients is null)
            return "";
        try
        {
            var reader = clients.CreateReader(datacenter);
            var tasks = await reader.GetAsync<List<PveTaskListItem>>($"nodes/{Uri.EscapeDataString(guest.Node)}/tasks",
                new Dictionary<string, string?> { ["vmid"] = guest.VmId.ToString(CultureInfo.InvariantCulture), ["limit"] = "20", ["source"] = "all" }, ct);
            var last = tasks.Where(t => HaStartCauseRules.IsStartTask(t.Type) && t.Upid is not null).OrderByDescending(t => t.StartTime).FirstOrDefault();
            if (last is null || string.Equals(last.Status, "OK", StringComparison.Ordinal) || string.IsNullOrEmpty(last.Status))
                return "";
            var log = await reader.GetAsync<List<PveTaskLogLine>>($"nodes/{Uri.EscapeDataString(guest.Node)}/tasks/{Uri.EscapeDataString(last.Upid!)}/log",
                new Dictionary<string, string?> { ["start"] = "0", ["limit"] = "200" }, ct);
            return HaStartCauseRules.Reason([.. log.OrderBy(l => l.N).Select(l => l.T ?? "")]);
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            // Unreadable log: the diagnosis stays the previous one, without the cause.
            return "";
        }
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return (await PlanAsync(context, ct)).Diagnosis;
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (diagnosis, guest, powerOn) = await PlanAsync(context, ct);
        if (diagnosis.Blocker is not null || guest is null)
            throw ApiException.InvalidState(diagnosis.Blocker ?? diagnosis.Cause);
        // A node that went down (or came back) since the window was opened: another action than the one shown.
        HealthFixShown.Ensure(context, diagnosis);
        if (powerOn is not null)
        {
            await hardware.PowerOnAsync(context.TargetId, powerOn, context.User, ct);
            return new OperationResult();
        }

        return await guests.RepairHaAsync(context.TargetId, guest.VmId, context.User, ct);
    }
}

/// <summary>
///     ha-put-back: VM taken out of HA by wilco and not put back: put back with the options kept in the database, armed and
///     audited (HaAdd); refused if it would stop the VM; "the VM starts" and "failback active" said beforehand.
/// </summary>
internal sealed class HaPutBackFix(IInventoryService inventory, IGuestOperationsService guests) : IHealthFix
{
    public HealthFixRight Right { get; } = new(UserRoles.HaVm, Capabilities.VmHa);

    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.HaPutBack];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var sid = context.Subject ?? "";
        var cause = HealthFixService.CauseOf(context.Finding);
        if (BackupFixRules.VmIdOfSid(sid) is not { } vmId)
            return new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Ha_NoGuest, sid));
        var guest = (await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(context.TargetId, ct), ct)).FirstOrDefault(g => g.VmId == vmId);
        if (guest is null || await guests.PendingPutBackAsync(context.TargetId, vmId, ct) is not { } options)
            return new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Ha_Repair_NotPending, sid));
        var text = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_HaPutBack_Cause, $"{guest.Name} ({vmId})",
            string.Join(", ", HaRepairRules.AddForm(options).Where(p => p.Key != "sid").Select(p => $"{p.Key}={p.Value}")));
        return new HealthFixDiagnosis(string.Concat([text, .. HaRepairRules.Warnings(options, guest.IsRunning).Select(w => " " + w)]),
            Messages.Sante_Fix_HaPutBack_Gesture, "bi-shield-check", $"{guest.Name} ({sid})");
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var diagnosis = await DiagnoseAsync(context, ct);
        if (diagnosis.Blocker is not null || BackupFixRules.VmIdOfSid(context.Subject ?? "") is not { } vmId)
            throw ApiException.InvalidState(diagnosis.Blocker ?? diagnosis.Cause);
        return await guests.PutBackPendingAsync(context.TargetId, vmId, context.User, ct);
    }
}

/// <summary>
///     backup-fleecing: the job moves to a fleecing storage present on all its hosts (local first), through
///     <c>ClusterConfigService.SaveBackupJobAsync</c> (job code, arming, audit); the rest of the job is kept as is.
/// </summary>
internal sealed class BackupFleecingFix(IInventoryService inventory, IClusterConfigService config, IProxmoxClientFactory? clients = null,
    IAuditService? audit = null) : IHealthFix
{
    /// <summary>Reading of the second action: the storage kept, its list before and after, the added nodes.</summary>
    private sealed record AddNodePlan(HealthFixDiagnosis Diagnosis, DatacenterRecord? Datacenter = null, HealthFixStorageNodesDto? Nodes = null);
    /// <summary>Right of "Edit the job" of the scheduled backups.</summary>
    public HealthFixRight Right { get; } = new(UserRoles.ManageBackupJobs, Capabilities.NodesMaintenance);

    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.BackupFleecing];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    private async Task<(HealthFixDiagnosis Diagnosis, BackupJobDto? Job, string? Storage)> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        var cause = HealthFixService.CauseOf(context.Finding);
        var job = (await config.GetBackupJobsAsync(context.TargetId, ct)).Jobs.FirstOrDefault(j => j.Id == context.Subject);
        if (job is null)
            return (new HealthFixDiagnosis(cause, Blocker: Messages.Sante_Fix_Fleecing_NoJob), null, null);
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        var all = await inventory.GetGuestsAsync(datacenter, ct);
        if (FleecingRules.Gaps(job, all, nodes, storages).Count == 0)
            return (new HealthFixDiagnosis(cause, Blocker: Messages.Sante_Fix_Fleecing_Nothing), job, null);
        if (BackupFixRules.FleecingChoice(job, all, nodes, storages) is not { } storage)
            return (new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Fleecing_NoChoice, job.Id, job.FleecingStorage)), job, null);
        return (new HealthFixDiagnosis(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Fleecing_Cause, job.Id, job.FleecingStorage, storage),
            Messages.Sante_Fix_Fleecing_Gesture, "bi-hdd-stack", $"{job.Id} : {storage}", Shown: storage), job, storage);
    }

    private static bool IsAddNode(HealthFixContext context) => context.Shown?.StartsWith(BackupFixRules.AddNodeChoice, StringComparison.Ordinal) == true;

    /// <summary>
    ///     "Add the node to the storage": the fleecing storage of the job is kept, the hosts where it is missing are
    ///     added to its node list. Infra admin (storage.cfg applies to the whole cluster); a ZFS pool missing on a host blocks before writing.
    /// </summary>
    private async Task<AddNodePlan> AddNodePlanAsync(HealthFixContext context, CancellationToken ct)
    {
        var cause = HealthFixService.CauseOf(context.Finding);
        if (clients is null)
            return new AddNodePlan(new HealthFixDiagnosis(cause));
        var job = (await config.GetBackupJobsAsync(context.TargetId, ct)).Jobs.FirstOrDefault(j => j.Id == context.Subject);
        if (job?.FleecingStorage is not { Length: > 0 } storage)
            return new AddNodePlan(new HealthFixDiagnosis(cause, Blocker: Messages.Sante_Fix_Fleecing_NoJob));
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        var present = storages.Where(s => s.Storage == storage).Select(s => s.Node).ToHashSet(StringComparer.Ordinal);
        var missing = FleecingRules.Gaps(job, await inventory.GetGuestsAsync(datacenter, ct), nodes, storages)
            .Select(g => g.Host).Where(h => !present.Contains(h)).Order(StringComparer.Ordinal).ToList();
        if (missing.Count == 0)
            return new AddNodePlan(new HealthFixDiagnosis(cause, Blocker: Messages.Sante_Fix_Fleecing_Nothing));
        var reader = clients.CreateReader(datacenter);
        var stored = await reader.GetAsync<JsonElement>($"storage/{Uri.EscapeDataString(storage)}", ct: ct);
        var before = BackupFixRules.Split(NodeParsers.Text(stored, "nodes"));
        if (BackupFixRules.NodesAfter(NodeParsers.Text(stored, "nodes"), missing) is not { } after)
            return new AddNodePlan(new HealthFixDiagnosis(cause, Blocker: F(Messages.Sante_Fix_AddNode_AllNodes, storage)));
        var blocker = context.User.Roles.Contains(UserRoles.DevOps, StringComparer.Ordinal) ? null : Messages.Sante_Fix_Accounts_AdminOnly;
        // ZFS pool: the added node must have it ("rpool/data": the "rpool" pool), otherwise the storage would stay inactive on it.
        if (NodeParsers.Text(stored, "type") == "zfspool" && NodeParsers.Text(stored, "pool") is { Length: > 0 } pool)
        {
            var root = pool.Split('/')[0];
            foreach (var host in missing)
            {
                var pools = await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(host)}/disks/zfs", ct: ct);
                if (pools.ValueKind != JsonValueKind.Array || !pools.EnumerateArray().Any(p => NodeParsers.Text(p, "name") == root))
                    blocker = F(Messages.Sante_Fix_AddNode_NoPool, pool, host);
            }
        }

        var shown = new HealthFixStorageNodesDto(storage, job.Id, before, after);
        return new AddNodePlan(new HealthFixDiagnosis(F(Messages.Sante_Fix_AddNode_Cause, job.Id, storage, ObjectList.Block(missing)), Messages.Sante_Fix_AddNode_Gesture,
            "bi-plus-lg", F(Messages.Sante_Fix_AddNode_Target, storage), blocker, Shown: BackupFixRules.AddNodeShown(storage, after), StorageNodes: shown), datacenter, shown);
    }

    /// <summary>
    ///     Writes the node list (PUT storage, <c>SendAsync</c> arming veto), reads the storage again on each added node; inactive:
    ///     previous list put back and refusal. Success and failure audited (StorageAdd).
    /// </summary>
    private async Task<OperationResult> AddNodeAsync(HealthFixContext context, CancellationToken ct)
    {
        if (!context.User.Roles.Contains(UserRoles.DevOps, StringComparer.Ordinal))
            throw ApiException.Forbidden(Messages.Sante_Fix_Accounts_AdminOnly);
        var plan = await AddNodePlanAsync(context, ct);
        if (plan.Diagnosis.Blocker is { } blocker)
            throw ApiException.InvalidState(blocker);
        if (plan is not { Datacenter: { } datacenter, Nodes: { } nodes } || clients is null || audit is null)
            throw ApiException.InvalidState(plan.Diagnosis.Cause);
        // Only the list seen in the dialog gets written: a storage or host changed since is refused.
        if (!string.Equals(context.Shown, plan.Diagnosis.Shown, StringComparison.Ordinal))
            throw ApiException.Conflict(Messages.Sante_Fix_Changed);
        var path = $"storage/{Uri.EscapeDataString(nodes.Storage)}";
        var detail = new AuditContext
        {
            Datacenter = datacenter, EntityName = nodes.Storage,
            Detail = AuditDetail.Of(nameof(Messages.Sante_Fix_AddNode_Audit), string.Join(", ", nodes.Added), nodes.Storage, string.Join(",", nodes.After))
        };
        var writer = clients.CreateWriter(datacenter, context.User);
        try
        {
            await writer.PutAsync(path, [new("nodes", string.Join(",", nodes.After))], ct);
            var reader = clients.CreateReader(datacenter);
            foreach (var host in nodes.Added)
            {
                var status = await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(host)}/storage/{Uri.EscapeDataString(nodes.Storage)}/status", ct: ct);
                if (NodeParsers.Number(status, "active") is not 1.0)
                {
                    await writer.PutAsync(path, [new("nodes", string.Join(",", nodes.Before))], CancellationToken.None);
                    throw ApiException.InvalidState(F(Messages.Sante_Fix_AddNode_Inactive, nodes.Storage, host));
                }
            }
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(context.User, AuditActions.StorageAdd, AuditEntityTypes.Datacenter, datacenter.Id, detail.Failed(ex.Message));
            throw;
        }

        await audit.LogAsync(context.User, AuditActions.StorageAdd, AuditEntityTypes.Datacenter, datacenter.Id, detail);
        return new OperationResult();
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return IsAddNode(context) ? (await AddNodePlanAsync(context, ct)).Diagnosis : (await PlanAsync(context, ct)).Diagnosis;
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (IsAddNode(context))
            return await AddNodeAsync(context, ct);
        var (diagnosis, job, storage) = await PlanAsync(context, ct);
        if (job is null || storage is null)
            throw ApiException.InvalidState(diagnosis.Blocker ?? diagnosis.Cause);
        HealthFixShown.Ensure(context, diagnosis);
        await config.SaveBackupJobAsync(context.TargetId, job.Id, ClusterConfigParsers.Request(job) with { FleecingStorage = storage }, context.User, ct);
        return new OperationResult();
    }
}

/// <summary>The same action on several elements: each attempted, the first result returned, the failures gathered into one error.</summary>
internal static class HealthFixRuns
{
    public static async Task<OperationResult> EachAsync<T>(IReadOnlyList<T> items, Func<T, string> name, Func<T, Task<OperationResult>> run)
    {
        OperationResult? first = null;
        var failures = new List<string>();
        foreach (var item in items)
        {
            try
            {
                var result = await run(item);
                first ??= result;
            }
            catch (ApiException ex)
            {
                failures.Add($"{name(item)} ({ex.Message})");
            }
        }

        if (failures.Count > 0)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Some_Failed, failures.Count, items.Count, ObjectList.Block(failures)));
        return first ?? new OperationResult();
    }
}
