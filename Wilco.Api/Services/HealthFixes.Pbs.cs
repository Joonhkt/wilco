using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Cause of a failed PBS job read in its last state: network (transient), token, rights or chunk (lasting: rerunning changes nothing).</summary>
internal enum PbsJobCause
{
    Unknown,
    Network,
    Token,
    Rights,
    Chunk
}

/// <summary>Pure core of the PBS actions of Health: targeted job, rerun call, full datastore.</summary>
internal static class PbsHealthFixRules
{
    /// <summary>Classifies the last state of a job: network first (transient, even if a chunk is cited), then token, rights, chunk.</summary>
    public static PbsJobCause Classify(string? state)
    {
        var text = (state ?? "").ToLowerInvariant();
        if (text.Length == 0)
            return PbsJobCause.Unknown;
        if (ContainsAny(text, "connection refused", "timed out", "timeout", "no route to host", "name or service not known", "network is unreachable", "connection reset", "broken pipe", "tls handshake"))
            return PbsJobCause.Network;
        if (ContainsAny(text, "authentication failed", "invalid token", "token expired", "401", "unauthorized", "invalid credentials", "invalid ticket"))
            return PbsJobCause.Token;
        if (ContainsAny(text, "permission check failed", "permission denied", "403", "access denied", "forbidden"))
            return PbsJobCause.Rights;
        return ContainsAny(text, "chunk", "corrupt", "checksum", "digest") ? PbsJobCause.Chunk : PbsJobCause.Unknown;
    }

    private static bool ContainsAny(string text, params string[] words) => words.Any(w => text.Contains(w, StringComparison.Ordinal));

    public const string Prune = "prune";
    public const string Verify = "verify";
    public const string Sync = "sync";
    public const string Gc = "gc";

    /// <summary>Subject of the "Failed job" item ("verify/v-archive"): the type and identifier of the job; null if unreadable.</summary>
    public static (string Type, string Id)? ParseJob(string? subject)
    {
        var slash = subject?.IndexOf('/', StringComparison.Ordinal) ?? -1;
        if (slash <= 0 || slash == subject!.Length - 1)
            return null;
        var type = subject[..slash];
        return type is Prune or Verify or Sync or Gc ? (type, subject[(slash + 1)..]) : null;
    }

    /// <summary>PBS call that reruns the job (<c>POST admin/{type}/{id}/run</c>); null for a GC (started on the datastore).</summary>
    public static string? RunPath(string type, string id) =>
        type is Prune or Verify or Sync ? $"admin/{type}/{Uri.EscapeDataString(id)}/run" : null;

    /// <summary>Audit code (3134 verify, 3135 prune, 3189 sync) and label of the tracked task.</summary>
    public static (string Action, string Task) Audit(string type) => type switch
    {
        Verify => (AuditActions.PbsVerify, Messages.Task_PbsVerify),
        Prune => (AuditActions.PbsPrune, Messages.Task_PbsPrune),
        Sync => (AuditActions.PbsSyncRun, Messages.Task_PbsSync),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Job PBS sans relance (GC : GarbageCollectAsync).")
    };

    /// <summary>
    ///     Full datastore: at the critical threshold of Health, or PBS ran out of space ("no space left on device", ENOSPC). A GC or a rerun
    ///     job would fail again: pruning first.
    /// </summary>
    public static bool IsFull(PbsDatastoreDto? store, string? lastError, double critical)
    {
        var text = lastError ?? store?.LastGcStatus ?? "";
        if (text.Contains("no space left", StringComparison.OrdinalIgnoreCase) || text.Contains("ENOSPC", StringComparison.Ordinal))
            return true;
        return store is { UsageReadable: true, Total: > 0 } && DisplayFormat.Ratio(store.Used, store.Total) >= critical;
    }
}

/// <summary>Common reading of the PBS actions: the server view read again just now and the critical threshold of the datastores.</summary>
internal sealed class PbsHealthReader(IPbsService pbs, ISettingsService settings)
{
    public IPbsService Pbs => pbs;

    /// <summary>PBS read again now; unreachable: its error, never "nothing left to fix".</summary>
    public async Task<PbsOverviewDto> OverviewAsync(HealthFixContext context, CancellationToken ct)
    {
        var overview = await pbs.GetOverviewAsync(context.TargetId, context.User, true, ct);
        return overview.Reachable ? overview : throw ApiException.InvalidState(overview.Error?.Message ?? F(Messages.Health_Unreachable, overview.Server.Name));
    }

    public double Critical => settings.GetInteger(Entities.Settings.HealthSettings.StorageCriticalPercent) / 100.0;

    /// <summary>The action on a PBS follows the buttons of its page: "operate a PBS" role and its function.</summary>
    public static readonly HealthFixRight Right = new(UserRoles.OperatePbs, Capabilities.PbsOperate);
}

/// <summary>
///     "Failed job": "Run the job again" (verify, prune, sync by <c>admin/{type}/{id}/run</c>, GC by the datastore). Diagnosis: the
///     job read again and the error of its last run; full datastore: prune first. Safe and reversible, done on its own (PO), except a prune
///     and a sync that removes what its source no longer has (they delete backups: never alone).
/// </summary>
internal sealed class PbsJobFix(IPbsService pbs, ISettingsService settings) : IHealthFix
{
    private readonly PbsHealthReader _Reader = new(pbs, settings);

    public IReadOnlyCollection<string> Checks => [HealthCheckIds.PbsJob];
    public bool IsSafeAuto => true;
    public bool IsDeletion => false;
    public HealthFixRight Right => PbsHealthReader.Right;

    private sealed record Plan(string Type, string Id, string Cause, string Target, string? Blocker);

    private async Task<Plan?> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        if (PbsHealthFixRules.ParseJob(context.Subject) is not var (type, id))
            return null;
        var overview = await _Reader.OverviewAsync(context, ct);
        if (overview.Jobs.FirstOrDefault(j => j.Type == type && j.Id == id) is not { } job || !(job.Failed || job.Warned))
            return null;
        var storeName = job.Store ?? job.Id;
        var store = overview.Datastores.FirstOrDefault(d => d.Name == storeName);
        string? blocker = null;
        if (context.Auto && type == PbsHealthFixRules.Prune)
            blocker = Messages.PbsFix_Blocker_PruneNotAuto;
        else if (context.Auto && type == PbsHealthFixRules.Sync && await SyncBlockerAsync(context.TargetId, id, ct) is { } deletes)
            blocker = deletes;
        else if (type != PbsHealthFixRules.Prune && PbsHealthFixRules.IsFull(store, job.LastRunState, _Reader.Critical))
            blocker = F(Messages.PbsFix_Blocker_Full, storeName);
        // Lasting cause (token, rights, chunk): the job is not rerun, neither on its own nor by hand, until it is fixed.
        var failure = PbsHealthFixRules.Classify(job.LastRunState);
        blocker ??= failure switch
        {
            PbsJobCause.Token => Messages.PbsFix_Blocker_Token,
            PbsJobCause.Rights => Messages.PbsFix_Blocker_Rights,
            PbsJobCause.Chunk => Messages.PbsFix_Blocker_Chunk,
            _ => null
        };
        var cause = F(Messages.PbsFix_Cause_JobFailed, type, id, storeName, job.LastRunState);
        if (failure == PbsJobCause.Network)
            cause = $"{cause} {Messages.PbsFix_Cause_Network}";
        return new Plan(type, id, cause, $"{overview.Server.Name} : {type} {id}", blocker);
    }

    /// <summary>Why this sync does not run on its own: it deletes backups ("remove-vanished"), or the option could not be read; null: it may.</summary>
    private async Task<string?> SyncBlockerAsync(string serverId, string id, CancellationToken ct)
    {
        try
        {
            var config = await _Reader.Pbs.GetConfigAsync(serverId, ct);
            if (config.JobsError is null && config.Jobs.FirstOrDefault(j => j.Kind == PbsJobKind.Sync && j.Id == id) is { } job)
                return job.RemoveVanished ? Messages.PbsFix_Blocker_SyncNotAuto : null;
        }
        catch (ApiException)
        {
            // Not read: same answer as an unknown job.
        }

        return Messages.PbsFix_Blocker_SyncUnread;
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct) =>
        await PlanAsync(context, ct) is { } plan
            ? new HealthFixDiagnosis(plan.Cause, Messages.PbsFix_Gesture_RunJob, "bi-arrow-repeat", plan.Target, plan.Blocker)
            : new HealthFixDiagnosis(Messages.PbsFix_Cause_Fixed);

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        var plan = await PlanAsync(context, ct);
        if (plan is null || plan.Blocker is not null)
            throw ApiException.InvalidState(plan?.Blocker ?? Messages.PbsFix_Cause_Fixed);
        return await _Reader.Pbs.RunJobAsync(context.TargetId, plan.Type, plan.Id, context.User, ct);
    }
}

/// <summary>
///     "Failed garbage collection": "Clean up the datastore" (GC rerun). Diagnosis: GC failed because the datastore is full,
///     so prune first ("Prune the datastore", never alone). The button of the item keeps the GC dialog of the PBS page; this action
///     runs on its own (safe and reversible).
/// </summary>
internal sealed class PbsGcFix(IPbsService pbs, ISettingsService settings) : IHealthFix
{
    private readonly PbsHealthReader _Reader = new(pbs, settings);

    public IReadOnlyCollection<string> Checks => [HealthCheckIds.PbsGc];
    public bool IsSafeAuto => true;
    public bool IsDeletion => false;
    public HealthFixRight Right => PbsHealthReader.Right;

    private async Task<(string Cause, string Target, string? Blocker)?> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        var overview = await _Reader.OverviewAsync(context, ct);
        if (overview.Datastores.FirstOrDefault(d => d.Name == context.Subject) is not { } store || !(PbsSummary.GcFailed(store) || PbsSummary.GcWarned(store)))
            return null;
        var blocker = PbsHealthFixRules.IsFull(store, null, _Reader.Critical) ? F(Messages.PbsFix_Blocker_Full, store.Name) : null;
        return (F(Messages.PbsFix_Cause_GcFailed, store.Name, store.LastGcStatus), $"{overview.Server.Name} : {store.Name}", blocker);
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct) =>
        await PlanAsync(context, ct) is { } plan
            ? new HealthFixDiagnosis(plan.Cause, Messages.PbsFix_Gesture_Gc, "bi-recycle", plan.Target, plan.Blocker)
            : new HealthFixDiagnosis(Messages.PbsFix_Cause_Fixed);

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        var plan = await PlanAsync(context, ct);
        if (plan is not { Blocker: null })
            throw ApiException.InvalidState(plan?.Blocker ?? Messages.PbsFix_Cause_Fixed);
        return await _Reader.Pbs.GarbageCollectAsync(context.TargetId, context.Subject!, context.User, ct);
    }
}

/// <summary>
///     "Backups with another owner": "Take back the backups" (<c>change-owner</c> to the account that backs up into the
///     datastore, that of the PVE storage). Content read again just now, only the groups still at fault; one job, one step per group, audited
///     (3152). Never done on its own; the token needs Datastore.Modify (PO).
/// </summary>
internal sealed class PbsOwnerFix(IPbsService pbs, ISettingsService settings) : IHealthFix
{
    private readonly PbsHealthReader _Reader = new(pbs, settings);

    public IReadOnlyCollection<string> Checks => [HealthCheckIds.PbsOwner];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;
    public HealthFixRight Right => PbsHealthReader.Right;

    private async Task<IReadOnlyList<PbsGroupDto>> GroupsAsync(HealthFixContext context, CancellationToken ct) =>
        string.IsNullOrEmpty(context.Subject)
            ? []
            : (await _Reader.Pbs.GetContentAsync(context.TargetId, context.Subject, true, ct)).Groups.Where(g => g.OwnerAlert is not null).ToList();

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        var groups = await GroupsAsync(context, ct);
        if (groups.Count == 0)
            return new HealthFixDiagnosis(Messages.PbsFix_Cause_Fixed);
        // Group that may be another datacenter's: never taken back, said when there is nothing else to do.
        var contested = groups.FirstOrDefault(g => g.OwnerAlert!.Contested is not null)?.OwnerAlert!.Contested;
        groups = Certain(groups);
        if (groups.Count == 0)
            return new HealthFixDiagnosis(contested!, Messages.PbsFix_Gesture_Owner, "bi-person-check", context.Subject, contested);
        var owners = ObjectList.Block(groups.Select(g => g.OwnerAlert!.ExpectedOwner).Distinct(StringComparer.Ordinal));
        return new HealthFixDiagnosis(F(Messages.PbsFix_Cause_Owner, groups.Count, context.Subject, owners), Messages.PbsFix_Gesture_Owner,
            "bi-person-check", F(Messages.PbsFix_Target_Groups, context.Subject, groups.Count), Shown: Shown(groups));
    }

    private static IReadOnlyList<PbsGroupDto> Certain(IReadOnlyList<PbsGroupDto> groups) => [.. groups.Where(g => g.OwnerAlert!.Contested is null)];

    /// <summary>Print of the groups and of their new owners (a datastore holds hundreds of them): sent back with the action.</summary>
    private static string Shown(IReadOnlyList<PbsGroupDto> groups) => TextRules.Sha256Hex(string.Join('\n',
        groups.Select(g => $"{g.Namespace}|{g.BackupType}/{g.BackupId}>{g.OwnerAlert!.ExpectedOwner}").Order(StringComparer.Ordinal)));

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        var found = await GroupsAsync(context, ct);
        var groups = Certain(found);
        if (groups.Count == 0)
            throw ApiException.InvalidState(found.Count == 0 ? Messages.PbsFix_Cause_Fixed : found[0].OwnerAlert!.Contested!);
        HealthFixShown.Ensure(context, new HealthFixDiagnosis(Messages.PbsFix_Gesture_Owner, Shown: Shown(groups)));
        var request = new PbsGroupsRequest
        {
            Action = PbsGroupAction.ChangeOwner,
            Groups = groups.Select(g => new PbsGroupRef { Namespace = g.Namespace, BackupType = g.BackupType, BackupId = g.BackupId }).ToList()
        };
        return new OperationResult { Job = await _Reader.Pbs.RunGroupsAsync(context.TargetId, context.Subject!, request, context.User, ct) };
    }
}
