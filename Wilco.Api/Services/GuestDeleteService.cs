using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Delete VMs (VM page, "…" of the Inventory, row or grouped bar): one or more VMs of the same datacenter, stopped, and optionally
///     their PBS backups. One job, one subtask per VM: the VM (purge of its disks, audit and follow-up by
///     <see cref="IGuestOperationsService.DestroyAsync" />), then its PBS groups, only if the VM is really gone.
/// </summary>
public interface IGuestDeleteService
{
    /// <summary>What would be deleted: each VM, what prevents it, its PBS backups (nothing is modified).</summary>
    Task<GuestDeletePlanDto> PlanAsync(IReadOnlyList<GuestTarget> targets, CancellationToken ct);

    /// <summary>
    ///     Starts the deletion: confirmation (VM name, or number of VMs), plan re-read, no VM running or busy, backups readable
    ///     and specific to each VM if they are requested; a refusal is audited.
    /// </summary>
    Task<JobDto> DeleteAsync(GuestDeleteRequest request, AppUser user, CancellationToken ct);
}

internal sealed class GuestDeleteService(
    IInventoryService inventory,
    IGuestOperationsService guests,
    IPbsService pbs,
    IPbsServerRepository servers,
    IJobRunner jobs,
    ITaskTracker tracker,
    IAuditService audit,
    Wilco.Api.Proxmox.IProxmoxClientFactory clients,
    IClusterConfigService config,
    IAccessContext access,
    ISettingsService settings,
    BackupListCache backupLists,
    TimeProvider time) : IGuestDeleteService
{
    public async Task<GuestDeletePlanDto> PlanAsync(IReadOnlyList<GuestTarget> targets, CancellationToken ct)
    {
        var checkedTargets = guests.CheckBulkTargets(targets);
        var datacenterId = SingleDatacenter(checkedTargets);
        var warnings = new List<string>();
        var items = new List<GuestDeleteItemDto>();
        var protections = (await servers.GetAllAsync(ct)).ToDictionary(s => s.Id, s => s.Protection, StringComparer.Ordinal);
        // Scheduled backups that take each VM: told in the window (read by whoever reads the whole datacenter, like the page).
        var jobs = access.Scope(Capabilities.Infrastructure).CoversDatacenter(datacenterId) && await config.GetBackupJobsAsync(datacenterId, ct) is { Error: null } read
            ? read.Jobs
            : [];
        foreach (var target in checkedTargets)
        {
            var context = await inventory.FindGuestAsync(datacenterId, target.VmId, ct);
            var guest = context.Guest;
            // Template covered by a template that is a member of a group: only cloned, never deleted.
            if (!access.Scope(Capabilities.VmCreate).CoversGuestDelete(datacenterId, guest.VmId, guest.Pool))
                throw ApiException.Forbidden(F(Messages.Roles_Error_FunctionDenied, FunctionCatalog.Find(Capabilities.VmCreate)?.Label ?? Capabilities.VmCreate,
                    F(Messages.Roles_Scope_Guest, guest.Name)));
            var configTask = ReadConfigAsync(context, ct);
            var liveTask = ReadLiveAsync(context, ct);
            var backups = await pbs.GetGuestBackupsAsync(datacenterId, target.VmId, ct);
            warnings.AddRange(backups.Warnings);
            if (GuestDeleteRules.JobsWarning(guest, jobs) is { } inJobs)
                warnings.Add(inJobs);
            // PBS backups deleted with the VM: one by one, only those proven to be its own (GuestCreationRules.Deletable);
            // those of a previous VM with the same number, of unknown origin or mixed with another datacenter stay on the PBS, told in the warnings.
            var readable = backups.Groups.Where(g => g is { Exists: true, ServerId: not null, Error: null }).ToList();
            var groups = readable.Where(g => g.Deletable.Count > 0).ToList();
            warnings.AddRange(readable.Where(g => g.EarlierCount > 0).Select(g => F(Words.Of(g.EarlierCount, Messages.GuestDelete_EarlierBackups_One, Messages.GuestDelete_EarlierBackups), g.Group, g.ServerName ?? g.ServerId, g.EarlierCount)));
            warnings.AddRange(readable.Where(g => g.Collisions.Count > 0).Select(g => F(Messages.GuestDelete_MixedBackups, g.Group, g.ServerName ?? g.ServerId)));
            warnings.AddRange(readable.Where(g => g is { CreationUnknown: true, Count: > 0, Collisions.Count: 0 })
                .Select(g => F(Messages.GuestDelete_UnknownBackups, g.Group, g.ServerName ?? g.ServerId, g.Count)));
            var files = await FileBackupsAsync(datacenterId, guest.VmId, warnings, ct);
            var (pveConfig, marked) = await configTask;
            // No stable marker (neither MAC, nor uuid, nor creation): the window says so, the step only starts shortly after the confirmation.
            if (!marked)
                warnings.Add(F(Messages.GuestDelete_NoStableMarker, guest.Name, settings.GetInteger(OperationsSettings.IdentityNoMarkerSeconds)));
            var (running, paused) = await liveTask;
            items.Add(new GuestDeleteItemDto
            {
                DatacenterId = datacenterId, VmId = guest.VmId, Name = guest.Name, Type = guest.Type, Template = guest.IsTemplate,
                // Paused (Proxmox lists it as "paused"): it is still running, Proxmox would refuse to delete it; stopped first as if running.
                Running = running,
                Paused = paused,
                Refusal = GuestLockRules.IsBusyLock(guest.Lock) ? F(Messages.GuestDelete_Busy, guest.Name, guest.Lock)
                    : pveConfig.Protected ? F(Messages.Error_Guest_Protected, guest.Name)
                    : null,
                Backups =
                [
                    .. groups.Select(g => new GuestDeleteGroupDto
                    {
                        ServerId = g.ServerId!, ServerName = g.ServerName ?? g.ServerId!,
                        ServerProtection = protections.GetValueOrDefault(g.ServerId!, DatacenterProtection.Production), Datastore = g.Datastore, Namespace = g.Namespace, Group = g.Group,
                        Count = g.Deletable.Count, LastBackup = g.Deletable.Max(), Snapshots = g.Deletable
                    })
                ],
                BackupsProblem = GuestDeleteRules.BackupsProblem(backups.Groups, backups.Warnings),
                FileBackups = files,
                Node = guest.Node,
                UnusedVolumes = pveConfig.Disks.Count(d => d.IsUnused)
            });
        }

        return new GuestDeletePlanDto { Guests = items, Warnings = [.. warnings.Distinct(StringComparer.Ordinal)] };
    }

    /// <summary>Proxmox configuration: protection ("protection: 1", Proxmox would refuse the deletion) and old volumes (unusedN) destroyed
    /// with the VM.</summary>
    /// <summary>Running or paused, re-read from Proxmox (the window and the deletion decide on the real state, not on the cached inventory).</summary>
    private async Task<(bool Running, bool Paused)> ReadLiveAsync(GuestContext context, CancellationToken ct)
    {
        PveGuestStatus? status = null;
        try
        {
            status = await clients.CreateReader(context.Datacenter).GetAsync<PveGuestStatus>($"{context.Path}/status/current", ct: ct);
        }
        catch (ApiException)
        {
            // Unreadable status: the state from the inventory.
        }

        return GuestDeleteRules.LiveState(status?.Status, status?.QmpStatus, context.Guest.Status);
    }

    /// <summary>Configuration read in Proxmox and presence of a stable identity marker (GuestIdentityRules.HasStableMarker).</summary>
    private async Task<(GuestConfig Config, bool Marked)> ReadConfigAsync(GuestContext context, CancellationToken ct)
    {
        var raw = await clients.RawConfigAsync(context, ct);
        return (GuestConfigParser.Parse(context.Guest.Type, raw), GuestIdentityRules.HasStableMarker(GuestConfigParser.CreatedAt(raw), GuestIdentityRules.Fingerprint(raw)));
    }

    public async Task<JobDto> DeleteAsync(GuestDeleteRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var plan = await PlanAsync(request.Targets, ct);
        var datacenter = await inventory.GetDatacenterAsync(plan.Guests[0].DatacenterId, ct);
        var names = plan.Guests.Select(g => g.Name).ToList();
        var expected = GuestDeleteRules.ConfirmText(names);
        var named = string.Join(", ", plan.Guests.Select(g => $"{g.Name} ({g.VmId})"));

        async Task<ApiException> RefuseAsync(ApiException refusal)
        {
            await audit.LogAsync(user, AuditActions.Destroy, AuditEntityTypes.Datacenter, datacenter.Id,
                new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Failure(named, refusal.Message) });
            return refusal;
        }

        // Irreversible action: VM name (or "delete N VMs") typed again, rechecked here; then all stopped and free.
        if (!GuestDeleteRules.Confirmed(request.Confirm, names))
            throw await RefuseAsync(ApiException.Validation(F(Messages.GuestDelete_Confirm, expected)));
        if (plan.Guests.FirstOrDefault(g => g.Refusal is not null) is { } refused)
            throw await RefuseAsync(ApiException.InvalidState(refused.Refusal!));
        if (!request.StopFirst && plan.Guests.FirstOrDefault(g => g.Running) is { } running)
            throw await RefuseAsync(ApiException.InvalidState(F(Messages.GuestDelete_Running, running.Name)));
        if (request.Backups && plan.Guests.FirstOrDefault(g => g.BackupsProblem is not null) is { } problem)
            throw await RefuseAsync(ApiException.InvalidState(problem.BackupsProblem!));
        // Never a backup the person has not seen: a backup made since the window was opened makes everything be refused (nothing
        // is deleted, neither the VM nor its backups); the steps only delete those of the re-read plan, all seen.
        if (request.Backups && GuestDeleteRules.UnseenBackups(request.SeenBackups, plan.Guests).Count > 0)
            throw await RefuseAsync(ApiException.ConfirmationRequired(Messages.GuestDelete_BackupsChanged));

        // VMs confirmed: re-read in Proxmox at launch (name, creation) and compared with the VMs shown; each destructive step (stop,
        // deletion, retry included) rechecks them just before its action (number taken over by another VM: nothing is done).
        var confirmed = new Dictionary<int, GuestIdentity>();
        foreach (var g in plan.Guests)
        {
            if (await guests.CaptureIdentityAsync(g.DatacenterId, g.VmId, ct) is not { } identity)
                continue;
            var shown = request.Targets.FirstOrDefault(t => t.DatacenterId == g.DatacenterId && t.VmId == g.VmId)?.Name ?? g.Name;
            if (!string.Equals(identity.Name, shown, StringComparison.Ordinal))
                throw await RefuseAsync(ApiException.InvalidState(F(Messages.GuestIdentity_Changed, g.VmId, shown, identity.Name)));
            confirmed[g.VmId] = identity;
        }

        async Task<bool> StillOursAsync(GuestDeleteItemDto g, CancellationToken token) =>
            await guests.EnsureSameGuestAsync(confirmed.GetValueOrDefault(g.VmId), token) == GuestIdentityMatch.Same;

        var title = plan.Guests.Count == 1 ? F(Messages.GuestDelete_Title, plan.Guests[0].Name) : F(Messages.GuestDelete_TitleMany, plan.Guests.Count);
        // One subtask per VM: the VM first (the rest of the subtask stops if it fails), then its PBS backups.
        var phases = plan.Guests.Select(g =>
        {
            var steps = new List<JobStep>();
            // Running: shut down first ("Stop then delete"), forced stop if the OS does not respond; the deletion only starts once stopped.
            if (g.Running)
                steps.Add(new JobStep(F(request.ForceStop ? Messages.GuestDelete_Step_ForceStop : Messages.GuestDelete_Step_Stop, g.Name),
                    async (step, token) => await StillOursAsync(g, token) ? await StopAsync(g, request.ForceStop, user, step.JobId, title, token) : null)
                {
                    Guard = true
                });
            steps.Add(new JobStep(F(Messages.GuestDelete_Step_Vm, g.Name, g.VmId), async token => await StillOursAsync(g, token) ? (await guests.DestroyAsync(g.DatacenterId, g.VmId, user, token)).Upid : null)
            {
                Guard = true
            });
            if (request.Backups)
            {
                // Outside PBS (NAS, folder): each backup of the VM, through its node, audited.
                steps.AddRange(g.FileBackups.Select(b => new JobStep(F(Messages.GuestDelete_Step_FileBackup, b.VolId, b.Storage),
                    async token => await DeleteFileBackupAsync(datacenter, g, b, user, token))));
                steps.AddRange(g.Backups.Select(b => new JobStep(
                    F(Messages.GuestDelete_Step_Backups, b.Group, b.ServerName, b.Namespace.Length > 0 ? $"{b.Datastore}/{b.Namespace}" : b.Datastore),
                    async token =>
                    {
                        await pbs.DeleteSnapshotsAsync(b.ServerId, b.Datastore, b.Namespace, b.Group.Split('/')[0], b.Group.Split('/')[1], b.Snapshots, user, token);
                        return null;
                    })));
            }

            return JobPhase.Of($"{g.Name} ({g.VmId})", steps, 1, blocking: false);
        }).ToList();

        return await jobs.StartPhasesAsync(ToolIds.GuestDelete, title, datacenter, user, phases, $"/inventory?dc={Uri.EscapeDataString(datacenter.Id)}");
    }

    /// <summary>
    ///     Stop before deletion: clean shutdown (Settings delay), then forced stop if it fails or is refused (paused VM), the VM
    ///     seen stopped each time (HA); refused if it is still running. Already stopped in the meantime: nothing to do (the stop is refused in that
    ///     state, the deletion follows).
    /// </summary>
    private async Task<string?> StopAsync(GuestDeleteItemDto g, bool forceNow, AppUser user, string jobId, string title, CancellationToken ct)
    {
        // "Force stop right away": no clean shutdown, the stop is sent at once (order of the stops: GuestDeleteRules.StopAttempts).
        if (GuestDeleteRules.StopAttempts(forceNow)[0] == PowerAction.Shutdown && await ShutdownAsync(g, user, jobId, title, ct))
            return null;

        // Forced stop retried ("got timeout" lock, VM still seen running): each attempt re-read, each task attached to the job.
        var maxAttempts = GuestDeleteRules.ForcedStopAttempts(settings.GetInteger(OperationsSettings.DeleteStopAttempts));
        var pause = TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(OperationsSettings.DeleteStopRetryPauseSeconds)));
        string? reason = null;
        for (var attempt = 1; ; attempt++)
        {
            OperationResult stop;
            try
            {
                stop = await guests.PowerAsync(g.DatacenterId, g.VmId, PowerAction.Stop, user, ct);
            }
            catch (ApiException ex) when (ex.Code == ApiErrorCodes.InvalidState)
            {
                return null;
            }
            catch (ApiException ex) when (GuestDeleteRules.NextStop(attempt, maxAttempts, false) == StopDecision.Retry)
            {
                reason = ex.Message;
                await Task.Delay(pause, time, ct);
                continue;
            }

            var stopped = true;
            if (stop.Upid is { } forced)
            {
                await tracker.AttachJobAsync(forced, jobId, title);
                var task = await tracker.WaitAsync(forced, ct);
                if (task.State is not (TaskState.Ok or TaskState.Warning))
                {
                    stopped = false;
                    reason = task.ExitStatus;
                }
            }

            stopped = stopped && await WaitStoppedAsync(g, ct);
            switch (GuestDeleteRules.NextStop(attempt, maxAttempts, stopped))
            {
                case StopDecision.Done:
                    return null;
                case StopDecision.Retry:
                    await Task.Delay(pause, time, ct);
                    continue;
                default:
                    throw ApiException.InvalidState(GuestDeleteRules.StopFailedMessage(g.Name, reason));
            }
        }
    }

    /// <summary>Clean shutdown of the VM, seen stopped; false: refused in this state (paused), failed or too long, the forced stop follows.</summary>
    private async Task<bool> ShutdownAsync(GuestDeleteItemDto g, AppUser user, string jobId, string title, CancellationToken ct)
    {
        // "Deletion: wait for the clean shutdown" (30 s by default): beyond it, the stop is forced (it interrupts the ongoing clean shutdown).
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(OperationsSettings.DeleteGracefulWaitSeconds))));
        try
        {
            var shutdown = await guests.PowerAsync(g.DatacenterId, g.VmId, PowerAction.Shutdown, user, ct);
            // Tasks attached to the job: one row, one toast (that of the job); a failed clean shutdown does not count as a failure there.
            if (shutdown.Upid is { } attached)
                await tracker.AttachJobAsync(attached, jobId, title);
            return (shutdown.Upid is not { } upid || (await tracker.WaitAsync(upid, patience.Token)).State is TaskState.Ok or TaskState.Warning)
                   && await WaitStoppedAsync(g, patience.Token);
        }
        catch (ApiException ex) when (ex.Code == ApiErrorCodes.InvalidState)
        {
            // Clean shutdown impossible in the current state: paused VM (forced stop, the only one allowed) or already stopped (refusal below).
            return false;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Too long: the stop is forced.
            return false;
        }
    }

    /// <summary>
    ///     Waits for the VM to be seen stopped (status re-read), at most for the "Clean shutdown of a VM" delay: a VM under HA only stops after the
    ///     short "hastop" task, which only forwards the request to the HA manager; false: it is still running.
    /// </summary>
    private async Task<bool> WaitStoppedAsync(GuestDeleteItemDto g, CancellationToken ct)
    {
        var deadline = time.GetUtcNow().AddSeconds(settings.GetInteger(OperationsSettings.ShutdownTimeoutSeconds));
        while (true)
        {
            var guest = (await inventory.FindFreshGuestAsync(g.DatacenterId, g.VmId, ct)).Guest;
            if (guest.IsStopped)
                return true;
            if (time.GetUtcNow() >= deadline)
                return false;
            await Task.Delay(settings.PollInterval(), time, ct);
        }
    }

    /// <summary>
    ///     vzdump backups of the VM outside PBS (file storage) deleted with it: those proven to be its own only
    ///     (<see cref="GuestCreationRules.DeletableFiles" />, creation date from the log and the tasks like the tab and the PBS)
    ///     ; those of a previous VM with the same number or of unknown origin stay, told in the warnings. Unreadable: none.
    /// </summary>
    private async Task<IReadOnlyList<BackupDto>> FileBackupsAsync(string datacenterId, int vmId, List<string> warnings, CancellationToken ct)
    {
        try
        {
            backupLists.Invalidate(datacenterId);
            var listing = await guests.GetBackupsAsync(datacenterId, vmId, ct);
            var files = listing.Storages.Where(s => s.Type != "pbs").Select(s => s.Storage).ToHashSet(StringComparer.Ordinal);
            var margin = TimeSpan.FromSeconds(settings.GetInteger(PbsSettings.EarlierGuestMarginSeconds));
            var deletable = GuestCreationRules.DeletableFiles(listing.Backups, files, listing.GuestCreated, margin, vmId);
            foreach (var storage in listing.Backups.Where(b => files.Contains(b.Storage)).GroupBy(b => b.Storage, StringComparer.Ordinal))
            {
                var earlier = storage.Count(b => GuestCreationRules.Ownership(b.Created, listing.GuestCreated, margin) == BackupOwnership.Earlier);
                var unknown = storage.Count(b => GuestCreationRules.Ownership(b.Created, listing.GuestCreated, margin) == BackupOwnership.Unknown);
                if (earlier > 0)
                    warnings.Add(F(Words.Of(earlier, Messages.GuestDelete_EarlierFileBackups_One, Messages.GuestDelete_EarlierFileBackups), storage.Key, earlier));
                if (unknown > 0)
                    warnings.Add(F(Messages.GuestDelete_UnknownFileBackups, storage.Key, unknown));
            }

            return deletable;
        }
        catch (ApiException)
        {
            return [];
        }
    }

    /// <summary>Deletes a backup of the VM outside PBS (write under arming), audited on success as on failure, task followed.</summary>
    private async Task<string?> DeleteFileBackupAsync(DatacenterRecord datacenter, GuestDeleteItemDto g, BackupDto backup, AppUser user, CancellationToken ct)
    {
        var entityType = g.Type == GuestType.Lxc ? AuditEntityTypes.Container : AuditEntityTypes.VirtualMachine;
        var context = new AuditContext { EntityName = g.Name, Datacenter = datacenter, Detail = backup.VolId };
        try
        {
            var upid = await clients.CreateWriter(datacenter, user)
                .DeleteAsync($"nodes/{Uri.EscapeDataString(g.Node)}/storage/{Uri.EscapeDataString(backup.Storage)}/content/{Uri.EscapeDataString(backup.VolId)}", ct: ct);
            await audit.LogAsync(user, AuditActions.BackupDelete, entityType, g.VmId.ToString(CultureInfo.InvariantCulture), context with { Upid = upid });
            if (upid is null || !upid.StartsWith("UPID:", StringComparison.Ordinal))
                return null;
            await tracker.TrackAsync(datacenter, upid, F(Messages.GuestDelete_Step_FileBackup, backup.VolId, backup.Storage), user);
            // File really gone before emptying the backup lists (otherwise re-read with it).
            await tracker.WaitAsync(upid, ct);
            return upid;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.BackupDelete, entityType, g.VmId.ToString(CultureInfo.InvariantCulture),
                context.Failed(ex.Message));
            throw;
        }
        finally
        {
            backupLists.Invalidate(datacenter.Id);
        }
    }

    /// <summary>A grouped deletion targets a single datacenter (a single arming): otherwise clear refusal.</summary>
    private static string SingleDatacenter(IReadOnlyList<GuestTarget> targets)
    {
        var ids = targets.Select(t => t.DatacenterId).Distinct(StringComparer.Ordinal).ToList();
        return ids.Count == 1 ? ids[0] : throw ApiException.Validation(Messages.GuestDelete_OneDatacenter);
    }
}
