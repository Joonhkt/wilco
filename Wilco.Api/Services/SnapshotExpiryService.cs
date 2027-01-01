using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services.Scheduling;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Automatic deletion of the snapshot taken before a package update: one database row per VM and per job (survives
///     an API restart), launched at the set time by <see cref="SnapshotExpiryScheduler" /> in the name of the person who launched the update
///     (permissions recomputed, arming given at launch: like a scheduled maintenance), cancellable, audited under "update the packages"
///     and, for the deletion itself, under "delete a snapshot". "0 min" is decided by the job at its end (QEMU agent).
/// </summary>
public interface ISnapshotExpiryService
{
    /// <summary>Records the deletion of a snapshot that has just been taken (no effect if this job already recorded it for this VM).</summary>
    Task PlanAsync(string jobId, DatacenterRecord datacenter, GuestPackagesGuestDto guest, string snapshot, SnapshotAutoDelete mode, int? hours, DateTimeOffset takenAt,
        AppUser user, AccessInputs? inputs, CancellationToken ct);

    /// <summary>
    ///     Snapshot taken by hand with "Delete after": its deletion is recorded like that of an update, under a job of
    ///     its own (no task row to attach to); "Manual" or a refused choice: nothing.
    /// </summary>
    Task PlanSnapshotAsync(string datacenterId, int vmId, string snapshot, SnapshotAutoDelete mode, int? hours, AppUser user, AccessInputs? inputs,
        CancellationToken ct);

    /// <summary>
    ///     At the end of the snapshot creation task (<paramref name="upid" />): if it failed, the planned deletion is cancelled (the snapshot
    ///     does not exist, another with the same name must not be deleted in its place). Returns right away.
    /// </summary>
    void CancelPlanIfCreationFails(string datacenterId, int vmId, string snapshot, string upid);

    /// <summary>
    ///     A snapshot with this name is deleted by hand or recreated: its still planned deletions (of a job other than <paramref name="exceptJobId" />)
    ///     are cancelled, so that they do not target another snapshot with the same name. Returns the ids of the cancelled rows (for <see cref="RestoreAsync" />).
    /// </summary>
    Task<IReadOnlyList<long>> CancelForSnapshotAsync(string datacenterId, int vmId, string snapshot, string? exceptJobId, CancellationToken ct);

    /// <summary>
    ///     The deletion by hand failed: these rows (cancelled by <see cref="CancelForSnapshotAsync" />) become "scheduled" again. Only those
    ///     still cancelled for "supprimé à la main" are touched.
    /// </summary>
    Task RestoreAsync(IReadOnlyList<long> ids, CancellationToken ct);

    /// <summary>Still planned deletions of the snapshots of this VM (name, time).</summary>
    Task<IReadOnlyList<(string Snapshot, DateTimeOffset DueAt)>> PlannedForGuestAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Deletions of this job (one per VM), the most recent last.</summary>
    Task<IReadOnlyList<SnapshotAutoDto>> ForJobAsync(string jobId, CancellationToken ct);

    /// <summary>One deletion (cancellation: permission on the VM checked by the caller); 404 if it does not exist.</summary>
    Task<SnapshotAutoDto> GetAsync(long id, CancellationToken ct);

    /// <summary>Cancels a still planned deletion: the snapshot stays, to be deleted by hand; 409 if it is already done, cancelled or in progress.</summary>
    Task<SnapshotAutoDto> CancelAsync(long id, AppUser user, CancellationToken ct);

    /// <summary>The update failed or the check did not complete: the planned deletion of this VM is dropped, the snapshot is kept.</summary>
    Task KeepAsync(string jobId, string datacenterId, int vmId, SnapshotKeepReason reason, AppUser user, CancellationToken ct);

    /// <summary>Snapshots deleted by hand ("Delete the N snapshots"): their planned deletions will not happen.</summary>
    Task DeletedByHandAsync(string jobId, string datacenterId, int vmId, CancellationToken ct);

    /// <summary>
    ///     "0 min": reserves this VM's row (scheduled then in progress), null if it does not exist or is no longer scheduled (cancelled during the
    ///     update); <see cref="DeleteAsync" /> finishes it.
    /// </summary>
    Task<SnapshotAutoDto?> BeginAsync(string jobId, string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Deletes the snapshot of a reserved row (in progress) and records the result: deleted, already absent, or failed with the reason.</summary>
    Task<SnapshotAutoState> DeleteAsync(SnapshotAutoDto row, AppUser user, CancellationToken ct, string? jobId = null, string? jobTitle = null);

    /// <summary>Launches those whose time has come (scheduler, and tests).</summary>
    Task RunDueAsync(CancellationToken ct);
}

internal sealed class SnapshotExpiryService(
    IDbContextFactory<WilcoDbContext> contexts,
    IGuestOperationsService guests,
    IInventoryService inventory,
    ITaskTracker tracker,
    IArmingService arming,
    IAccessResolver resolver,
    IAuditService audit,
    TimeProvider time,
    ILogger<SnapshotExpiryService> logger,
    ScheduleSeals seals,
    ISettingsService? settings = null,
    IPasskeyService? passkeys = null) : ISnapshotExpiryService
{
    /// <summary>Row left "in progress" for longer (API stopped during the deletion): never relaunched, noted as failed.</summary>
    private static readonly TimeSpan _StaleAfter = TimeSpan.FromHours(2);

    /// <summary>Job number of a snapshot taken by hand: there is no update behind it.</summary>
    private const string ManualPrefix = "snap-";

    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    public async Task PlanAsync(string jobId, DatacenterRecord datacenter, GuestPackagesGuestDto guest, string snapshot, SnapshotAutoDelete mode, int? hours,
        DateTimeOffset takenAt, AppUser user, AccessInputs? inputs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        ArgumentNullException.ThrowIfNull(guest);
        ArgumentNullException.ThrowIfNull(user);
        // A snapshot with the same name is taken: the old planned deletion must no longer target it.
        await CancelForSnapshotAsync(datacenter.Id, guest.VmId, snapshot, jobId, ct);
        if (mode == SnapshotAutoDelete.Manual || SnapshotExpiryRules.Validate(mode, hours) is not null)
            return;
        var row = new SnapshotExpiryRow
        {
            DatacenterId = datacenter.Id, VmId = guest.VmId, VmName = guest.Name, VmType = guest.Type, JobId = jobId, Snapshot = snapshot, Mode = mode,
            Hours = mode == SnapshotAutoDelete.Custom ? hours : null,
            // PostgreSQL only keeps UTC.
            DueAt = SnapshotExpiryRules.DueAt(takenAt, mode, hours)?.ToUniversalTime(), State = SnapshotAutoState.Planned, CreatedAt = time.GetUtcNow(),
            Protection = datacenter.Protection, UserId = user.Id, UserEmail = user.Email,
            UserRolesJson = JsonSerializer.Serialize(user.Roles, _Json),
            AccessJson = JsonSerializer.Serialize(inputs ?? new AccessInputs(user.Id, user.Email, user.Roles, []), _Json)
        };
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            if (await db.SnapshotExpiries.AnyAsync(s => s.JobId == jobId && s.DatacenterId == datacenter.Id && s.VmId == guest.VmId, ct))
                return;
            db.SnapshotExpiries.Add(row);
            await db.SaveChangesAsync(ct);
            // The operation that takes the snapshot was armed: this deletion was approved with it.
            seals.Seal(row);
            await db.SaveChangesAsync(ct);
        }

        if (row.DueAt is { } due)
            await AuditAsync(user, row, datacenter, true, nameof(Messages.Packages_Auto_Audit_Planned), row.VmName, row.VmId, row.Snapshot, Moment(due));
    }

    public void CancelPlanIfCreationFails(string datacenterId, int vmId, string snapshot, string upid) =>
        _ = Task.Run(async () =>
        {
            try
            {
                var task = await tracker.WaitAsync(upid, CancellationToken.None);
                if (SnapshotExpiryRules.CreationFailed(task.State))
                    await CancelForSnapshotAsync(datacenterId, vmId, snapshot, null, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Snapshot {Snapshot} de {Vm} : suppression prévue non annulée après l'échec de sa création ({Message})", snapshot, vmId, ex.Message);
            }
        });

    public async Task PlanSnapshotAsync(string datacenterId, int vmId, string snapshot, SnapshotAutoDelete mode, int? hours, AppUser user, AccessInputs? inputs,
        CancellationToken ct)
    {
        if (mode == SnapshotAutoDelete.Manual)
        {
            // "Never" on an already scheduled name: the old deletion is cancelled.
            await CancelForSnapshotAsync(datacenterId, vmId, snapshot, null, ct);
            return;
        }

        if (SnapshotExpiryRules.ValidateAtCreation(mode, hours) is not null)
            return;
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var guest = new GuestPackagesGuestDto { DatacenterId = context.Datacenter.Id, VmId = vmId, Name = context.Guest.Name, Type = context.Guest.Type };
        await PlanAsync(ManualPrefix + Guid.NewGuid().ToString("N")[..16], context.Datacenter, guest, snapshot, mode, hours, time.GetUtcNow(), user, inputs, ct);
    }

    public async Task<IReadOnlyList<(string Snapshot, DateTimeOffset DueAt)>> PlannedForGuestAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.SnapshotExpiries.AsNoTracking()
            .Where(s => s.DatacenterId == datacenterId && s.VmId == vmId && s.State == SnapshotAutoState.Planned && s.DueAt != null)
            .Select(s => new { s.Snapshot, s.DueAt }).ToListAsync(ct);
        return [.. rows.Select(r => (r.Snapshot, r.DueAt!.Value))];
    }

    public async Task<IReadOnlyList<SnapshotAutoDto>> ForJobAsync(string jobId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.SnapshotExpiries.AsNoTracking().Where(s => s.JobId == jobId).OrderBy(s => s.Id).ToListAsync(ct);
        return [.. rows.Select(ToDto)];
    }

    public async Task<SnapshotAutoDto> GetAsync(long id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return ToDto(await db.SnapshotExpiries.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw ApiException.NotFound(Messages.Packages_Auto_NotFound));
    }

    public async Task<SnapshotAutoDto> CancelAsync(long id, AppUser user, CancellationToken ct)
    {
        SnapshotExpiryRow row;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            row = await db.SnapshotExpiries.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw ApiException.NotFound(Messages.Packages_Auto_NotFound);
            // Only if the scheduler has not reserved it in the meantime.
            if (await db.SnapshotExpiries.Where(s => s.Id == id && s.State == SnapshotAutoState.Planned)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, SnapshotAutoState.Cancelled).SetProperty(x => x.FinishedAt, time.GetUtcNow()), ct) == 0)
                throw ApiException.Conflict(Messages.Packages_Auto_NotPlanned);
        }

        await AuditAsync(user, row, null, true, nameof(Messages.Packages_Auto_Audit_Cancelled), row.VmName, row.VmId, row.Snapshot);
        row.State = SnapshotAutoState.Cancelled;
        row.FinishedAt = time.GetUtcNow();
        return ToDto(row);
    }

    public async Task KeepAsync(string jobId, string datacenterId, int vmId, SnapshotKeepReason reason, AppUser user, CancellationToken ct)
    {
        var text = SnapshotExpiryRules.KeptText(reason);
        SnapshotExpiryRow? row;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            row = await db.SnapshotExpiries.AsNoTracking()
                .FirstOrDefaultAsync(s => s.JobId == jobId && s.DatacenterId == datacenterId && s.VmId == vmId && s.State != SnapshotAutoState.Done, ct);
            if (row is null || await db.SnapshotExpiries.Where(s => s.Id == row.Id && (s.State == SnapshotAutoState.Planned || s.State == SnapshotAutoState.Running))
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, SnapshotAutoState.Kept).SetProperty(x => x.Detail, text).SetProperty(x => x.FinishedAt, time.GetUtcNow()), ct) == 0)
                return;
        }

        await AuditAsync(user, row, null, true, nameof(Messages.Packages_Auto_Audit_Kept), row.VmName, row.VmId, row.Snapshot, AuditDetail.Of(KeptKey(reason)));
    }

    public async Task<IReadOnlyList<long>> CancelForSnapshotAsync(string datacenterId, int vmId, string snapshot, string? exceptJobId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var ids = await db.SnapshotExpiries.Where(s => s.DatacenterId == datacenterId && s.VmId == vmId && s.Snapshot == snapshot
                                                       && s.State == SnapshotAutoState.Planned && s.JobId != exceptJobId)
            .Select(s => s.Id).ToListAsync(ct);
        if (ids.Count == 0)
            return ids;
        await db.SnapshotExpiries.Where(s => ids.Contains(s.Id) && s.State == SnapshotAutoState.Planned)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, SnapshotAutoState.Cancelled).SetProperty(x => x.Detail, Messages.Packages_Auto_ManualDelete)
                .SetProperty(x => x.FinishedAt, time.GetUtcNow()), ct);
        return ids;
    }

    public async Task RestoreAsync(IReadOnlyList<long> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
            return;
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.SnapshotExpiries.Where(s => ids.Contains(s.Id) && s.State == SnapshotAutoState.Cancelled && s.Detail == Messages.Packages_Auto_ManualDelete)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, SnapshotAutoState.Planned).SetProperty(x => x.Detail, (string?)null)
                .SetProperty(x => x.FinishedAt, (DateTimeOffset?)null), ct);
    }

    public async Task DeletedByHandAsync(string jobId, string datacenterId, int vmId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.SnapshotExpiries.Where(s => s.JobId == jobId && s.DatacenterId == datacenterId && s.VmId == vmId && s.State == SnapshotAutoState.Planned)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, SnapshotAutoState.Cancelled).SetProperty(x => x.Detail, Messages.Packages_Auto_ManualDelete)
                .SetProperty(x => x.FinishedAt, time.GetUtcNow()), ct);
    }

    public async Task<SnapshotAutoDto?> BeginAsync(string jobId, string datacenterId, int vmId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.SnapshotExpiries.AsNoTracking().FirstOrDefaultAsync(s => s.JobId == jobId && s.DatacenterId == datacenterId && s.VmId == vmId, ct);
        if (row is null || await db.SnapshotExpiries.Where(s => s.Id == row.Id && s.State == SnapshotAutoState.Planned)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, SnapshotAutoState.Running), ct) != 1)
            return null;
        row.State = SnapshotAutoState.Running;
        return ToDto(row);
    }

    public async Task<SnapshotAutoState> DeleteAsync(SnapshotAutoDto row, AppUser user, CancellationToken ct, string? jobId = null, string? jobTitle = null)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(user);
        var (state, detail) = (SnapshotAutoState.Done, (string?)null);
        string? failure = null;
        try
        {
            var result = await guests.DeleteSnapshotAsync(row.DatacenterId, row.VmId, row.Snapshot, row.VmId.ToString(CultureInfo.InvariantCulture), user, ct);
            if (result.Upid is { } upid)
            {
                // "0 min" in the update job: the deletion's bar is filed under this job, after those of the snapshot and the update.
                if (jobId is not null && jobTitle is not null)
                    await tracker.AttachJobAsync(upid, jobId, jobTitle);
                var task = await tracker.WaitAsync(upid, ct);
                if (task.State is not (TaskState.Ok or TaskState.Warning))
                    throw new InvalidOperationException(task.ExitStatus);
            }
        }
        // VM or snapshot gone (deleted by hand since): nothing to do, said so.
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            detail = Messages.Packages_Auto_Gone;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Suppression automatique du snapshot {Snapshot} de {Vm} en échec", row.Snapshot, row.VmId);
            (state, detail, failure) = (SnapshotAutoState.Failed, ex.Message.Length <= 2000 ? ex.Message : ex.Message[..2000], ex.Message);
        }

        await using (var db = await contexts.CreateDbContextAsync(CancellationToken.None))
            await db.SnapshotExpiries.Where(s => s.Id == row.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, state).SetProperty(x => x.Detail, detail).SetProperty(x => x.FinishedAt, time.GetUtcNow()), CancellationToken.None);
        var label = SnapshotExpiryRules.Label(row.Mode, row.Hours);
        if (state == SnapshotAutoState.Failed)
            await AuditAsync(user, row, null, false, nameof(Messages.Packages_Auto_Audit_Failed), row.Name, row.VmId, row.Snapshot, AuditDetail.Verbatim(failure));
        else
            await AuditAsync(user, row, null, true, nameof(Messages.Packages_Auto_Audit_Deleted), row.Name, row.VmId, row.Snapshot, AuditDetail.Ui(label));
        return state;
    }

    public async Task RunDueAsync(CancellationToken ct)
    {
        List<SnapshotExpiryRow> due;
        var now = time.GetUtcNow();
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            // Left "in progress" well after its time (API stopped during the deletion): never relaunched, noted as failed.
            var stale = now - _StaleAfter;
            await db.SnapshotExpiries.Where(s => s.State == SnapshotAutoState.Running && (s.DueAt ?? s.CreatedAt) < stale)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, SnapshotAutoState.Failed).SetProperty(x => x.Detail, Messages.Packages_Auto_Interrupted)
                    .SetProperty(x => x.FinishedAt, now), ct);
            due = await db.SnapshotExpiries.AsNoTracking().Where(s => s.State == SnapshotAutoState.Planned && s.DueAt != null && s.DueAt <= now)
                .OrderBy(s => s.DueAt).ToListAsync(ct);
        }

        foreach (var row in due)
            if (await UpdateAllowsAsync(row, ct))
                await RunAsync(row, ct);
    }

    /// <summary>
    ///     The snapshot taken before an update only goes once this update is finished: still running, seen again on the next round;
    ///     interrupted, failed or cancelled, the snapshot is kept (the only way back).
    /// </summary>
    private async Task<bool> UpdateAllowsAsync(SnapshotExpiryRow row, CancellationToken ct)
    {
        if (row.JobId.StartsWith(ManualPrefix, StringComparison.Ordinal))
            return true;
        JobState? state;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            state = await db.Jobs.AsNoTracking().Where(j => j.Id == row.JobId).Select(j => (JobState?)j.State).FirstOrDefaultAsync(ct);
        var finished = SnapshotExpiryRules.UpdateFinished(state);
        if (finished == false)
            await KeepAsync(row.JobId, row.DatacenterId, row.VmId, SnapshotKeepReason.UpdateInterrupted,
                new AppUser(row.UserId, row.UserEmail, JsonSerializer.Deserialize<List<string>>(row.UserRolesJson, _Json) ?? [], null, null) { Automated = true }, ct);
        return finished == true;
    }

    /// <summary>
    ///     A deletion at the set time: reserved ("in progress"), the person's permissions recomputed, arming specific to this deletion
    ///     (the arming given when launching the update), then the same deletion as a click; the guard is given back at the end, without touching the person's arming.
    /// </summary>
    private async Task RunAsync(SnapshotExpiryRow row, CancellationToken ct)
    {
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            if (await db.SnapshotExpiries.Where(s => s.Id == row.Id && s.State == SnapshotAutoState.Planned)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, SnapshotAutoState.Running), ct) != 1)
                return;
        }

        row.State = SnapshotAutoState.Running;
        var user = new AppUser(row.UserId, row.UserEmail, JsonSerializer.Deserialize<List<string>>(row.UserRolesJson, _Json) ?? [], null, null) { Automated = true };
        DatacenterRecord? datacenter = null;
        // Guard specific to this deletion: never the person's arming, which would disarm their jobs and approvals when finishing.
        var flow = "snapshot-expiry:" + row.Id.ToString(CultureInfo.InvariantCulture);
        AccessInputs? inputs = null;
        try
        {
            datacenter = await inventory.GetDatacenterAsync(row.DatacenterId, ct);
            if (row.Protection == DatacenterProtection.Test && datacenter.Protection == DatacenterProtection.Production)
                throw ApiException.Locked(F(Messages.Packages_Auto_BecameProduction, datacenter.Name), datacenter.Name);
            // Same VM life, same snapshot: number reused by another VM or snapshot with the same name taken afterwards, nothing is deleted.
            if (await TargetAsync(row, ct) is var target and not SnapshotExpiryTarget.Same)
            {
                logger.LogWarning("Suppression automatique du snapshot {Snapshot} de {Vm} abandonnée : {Target}", row.Snapshot, row.VmId, target);
                await FinishAsync(row, SnapshotAutoState.Done, Messages.Packages_Auto_Gone, ct);
                return;
            }

            inputs = JsonSerializer.Deserialize<AccessInputs>(row.AccessJson, _Json) ?? new AccessInputs(row.UserId, row.UserEmail, [], []);
            var rights = await resolver.ResolveScheduledAsync(inputs, ct);
            var pool = (await inventory.FindGuestAsync(row.DatacenterId, row.VmId, ct)).Guest.Pool;
            if (rights.Blocked || !AccessScope.Of(rights.Grants, Capabilities.VmSnapshotsDelete).CoversGuest(row.DatacenterId, row.VmId, pool))
                throw ApiException.Forbidden(F(Messages.Packages_Auto_RightsWithdrawn, row.UserEmail));
            user = user with { Roles = inputs.RolesWith(rights.Roles, rights.Blocked) };
            var byPerson = inputs.KeyId is null;
            if (byPerson && datacenter.Protection == DatacenterProtection.Production && seals.Read(row) is null)
                throw ApiException.Locked(Messages.Packages_Auto_NotApproved, datacenter.Name);
            // Production under passkey: what a person approved with the snapshot opens this deletion only; a key would need a signed scope kept with it.
            if (passkeys is not null && settings is not null && PasskeyScheduling.Required(datacenter, settings))
            {
                var (owner, until) = (PasskeyScheduling.Owner("snapshot", row.Id), time.GetUtcNow() + TimeSpan.FromHours(1));
                var isContainer = row.VmType == GuestType.Lxc;
                if (!byPerson)
                    await PasskeyScheduling.RearmAsync(passkeys, arming, owner, user, datacenter, flow, until, ct);
                else if (!await PasskeyScheduling.OpenAsync(passkeys, arming, owner, ScheduleArmedBy.Code, user, [datacenter],
                             [new OperationCode(isContainer ? OperationObjects.Lxc : OperationObjects.Vm, 43).ToString()], flow, until, ct,
                             [$"{(isContainer ? "lxc" : "qemu")}/{row.VmId.ToString(CultureInfo.InvariantCulture)}"]))
                    throw ApiException.Locked(F(Messages.Packages_Auto_RemotePasskey, datacenter.Name), datacenter.Name);
            }
            else
                arming.HoldForScheduledJob(flow, user.ArmingId, datacenter);
            // No job behind this deletion: its order is numbered as it leaves.
            OperationScope.Direct = new DirectNumbers();
            using (arming.EnterJob(flow))
                await DeleteAsync(ToDto(row), user, ct);
        }
        // VM gone: nothing to delete.
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            await FinishAsync(row, SnapshotAutoState.Done, Messages.Packages_Auto_Gone, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            ex = ScheduledKeyRefusal.Of(ex, inputs?.KeyId);
            logger.LogWarning(ex, "Suppression automatique du snapshot {Snapshot} de {Vm} refusée", row.Snapshot, row.VmId);
            await FinishAsync(row, SnapshotAutoState.Kept, ex is ApiException ? ex.Message : Messages.Packages_Auto_Interrupted, ct);
            if (ex is ScheduledKeyRefusedException)
                await AuditAsync(user, row, datacenter, false, nameof(Messages.Schedule_Audit_KeyRefused), $"{row.VmName} ({row.VmId}) : {row.Snapshot}", AuditDetail.Verbatim(ex.Message));
            else
                await AuditAsync(user, row, datacenter, false, nameof(Messages.Packages_Auto_Audit_Kept), row.VmName, row.VmId, row.Snapshot, AuditDetail.Verbatim(ex.Message));
        }
        finally
        {
            arming.ReleaseJob(flow);
        }
    }

    /// <summary>
    ///     What the row still targets at its time: the VM of the number (its creation date) and the snapshot with this name (its time) read again,
    ///     judged by <see cref="SnapshotExpiryRules.Target" />; VM gone: <see cref="SnapshotExpiryTarget.GuestGone" />.
    /// </summary>
    internal async Task<SnapshotExpiryTarget> TargetAsync(SnapshotExpiryRow row, CancellationToken ct)
    {
        GuestCreation creation;
        IReadOnlyList<SnapshotDto> snapshots;
        try
        {
            creation = await guests.GetCreationAsync(row.DatacenterId, row.VmId, ct);
            snapshots = await guests.GetSnapshotsAsync(row.DatacenterId, row.VmId, ct);
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            return SnapshotExpiryTarget.GuestGone;
        }

        var snapshot = snapshots.FirstOrDefault(s => s.Name == row.Snapshot);
        var margin = TimeSpan.FromSeconds(settings?.GetInteger(PbsSettings.EarlierGuestMarginSeconds)
                                          ?? long.Parse(PbsSettings.EarlierGuestMarginSeconds.Default, CultureInfo.InvariantCulture));
        return SnapshotExpiryRules.Target(row.CreatedAt, creation, snapshot is not null, snapshot?.Created, margin);
    }

    private async Task FinishAsync(SnapshotExpiryRow row, SnapshotAutoState state, string detail, CancellationToken ct)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
            await db.SnapshotExpiries.Where(s => s.Id == row.Id && s.State == SnapshotAutoState.Running)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, state).SetProperty(x => x.Detail, detail).SetProperty(x => x.FinishedAt, time.GetUtcNow()),
                    CancellationToken.None);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Suppression automatique {Id} : résultat non enregistré", row.Id);
        }
    }

    private static string KeptKey(SnapshotKeepReason reason) => reason switch
    {
        SnapshotKeepReason.UpdateFailed => nameof(Messages.Packages_Auto_Kept_UpdateFailed),
        SnapshotKeepReason.RebootPending => nameof(Messages.Packages_Auto_Kept_RebootPending),
        SnapshotKeepReason.NoAgent => nameof(Messages.Packages_Auto_Kept_NoAgent),
        SnapshotKeepReason.AgentSilent => nameof(Messages.Packages_Auto_Kept_AgentSilent),
        SnapshotKeepReason.UpdateInterrupted => nameof(Messages.Packages_Auto_Kept_UpdateInterrupted),
        _ => nameof(Messages.Packages_Auto_Kept_ExecFailed)
    };

    /// <summary>Time of a planned deletion, as the audit will read it ("24/10 à 18:30", server local time).</summary>
    private static string Moment(DateTimeOffset value) => value.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);

    private async Task AuditAsync(AppUser user, string datacenterId, int vmId, string name, GuestType type, DatacenterRecord? datacenter, bool success, string key,
        params object?[] args)
    {
        try
        {
            datacenter ??= await inventory.GetDatacenterAsync(datacenterId, CancellationToken.None);
            await audit.LogAsync(user, SnapshotExpiryRules.AuditActionOf(key is nameof(Messages.Packages_Auto_Audit_Deleted) or nameof(Messages.Packages_Auto_Audit_Failed)), AuditEntityTypes.FromGuest(type), vmId.ToString(CultureInfo.InvariantCulture), new AuditContext
            {
                EntityName = name, Datacenter = datacenter, Success = success, Detail = AuditDetail.Of(key, args)
            });
        }
        // The audit must never undo a deletion already done or cancelled.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Suppression automatique d'un snapshot de {Vm} : audit non écrit", vmId);
        }
    }

    private Task AuditAsync(AppUser user, SnapshotExpiryRow row, DatacenterRecord? datacenter, bool success, string key, params object?[] args) =>
        AuditAsync(user, row.DatacenterId, row.VmId, row.VmName, row.VmType, datacenter, success, key, args);

    private Task AuditAsync(AppUser user, SnapshotAutoDto row, DatacenterRecord? datacenter, bool success, string key, params object?[] args) =>
        AuditAsync(user, row.DatacenterId, row.VmId, row.Name, row.Type, datacenter, success, key, args);

    private static SnapshotAutoDto ToDto(SnapshotExpiryRow row) => new()
    {
        Id = row.Id, DatacenterId = row.DatacenterId, VmId = row.VmId, Name = row.VmName, Snapshot = row.Snapshot, Mode = row.Mode, DueAt = row.DueAt,
        State = row.State, FinishedAt = row.FinishedAt, Detail = row.Detail, Hours = row.Hours, Type = row.VmType
    };
}

/// <summary>Scheduler of the automatic snapshot deletions: every N seconds (parameter), those whose time has come are launched.</summary>
internal sealed class SnapshotExpiryScheduler(
    ISnapshotExpiryService expiries,
    ISettingsService settings,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<SnapshotExpiryScheduler> logger)
    : PeriodicReader(settings, lifetime, time, logger, PaquetsSettings.SnapshotAutoCheckSeconds, seconds => TimeSpan.FromSeconds(Math.Max(10, seconds)),
        "Suppressions automatiques de snapshots : lecture en échec, nouvel essai dans {Interval}")
{
    protected override Task ReadAsync(CancellationToken stoppingToken) => expiries.RunDueAsync(stoppingToken);
}
