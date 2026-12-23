using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>End of the move: kept VMs, reminders, keep longer, deletion and return.</summary>
internal sealed partial class RelocationService
{
    public async Task<IReadOnlyList<RelocationDto>> ByJobAsync(string jobId, AppUser user, CancellationToken ct)
    {
        var read = access.Scope(Capabilities.Infrastructure);
        var shown = new List<RelocationDto>();
        foreach (var row in await store.ByJobAsync(jobId, ct))
            if (row.UserId == user.Id || await SeesAsync(read, row.ToDto(), ct))
                shown.Add(row.ToDto());
        return shown;
    }

    public async Task<IReadOnlyList<RelocationDto>> KeptAsync(CancellationToken ct)
    {
        var read = access.Scope(Capabilities.Infrastructure);
        var shown = new List<RelocationDto>();
        foreach (var row in (await store.KeptAsync(ct)).Select(r => r.ToDto()))
            if (await SeesAsync(read, row, ct))
                shown.Add(row);
        return shown;
    }

    /// <summary>
    ///     A moved VM is only named to those who see it (before or after), or see its whole datacenter: never to those who only touch the
    ///     datacenter through something else (another VM, a node, a storage member of an object group).
    /// </summary>
    private async Task<bool> SeesAsync(AccessScope read, RelocationDto row, CancellationToken ct) =>
        read.CoversDatacenter(row.SourceId) || read.CoversDatacenter(row.DestinationId)
                                            || await CoversAsync(read, row.SourceId, row.VmId, ct) || await CoversAsync(read, row.DestinationId, row.TargetVmId, ct);

    private async Task<bool> CoversAsync(AccessScope read, string datacenterId, int vmId, CancellationToken ct)
    {
        if (vmId <= 0 || !read.TouchesDatacenter(datacenterId))
            return false;
        try
        {
            return read.CoversGuest(datacenterId, vmId, (await inventory.FindGuestAsync(datacenterId, vmId, ct)).Guest.Pool);
        }
        catch (ApiException)
        {
            // VM gone (deleted, silent datacenter): its pool is no longer known, only a permission on this number covers it.
            return read.CoversGuest(datacenterId, vmId, null);
        }
    }

    public async Task<IReadOnlyList<RelocationDto>> RemindersAsync(AppUser user, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var due = (await store.KeptAsync(ct)).Where(r => r.UserId == user.Id && RelocationRules.ReminderDue(now, r.State, r.ReminderAt)).ToList();
        return [.. (await StillKeptAsync(due, ct)).Select(r => r.ToDto())];
    }

    /// <summary>Rows whose kept VM still exists; those whose VM has disappeared (deleted by hand) become "deleted".</summary>
    private async Task<IReadOnlyList<RelocationRow>> StillKeptAsync(IReadOnlyList<RelocationRow> rows, CancellationToken ct)
    {
        var kept = new List<RelocationRow>();
        foreach (var group in rows.GroupBy(r => r.KeptOnSource ? r.SourceId : r.DestinationId))
        {
            IReadOnlySet<int> present;
            try
            {
                present = (await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(group.Key, ct), ct)).Select(g => g.VmId).ToHashSet();
            }
            catch (ApiException)
            {
                kept.AddRange(group);
                continue;
            }

            foreach (var row in group)
            {
                if (present.Contains(row.KeptVmId))
                    kept.Add(row);
                else
                    await store.UpdateAsync(row.Id, r => r.State = RelocationState.Deleted, ct);
            }
        }

        return kept;
    }

    public async Task<IReadOnlyList<RelocationDto>> KeepAsync(IReadOnlyList<long> ids, AppUser user, CancellationToken ct)
    {
        var rows = await VisibleKeptAsync(ids, Capabilities.VmMigrate, ct);
        var until = time.GetUtcNow().AddDays(ReminderDays);
        var result = new List<RelocationDto>();
        foreach (var row in rows)
        {
            var updated = await store.UpdateAsync(row.Id, r => (r.ReminderAt, r.ReminderSentAt) = (until, null), ct);
            var datacenter = await inventory.GetDatacenterAsync(row.KeptOnSource ? row.SourceId : row.DestinationId, ct);
            await audit.LogAsync(user, AuditActions.Relocate, AuditEntityTypes.FromGuest(row.Type), row.KeptVmId.ToString(CultureInfo.InvariantCulture), new AuditContext
            {
                EntityName = row.Name, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_Relocation_KeptStopped), until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            });
            if (updated is not null)
                result.Add(updated.ToDto());
        }

        return result;
    }

    /// <summary>Requested moves still kept, for which the caller has the function on the kept VM.</summary>
    private async Task<IReadOnlyList<RelocationRow>> VisibleKeptAsync(IReadOnlyList<long> ids, string function, CancellationToken ct)
    {
        var scope = access.Scope(function);
        var rows = (await store.GetManyAsync([.. ids.Distinct()], ct)).Where(r => RelocationRules.IsKept(r.State)).ToList();
        var allowed = new List<RelocationRow>();
        foreach (var row in rows)
        {
            var datacenterId = row.KeptOnSource ? row.SourceId : row.DestinationId;
            try
            {
                var context = await inventory.FindGuestAsync(datacenterId, row.KeptVmId, ct);
                if (scope.CoversGuest(datacenterId, row.KeptVmId, context.Guest.Pool))
                    allowed.Add(row);
            }
            catch (ApiException ex) when (ex.Code == ApiErrorCodes.NotFound)
            {
                await store.UpdateAsync(row.Id, r => r.State = RelocationState.Deleted, ct);
            }
        }

        return allowed.Count > 0 ? allowed : throw ApiException.NotFound(Messages.Relocation_Error_NotFound);
    }

    public async Task<JobDto> DeleteKeptAsync(IReadOnlyList<long> ids, AppUser user, CancellationToken ct)
    {
        var rows = await VisibleKeptAsync(ids, Capabilities.VmCreate, ct);
        var keptId = rows[0].KeptOnSource ? rows[0].SourceId : rows[0].DestinationId;
        if (rows.Any(r => (r.KeptOnSource ? r.SourceId : r.DestinationId) != keptId))
            throw ApiException.Validation(Messages.Error_BulkMigration_OneDatacenter);
        var datacenter = await inventory.GetDatacenterAsync(keptId, ct);
        // Never the only VM left: the kept VM must be stopped and the other exist on the other side.
        foreach (var row in rows)
        {
            var kept = await EnsureSameGuestAsync(row, keptId, row.KeptVmId, datacenter.Name, ct);
            if (kept.Guest.IsRunning || kept.Guest.IsPaused)
                throw ApiException.InvalidState(F(Messages.Relocation_Error_KeptRunning, row.Name, datacenter.Name));
            var otherId = row.KeptOnSource ? row.DestinationId : row.SourceId;
            try
            {
                // The other side read again like the kept VM (creation date, name): a number reused by another VM does not count as a copy.
                await EnsureSameGuestAsync(row, otherId, row.KeptOnSource ? row.ArrivalVmId : row.VmId, row.KeptOnSource ? row.DestinationName : row.SourceName, ct);
            }
            catch (ApiException ex) when (ex.Code == ApiErrorCodes.NotFound)
            {
                throw ApiException.InvalidState(F(Messages.Relocation_Error_CopyMissing, row.Name,
                    row.KeptOnSource ? row.DestinationName : row.SourceName));
            }
        }

        var steps = rows.Select(row => new JobStep($"{row.Name} ({row.KeptVmId.ToString(CultureInfo.InvariantCulture)}) · {datacenter.Name}",
            async (context, token) =>
            {
                await context.ReportAsync(F(Messages.Relocation_Step_Delete, datacenter.Name));
                // Read again at the time of acting: the number may have been reused, or the VM powered back on, since the job was prepared.
                inventory.Invalidate(keptId);
                var kept = await EnsureSameGuestAsync(row, keptId, row.KeptVmId, datacenter.Name, token);
                if (kept.Guest.IsRunning || kept.Guest.IsPaused)
                    throw ApiException.InvalidState(F(Messages.Relocation_Error_KeptRunning, row.Name, datacenter.Name));
                await UnlockIfNeededAsync(keptId, row.KeptVmId, user, context, token);
                await WaitAsync(await guests.DestroyAsync(keptId, row.KeptVmId, user, token), row.Name, token);
                await store.UpdateAsync(row.Id, r => r.State = RelocationState.Deleted, CancellationToken.None);
                return null;
            })).ToList();
        return await jobs.StartAsync(ToolIds.Relocation, F(Messages.Job_RelocationDelete_Title, steps.Count), datacenter, user,
            steps, 1, $"/inventory?dc={Uri.EscapeDataString(keptId)}", OperationCodes.ForAudit(AuditActions.Destroy, AuditEntityTypes.VirtualMachine));
    }

    public async Task<JobDto> ReturnAsync(IReadOnlyList<long> ids, AppUser user, CancellationToken ct)
    {
        var rows = (await VisibleKeptAsync(ids, Capabilities.VmMigrate, ct)).Where(r => r.State == RelocationState.Done && r.KeptOnSource).ToList();
        if (rows.Count == 0)
            throw ApiException.InvalidState(F(Messages.Relocation_Error_NotKept, ObjectList.Block(ids)));
        if (rows.Select(r => (r.SourceId, r.DestinationId)).Distinct().Count() > 1)
            throw ApiException.Validation(Messages.Error_BulkMigration_OneDatacenter);
        var source = await inventory.GetDatacenterAsync(rows[0].SourceId, ct);
        var destination = await inventory.GetDatacenterAsync(rows[0].DestinationId, ct);
        if (!arming.IsArmed(user.ArmingId, destination))
            throw ApiException.Locked(F(Messages.Error_Datacenter_Locked, destination.Name), destination.Name);

        // The copy is read again (same VM as that of the move) and must be within the person's "migration" scope: it is stopped.
        var migrate = access.Scope(Capabilities.VmMigrate);
        foreach (var row in rows)
        {
            await EnsureSameGuestAsync(row, source.Id, row.VmId, source.Name, ct);
            var copy = await EnsureSameGuestAsync(row, destination.Id, row.ArrivalVmId, destination.Name, ct);
            if (!migrate.CoversGuest(destination.Id, row.ArrivalVmId, copy.Guest.Pool))
                throw ApiException.NotFound(Messages.Relocation_Error_NotFound);
        }

        var steps = rows.Select(row => new JobStep($"{row.Name} ({row.VmId.ToString(CultureInfo.InvariantCulture)}) → {source.Name}",
            async (context, token) =>
            {
                arming.HoldForJob(context.JobId, user.ArmingId, destination);
                inventory.Invalidate(destination.Id);
                var copy = await EnsureSameGuestAsync(row, destination.Id, row.ArrivalVmId, destination.Name, token);
                // Copy stopped (VM stopped before the move, or since): the original comes back stopped too, never started automatically.
                var running = copy.Guest.IsRunning || copy.Guest.IsPaused;
                if (running)
                {
                    await context.ReportAsync(F(Messages.Relocation_Step_StopCopy, destination.Name));
                    await StopAsync(destination.Id, row.ArrivalVmId, user, token);
                }

                // The original is read again before touching it: never unlocked or started if the number carries another VM.
                inventory.Invalidate(source.Id);
                await EnsureSameGuestAsync(row, source.Id, row.VmId, source.Name, token);
                await UnlockIfNeededAsync(source.Id, row.VmId, user, context, token);
                if (running)
                {
                    await context.ReportAsync(F(Messages.Relocation_Step_StartOriginal, source.Name));
                    await WaitAsync(await guests.PowerAsync(source.Id, row.VmId, PowerAction.Start, user, token), row.Name, token);
                }
                var now = time.GetUtcNow();
                await store.UpdateAsync(row.Id, r =>
                {
                    r.State = RelocationState.Returned;
                    r.KeptOnSource = false;
                    r.ReminderAt = now.AddDays(ReminderDays);
                    r.ReminderSentAt = null;
                }, CancellationToken.None);
                return null;
            })).ToList();
        return await jobs.StartAsync(ToolIds.Relocation, F(Messages.Job_RelocationReturn_Title, steps.Count), source, user,
            steps, 1, $"/inventory?dc={Uri.EscapeDataString(source.Id)}");
    }

    /// <summary>
    ///     The VM with the number is indeed that of the move (<see cref="GuestLifeRules.Replaced" />): not born after its end, and with the same
    ///     name; otherwise
    ///     refusal: "Delete the kept VM" or "Back" never touch a VM that reused the number.
    /// </summary>
    private async Task<GuestContext> EnsureSameGuestAsync(RelocationRow row, string datacenterId, int vmId, string datacenterName, CancellationToken ct)
    {
        var current = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var born = (await guests.GetCreationAsync(datacenterId, vmId, ct))?.Latest;
        var margin = TimeSpan.FromSeconds(settings.GetInteger(Entities.Settings.InventaireSettings.ReusedNumberMarginSeconds));
        return GuestLifeRules.Replaced(row.FinishedAt ?? row.StartedAt, born, margin, row.Name, current.Guest.Name)
            ? throw ApiException.InvalidState(F(Messages.Relocation_Error_Replaced, row.Name, vmId, datacenterName, current.Guest.Name))
            : current;
    }

    /// <summary>Original left locked by remote_migrate ("migrate", without a task): unlocked through the SSH key before touching it.</summary>
    private async Task UnlockIfNeededAsync(string datacenterId, int vmId, AppUser user, JobStepContext context, CancellationToken ct)
    {
        inventory.Invalidate(datacenterId);
        var current = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (current.Guest.Lock is not "migrate")
            return;
        await context.ReportAsync(Messages.Relocation_Step_Unlock);
        await locks.UnlockAsync(datacenterId, vmId, user, ct);
    }

    public async Task<JobDto> AnswerAsync(string jobId, int stepIndex, bool resume, AppUser user, CancellationToken ct)
    {
        var job = await jobs.GetAsync(jobId, ct);
        if (job is null || job.Tool != ToolIds.Relocation
                        || (job.RequestedById != user.Id && !access.Scope(Capabilities.VmMigrate).CoversDatacenter(job.DatacenterId)))
            throw ApiException.NotFound(Messages.Jobs_NotFound);
        return await jobs.ResolveManualAsync(jobId, stepIndex, resume ? JobManualResolution.Done : JobManualResolution.Skipped, user);
    }

    public async Task<int> SendRemindersAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var due = (await store.KeptAsync(ct)).Where(r => r.ReminderSentAt is null && RelocationRules.ReminderDue(now, r.State, r.ReminderAt)).ToList();
        var kept = await StillKeptAsync(due, ct);
        var sent = 0;
        foreach (var group in kept.GroupBy(r => (r.UserId, r.JobId, r.KeptOnSource)))
        {
            var rows = group.ToList();
            var first = rows[0];
            NotificationText Compose()
            {
                var days = Math.Max(1, (int)Math.Round((now - (first.FinishedAt ?? first.StartedAt)).TotalDays));
                var stoppedFor = Words.N(days, Messages.Relocation_Day, Messages.Relocation_Days);
                var subject = rows.Count == 1
                    ? F(Messages.Relocation_Mail_SubjectOne, first.Name, stoppedFor)
                    : F(Messages.Relocation_Mail_Subject, rows.Count, stoppedFor);
                var running = first.KeptOnSource ? first.DestinationName : first.SourceName;
                var stopped = first.KeptOnSource ? first.SourceName : first.DestinationName;
                var since = TimeZoneInfo.ConvertTime(first.FinishedAt ?? first.StartedAt, time.LocalTimeZone).ToString("d", CultureInfo.CurrentCulture);
                var size = DisplayFormat.Bytes(rows.Sum(r => r.KeptBytes));
                return new NotificationText(subject, F(rows.Count == 1 ? Messages.Relocation_Mail_BodyOne : Messages.Relocation_Mail_Body,
                    rows.Count == 1 ? first.Name : ObjectList.Block(rows.Select(r => r.Name)), running, since, stopped, size, ReminderDays));
            }

            try
            {
                var result = await notifications.SendToUserAsync(first.UserEmail, Compose,
                    new NotificationLink(AuditEntityTypes.FromGuest(first.Type), first.KeptVmId.ToString(CultureInfo.InvariantCulture),
                        $"/inventory?dc={Uri.EscapeDataString(first.KeptOnSource ? first.SourceId : first.DestinationId)}"), AppUser.System);
                if (result.Status == NotificationStatus.Failed)
                    continue;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Déménager : rappel de {Guests} non envoyé", string.Join(", ", rows.Select(r => r.Name)));
                continue;
            }

            foreach (var row in rows)
                await store.UpdateAsync(row.Id, r => r.ReminderSentAt = now, ct);
            sent++;
        }

        return sent;
    }
}
