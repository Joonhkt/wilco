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
///     Scheduled maintenances and evacuations: saved with the identity of whoever schedules them, started at the set
///     time by <see cref="MaintenanceScheduler" /> in that person's name (rights and roles recomputed, arming given when scheduling), otherwise
///     refused with the reason. A row is reserved ("running") before it is started: never started twice, nor cancelled or
///     modified meanwhile. Everything is audited.
/// </summary>
public interface IMaintenanceScheduleService
{
    /// <summary>
    ///     Schedules the maintenance of a node (the wizard request): future time within the limit of the setting, datacenter armed by
    ///     the person if it is in production; replaces <see cref="MaintenanceScheduleRequest.Replaces" /> if given (409 if it
    ///     is being started).
    /// </summary>
    Task<ScheduledMaintenanceDto> ScheduleAsync(string datacenterId, string node, MaintenanceScheduleRequest request, AppUser user,
        AccessInputs? inputs, CancellationToken ct);

    /// <summary>Pending, starting or refused schedules of the datacenters the person sees, soonest first.</summary>
    Task<IReadOnlyList<ScheduledMaintenanceDto>> ListAsync(CancellationToken ct);

    /// <summary>Cancels a schedule (or clears a refusal): "Node maintenance" on its datacenter; audited. 409 if it is running.</summary>
    Task CancelAsync(int id, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Schedule reopened then started "Now": it is removed (audited) so as not to start again at its time. No effect if
    ///     it no longer exists or is already being started. Only that of the started node (<c>node</c>): a member node never
    ///     removes the schedule of another node.
    /// </summary>
    Task ReplacedByLaunchAsync(int id, string datacenterId, AppUser user, CancellationToken ct, string? node = null);

    /// <summary>Launches those whose time has come (scheduler, and tests).</summary>
    Task RunDueAsync(CancellationToken ct);
}

internal sealed class MaintenanceScheduleService(
    IDbContextFactory<WilcoDbContext> contexts,
    IInventoryService inventory,
    IDatacenterRepository datacenters,
    IMaintenanceService maintenance,
    IArmingService arming,
    IAccessResolver resolver,
    IAccessContext access,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time,
    IGuestOperationsService guests,
    ILogger<MaintenanceScheduleService> logger,
    ScheduleSeals seals,
    ScheduleNotices notices,
    IPasskeyService? passkeys = null,
    LinkedModules.RecordKeepers? keepers = null,
    IPasskeyJobScopeStore? people = null) : IMaintenanceScheduleService
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    public async Task<ScheduledMaintenanceDto> ScheduleAsync(string datacenterId, string node, MaintenanceScheduleRequest request, AppUser user,
        AccessInputs? inputs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(node) || node == MaintenancePlanner.ClusterChoice)
            throw ApiException.Validation(Messages.Error_Validation_Data);
        if (MaintenanceScheduleRules.Validate(request.RunAt, time.GetUtcNow(), (int)settings.GetInteger(MaintenanceSettings.ScheduleMaxDays)) is { } refused)
            throw ApiException.Validation(refused);
        // Storages of local disks in its object groups: refused at scheduling time, re-checked at start.
        await maintenance.EnsureStoragesAsync(datacenterId, node, request.Maintenance, user, ct);
        // The request is checked as for an immediate start (preview); the cluster checks are redone at the set time.
        var preview = await maintenance.PreviewAsync(datacenterId, node, request.Maintenance, ct);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        // Title of the actual plan ("Bring back" imposed, evacuation added…), like the start window and the job.
        var title = MaintenancePlanner.Title(node, preview.Operations);
        // Before anything is signed: nothing here could go through a module that asks for a passkey at each order.
        if (keepers is not null)
            await keepers.EnsureSchedulableAsync(user, datacenterId, PlanTargetKind.Node, null, ct);
        var preuve = passkeys is null ? null : await PasskeyScheduling.SignAsync(passkeys, settings, datacenter, user, request.Passkey, "maintenance", ct);
        // Production under passkey: the signed scope stands for arming (re-checked by the connector at the set time).
        if (!PasskeyScheduling.EnsureAllowed(datacenter, settings, preuve is not null) && !arming.IsArmed(user.ArmingId, datacenter))
        {
            // Refusal traced here: the refusal middleware leaves to the operation the audit of a locked datacenter.
            var locked = ApiException.Locked(F(Messages.Error_Datacenter_Locked, datacenter.Name), datacenter.Name);
            await audit.LogAsync(user, AuditActions.MaintenanceSchedule, AuditEntityTypes.Node, node, new AuditContext
            {
                EntityName = node, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.Maintenance_Schedule_Audit_NotScheduled), title, locked.Message)
            });
            throw locked;
        }

        // Kept with the choices: the snapshots shown (only these will be deleted) and the markers of the VMs they name.
        var kept = request.Maintenance with { ChosenIdentities = await ChosenAsync(datacenter, request.Maintenance, ct) };
        if (kept.SnapshotsSeen is null && MaintenanceSnapshotRules.AnyAsked(kept.DeleteSnapshots, kept.DeleteSnapshotVmIds))
            kept = kept with { SnapshotsSeen = MaintenanceSnapshotRules.Seen(preview.Guests.Select(g => (g.VmId, g.Snapshots))) };
        var row = new ScheduledMaintenanceRow
        {
            DatacenterId = datacenter.Id, Node = node, Title = title, RequestJson = JsonSerializer.Serialize(kept, _Json),
            // PostgreSQL only keeps UTC: the entered time (Paris time, +02:00) is converted to it.
            RunAt = request.RunAt.ToUniversalTime(), State = ScheduledMaintenanceState.Pending, CreatedAt = time.GetUtcNow(), UserId = user.Id, UserEmail = user.Email,
            // Kept: scheduled on a test datacenter (without arming), it will never arm a production one.
            Protection = datacenter.Protection,
            UserRolesJson = JsonSerializer.Serialize(user.Roles, _Json),
            AccessJson = JsonSerializer.Serialize(inputs ?? new AccessInputs(user.Id, user.Email, user.Roles, []), _Json)
        };
        ScheduledMaintenanceRow? previous = null;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Replaced: never a row the scheduler has just reserved (it is starting); clear refusal rather than a duplicate.
            if (request.Replaces is { } replaced)
            {
                // Read before being cleared: its removal is audited (like an immediate start replacing it).
                // Only a row of the same node: the right checked is that of this node, never that of another (not found for them).
                previous = await db.ScheduledMaintenances.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == replaced && s.DatacenterId == datacenter.Id && s.Node == node, ct);
                if (await db.ScheduledMaintenances
                        .Where(s => s.Id == replaced && s.DatacenterId == datacenter.Id && s.Node == node && s.State != ScheduledMaintenanceState.Running)
                        .ExecuteDeleteAsync(ct) == 0)
                    throw await GoneOrRunningAsync(db, replaced, datacenter.Id, ct, node);
            }

            db.ScheduledMaintenances.Add(row);
            await db.SaveChangesAsync(ct);
            seals.Seal(row, preuve is null ? ScheduleArmedBy.Code : ScheduleArmedBy.Passkey);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        if (preuve is not null)
            await passkeys!.KeepJobAsync(PasskeyScheduling.Owner("maintenance", row.Id), preuve, ct);

        if (previous is not null)
        {
            await audit.LogAsync(user, AuditActions.MaintenanceSchedule, AuditEntityTypes.Node, previous.Node, new AuditContext
            {
                EntityName = previous.Node, Datacenter = datacenter,
                Detail = AuditDetail.Of(nameof(Messages.Maintenance_Schedule_Audit_Replaced), previous.Title, MaintenanceScheduleRules.When(previous.RunAt))
            });
        }

        await audit.LogAsync(user, AuditActions.MaintenanceSchedule, AuditEntityTypes.Node, node, new AuditContext
        {
            EntityName = node, Datacenter = datacenter,
            Detail = AuditDetail.Of(nameof(Messages.Maintenance_Schedule_Audit_Created), title, MaintenanceScheduleRules.When(row.RunAt))
        });
        return ToDto(row, datacenter.Name);
    }

    /// <summary>Identity, today, of the VMs named by the choices of the request; one that cannot be read refuses the schedule.</summary>
    private async Task<IReadOnlyList<GuestIdentity>> ChosenAsync(DatacenterRecord datacenter, MaintenanceRequest request, CancellationToken ct)
    {
        var ids = MaintenanceScheduleRules.ChosenVmIds(request);
        if (ids.Count == 0)
            return [];
        var chosen = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => ids.Contains(g.VmId)).OrderBy(g => g.VmId)
            .Select(g => new GuestTarget { DatacenterId = datacenter.Id, VmId = g.VmId, Name = g.Name }).ToList();
        if (chosen.Count == 0)
            return [];
        var gate = await guests.ConfirmShownAsync(chosen, ct, harmless: true);
        var identities = new List<GuestIdentity>();
        foreach (var target in chosen)
        {
            // Not confirmed: passing the gate gives the reason.
            if (gate.Confirmed(target) is not { } identity)
                await gate.PassAsync(target, ct);
            else
                identities.Add(identity);
        }

        return identities;
    }

    /// <summary>Another VM took one of the chosen numbers since the scheduling: nothing is launched, the refusal names it.</summary>
    private async Task EnsureSameGuestsAsync(DatacenterRecord datacenter, ScheduledMaintenanceRow row, MaintenanceRequest request, CancellationToken ct)
    {
        if (request.ChosenIdentities.Count == 0)
            return;
        inventory.Invalidate(datacenter.Id);
        var current = (await inventory.GetGuestsAsync(datacenter, ct)).ToDictionary(g => g.VmId);
        var others = new List<string>();
        var gate = guests.KeptGate(request.ChosenIdentities);
        foreach (var chosen in request.ChosenIdentities)
        {
            // Deleted since: its choice no longer applies to anything.
            if (!current.TryGetValue(chosen.VmId, out var guest))
                continue;
            // Scheduled by an earlier version (name and creation only): compared on these alone.
            if (chosen.CapturedAt is null)
            {
                if (!EvacuationIdentityRules.Same(chosen.Name, chosen.CreatedAt, row.CreatedAt, guest.Name, await guests.GetCreatedAtAsync(datacenter.Id, guest.VmId, ct)))
                    others.Add($"{guest.Name} ({guest.VmId})");
                continue;
            }

            try
            {
                await gate.PassAsync(new GuestTarget { DatacenterId = datacenter.Id, VmId = chosen.VmId, Name = chosen.Name }, ct);
            }
            catch (ApiException ex) when (ex.Code == ApiErrorCodes.NotFound)
            {
                // Deleted in the meantime: same as above.
            }
            catch (ApiException ex) when (ex is GuestIdentityUnprovenException || ex.Code == ApiErrorCodes.InvalidState)
            {
                others.Add($"{guest.Name} ({guest.VmId})");
            }
        }

        if (others.Count > 0)
            throw ApiException.InvalidState(F(Messages.Maintenance_Schedule_OtherGuest, ObjectList.Block(others)));
    }

    public async Task<IReadOnlyList<ScheduledMaintenanceDto>> ListAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var scope = access.Scope(Capabilities.Infrastructure);
        // Member node: the schedules of its nodes too.
        var rows = (await db.ScheduledMaintenances.AsNoTracking().OrderBy(s => s.RunAt).ToListAsync(ct))
            .Where(r => scope.CoversDatacenter(r.DatacenterId) || scope.CoversNode(r.DatacenterId, r.Node)).ToList();
        var names = (await datacenters.GetAllAsync(ct)).ToDictionary(d => d.Id, d => d.Name, StringComparer.Ordinal);
        var jobs = await JobsAsync(db, [.. rows.Where(r => r.State == ScheduledMaintenanceState.Done)], ct);
        var jobIds = jobs.Values.ToList();
        var states = await db.Jobs.AsNoTracking().Where(j => jobIds.Contains(j.Id)).ToDictionaryAsync(j => j.Id, j => j.State, ct);
        var passed = await ActionPlannerService.OnlyPassedAsync(db, [.. states.Where(s => s.Value == JobState.Ok).Select(s => s.Key)], ct);
        return [.. rows.Select(r => ToDto(r, names.GetValueOrDefault(r.DatacenterId, r.DatacenterId)) with
        {
            LastJobState = jobs.TryGetValue(r.Id, out var job) && states.TryGetValue(job, out var state) ? state : null,
            LastJobOnlyPassed = job is not null && passed.Contains(job)
        })];
    }

    /// <summary>
    ///     Job of each started maintenance: the one its row keeps. Only a row started by an older version has none: looked for among the jobs whose
    ///     number says "scheduled maintenance" (<see cref="ActionScheduleRules.MaintenanceJobs" />), those kept by another row left out.
    /// </summary>
    private async Task<Dictionary<int, string>> JobsAsync(WilcoDbContext db, IReadOnlyCollection<ScheduledMaintenanceRow> done, CancellationToken ct)
    {
        var found = new Dictionary<int, string>();
        var old = new List<ScheduledMaintenanceDto>();
        foreach (var row in done)
            if (row.JobId() is { } id)
                found[row.Id] = id;
            else
                old.Add(ToDto(row, row.DatacenterId));
        if (old.Count == 0)
            return found;

        var window = ActionScheduleRules.MaintenanceWindow(settings.GetInteger(MaintenanceSettings.ScheduleWindowHours), settings.GetInteger(MaintenanceSettings.ScheduleMaxLateMinutes),
            settings.GetInteger(MaintenanceSettings.ScheduleRetryMinutes), settings.GetInteger(MaintenanceSettings.ScheduleRetryEveryMinutes));
        var (from, to) = (old.Min(m => m.RunAt).ToUniversalTime(), old.Max(m => m.RunAt).ToUniversalTime() + window);
        var code = OperationCodes.MaintenanceScheduled.ToString();
        var kept = found.Values.ToList();
        var jobs = await db.Jobs.AsNoTracking()
            .Where(j => j.Tool == ToolIds.Maintenance && j.OperationNumber != null && j.OperationNumber.StartsWith(code) && j.StartedAt >= from && j.StartedAt <= to && !kept.Contains(j.Id))
            .Select(j => new { j.Id, j.DatacenterId, j.Title, j.StartedAt }).ToListAsync(ct);
        foreach (var (id, job) in ActionScheduleRules.MaintenanceJobs(old, jobs.Select(j => (j.Id, j.DatacenterId, j.Title, j.StartedAt)), window))
            found[id] = job;
        return found;
    }

    public async Task CancelAsync(int id, AppUser user, CancellationToken ct)
    {
        ScheduledMaintenanceRow row;
        DatacenterRecord datacenter;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            row = await db.ScheduledMaintenances.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct)
                  ?? throw ApiException.NotFound(Messages.Maintenance_Schedule_NotFound);
            // Member node: those of its nodes; the other one is told like an unknown row (never "it exists, not yours").
            if (!access.Allows(Capabilities.NodesMaintenance, ScopeType.Datacenter, row.DatacenterId, row.DatacenterId)
                && !access.Scope(Capabilities.NodesMaintenance).CoversNode(row.DatacenterId, row.Node))
                throw ApiException.NotFound(Messages.Maintenance_Schedule_NotFound);
            datacenter = await inventory.GetDatacenterAsync(row.DatacenterId, ct);
            arming.RequireForKey(user, datacenter);
            // Cleared only if the scheduler has not reserved it in the meantime (it is starting: 409).
            if (await db.ScheduledMaintenances.Where(s => s.Id == id && s.State != ScheduledMaintenanceState.Running).ExecuteDeleteAsync(ct) == 0)
                throw await GoneOrRunningAsync(db, id, null, ct);
        }

        // Its signed scope goes with it.
        if (passkeys is not null)
            await passkeys.ForgetJobAsync(PasskeyScheduling.Owner("maintenance", id), ct);
        await audit.LogAsync(user, AuditActions.MaintenanceUnschedule, AuditEntityTypes.Node, row.Node, new AuditContext
        {
            EntityName = row.Node, Datacenter = datacenter,
            Detail = AuditDetail.Of(nameof(Messages.Maintenance_Schedule_Audit_Cancelled), row.Title, MaintenanceScheduleRules.When(row.RunAt))
        });
    }

    public async Task ReplacedByLaunchAsync(int id, string datacenterId, AppUser user, CancellationToken ct, string? node = null)
    {
        try
        {
            ScheduledMaintenanceRow? row;
            await using (var db = await contexts.CreateDbContextAsync(ct))
            {
                row = await db.ScheduledMaintenances.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == id && s.DatacenterId == datacenterId && s.State != ScheduledMaintenanceState.Running
                                              && (node == null || s.Node == node), ct);
                if (row is null || await db.ScheduledMaintenances.Where(s => s.Id == id && s.State != ScheduledMaintenanceState.Running).ExecuteDeleteAsync(ct) == 0)
                    return;
            }

            var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
            await audit.LogAsync(user, AuditActions.MaintenanceSchedule, AuditEntityTypes.Node, row.Node, new AuditContext
            {
                EntityName = row.Node, Datacenter = datacenter,
                Detail = AuditDetail.Of(nameof(Messages.Maintenance_Schedule_Audit_LaunchedNow), row.Title, MaintenanceScheduleRules.When(row.RunAt))
            });
        }
        // The job is started: a failure here must not suggest otherwise (the row stays, cancellable in Tasks).
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Programmation {Id} non retirée après un lancement immédiat", id);
        }
    }

    public async Task RunDueAsync(CancellationToken ct)
    {
        List<ScheduledMaintenanceRow> due;
        var now = time.GetUtcNow();
        var maxLate = TimeSpan.FromMinutes(Math.Clamp(settings.GetInteger(MaintenanceSettings.ScheduleMaxLateMinutes), 1, 1440));
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            // Still "running" long after its time (API stopped during the start): never restarted, noted as not started.
            var stale = now - 2 * maxLate;
            await db.ScheduledMaintenances.Where(s => s.State == ScheduledMaintenanceState.Running && s.RunAt < stale)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, ScheduledMaintenanceState.Failed)
                    .SetProperty(x => x.Message, Messages.Maintenance_Schedule_Interrupted), ct);
            // "Done" rows are purged after the delay in the Settings.
            var keep = now - TimeSpan.FromDays(Math.Clamp(settings.GetInteger(MaintenanceSettings.ScheduleDoneKeepDays), 1, 365));
            await db.ScheduledMaintenances.Where(s => s.State == ScheduledMaintenanceState.Done && s.RunAt < keep).ExecuteDeleteAsync(ct);
            due = await db.ScheduledMaintenances.AsNoTracking()
                .Where(s => s.State == ScheduledMaintenanceState.Pending && s.RunAt <= now).OrderBy(s => s.RunAt).ToListAsync(ct);
        }

        // Postponed: not before its next attempt.
        var waiting = new List<ScheduledMaintenanceRow>();
        try
        {
            foreach (var row in due.Where(r => !_Deferred.TryGetValue(r.Id, out var next) || next <= now))
                if (await RunAsync(row, maxLate, ct))
                    waiting.Add(row);
        }
        finally
        {
            // Already refused: said even if the API stops here.
            foreach (var author in waiting.GroupBy(r => r.UserId, StringComparer.Ordinal))
                await TellWaitingAsync([.. author]);
        }
    }

    /// <summary>
    ///     One line for their author (or the administrators once the author is gone), with the list: those planned later that would be refused for the same
    ///     reason are refused now. None of them has started: no node is left halfway.
    /// </summary>
    private async Task TellWaitingAsync(List<ScheduledMaintenanceRow> waiting)
    {
        var (userId, email) = (waiting[0].UserId, waiting[0].UserEmail);
        try
        {
            await using var db = await contexts.CreateDbContextAsync();
            foreach (var row in await db.ScheduledMaintenances.AsNoTracking().Where(s => s.UserId == userId && s.State == ScheduledMaintenanceState.Pending)
                         .OrderBy(s => s.RunAt).ToListAsync())
            {
                if (!await WillWaitAsync(row, CancellationToken.None)
                    || await db.ScheduledMaintenances.Where(s => s.Id == row.Id && s.State == ScheduledMaintenanceState.Pending).ExecuteUpdateAsync(s => s
                        .SetProperty(x => x.State, ScheduledMaintenanceState.Failed).SetProperty(x => x.Message, Messages.Maintenance_Schedule_ToSave)) == 0)
                    continue;
                _Deferred.TryRemove(row.Id, out _);
                waiting.Add(row);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Maintenances programmées de {User} : les suivantes n'ont pas été relues", email);
        }

        try
        {
            await notices.WaitingAsync(userId, email, [.. waiting.Select(r => (r.Title, r.DatacenterId))], false, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Maintenances programmées de {User} en attente : avis en échec", email);
        }
    }

    /// <summary>Would it be refused at its time until somebody schedules it again? One made by a key keeps the rule of the keys for its arming.</summary>
    private async Task<bool> WillWaitAsync(ScheduledMaintenanceRow row, CancellationToken ct)
    {
        if (await datacenters.GetAsync(row.DatacenterId, ct) is not { } datacenter)
            return false;
        if ((row.Protection == DatacenterProtection.Test && datacenter.Protection == DatacenterProtection.Production)
            || (people is not null && await people.PersonGoneAsync(row.UserId, ct)))
            return true;
        if (datacenter.Protection != DatacenterProtection.Production || JsonSerializer.Deserialize<AccessInputs>(row.AccessJson, _Json)?.KeyId is not null)
            return false;
        return seals.Read(row) is not { } approvedBy
               || (passkeys is not null && await PasskeyScheduling.WillRefuseAsync(passkeys, settings, PasskeyScheduling.Owner("maintenance", row.Id), approvedBy, datacenter, null, ct));
    }

    /// <summary>
    ///     A schedule at its set time: reserved ("running"), time not too far past, the person's rights recomputed, datacenter
    ///     opened for this start alone by the approval given when scheduling (the person is never armed by it), then the same start as a click on "Start"; the row
    ///     becomes "Done" (the job takes over) or keeps the reason for the refusal. True: refused until somebody schedules it again.
    /// </summary>
    private async Task<bool> RunAsync(ScheduledMaintenanceRow row, TimeSpan maxLate, CancellationToken ct)
    {
        // Reservation: only once, and nothing if it has just been cancelled or modified.
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            if (await db.ScheduledMaintenances.Where(s => s.Id == row.Id && s.State == ScheduledMaintenanceState.Pending)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, ScheduledMaintenanceState.Running), ct) != 1)
                return false;
        }

        var user = new AppUser(row.UserId, row.UserEmail, JsonSerializer.Deserialize<List<string>>(row.UserRolesJson, _Json) ?? [], null, null) { Automated = true };
        DatacenterRecord? datacenter = null;
        var mustBeSaved = false;
        var starting = false;
        JobDto job;
        AccessInputs? inputs = null;
        try
        {
            // Postponed by a temporary refusal: its time is passed because of its own attempts, not because of a stopped API.
            if (time.GetUtcNow() - row.RunAt > maxLate && !_Deferred.ContainsKey(row.Id))
                throw ApiException.InvalidState(F(Messages.Maintenance_Schedule_Late, (int)maxLate.TotalMinutes));
            datacenter = await inventory.GetDatacenterAsync(row.DatacenterId, ct);
            if (row.Protection == DatacenterProtection.Test && datacenter.Protection == DatacenterProtection.Production)
            {
                mustBeSaved = true;
                throw ApiException.Locked(F(Messages.Maintenance_Schedule_BecameProduction, datacenter.Name), datacenter.Name);
            }

            // Without its author, no rights are left: refused here, for somebody to be told.
            if (people is not null && await people.PersonGoneAsync(row.UserId, ct))
            {
                mustBeSaved = true;
                throw ApiException.Locked(Messages.Maintenance_Schedule_ToSave, datacenter.Name);
            }

            inputs = JsonSerializer.Deserialize<AccessInputs>(row.AccessJson, _Json) ?? new AccessInputs(row.UserId, row.UserEmail, [], []);
            // Made by a key: it starts and works under the key (arming, revocation, audit), never under its person alone.
            user = user with { TokenId = inputs.KeyId };
            var approvedBy = inputs.KeyId is null ? seals.Read(row) : null;
            var owner = PasskeyScheduling.Owner("maintenance", row.Id);
            // Not approved as it is, or signed with a passkey removed since.
            if (datacenter.Protection == DatacenterProtection.Production && inputs.KeyId is null
                && (approvedBy is null || (approvedBy == ScheduleArmedBy.Passkey && passkeys is not null && await passkeys.IsJobRevokedAsync(owner, ct))))
            {
                mustBeSaved = true;
                throw ApiException.Locked(Messages.Maintenance_Schedule_ToSave, datacenter.Name);
            }

            var rights = await resolver.ResolveScheduledAsync(inputs, ct);
            // The whole datacenter, or this node member of one of its groups (its rights, and its limit, pass to the start).
            if (NodeMemberRules.Decide(AccessScope.Of(rights.Grants, Capabilities.NodesMaintenance), AccessScope.Of(rights.Grants, Capabilities.Infrastructure),
                    row.DatacenterId, row.Node) != NodeAccessVerdict.Allowed)
                throw ApiException.Forbidden(F(Messages.Maintenance_Schedule_RightsWithdrawn, row.UserEmail));
            // Roles re-read at the set time: a role removed since scheduling no longer counts for the start.
            user = user with { Roles = inputs.RolesWith(rights.Roles, rights.Blocked) };

            var request = JsonSerializer.Deserialize<MaintenanceRequest>(row.RequestJson, _Json) ?? new MaintenanceRequest();
            await EnsureSameGuestsAsync(datacenter, row, request, ct);
            // Production under passkey: the scope signed when scheduling arms this single start (own flow), re-checked and counted by the
            // connector; clear refusal otherwise, nothing is written.
            var flow = "maintenance-run:" + row.Id.ToString(CultureInfo.InvariantCulture);
            var until = time.GetUtcNow() + TimeSpan.FromHours(Math.Max(1, settings.GetInteger(SecuritySettings.JobArmingMaxHours)));
            if (passkeys is not null && PasskeyScheduling.Required(datacenter, settings))
            {
                if (approvedBy is null)
                    await PasskeyScheduling.RearmAsync(passkeys, arming, owner, user, datacenter, flow, until, ct);
                else if (!await PasskeyScheduling.OpenAsync(passkeys, arming, owner, approvedBy.Value, user, [datacenter], PasskeyPlan.ForMaintenance().Gestures,
                             flow, until, ct))
                {
                    mustBeSaved = true;
                    throw ApiException.Locked(Messages.Maintenance_Schedule_ToSave, datacenter.Name);
                }
            }
            // This start alone is open, with the job it creates: the person is never armed. A key's own disarm still stops it.
            else if (inputs.KeyId is null)
                arming.HoldForScheduledJob(flow, user.ArmingId, datacenter);
            else
                arming.HoldForResumedJob(flow, user.ArmingId, datacenter, until);

            starting = true;
            using (arming.EnterJob(flow))
                job = await maintenance.StartAsync(row.DatacenterId, row.Node, request, user, ct, scheduled: true, grants: rights.Grants);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Temporary refusal (backup, another maintenance): new attempt later within the configured window, said on the row.
            if (await DeferAsync(row, ex, ct))
                return false;
            if (ex is TransientRefusalException && _Deferred.ContainsKey(row.Id))
                ex = ApiException.InvalidState(F(Messages.Maintenance_Schedule_GaveUp, (int)settings.GetInteger(MaintenanceSettings.ScheduleRetryMinutes), ex.Message));
            _Deferred.TryRemove(row.Id, out _);
            // A 409 refusal of the start is already audited by the maintenance.
            await RefuseAsync(row, user, datacenter, mustBeSaved ? ex : ScheduledKeyRefusal.Of(ex, inputs?.KeyId), starting && ex is ApiException { StatusCode: StatusCodes.Status409Conflict }, ct);
            return mustBeSaved;
        }

        _Deferred.TryRemove(row.Id, out _);
        // Started: the job takes over. Nothing from here marks it refused or restarts it (at worst, it stays "running").
        try
        {
            // Before the audit, and even if the API is stopping: a started maintenance must not be noted "not started" later.
            await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
            // The row stays, "Done" (the Scheduler shows it like a past VM schedule).
            // The reason for a past postponement no longer applies: the "Done" row does not keep it. It keeps its job: a plan may start the same one.
            var kept = ScheduledMaintenanceRow.WithJob(row.RequestJson, job.Id);
            await db.ScheduledMaintenances.Where(s => s.Id == row.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, ScheduledMaintenanceState.Done).SetProperty(x => x.Message, (string?)null).SetProperty(x => x.RequestJson, kept), CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Maintenance programmée {Id} ({Title}) lancée, mais sa ligne n'a pas été notée faite", row.Id, row.Title);
        }

        try
        {
            await audit.LogAsync(user, AuditActions.MaintenanceSchedule, AuditEntityTypes.Node, row.Node, new AuditContext
            {
                EntityName = row.Node, Datacenter = datacenter,
                Detail = AuditDetail.Of(datacenter.Protection == DatacenterProtection.Production
                    ? nameof(Messages.Maintenance_Schedule_Audit_Started)
                    : nameof(Messages.Maintenance_Schedule_Audit_StartedTest), row.Title, MaintenanceScheduleRules.When(row.RunAt))
            });
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Maintenance programmée {Id} ({Title}) lancée, mais son lancement n'a pas été noté dans l'audit", row.Id, row.Title);
        }

        return false;
    }

    /// <summary>Schedules postponed by a temporary refusal: next attempt (in memory; after an API restart, the passed time applies).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, DateTimeOffset> _Deferred = new();

    /// <summary>Temporary refusal within the attempt window: the row goes back to "upcoming" with the reason, retried at the configured step; false
    /// otherwise.</summary>
    private async Task<bool> DeferAsync(ScheduledMaintenanceRow row, Exception ex, CancellationToken ct)
    {
        var window = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.ScheduleRetryMinutes));
        var every = (int)Math.Max(1, settings.GetInteger(MaintenanceSettings.ScheduleRetryEveryMinutes));
        var now = time.GetUtcNow();
        if (!MaintenanceFrictionRules.RetrySchedule(ex is TransientRefusalException, row.RunAt, now, window))
            return false;

        _Deferred[row.Id] = now + TimeSpan.FromMinutes(every);
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.ScheduledMaintenances.Where(s => s.Id == row.Id && s.State == ScheduledMaintenanceState.Running)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, ScheduledMaintenanceState.Pending)
                .SetProperty(x => x.Message, Truncate(F(Messages.Maintenance_Schedule_Deferred, every, ex.Message))), ct);
        logger.LogInformation("Maintenance programmée {Id} ({Title}) décalée de {Minutes} min : {Reason}", row.Id, row.Title, every, ex.Message);
        return true;
    }

    /// <summary>Refusal (blocking check, right removed, datacenter gone…): nothing is started, the reason stays visible in Tasks.</summary>
    private async Task RefuseAsync(ScheduledMaintenanceRow row, AppUser user, DatacenterRecord? datacenter, Exception ex, bool audited,
        CancellationToken ct)
    {
        var reason = ex is ApiException ? ex.Message : Messages.Maintenance_Schedule_Unexpected;
        logger.LogWarning(ex, "Maintenance programmée {Id} ({Title}) non lancée", row.Id, row.Title);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            await db.ScheduledMaintenances.Where(s => s.Id == row.Id && s.State == ScheduledMaintenanceState.Running)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, ScheduledMaintenanceState.Failed).SetProperty(x => x.Message, Truncate(reason)), ct);
        }
        catch (Exception writeEx) when (!ct.IsCancellationRequested)
        {
            // Row left "running": never restarted, noted as interrupted later (RunDueAsync).
            logger.LogError(writeEx, "Maintenance programmée {Id} : refus non enregistré", row.Id);
        }

        if (!audited)
            await audit.LogAsync(user, AuditActions.MaintenanceSchedule, AuditEntityTypes.Node, row.Node, new AuditContext
            {
                EntityName = row.Node, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(ScheduledKeyRefusal.AuditKey(ex, nameof(Messages.Maintenance_Schedule_Audit_Refused)), row.Title, reason)
            });
    }

    /// <summary>Nothing cleared: it no longer exists (404) or the scheduler is starting it (409).</summary>
    private static async Task<ApiException> GoneOrRunningAsync(WilcoDbContext db, int id, string? datacenterId, CancellationToken ct, string? node = null) =>
        await db.ScheduledMaintenances.AnyAsync(s => s.Id == id && (datacenterId == null || s.DatacenterId == datacenterId)
                                                                && (node == null || s.Node == node)
                                                                && s.State == ScheduledMaintenanceState.Running, ct)
            ? ApiException.Conflict(Messages.Maintenance_Schedule_Running)
            : ApiException.NotFound(Messages.Maintenance_Schedule_NotFound);

    private static string Truncate(string text) => TextRules.Cut(text, 2000);

    private static ScheduledMaintenanceDto ToDto(ScheduledMaintenanceRow row, string datacenterName) => new()
    {
        Id = row.Id, DatacenterId = row.DatacenterId, DatacenterName = datacenterName, Node = row.Node, Title = row.Title, RunAt = row.RunAt,
        CreatedAt = row.CreatedAt, RequestedBy = row.UserEmail, State = row.State, Message = row.Message,
        // Without what was noted for the launch (names of VMs and snapshots): a reader of the node may not see them all.
        Maintenance = (JsonSerializer.Deserialize<MaintenanceRequest>(row.RequestJson, _Json) ?? new MaintenanceRequest()) with { ChosenIdentities = [], SnapshotsSeen = null }
    };
}

/// <summary>Scheduler of the scheduled maintenances: every N seconds (setting), those whose time has come are started.</summary>
internal sealed class MaintenanceScheduler(
    IMaintenanceScheduleService schedules,
    ISettingsService settings,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<MaintenanceScheduler> logger)
    : PeriodicReader(settings, lifetime, time, logger, MaintenanceSettings.ScheduleCheckSeconds, seconds => TimeSpan.FromSeconds(Math.Max(10, seconds)),
        "Maintenances programmées : lecture en échec, nouvel essai dans {Interval}")
{
    protected override Task ReadAsync(CancellationToken stoppingToken) => schedules.RunDueAsync(stoppingToken);
}
