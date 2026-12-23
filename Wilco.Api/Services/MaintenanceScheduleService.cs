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
    ILogger<MaintenanceScheduleService> logger,
    IPasskeyService? passkeys = null) : IMaintenanceScheduleService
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

        var row = new ScheduledMaintenanceRow
        {
            DatacenterId = datacenter.Id, Node = node, Title = title, RequestJson = JsonSerializer.Serialize(request.Maintenance, _Json),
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

    public async Task<IReadOnlyList<ScheduledMaintenanceDto>> ListAsync(CancellationToken ct)
    {
        List<ScheduledMaintenanceRow> rows;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            rows = await db.ScheduledMaintenances.AsNoTracking().OrderBy(s => s.RunAt).ToListAsync(ct);
        var scope = access.Scope(Capabilities.Infrastructure);
        var names = (await datacenters.GetAllAsync(ct)).ToDictionary(d => d.Id, d => d.Name, StringComparer.Ordinal);
        // Member node: the schedules of its nodes too.
        return [.. rows.Where(r => scope.CoversDatacenter(r.DatacenterId) || scope.CoversNode(r.DatacenterId, r.Node))
            .Select(r => ToDto(r, names.GetValueOrDefault(r.DatacenterId, r.DatacenterId)))];
    }

    public async Task CancelAsync(int id, AppUser user, CancellationToken ct)
    {
        ScheduledMaintenanceRow row;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            row = await db.ScheduledMaintenances.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct)
                  ?? throw ApiException.NotFound(Messages.Maintenance_Schedule_NotFound);
            // Member node: those of its nodes; the other one is told like an unknown row (never "it exists, not yours").
            if (!access.Allows(Capabilities.NodesMaintenance, ScopeType.Datacenter, row.DatacenterId, row.DatacenterId)
                && !access.Scope(Capabilities.NodesMaintenance).CoversNode(row.DatacenterId, row.Node))
                throw ApiException.NotFound(Messages.Maintenance_Schedule_NotFound);
            // Cleared only if the scheduler has not reserved it in the meantime (it is starting: 409).
            if (await db.ScheduledMaintenances.Where(s => s.Id == id && s.State != ScheduledMaintenanceState.Running).ExecuteDeleteAsync(ct) == 0)
                throw await GoneOrRunningAsync(db, id, null, ct);
        }

        var datacenter = await inventory.GetDatacenterAsync(row.DatacenterId, ct);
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
        foreach (var row in due.Where(r => !_Deferred.TryGetValue(r.Id, out var next) || next <= now))
            await RunAsync(row, maxLate, ct);
    }

    /// <summary>
    ///     A schedule at its set time: reserved ("running"), time not too far past, the person's rights recomputed, datacenter
    ///     armed in their name at the last moment (the arming given when scheduling), then the same start as a click on "Start"; the row
    ///     becomes "Done" (the job takes over) or keeps the reason for the refusal.
    /// </summary>
    private async Task RunAsync(ScheduledMaintenanceRow row, TimeSpan maxLate, CancellationToken ct)
    {
        // Reservation: only once, and nothing if it has just been cancelled or modified.
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            if (await db.ScheduledMaintenances.Where(s => s.Id == row.Id && s.State == ScheduledMaintenanceState.Pending)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, ScheduledMaintenanceState.Running), ct) != 1)
                return;
        }

        var user = new AppUser(row.UserId, row.UserEmail, JsonSerializer.Deserialize<List<string>>(row.UserRolesJson, _Json) ?? [], null, null) { Automated = true };
        DatacenterRecord? datacenter = null;
        var armedHere = false;
        var starting = false;
        AccessInputs? inputs = null;
        try
        {
            // Postponed by a temporary refusal: its time is passed because of its own attempts, not because of a stopped API.
            if (time.GetUtcNow() - row.RunAt > maxLate && !_Deferred.ContainsKey(row.Id))
                throw ApiException.InvalidState(F(Messages.Maintenance_Schedule_Late, (int)maxLate.TotalMinutes));
            datacenter = await inventory.GetDatacenterAsync(row.DatacenterId, ct);
            if (row.Protection == DatacenterProtection.Test && datacenter.Protection == DatacenterProtection.Production)
                throw ApiException.Locked(F(Messages.Maintenance_Schedule_BecameProduction, datacenter.Name), datacenter.Name);
            inputs = JsonSerializer.Deserialize<AccessInputs>(row.AccessJson, _Json) ?? new AccessInputs(row.UserId, row.UserEmail, [], []);
            var rights = await resolver.ResolveScheduledAsync(inputs, ct);
            // The whole datacenter, or this node member of one of its groups (its rights, and its limit, pass to the start).
            if (NodeMemberRules.Decide(AccessScope.Of(rights.Grants, Capabilities.NodesMaintenance), AccessScope.Of(rights.Grants, Capabilities.Infrastructure),
                    row.DatacenterId, row.Node) != NodeAccessVerdict.Allowed)
                throw ApiException.Forbidden(F(Messages.Maintenance_Schedule_RightsWithdrawn, row.UserEmail));
            // Roles re-read at the set time: a role removed since scheduling no longer counts for the start.
            user = user with { Roles = inputs.RolesWith(rights.Roles, rights.Blocked) };

            var request = JsonSerializer.Deserialize<MaintenanceRequest>(row.RequestJson, _Json) ?? new MaintenanceRequest();
            // Production under passkey: the scope signed when scheduling arms this single start (own flow), re-checked and counted by the
            // connector; clear refusal otherwise, nothing is written.
            string? flow = null;
            if (passkeys is not null && PasskeyScheduling.Required(datacenter, settings))
            {
                flow = "maintenance-run:" + row.Id.ToString(CultureInfo.InvariantCulture);
                await PasskeyScheduling.RearmAsync(passkeys, arming, PasskeyScheduling.Owner("maintenance", row.Id), user, datacenter, flow,
                    time.GetUtcNow() + TimeSpan.FromHours(Math.Max(1, settings.GetInteger(SecuritySettings.JobArmingMaxHours))), ct);
            }
            // Armed at the last moment; disarmed if the start is refused, unless the person was already armed.
            else if (!arming.IsArmed(user.ArmingId, datacenter))
            {
                arming.Arm(user.ArmingId, datacenter);
                armedHere = true;
            }

            starting = true;
            JobDto job;
            using (flow is null ? null : arming.EnterJob(flow))
                job = await maintenance.StartAsync(row.DatacenterId, row.Node, request, user, ct, scheduled: true, grants: rights.Grants);
            // Arming for the job alone: kept for its writes, the personal arming given here is removed right away (the person,
            // absent, does not stay armed on production for its whole duration).
            if (armedHere)
            {
                arming.HoldForJob(job.Id, user.ArmingId, datacenter);
                arming.DropPersonal(user.ArmingId, datacenter);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Only the personal arming set here is removed: Disarm would also remove the armings of the person's running jobs.
            if (armedHere && datacenter is not null)
                arming.DropPersonal(user.ArmingId, datacenter);
            // Temporary refusal (backup, another maintenance): new attempt later within the configured window, said on the row.
            if (await DeferAsync(row, ex, ct))
                return;
            if (ex is TransientRefusalException && _Deferred.ContainsKey(row.Id))
                ex = ApiException.InvalidState(F(Messages.Maintenance_Schedule_GaveUp, (int)settings.GetInteger(MaintenanceSettings.ScheduleRetryMinutes), ex.Message));
            _Deferred.TryRemove(row.Id, out _);
            // A 409 refusal of the start is already audited by the maintenance.
            await RefuseAsync(row, user, datacenter, ScheduledKeyRefusal.Of(ex, inputs?.KeyId), starting && ex is ApiException { StatusCode: StatusCodes.Status409Conflict }, ct);
            return;
        }

        _Deferred.TryRemove(row.Id, out _);
        // Started: the job takes over. Nothing from here marks it refused or restarts it (at worst, it stays "running").
        try
        {
            await audit.LogAsync(user, AuditActions.MaintenanceSchedule, AuditEntityTypes.Node, row.Node, new AuditContext
            {
                EntityName = row.Node, Datacenter = datacenter,
                Detail = AuditDetail.Of(datacenter.Protection == DatacenterProtection.Production
                    ? nameof(Messages.Maintenance_Schedule_Audit_Started)
                    : nameof(Messages.Maintenance_Schedule_Audit_StartedTest), row.Title, MaintenanceScheduleRules.When(row.RunAt))
            });
            await using var db = await contexts.CreateDbContextAsync(ct);
            // The row stays, "Done" (the Scheduler shows it like a past VM schedule).
            // The reason for a past postponement no longer applies: the "Done" row does not keep it.
            await db.ScheduledMaintenances.Where(s => s.Id == row.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, ScheduledMaintenanceState.Done).SetProperty(x => x.Message, (string?)null), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Maintenance programmée {Id} ({Title}) lancée, mais sa ligne n'a pas été notée faite", row.Id, row.Title);
        }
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
        Maintenance = JsonSerializer.Deserialize<MaintenanceRequest>(row.RequestJson, _Json) ?? new MaintenanceRequest()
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
