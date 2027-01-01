using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>End of the move: kept VMs, reminders, keep longer, deletion and return.</summary>
internal sealed partial class RelocationService
{
    public async Task<IReadOnlyList<RelocationDto>> ByJobAsync(string jobId, AppUser user, CancellationToken ct)
    {
        await SettleAsync(ct);
        var read = access.Scope(Capabilities.Infrastructure);
        var shown = new List<RelocationDto>();
        foreach (var row in await store.ByJobAsync(jobId, ct))
            if (row.UserId == user.Id || await SeesAsync(read, row.ToDto(), ct))
                shown.Add(row.ToDto());
        return shown;
    }

    public async Task<IReadOnlyList<RelocationDto>> KeptAsync(CancellationToken ct)
    {
        await SettleAsync(ct);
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
                if (present.Contains(row.KeptVmId) || !await IsGoneAsync(row, ct))
                    kept.Add(row);
                else
                    await store.UpdateAsync(row.Id, r => r.State = RelocationState.Deleted, ct);
            }
        }

        return kept;
    }

    /// <summary>The kept VM no longer exists: Proxmox says its number is free. Missing from one list proves nothing; unreadable: not gone.</summary>
    private async Task<bool> IsGoneAsync(RelocationRow row, CancellationToken ct)
    {
        try
        {
            var datacenter = await inventory.GetDatacenterAsync(row.KeptOnSource ? row.SourceId : row.DestinationId, ct);
            return await VmIds.IsFreeAsync(clients.CreateReader(datacenter), row.KeptVmId, ct);
        }
        catch (ApiException)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<RelocationDto>> KeepAsync(IReadOnlyList<long> ids, AppUser user, CancellationToken ct)
    {
        var migrate = access.Scope(Capabilities.VmMigrate);
        var rows = await VisibleKeptAsync(ids, migrate.CoversGuest, ct);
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

    /// <summary>Requested moves still kept, whose kept VM is covered by the rights of the caller (datacenter, number, pool).</summary>
    private async Task<IReadOnlyList<RelocationRow>> VisibleKeptAsync(IReadOnlyList<long> ids, Func<string, int, string?, bool> covers, CancellationToken ct)
    {
        await SettleAsync(ct);
        var rows = (await store.GetManyAsync([.. ids.Distinct()], ct)).Where(r => RelocationRules.IsKept(r.State, r.ReminderAt)).ToList();
        var allowed = new List<RelocationRow>();
        foreach (var row in rows)
        {
            var datacenterId = row.KeptOnSource ? row.SourceId : row.DestinationId;
            try
            {
                var context = await inventory.FindGuestAsync(datacenterId, row.KeptVmId, ct);
                if (covers(datacenterId, row.KeptVmId, context.Guest.Pool))
                    allowed.Add(row);
            }
            catch (ApiException ex) when (ex.Code == ApiErrorCodes.NotFound)
            {
                if (await IsGoneAsync(row, ct))
                    await store.UpdateAsync(row.Id, r => r.State = RelocationState.Deleted, ct);
            }
        }

        return allowed.Count > 0 ? allowed : throw ApiException.NotFound(Messages.Relocation_Error_NotFound);
    }

    public async Task<JobDto> DeleteKeptAsync(IReadOnlyList<long> ids, AppUser user, CancellationToken ct)
    {
        // Like every deletion of a VM: never through a template of an object group, open to cloning only.
        var rows = await VisibleKeptAsync(ids, access.Scope(Capabilities.VmCreate).CoversGuestDelete, ct);
        var keptId = rows[0].KeptOnSource ? rows[0].SourceId : rows[0].DestinationId;
        if (rows.Any(r => (r.KeptOnSource ? r.SourceId : r.DestinationId) != keptId))
            throw ApiException.Validation(Messages.Error_BulkMigration_OneDatacenter);
        var datacenter = await inventory.GetDatacenterAsync(keptId, ct);
        // Never the only VM left: the kept VM must be stopped and the other exist on the other side.
        foreach (var row in rows)
            await EnsureDeletableAsync(row, datacenter, ct);

        var steps = rows.Select(row => new JobStep($"{row.Name} ({row.KeptVmId.ToString(CultureInfo.InvariantCulture)}) · {datacenter.Name}",
            async (context, token) =>
            {
                await context.ReportAsync(F(Messages.Relocation_Step_Delete, datacenter.Name));
                // Read again at the time of acting: the move may have been returned, the number reused, the VM powered back on or its copy deleted
                // since the job was prepared.
                await EnsureUnchangedAsync(row, token);
                inventory.Invalidate(row.SourceId);
                inventory.Invalidate(row.DestinationId);
                await EnsureDeletableAsync(row, datacenter, token);
                await UnlockIfNeededAsync(keptId, row.KeptVmId, user, context, token);
                await WaitAsync(await guests.DestroyAsync(keptId, row.KeptVmId, user, token), row.Name, token);
                await store.UpdateAsync(row.Id, r => r.State = RelocationState.Deleted, CancellationToken.None);
                return null;
            })).ToList();
        return await jobs.StartAsync(ToolIds.Relocation, F(Messages.Job_RelocationDelete_Title, steps.Count), datacenter, user,
            steps, 1, $"/inventory?dc={Uri.EscapeDataString(keptId)}", OperationCodes.ForAudit(AuditActions.Destroy, AuditEntityTypes.VirtualMachine));
    }

    /// <summary>Never the only VM left: the kept VM is stopped, and the other one is still its copy on the other side.</summary>
    private async Task EnsureDeletableAsync(RelocationRow row, DatacenterRecord datacenter, CancellationToken ct)
    {
        var kept = await EnsureSameGuestAsync(row, datacenter.Id, row.KeptVmId, datacenter.Name, ct);
        if (kept.Guest.IsRunning || kept.Guest.IsPaused)
            throw ApiException.InvalidState(F(Messages.Relocation_Error_KeptRunning, row.Name, datacenter.Name));
        var (otherId, otherName, otherVmId) = row.KeptOnSource ? (row.DestinationId, row.DestinationName, row.ArrivalVmId) : (row.SourceId, row.SourceName, row.VmId);
        try
        {
            // The other side read again like the kept VM (creation date, name): a number reused by another VM does not count as a copy; nor does
            // a VM still locked, whose disks may be half written.
            var other = await EnsureSameGuestAsync(row, otherId, otherVmId, otherName, ct);
            if (other.Guest.Lock is { Length: > 0 } held)
                throw ApiException.InvalidState(Words.Labeled($"{row.Name} ({otherName})", F(Messages.Relocation_Refusal_Busy, held)));
        }
        catch (ApiException ex) when (ex.Code == ApiErrorCodes.NotFound)
        {
            throw ApiException.InvalidState(F(Messages.Relocation_Error_CopyMissing, row.Name, otherName));
        }

        await EnsureCopyAsync(row, ct);
        await EnsureNotRunSinceAsync(row, kept, datacenter, ct);
    }

    /// <summary>
    ///     The kept VM was not started since it is kept (end of the move, or "Back"): what it wrote then exists only there. Read on each node of the
    ///     cluster, where it may have moved; a node that does not answer: refused, the deletion can wait.
    /// </summary>
    private async Task EnsureNotRunSinceAsync(RelocationRow row, GuestContext kept, DatacenterRecord datacenter, CancellationToken ct)
    {
        if (row.FinishedAt is not { } since)
            return;
        // The original was already stopped when it was compared: a run in that same second came after. The copy that "Back" stopped may have run in it.
        var from = since.ToUnixTimeSeconds() + (row.KeptOnSource ? 0 : 1);
        var reader = clients.CreateReader(datacenter);
        foreach (var node in await inventory.GetNodesAsync(datacenter, ct))
        {
            foreach (var type in _Runs.Where(t => t.StartsWith(kept.Guest.Type == GuestType.Lxc ? "vz" : "qm", StringComparison.Ordinal)))
            {
                var started = await reader.GetAsync<List<PveTaskListItem>>($"nodes/{Uri.EscapeDataString(node.Name)}/tasks", new Dictionary<string, string?>
                {
                    ["vmid"] = row.KeptVmId.ToString(CultureInfo.InvariantCulture), ["typefilter"] = type,
                    ["since"] = from.ToString(CultureInfo.InvariantCulture), ["limit"] = "1", ["source"] = "all"
                }, ct);
                if (started.Count > 0)
                    throw ApiException.InvalidState(F(Messages.Relocation_Error_KeptRan, row.Name, datacenter.Name));
            }
        }
    }

    /// <summary>The move is as it was when the job was prepared: neither returned nor deleted by another job since.</summary>
    private async Task EnsureUnchangedAsync(RelocationRow row, CancellationToken ct)
    {
        if (await store.GetAsync(row.Id, ct) is not { } now || now.State != row.State || now.KeptOnSource != row.KeptOnSource)
            throw ApiException.InvalidState(F(Messages.Relocation_Error_NotKept, ObjectList.Block([row.Name])));
    }

    public async Task<JobDto> ReturnAsync(IReadOnlyList<long> ids, AppUser user, CancellationToken ct)
    {
        var migrate = access.Scope(Capabilities.VmMigrate);
        var rows = (await VisibleKeptAsync(ids, migrate.CoversGuest, ct)).Where(r => r.KeptOnSource).ToList();
        if (rows.Count == 0)
            throw ApiException.InvalidState(F(Messages.Relocation_Error_NotKept, ObjectList.Block(ids)));
        if (rows.Select(r => (r.SourceId, r.DestinationId)).Distinct().Count() > 1)
            throw ApiException.Validation(Messages.Error_BulkMigration_OneDatacenter);
        var source = await inventory.GetDatacenterAsync(rows[0].SourceId, ct);
        var destination = await inventory.GetDatacenterAsync(rows[0].DestinationId, ct);
        if (!arming.IsArmed(user.ArmingId, destination))
            throw ApiException.Locked(F(Messages.Error_Datacenter_Locked, destination.Name), destination.Name);

        // The copy is read again (same VM as that of the move) and must be within the person's "migration" scope: it is stopped.
        foreach (var row in rows)
        {
            await EnsureSameGuestAsync(row, source.Id, row.VmId, source.Name, ct);
            var copy = await EnsureSameGuestAsync(row, destination.Id, row.ArrivalVmId, destination.Name, ct);
            if (!migrate.CoversGuest(destination.Id, row.ArrivalVmId, copy.Guest.Pool))
                throw ApiException.NotFound(Messages.Relocation_Error_NotFound);
            await EnsureCopyAsync(row, ct);
        }

        var steps = rows.Select(row => new JobStep($"{row.Name} ({row.VmId.ToString(CultureInfo.InvariantCulture)}) → {source.Name}",
            async (context, token) =>
            {
                arming.HoldForJob(context.JobId, user.ArmingId, destination);
                await EnsureUnchangedAsync(row, token);
                inventory.Invalidate(destination.Id);
                var copy = await EnsureSameGuestAsync(row, destination.Id, row.ArrivalVmId, destination.Name, token);
                inventory.Invalidate(source.Id);
                await EnsureCopyAsync(row, token);
                // Copy stopped (VM stopped before the move, or since): the original comes back stopped too, never started automatically.
                var running = copy.Guest.IsRunning || copy.Guest.IsPaused;
                if (running)
                {
                    await NoteStopAsync(destination.Id, row.ArrivalVmId, token);
                    await context.ReportAsync(F(Messages.Relocation_Step_StopCopy, destination.Name));
                    await StopAsync(destination.Id, row.ArrivalVmId, user, context.ReportAsync, token);
                }

                // The copy that ran is off from here, by this try or an earlier one: a failure says it, nothing starts it again (its twin may run).
                var copyOff = running || await StoppedByReturnAsync(row, token);
                // "Back" run again after a failure finds the copy stopped by the first one; a move stopped before it started its copy, too.
                var start = copyOff || row is { State: RelocationState.Failed, Interrupted: true };
                if (start && !running)
                    await EnsureCopyStoppedAsync(row, token);
                try
                {
                    // The original is read again before touching it: never unlocked or started if the number carries another VM.
                    inventory.Invalidate(source.Id);
                    await EnsureSameGuestAsync(row, source.Id, row.VmId, source.Name, token);
                    await UnlockIfNeededAsync(source.Id, row.VmId, user, context, token);
                    // Start with the node: as on the copy, which becomes the kept VM and loses it.
                    if (StartsWithNode(await guests.GetRawConfigAsync(destination.Id, row.ArrivalVmId, token)))
                    {
                        await SetOnbootAsync(source.Id, row.VmId, true, user, token);
                        await SetOnbootAsync(destination.Id, row.ArrivalVmId, false, user, token);
                    }

                    // Already running: started by an earlier try that was cut, or by hand. The copy was read as off: only the end of the return is missing.
                    if (start && await LiveStatusAsync(source.Id, row.VmId, token) != GuestStatuses.Running)
                    {
                        await context.ReportAsync(F(Messages.Relocation_Step_StartOriginal, source.Name));
                        await WaitAsync(await guests.PowerAsync(source.Id, row.VmId, PowerAction.Start, user, token), row.Name, token);
                    }

                    // Under HA, the end of the task only says that the request was passed on.
                    if (start && !await SeenRunningAsync(source.Id, row.VmId, token))
                        throw ApiException.InvalidState(F(Messages.Relocation_Error_NotStarted, row.Name, source.Name));
                }
                // "Interrupt" during a wait (locked original) too: the copy is off all the same.
                catch (Exception ex) when (copyOff && ex is (ApiException or OperationCanceledException))
                {
                    var reason = ex is OperationCanceledException ? Messages.SousTaches_WaitInterrupted : ex.Message;
                    throw ApiException.InvalidState(F(Messages.Relocation_Return_CopyOff, reason.TrimEnd('.'), row.Name, destination.Name));
                }

                var now = time.GetUtcNow();
                await store.UpdateAsync(row.Id, r =>
                {
                    r.State = RelocationState.Returned;
                    r.KeptOnSource = false;
                    // The copy is kept from now on: what it runs later would be written only there.
                    r.FinishedAt = now;
                    r.ReminderAt = now.AddDays(ReminderDays);
                    r.ReminderSentAt = null;
                }, CancellationToken.None);
                // The copy is the kept VM from now on: off on purpose.
                await ForgetStopAsync(destination.Id, row.ArrivalVmId);
                return null;
            })).ToList();
        var job = await jobs.StartAsync(ToolIds.Relocation, F(Messages.Job_RelocationReturn_Title, steps.Count), source, user,
            steps, 1, $"/inventory?dc={Uri.EscapeDataString(source.Id)}");
        arming.HoldForJob(job.Id, user.ArmingId, destination);
        return job;
    }

    /// <summary>The copy ran when an earlier "Back" stopped it: noted since the end of the move, also before a restart of wilco.</summary>
    private async Task<bool> StoppedByReturnAsync(RelocationRow row, CancellationToken ct) =>
        (await stops.PendingAsync(ct)).Any(n => n.DatacenterId == row.DestinationId && n.VmId == row.ArrivalVmId && n.CreatedAt >= (row.FinishedAt ?? row.StartedAt));

    /// <summary>A copy found stopped in the list, read live before its original starts: unreadable or running, the original stays off.</summary>
    private async Task EnsureCopyStoppedAsync(RelocationRow row, CancellationToken ct)
    {
        string status;
        try
        {
            status = await LiveStatusAsync(row.DestinationId, row.ArrivalVmId, ct);
        }
        catch (ApiException ex)
        {
            throw ApiException.InvalidState(F(Messages.Relocation_Return_CopyUnread, row.Name, row.DestinationName, row.SourceName, ex.Message));
        }

        if (status != GuestStatuses.Stopped)
            throw ApiException.InvalidState(F(Messages.Relocation_Error_TwinRuns, row.Name, row.DestinationName, row.SourceName));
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

    /// <summary>
    ///     The VMs of the two sides are the same machine (unique identifier, network cards): a name and an unread date prove nothing. In
    ///     doubt, refusal: neither the last copy of the data nor somebody else's VM is touched.
    /// </summary>
    private async Task EnsureCopyAsync(RelocationRow row, CancellationToken ct)
    {
        var original = await guests.GetRawConfigAsync(row.SourceId, row.VmId, ct);
        var copy = await guests.GetRawConfigAsync(row.DestinationId, row.ArrivalVmId, ct);
        if (!SameMachine(row.Type, original, copy))
            throw ApiException.InvalidState(F(Messages.Relocation_Error_NotCopy, row.Name, row.SourceName, row.DestinationName));
    }

    internal static bool SameMachine(GuestType type, IReadOnlyDictionary<string, string> original, IReadOnlyDictionary<string, string> copy)
    {
        return RelocationSafetyRules.SameMachine(original.GetValueOrDefault("smbios1"), Macs(original), copy.GetValueOrDefault("smbios1"), Macs(copy));

        IEnumerable<string?> Macs(IReadOnlyDictionary<string, string> raw) => GuestConfigParser.Parse(type, raw).Networks.Select(n => n.Mac);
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

    public async Task SettleAsync(CancellationToken ct)
    {
        foreach (var row in await store.OpenAsync(ct))
        {
            // Job not known by its row yet: a launch in progress, unless none is.
            var job = row.JobId is { } id ? await jobs.GetAsync(id, ct) : null;
            if (job is { IsFinished: false } || (row.JobId is null && _Launch.CurrentCount == 0))
                continue;
            var cause = job is null or { State: JobState.Interrupted } ? Messages.Jobs_StepInterrupted : Messages.Audit_Action_JobCancel;
            // Never started: nothing was sent. Otherwise the copy may go on, or be half made: both sides are to be looked at.
            var reason = row.State == RelocationState.Pending
                ? F(Messages.Relocation_Failed_Kept, cause, row.Name, row.SourceName)
                : F(Messages.Relocation_Failed_Unknown, cause, row.Name, row.SourceName, row.DestinationName);
            var now = time.GetUtcNow();
            await store.UpdateAsync(row.Id, r =>
            {
                if (r.State == row.State && r.JobId == row.JobId)
                    (r.State, r.Reason, r.FinishedAt) = (RelocationState.Failed, reason, now);
            }, CancellationToken.None);
        }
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
