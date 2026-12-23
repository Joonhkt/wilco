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

using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Services;

/// <summary>
///     Action scheduler: schedules (sequence of actions on VMs of a datacenter, once or repeated), listed with the scheduled
///     maintenances and evacuations included; calendar of runs; launch at the set time by <see cref="ActionPlannerScheduler" />.
/// </summary>
public interface IActionPlannerService
{
    /// <summary>Schedules of the datacenters the person sees (all, or <paramref name="datacenterId" />), with the scheduled ones included.</summary>
    Task<IReadOnlyList<ActionScheduleDto>> ListAsync(string? datacenterId, CancellationToken ct);

    Task<ActionScheduleDto> GetAsync(int id, CancellationToken ct);
    Task<ActionScheduleDto> CreateAsync(ActionScheduleRequest request, AppUser user, AccessInputs? inputs, CancellationToken ct);
    Task<ActionScheduleDto> UpdateAsync(int id, ActionScheduleRequest request, AppUser user, AccessInputs? inputs, CancellationToken ct);
    Task DeleteAsync(int id, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Pauses (<paramref name="active" /> false) or resumes; resuming a past "once": refusal (date to come). Whoever resumes becomes
    ///     its author (their rights apply at the set time), as for Edit.
    /// </summary>
    Task<ActionScheduleDto> SetActiveAsync(int id, bool active, AppUser user, AccessInputs? inputs, CancellationToken ct);

    /// <summary>
    ///     "Run now": the sequence starts right away under the identity and rights of THE PERSON WHO CLICKS (not the author's),
    ///     with its set-time checks (rights read again, datacenter armed by them, target read again), audit and job like a normal run;
    ///     the next execution is not touched. Refusal (not armed, rights, target): clear error, already audited by the launcher.
    /// </summary>
    Task<JobDto> RunNowAsync(int id, AppUser user, AccessInputs? inputs, CancellationToken ct);

    /// <summary>Runs planned in [<paramref name="from" />, <paramref name="to" />[ (62 days at most).</summary>
    Task<IReadOnlyList<ActionAgendaItemDto>> AgendaAsync(DateTimeOffset from, DateTimeOffset to, string? datacenterId, int? vmId, CancellationToken ct);

    /// <summary>Launches those whose time has come (scheduler, and tests).</summary>
    Task RunDueAsync(CancellationToken ct);
}

internal sealed class ActionPlannerService(
    IDbContextFactory<WilcoDbContext> contexts,
    IInventoryService inventory,
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IMaintenanceScheduleService maintenances,
    IActionPlanRunner runner,
    IAccessContext access,
    IArmingService arming,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time,
    ILogger<ActionPlannerService> logger,
    IPasskeyService? passkeys = null) : IActionPlannerService
{
    private const int MaxAgendaDays = 62;
    private const string MaintenanceLink = AppLinks.ActionPlanner;
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<ActionScheduleDto>> ListAsync(string? datacenterId, CancellationToken ct)
    {
        var names = await NamesAsync(ct);
        var rows = await VisibleRowsAsync(datacenterId, ct);
        var planned = rows.Select(r => ToDto(r, names)).ToList();
        var resumed = (await maintenances.ListAsync(ct))
            .Where(m => datacenterId is null || m.DatacenterId == datacenterId)
            .Select(m => new ActionScheduleDto
            {
                Id = m.Id, Source = ActionScheduleSource.Maintenance, DatacenterId = m.DatacenterId, DatacenterName = m.DatacenterName, Name = m.Title,
                // A node, and the date of the schedule, never "VM" nor 01/01/0001.
                TargetKind = PlanTargetKind.Node, TargetId = m.Node, CreatedAt = m.CreatedAt,
                When = new ActionScheduleWhen { Repeat = ActionRepeat.Once, RunAt = m.RunAt }, Active = m.State == ScheduledMaintenanceState.Pending,
                Author = m.RequestedBy, NextRunAt = m.State == ScheduledMaintenanceState.Done ? null : m.RunAt, LastMessage = m.Message, Link = MaintenanceLink,
                // "Done" (launched) or "Refused" like a VM schedule; pending or running: nothing.
                LastOutcome = m.State switch
                {
                    ScheduledMaintenanceState.Done => ActionRunOutcome.Started,
                    ScheduledMaintenanceState.Failed => ActionRunOutcome.Refused,
                    _ => null
                }
            });
        return [.. planned.Concat(resumed).OrderBy(s => s.NextRunAt ?? DateTimeOffset.MaxValue).ThenBy(s => s.Name, StringComparer.CurrentCulture)];
    }

    public async Task<ActionScheduleDto> GetAsync(int id, CancellationToken ct)
    {
        var row = await FindVisibleAsync(id, ct);
        return ToDto(row, await NamesAsync(ct));
    }

    public async Task<ActionScheduleDto> CreateAsync(ActionScheduleRequest request, AppUser user, AccessInputs? inputs, CancellationToken ct)
    {
        var datacenter = await CheckAsync(request, ct);
        var preuve = await SignAsync(datacenter, user, request, ct);
        RequireArmed(datacenter, user, preuve is not null);
        var pbsArmed = await RequirePbsArmedAsync(request, user, ct);
        var now = time.GetUtcNow();
        var row = new ActionScheduleRow
        {
            DatacenterId = datacenter.Id, Name = request.Name.Trim(), VmIdsJson = Serialize(request.VmIds.Distinct().ToList()), TargetsSetAt = now,
            TargetKind = request.TargetKind, NodeNamesJson = Serialize(request.NodeNames.Distinct(StringComparer.Ordinal).ToList()),
            TargetId = request.TargetId, PbsArmed = pbsArmed,
            StepsJson = Serialize(request.Steps), WhenJson = Serialize(Normalize(request.When)), Active = request.Active,
            NextRunAt = request.Active ? Utc(ActionScheduleRules.Next(request.When, now, time.LocalTimeZone)) : null,
            CreatedAt = now, UpdatedAt = now, Protection = datacenter.Protection, UserId = user.Id, UserEmail = user.Email,
            UserRolesJson = Serialize(user.Roles), AccessJson = Serialize(inputs ?? new AccessInputs(user.Id, user.Email, user.Roles, []))
        };
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            db.ActionSchedules.Add(row);
            await db.SaveChangesAsync(ct);
        }

        await KeepAsync(row.Id, preuve, ct);

        await LogAsync(user, AuditActions.ActionScheduleCreate, row, datacenter, nameof(Messages.ActionPlanner_Audit_Created),
            row.NextRunAt is { } next ? MaintenanceScheduleRules.When(next) : "-");
        return ToDto(row, await NamesAsync(ct)) with { Warnings = await SameMinuteWarningsAsync(row, datacenter, ct) };
    }

    public async Task<ActionScheduleDto> UpdateAsync(int id, ActionScheduleRequest request, AppUser user, AccessInputs? inputs, CancellationToken ct)
    {
        await RequireManageAsync(await FindVisibleAsync(id, ct), false, ct);
        var datacenter = await CheckAsync(request, ct);
        var preuve = await SignAsync(datacenter, user, request, ct);
        RequireArmed(datacenter, user, preuve is not null);
        var pbsArmed = await RequirePbsArmedAsync(request, user, ct);
        var now = time.GetUtcNow();
        ActionScheduleRow row;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            row = await db.ActionSchedules.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw ApiException.NotFound(Messages.ActionPlanner_NotFound);
            // Emptied of its deleted VMs (ActionScheduleGuests) then corrected: "Not run: no VM left" no longer applies.
            if (row is { TargetKind: PlanTargetKind.Vm, LastOutcome: ActionRunOutcome.Refused } && (Deserialize<List<int>>(row.VmIdsJson) ?? []).Count == 0)
            {
                row.LastOutcome = null;
                row.LastMessage = null;
            }

            row.DatacenterId = datacenter.Id;
            row.Name = request.Name.Trim();
            row.VmIdsJson = Serialize(request.VmIds.Distinct().ToList());
            // VM and Docker host reviewed by the person (all in the inventory, CheckAsync): today's ones are what they target.
            row.TargetsSetAt = now;
            row.TargetKind = request.TargetKind;
            row.NodeNamesJson = Serialize(request.NodeNames.Distinct(StringComparer.Ordinal).ToList());
            row.TargetId = request.TargetId;
            row.PbsArmed = pbsArmed;
            row.StepsJson = Serialize(request.Steps);
            row.WhenJson = Serialize(Normalize(request.When));
            row.Active = request.Active;
            row.NextRunAt = request.Active ? Utc(ActionScheduleRules.Next(request.When, now, time.LocalTimeZone)) : null;
            row.UpdatedAt = now;
            row.Protection = datacenter.Protection;
            // Whoever edits becomes its author: their rights (and their arming) apply at the set time.
            row.UserId = user.Id;
            row.UserEmail = user.Email;
            row.UserRolesJson = Serialize(user.Roles);
            row.AccessJson = Serialize(inputs ?? new AccessInputs(user.Id, user.Email, user.Roles, []));
            // Resumed by someone: no longer a schedule stopped by the departure of the former author.
            row.StoppedByDeparture = null;
            await db.SaveChangesAsync(ct);
        }

        // Edited: the previous scope (other sequence, other author) no longer applies; the new signature replaces it.
        await KeepAsync(id, preuve, ct);
        await LogAsync(user, AuditActions.ActionScheduleUpdate, row, datacenter, nameof(Messages.ActionPlanner_Audit_Updated));
        return ToDto(row, await NamesAsync(ct)) with { Warnings = await SameMinuteWarningsAsync(row, datacenter, ct) };
    }

    /// <summary>
    ///     Warning (never a refusal): another active schedule of the datacenter targets a same VM at the same minute (two sequences in
    ///     parallel on the VM, e.g. start and force stop). Empty for a paused schedule or one without ticked VMs.
    /// </summary>
    private async Task<IReadOnlyList<string>> SameMinuteWarningsAsync(ActionScheduleRow row, DatacenterRecord datacenter, CancellationToken ct)
    {
        var vms = Deserialize<List<int>>(row.VmIdsJson) ?? [];
        if (!row.Active || row.TargetKind != PlanTargetKind.Vm || vms.Count == 0)
            return [];
        var when = Deserialize<ActionScheduleWhen>(row.WhenJson) ?? new ActionScheduleWhen();
        List<ActionScheduleRow> others;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            others = await db.ActionSchedules.AsNoTracking()
                .Where(s => s.Id != row.Id && s.Active && s.DatacenterId == row.DatacenterId && s.TargetKind == PlanTargetKind.Vm).OrderBy(s => s.Id).ToListAsync(ct);
        var warnings = new List<string>();
        var now = time.GetUtcNow();
        var names = (await inventory.GetGuestsAsync(datacenter, ct)).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Name);
        foreach (var other in others)
        {
            var shared = vms.Intersect(Deserialize<List<int>>(other.VmIdsJson) ?? []).Order().ToList();
            if (shared.Count == 0 || !ActionScheduleRules.SameMinute(when, Deserialize<ActionScheduleWhen>(other.WhenJson) ?? new ActionScheduleWhen(), now, time.LocalTimeZone))
                continue;
            var vm = string.Join(", ", shared.Select(id => names.TryGetValue(id, out var name) ? name : id.ToString(CultureInfo.InvariantCulture)));
            warnings.Add(F(Messages.ActionPlanner_Warning_SameMinute, vm, other.Name));
        }

        return warnings;
    }

    /// <summary>
    ///     Creating or editing a schedule requires the datacenter to be armed,
    ///     like the veto of a write (403 DatacenterLocked, audited by the security middleware); it is checked again at the set time.
    /// </summary>
    private void RequireArmed(DatacenterRecord datacenter, AppUser user, bool signed = false)
    {
        // Production under passkey: the signed scope takes the place of arming (checked again by the connector at each run).
        if (PasskeyScheduling.EnsureAllowed(datacenter, settings, signed))
            return;
        if (!arming.IsArmed(user.ArmingId, datacenter))
            throw ApiException.Locked(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_Locked, datacenter.Name), datacenter.Name);
    }

    /// <summary>Passkey signature of the schedule (production under passkey), null otherwise.</summary>
    private Task<PreuvePortee?> SignAsync(DatacenterRecord datacenter, AppUser user, ActionScheduleRequest request, CancellationToken ct) =>
        passkeys is null ? Task.FromResult<PreuvePortee?>(null) : PasskeyScheduling.SignAsync(passkeys, settings, datacenter, user, request.Passkey, "plan", ct);

    /// <summary>Keeps the proof with the schedule; without proof, a previous scope drops (nothing covers it any more).</summary>
    private async Task KeepAsync(int id, PreuvePortee? preuve, CancellationToken ct)
    {
        if (passkeys is null)
            return;
        var owner = PasskeyScheduling.Owner("plan", id);
        if (preuve is null)
            await passkeys.ForgetJobAsync(owner, ct);
        else
            await passkeys.KeepJobAsync(owner, preuve, ct);
    }

    /// <summary>
    ///     Arm and schedule arms the datacenter and the PBS, the API checks both: a schedule on a PBS server also requires
    ///     that server to be armed (same 403 DatacenterLocked refusal, audited). True only for a production server that is really armed: a
    ///     test server, armed by default, gives no arming for the set time; switched to production, it still has to be armed.
    /// </summary>
    private async Task<bool> RequirePbsArmedAsync(ActionScheduleRequest request, AppUser user, CancellationToken ct)
    {
        if (request.TargetKind != PlanTargetKind.Pbs)
            return false;
        var server = await pbsServers.GetAsync(request.TargetId ?? "", ct)
                     ?? throw ApiException.Validation(F(Messages.Error_Pbs_NotFound, request.TargetId ?? ""));
        RequireArmed(server, user);
        return server.Protection == DatacenterProtection.Production;
    }

    public async Task DeleteAsync(int id, AppUser user, CancellationToken ct)
    {
        var row = await FindVisibleAsync(id, ct);
        await RequireManageAsync(row, false, ct);
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            // Bin: the schedule goes there; restored, it comes back disabled.
            var tracked = await db.ActionSchedules.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw ApiException.NotFound(Messages.ActionPlanner_NotFound);
            var datacenter = await db.Endpoints.Where(e => e.Id == tracked.DatacenterId).Select(e => e.Name).FirstOrDefaultAsync(ct);
            TrashBin.Add(db, TrashKinds.ActionSchedule, tracked.Name, tracked, user, time.GetUtcNow(), tracked.DatacenterId, datacenter);
            db.ActionSchedules.Remove(tracked);
            await db.SaveChangesAsync(ct);
        }

        await KeepAsync(id, null, ct);
        await LogAsync(user, AuditActions.ActionScheduleDelete, row, await inventory.GetDatacenterAsync(row.DatacenterId, ct),
            nameof(Messages.ActionPlanner_Audit_Deleted));
    }

    public async Task<ActionScheduleDto> SetActiveAsync(int id, bool active, AppUser user, AccessInputs? inputs, CancellationToken ct)
    {
        var row = await FindVisibleAsync(id, ct);
        await RequireManageAsync(row, active, ct);
        if (active)
        {
            // Emptied of its deleted VMs (reused number): nothing to resume until the person has chosen other VMs.
            if (row.TargetKind == PlanTargetKind.Vm && (Deserialize<List<int>>(row.VmIdsJson) ?? []).Count == 0)
                throw ApiException.Validation(Messages.ActionPlanner_Validation_NoVm);
            // Whoever resumes becomes its author: the sequence never restarts under the identity of whoever paused or created it.
            // The PBS arming given at scheduling was that of the former author: it does not pass to another.
            row.PbsArmed &= row.UserId == user.Id;
            // Passkey scope signed by the former author: it does not pass to another (to be signed again by editing).
            if (row.UserId != user.Id)
                await KeepAsync(id, null, ct);
            row.UserId = user.Id;
            row.UserEmail = user.Email;
            row.UserRolesJson = Serialize(user.Roles);
            row.AccessJson = Serialize(inputs ?? new AccessInputs(user.Id, user.Email, user.Roles, []));
        }

        var next = active ? Utc(ActionScheduleRules.Next(Deserialize<ActionScheduleWhen>(row.WhenJson) ?? new ActionScheduleWhen(), time.GetUtcNow(), time.LocalTimeZone)) : null;
        if (active && next is null)
            throw ApiException.Validation(Messages.ActionPlanner_Validation_PastDate);
        await using (var db = await contexts.CreateDbContextAsync(ct))
            await db.ActionSchedules.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Active, active)
                .SetProperty(x => x.NextRunAt, next).SetProperty(x => x.UpdatedAt, time.GetUtcNow()).SetProperty(x => x.StoppedByDeparture, (string?)null)
                .SetProperty(x => x.PbsArmed, row.PbsArmed).SetProperty(x => x.UserId, row.UserId).SetProperty(x => x.UserEmail, row.UserEmail)
                .SetProperty(x => x.UserRolesJson, row.UserRolesJson).SetProperty(x => x.AccessJson, row.AccessJson), ct);
        row.Active = active;
        row.NextRunAt = next;
        await LogAsync(user, active ? AuditActions.ActionScheduleResume : AuditActions.ActionSchedulePause, row, await inventory.GetDatacenterAsync(row.DatacenterId, ct),
            active ? nameof(Messages.ActionPlanner_Audit_Resumed) : nameof(Messages.ActionPlanner_Audit_Paused));
        return ToDto(row, await NamesAsync(ct));
    }

    public async Task<IReadOnlyList<ActionAgendaItemDto>> AgendaAsync(DateTimeOffset from, DateTimeOffset to, string? datacenterId, int? vmId, CancellationToken ct)
    {
        // [start, end[ period: an end equal to or before the start is empty, not "too long".
        if (to <= from)
            throw ApiException.Validation(Messages.ActionPlanner_Validation_RangeOrder);
        if (to - from > TimeSpan.FromDays(MaxAgendaDays))
            throw ApiException.Validation(Messages.ActionPlanner_Validation_Range);
        // Npgsql refuses a DateTimeOffset with a non-zero offset on a UTC column: bounds brought back to UTC before any query.
        from = from.ToUniversalTime();
        to = to.ToUniversalTime();
        var names = await NamesAsync(ct);
        var items = new List<ActionAgendaItemDto>();
        var rows = await VisibleRowsAsync(datacenterId, ct);
        // Page of a VM: only the schedules that target it, without the scheduled maintenances.
        if (vmId is { } onlyVm)
            rows = [.. rows.Where(r => ActionScheduleRules.TargetsVm(r.TargetKind, Deserialize<List<int>>(r.VmIdsJson) ?? [], onlyVm))];
        var pastRuns = await PastRunsAsync([.. rows.Select(r => r.Id)], from, to, ct);
        var estimates = await EstimatesAsync([.. rows.Select(r => r.Id)], ct);
        foreach (var row in rows.Where(r => r.Active || pastRuns.ContainsKey(r.Id)))
        {
            var when = Deserialize<ActionScheduleWhen>(row.WhenJson) ?? new ActionScheduleWhen();
            var steps = (Deserialize<List<ActionStepDto>>(row.StepsJson) ?? []).Select(s => s.Kind).ToList();
            var count = (Deserialize<List<int>>(row.VmIdsJson) ?? []).Count;
            // Past: the runs actually processed (launched, succeeded, failed, refused), never those the time computation would assume.
            // Upcoming: the planned times, from the current schedule (a paused schedule has none).
            var past = pastRuns.GetValueOrDefault(row.Id) ?? [];
            items.AddRange(past.Select(run => new ActionAgendaItemDto
            {
                Source = ActionScheduleSource.Planner, ScheduleId = row.Id, Title = row.Name, DatacenterId = row.DatacenterId,
                DatacenterName = names.GetValueOrDefault(row.DatacenterId, row.DatacenterId), At = run.DueAt, VmCount = count, TargetKind = row.TargetKind,
                Steps = steps, Outcome = run.Outcome, Message = run.Message, JobState = run.JobState, EstimatedMinutes = run.Minutes
            }));
            if (!row.Active)
                continue;
            var start = ActionScheduleRules.FutureFrom(from, time.GetUtcNow());
            if (start >= to)
                continue;
            items.AddRange(ActionScheduleRules.Occurrences(when, start, to, time.LocalTimeZone).Select(at => new ActionAgendaItemDto
            {
                Source = ActionScheduleSource.Planner, ScheduleId = row.Id, Title = row.Name, DatacenterId = row.DatacenterId,
                DatacenterName = names.GetValueOrDefault(row.DatacenterId, row.DatacenterId), At = at, VmCount = count, TargetKind = row.TargetKind,
                Steps = steps, EstimatedMinutes = estimates.GetValueOrDefault(row.Id).Mean, LongestMinutes = estimates.GetValueOrDefault(row.Id).Longest
            }));
        }

        var maintenanceMinutes = (int)settings.GetInteger(MaintenanceSettings.ScheduleWindowHours) * 60;
        if (vmId is null)
            items.AddRange((await maintenances.ListAsync(ct))
                .Where(m => m.State == ScheduledMaintenanceState.Pending && m.RunAt >= from && m.RunAt < to && (datacenterId is null || m.DatacenterId == datacenterId))
                .Select(m => new ActionAgendaItemDto
                {
                    Source = ActionScheduleSource.Maintenance, ScheduleId = m.Id, Title = m.Title, DatacenterId = m.DatacenterId,
                    DatacenterName = m.DatacenterName, At = m.RunAt, Link = MaintenanceLink, EstimatedMinutes = maintenanceMinutes
                }));
        return [.. items.OrderBy(i => i.At)];
    }

    private sealed record PastRun(DateTimeOffset DueAt, ActionRunOutcome Outcome, string? Message, JobState? JobState, int? Minutes);

    /// <summary>Last finished runs kept to estimate the duration of a calendar block.</summary>
    private const int EstimateRuns = 10;

    /// <summary>Duration of upcoming blocks: average and longest of the last finished runs of each schedule (duration of their job).</summary>
    private async Task<Dictionary<int, (int? Mean, int? Longest)>> EstimatesAsync(IReadOnlyCollection<int> scheduleIds, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await (from r in db.ActionScheduleRuns.AsNoTracking()
                          where scheduleIds.Contains(r.ScheduleId) && r.JobId != null
                          join j in db.Jobs.AsNoTracking() on r.JobId equals j.Id
                          where j.EndedAt != null
                          orderby r.DueAt descending
                          select new { r.ScheduleId, j.StartedAt, j.EndedAt }).ToListAsync(ct);
        return rows.GroupBy(r => r.ScheduleId).ToDictionary(g => g.Key,
            g => ActionAgendaRules.Estimate(g.Take(EstimateRuns).Select(r => (int)Math.Ceiling((r.EndedAt!.Value - r.StartedAt).TotalMinutes))));
    }

    /// <summary>Actual runs of the period, per schedule; for a launched job, its current state (succeeded, failed, running).</summary>
    private async Task<Dictionary<int, List<PastRun>>> PastRunsAsync(IReadOnlyCollection<int> scheduleIds, DateTimeOffset since, DateTimeOffset until, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await (from r in db.ActionScheduleRuns.AsNoTracking()
                          where scheduleIds.Contains(r.ScheduleId) && r.DueAt >= since && r.DueAt < until
                          join j in db.Jobs.AsNoTracking() on r.JobId equals j.Id into jobs
                          from j in jobs.DefaultIfEmpty()
                          orderby r.DueAt
                          select new { r.ScheduleId, r.DueAt, r.Outcome, r.Message, State = j == null ? (JobState?)null : j.State, Started = j == null ? (DateTimeOffset?)null : j.StartedAt,
                              Ended = j == null ? null : j.EndedAt }).ToListAsync(ct);
        return rows.GroupBy(r => r.ScheduleId).ToDictionary(g => g.Key, g => g.Select(r => new PastRun(r.DueAt, r.Outcome, r.Message, r.State,
            r.Started is { } started && r.Ended is { } ended ? Math.Max(1, (int)Math.Ceiling((ended - started).TotalMinutes)) : null)).ToList());
    }

    /// <summary>Executes the schedule right away, under the identity of the person; the next execution is not changed.</summary>
    public async Task<JobDto> RunNowAsync(int id, AppUser user, AccessInputs? inputs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        var row = await FindVisibleAsync(id, ct);
        await RequireManageAsync(row, true, ct);
        var steps = Deserialize<List<ActionStepDto>>(row.StepsJson) ?? [];
        var vmIds = Deserialize<List<int>>(row.VmIdsJson) ?? [];
        if (row.TargetKind == PlanTargetKind.Vm && vmIds.Count == 0)
            throw ApiException.Validation(Messages.ActionPlanner_Validation_NoVm);
        var now = time.GetUtcNow();
        var when = Deserialize<ActionScheduleWhen>(row.WhenJson) ?? new ActionScheduleWhen();
        var who = user with { Automated = false };
        // The PBS server arming given at scheduling was that of its author: it does not pass to another person.
        var launch = await runner.LaunchAsync(new ActionPlanRun(row.Id, row.Name, row.DatacenterId, vmIds, steps, now, row.Protection, who,
            inputs ?? new AccessInputs(user.Id, user.Email, user.Roles, []), ActionScheduleRules.DatedSnapshot(when, steps), row.TargetKind,
            Deserialize<List<string>>(row.NodeNamesJson) ?? [], row.TargetId, row.PbsArmed && row.UserId == user.Id, row.TargetsSetAt ?? row.CreatedAt), ct);
        var outcome = launch.Job is null ? ActionRunOutcome.Refused : ActionRunOutcome.Started;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            // The actual run goes into the history (past calendar); the next execution remains that of the schedule.
            db.ActionScheduleRuns.Add(new ActionScheduleRunRow
            {
                ScheduleId = row.Id, DueAt = now, RanAt = now, Outcome = outcome,
                Message = launch.Refusal == null ? null : Truncate(launch.Refusal), JobId = launch.Job?.Id
            });
            await db.SaveChangesAsync(ct);
        }

        return launch.Job ?? throw ApiException.Validation(launch.Refusal ?? Messages.ActionPlanner_Refused_Unexpected);
    }

    /// <summary>Deletes runs older than the configured retention.</summary>
    private async Task PurgeRunsAsync(CancellationToken ct)
    {
        var before = ActionScheduleRules.RunRetentionLimit(time.GetUtcNow(), (int)settings.GetInteger(ActionPlannerSettings.RunHistoryDays));
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.ActionScheduleRuns.Where(r => r.RanAt < before).ExecuteDeleteAsync(ct);
    }

    public async Task RunDueAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        List<ActionScheduleRow> due;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            due = await db.ActionSchedules.AsNoTracking().Where(s => s.Active && s.NextRunAt != null && s.NextRunAt <= now)
                .OrderBy(s => s.NextRunAt).ToListAsync(ct);
        var maxLate = TimeSpan.FromMinutes(Math.Clamp(settings.GetInteger(ActionPlannerSettings.MaxLateMinutes), 1, 1440));
        foreach (var row in due)
        {
            try
            {
                await RunAsync(row, now, maxLate, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Programmation {Id} ({Name}) : passage en échec", row.Id, row.Name);
            }
        }

        try
        {
            await PurgeRunsAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Historique des passages : purge en échec");
        }
    }

    /// <summary>
    ///     A run: the next execution is moved forward first (reservation: never launched twice, nor edited since the read,
    ///     "once" paused), then the launch (or the refusal) and its outcome.
    /// </summary>
    private async Task RunAsync(ActionScheduleRow row, DateTimeOffset now, TimeSpan maxLate, CancellationToken ct)
    {
        var dueAt = row.NextRunAt!.Value;
        var when = Deserialize<ActionScheduleWhen>(row.WhenJson) ?? new ActionScheduleWhen();
        var next = Utc(ActionScheduleRules.AfterRun(when, dueAt, now, time.LocalTimeZone));
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            // UpdatedAt: a change made since the read (other sequence, other author) is never launched with the old content.
            if (await db.ActionSchedules.Where(s => s.Id == row.Id && s.Active && s.NextRunAt == dueAt && s.UpdatedAt == row.UpdatedAt)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.NextRunAt, next).SetProperty(x => x.Active, next != null)
                        .SetProperty(x => x.LastRunAt, now), ct) != 1)
                return;
        }

        var user = new AppUser(row.UserId, row.UserEmail, Deserialize<List<string>>(row.UserRolesJson) ?? [], null, null) { Automated = true };
        ActionPlanLaunch launch;
        if (now - dueAt > maxLate)
        {
            launch = new ActionPlanLaunch(null, F(Messages.ActionPlanner_Refused_Late, (int)maxLate.TotalMinutes));
            await audit.LogAsync(user, AuditActions.ActionScheduleRun, AuditEntityTypes.Datacenter, row.DatacenterId, new AuditContext
            {
                EntityName = row.Name, Success = false, Detail = AuditDetail.Of(nameof(Messages.ActionPlanner_Audit_Refused), row.Name, launch.Refusal)
            });
        }
        else
        {
            var inputs = Deserialize<AccessInputs>(row.AccessJson) ?? new AccessInputs(row.UserId, row.UserEmail, [], []);
            var steps = Deserialize<List<ActionStepDto>>(row.StepsJson) ?? [];
            try
            {
                launch = await runner.LaunchAsync(new ActionPlanRun(row.Id, row.Name, row.DatacenterId, Deserialize<List<int>>(row.VmIdsJson) ?? [],
                    steps, dueAt, row.Protection, user, inputs, ActionScheduleRules.DatedSnapshot(when, steps), row.TargetKind,
                    Deserialize<List<string>>(row.NodeNamesJson) ?? [], row.TargetId, row.PbsArmed, row.TargetsSetAt ?? row.CreatedAt), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // API stopped between the reservation and the launch: the run is given back (launched again at startup, or refused "late"),
                // never lost without a trace; a sequence edited in the meantime is not touched.
                await using var undo = await contexts.CreateDbContextAsync(CancellationToken.None);
                await undo.ActionSchedules.Where(s => s.Id == row.Id && s.NextRunAt == next && s.LastRunAt == now)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.NextRunAt, dueAt).SetProperty(x => x.Active, true), CancellationToken.None);
                throw;
            }
        }

        var outcome = launch.Job is null ? ActionRunOutcome.Refused : ActionRunOutcome.Started;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            await db.ActionSchedules.Where(s => s.Id == row.Id).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.LastOutcome, outcome)
                .SetProperty(x => x.LastMessage, launch.Refusal == null ? null : Truncate(launch.Refusal))
                .SetProperty(x => x.LastJobId, launch.Job == null ? null : launch.Job.Id), ct);
            // The actual run: it is from these rows that the calendar shows the past.
            db.ActionScheduleRuns.Add(new ActionScheduleRunRow
            {
                ScheduleId = row.Id, DueAt = dueAt, RanAt = now, Outcome = outcome,
                Message = launch.Refusal == null ? null : Truncate(launch.Refusal), JobId = launch.Job?.Id
            });
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>Validation (pure core), datacenter visible, VMs known, and each action allowed to the person on this datacenter.</summary>
    private async Task<DatacenterRecord> CheckAsync(ActionScheduleRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ActionScheduleRules.Validate(request, time.GetUtcNow(), (int)settings.GetInteger(ActionPlannerSettings.MaxSteps),
                (int)settings.GetInteger(ActionPlannerSettings.MaxVms)) is { } error)
            throw ApiException.Validation(error);
        var read = access.Scope(Capabilities.Infrastructure);
        if (ActionPlannerScope.IsPartial(read, request.DatacenterId))
            return await CheckOnPartAsync(request, read, ct);
        // Refusal of a creation or an edit, neutral (foreign node = made-up one), never "no longer exists".
        if (!read.CoversDatacenter(request.DatacenterId))
            throw ApiException.NotFound(Messages.ActionPlanner_TargetUnknown);
        RequireManage(request.DatacenterId);
        var datacenter = await inventory.GetDatacenterAsync(request.DatacenterId, ct);
        RequireSteps(request.Steps, datacenter.Id, request.TargetKind);
        if (request.VmIds.Count > 0)
        {
            var known = (await inventory.GetGuestsAsync(datacenter, ct)).Select(g => g.VmId).ToHashSet();
            if (request.VmIds.FirstOrDefault(id => !known.Contains(id)) is var missing and > 0)
                throw ApiException.Validation(F(Messages.ActionPlanner_Validation_UnknownVm, missing.ToString(CultureInfo.InvariantCulture)));
        }

        if (request.NodeNames.Count > 0)
        {
            var nodes = (await inventory.GetNodesAsync(datacenter, ct)).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
            if (request.NodeNames.FirstOrDefault(n => !nodes.Contains(n)) is { } unknown)
                throw ApiException.Validation(F(Messages.ActionPlanner_Validation_UnknownNode, unknown));
        }
        return datacenter;
    }

    /// <summary>
    ///     Account limited to pools or VMs of the datacenter: VMs within its scope only. A VM from elsewhere answers like an unknown
    ///     VM; another target, a node or a storage outside its groups, like an unknown node (no oracle); then each action
    ///     allowed on each VM (403 otherwise).
    /// </summary>
    private async Task<DatacenterRecord> CheckOnPartAsync(ActionScheduleRequest request, AccessScope read, CancellationToken ct)
    {
        if (request.TargetKind != PlanTargetKind.Vm || request.NodeNames.Count > 0)
            throw ApiException.NotFound(Messages.ActionPlanner_TargetUnknown);
        var datacenter = await inventory.GetDatacenterAsync(request.DatacenterId, ct);
        var pools = await PoolsAsync(datacenter, ct);
        if (request.VmIds.FirstOrDefault(id => !(pools.TryGetValue(id, out var pool) && read.CoversGuest(datacenter.Id, id, pool))) is var missing and > 0)
            throw ApiException.Validation(F(Messages.ActionPlanner_Validation_UnknownVm, missing.ToString(CultureInfo.InvariantCulture)));
        if (!ActionPlannerScope.TargetsWithin(access.Scope, datacenter.Id, request.Steps))
            throw ApiException.NotFound(Messages.ActionPlanner_TargetUnknown);
        if (ActionPlannerScope.Missing(access.Scope, datacenter.Id, request.VmIds, request.Steps, pools) is { } missingFunction)
            throw await FunctionDeniedAsync(datacenter, missingFunction, ct);
        return datacenter;
    }

    /// <summary>
    ///     Managing a schedule (edit, delete, pause, resume, run): the function on its datacenter, and each action
    ///     (<paramref name="steps" />); limited account: each action on each of its VMs.
    /// </summary>
    private async Task RequireManageAsync(ActionScheduleRow row, bool steps, CancellationToken ct)
    {
        var actions = Deserialize<List<ActionStepDto>>(row.StepsJson) ?? [];
        if (ActionPlannerScope.IsPartial(access.Scope(Capabilities.Infrastructure), row.DatacenterId))
        {
            if (ActionPlannerScope.Missing(access.Scope, row.DatacenterId, Deserialize<List<int>>(row.VmIdsJson) ?? [], actions,
                    await PoolsAsync(row.DatacenterId, ct)) is { } missing)
                throw await FunctionDeniedAsync(await inventory.GetDatacenterAsync(row.DatacenterId, ct), missing, ct);
            return;
        }

        RequireManage(row.DatacenterId);
        if (steps)
            RequireSteps(actions, row.DatacenterId, row.TargetKind);
    }

    /// <summary>
    ///     Refusal of a limited account: the function by its name and the first VM (within its scope) that does not have it, like the other
    ///     rights refusals ("You do not have the … function on VM …"); never the internal identifier of the function.
    /// </summary>
    private async Task<ApiException> FunctionDeniedAsync(DatacenterRecord datacenter, (string Function, int? VmId) missing, CancellationToken ct)
    {
        var where = F(Messages.Roles_Scope_Datacenter, datacenter.Name);
        if (missing.VmId is { } vmId)
        {
            string? name = null;
            try
            {
                name = (await inventory.GetGuestsAsync(datacenter, ct)).FirstOrDefault(g => g.VmId == vmId)?.Name;
            }
            catch (ApiException)
            {
                // Unreadable inventory: the number alone.
            }

            where = F(Messages.Roles_Scope_Guest, name is null ? vmId.ToString(CultureInfo.InvariantCulture) : $"{name} ({vmId})");
        }

        return ApiException.Forbidden(F(Messages.Roles_Error_FunctionDenied, Label(missing.Function), where));
    }

    private static string Label(string function) => FunctionCatalog.Find(function)?.Label ?? function;

    /// <summary>Pool of each VM of the datacenter (inventory); unreadable: no VM (nothing is shown or accepted for a limited account).</summary>
    private async Task<IReadOnlyDictionary<int, string?>> PoolsAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            return (await inventory.GetGuestsAsync(datacenter, ct)).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Pool);
        }
        catch (ApiException)
        {
            return new Dictionary<int, string?>();
        }
    }

    /// <summary>Schedule, edit, pause, resume or delete: the function on THIS datacenter (the role alone is not enough).</summary>
    private void RequireManage(string datacenterId)
    {
        if (!access.Allows(Capabilities.NodesMaintenance, ScopeType.Datacenter, datacenterId, datacenterId))
            throw ApiException.Forbidden(F(Messages.ActionPlanner_Forbidden, Label(Capabilities.NodesMaintenance)));
    }

    /// <summary>
    ///     Each action of the sequence allowed to the person on the datacenter; on a PBS server, on "all", like the PBS API.
    /// </summary>
    private void RequireSteps(IEnumerable<ActionStepDto> steps, string datacenterId, PlanTargetKind target)
    {
        foreach (var capability in steps.Select(s => ActionScheduleRules.Capability(s.Kind)).Distinct(StringComparer.Ordinal))
            if (target == PlanTargetKind.Pbs ? !access.Scope(capability).IsEverything : !access.Allows(capability, ScopeType.Datacenter, datacenterId, datacenterId))
                throw ApiException.Forbidden(F(Messages.ActionPlanner_Forbidden, Label(capability)));
    }

    private async Task<List<ActionScheduleRow>> VisibleRowsAsync(string? datacenterId, CancellationToken ct)
    {
        List<ActionScheduleRow> rows;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            rows = await db.ActionSchedules.AsNoTracking().Where(s => datacenterId == null || s.DatacenterId == datacenterId).ToListAsync(ct);
        var scope = access.Scope(Capabilities.Infrastructure);
        var visible = rows.Where(r => scope.CoversDatacenter(r.DatacenterId)).ToList();
        // Limited account: the schedules of THEIR VMs only, never a node, a cluster or a VM from elsewhere.
        foreach (var part in rows.Where(r => r.TargetKind == PlanTargetKind.Vm && ActionPlannerScope.IsPartial(scope, r.DatacenterId)).GroupBy(r => r.DatacenterId))
        {
            var pools = await PoolsAsync(part.Key, ct);
            visible.AddRange(part.Where(r => SeesOnPart(scope, r, pools)));
        }

        return visible;
    }

    private async Task<IReadOnlyDictionary<int, string?>> PoolsAsync(string datacenterId, CancellationToken ct)
    {
        try
        {
            return await PoolsAsync(await inventory.GetDatacenterAsync(datacenterId, ct), ct);
        }
        catch (ApiException)
        {
            return new Dictionary<int, string?>();
        }
    }

    private static bool SeesOnPart(AccessScope read, ActionScheduleRow row, IReadOnlyDictionary<int, string?> pools) =>
        ActionPlannerScope.Sees(read, row.DatacenterId, row.TargetKind, Deserialize<List<int>>(row.VmIdsJson) ?? [],
            Deserialize<List<ActionStepDto>>(row.StepsJson) ?? [], pools);

    private async Task<ActionScheduleRow> FindVisibleAsync(int id, CancellationToken ct)
    {
        ActionScheduleRow? row;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            row = await db.ActionSchedules.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        var read = access.Scope(Capabilities.Infrastructure);
        // Limited account: a schedule that is not about their VMs answers like a schedule that does not exist.
        return row is not null && (read.CoversDatacenter(row.DatacenterId)
                                   || (row.TargetKind == PlanTargetKind.Vm && ActionPlannerScope.IsPartial(read, row.DatacenterId)
                                                                           && SeesOnPart(read, row, await PoolsAsync(row.DatacenterId, ct))))
            ? row
            : throw ApiException.NotFound(Messages.ActionPlanner_NotFound);
    }

    private async Task<Dictionary<string, string>> NamesAsync(CancellationToken ct) =>
        (await datacenters.GetAllAsync(ct)).ToDictionary(d => d.Id, d => d.Name, StringComparer.Ordinal);

    private Task LogAsync(AppUser user, string action, ActionScheduleRow row, DatacenterRecord datacenter, string detail, params object?[] extra) =>
        audit.LogAsync(user, action, AuditEntityTypes.Datacenter, row.DatacenterId, new AuditContext
        {
            EntityName = row.Name, Datacenter = datacenter, Detail = AuditDetail.Of(detail, [row.Name, .. extra])
        });

    /// <summary>Only the fields useful to the chosen mode are kept.</summary>
    private static ActionScheduleWhen Normalize(ActionScheduleWhen when) => when.Repeat switch
    {
        ActionRepeat.Once => new ActionScheduleWhen { Repeat = ActionRepeat.Once, RunAt = when.RunAt?.ToUniversalTime() },
        ActionRepeat.Weekly => new ActionScheduleWhen { Repeat = when.Repeat, Time = when.Time, Days = [.. when.Days.Distinct().Order()] },
        ActionRepeat.Monthly => new ActionScheduleWhen { Repeat = when.Repeat, Time = when.Time, DayOfMonth = when.DayOfMonth },
        _ => new ActionScheduleWhen { Repeat = when.Repeat, Time = when.Time }
    };

    /// <summary>Npgsql only writes a zero offset into a timestamptz: the local time (Europe/Paris) of the rules is converted to UTC.</summary>
    private static DateTimeOffset? Utc(DateTimeOffset? at) => at?.ToUniversalTime();

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, _Json);
    private static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, _Json);
    private static string Truncate(string text) => TextRules.Cut(text, 2000);

    private static ActionScheduleDto ToDto(ActionScheduleRow row, IReadOnlyDictionary<string, string> names) => new()
    {
        Id = row.Id, Source = ActionScheduleSource.Planner, DatacenterId = row.DatacenterId, DatacenterName = names.GetValueOrDefault(row.DatacenterId, row.DatacenterId),
        Name = row.Name, VmIds = Deserialize<List<int>>(row.VmIdsJson) ?? [], TargetKind = row.TargetKind,
        NodeNames = Deserialize<List<string>>(row.NodeNamesJson) ?? [], TargetId = row.TargetId, Steps = Deserialize<List<ActionStepDto>>(row.StepsJson) ?? [],
        When = Deserialize<ActionScheduleWhen>(row.WhenJson) ?? new ActionScheduleWhen(), Active = row.Active, Author = row.UserEmail,
        CreatedAt = row.CreatedAt, NextRunAt = row.NextRunAt, LastRunAt = row.LastRunAt, LastOutcome = row.LastOutcome, LastMessage = row.LastMessage,
        LastJobId = row.LastJobId
    };
}

/// <summary>Action scheduler: every N seconds (setting), the schedules whose time has come are launched.</summary>
internal sealed class ActionPlannerScheduler(
    IActionPlannerService planner,
    ISettingsService settings,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<ActionPlannerScheduler> logger)
    : PeriodicReader(settings, lifetime, time, logger, ActionPlannerSettings.CheckSeconds, seconds => TimeSpan.FromSeconds(Math.Max(10, seconds)),
        "Planificateur d'actions : lecture en échec, nouvel essai dans {Interval}")
{
    protected override Task ReadAsync(CancellationToken stoppingToken) => planner.RunDueAsync(stoppingToken);
}
