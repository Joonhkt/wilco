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
    ScheduleSeals seals,
    ScheduleNotices notices,
    IPasskeyService? passkeys = null,
    LinkedModules.RecordKeepers? keepers = null,
    IPasskeyJobScopeStore? people = null) : IActionPlannerService
{
    private const int MaxAgendaDays = 62;
    private const string MaintenanceLink = AppLinks.ActionPlanner;
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<ActionScheduleDto>> ListAsync(string? datacenterId, CancellationToken ct)
    {
        var names = await NamesAsync(ct);
        var rows = await VisibleRowsAsync(datacenterId, ct);
        var jobIds = rows.Select(r => r.LastJobId).OfType<string>().Distinct().ToList();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var states = await db.Jobs.AsNoTracking().Where(j => jobIds.Contains(j.Id)).ToDictionaryAsync(j => j.Id, j => j.State, ct);
        var planned = rows.Select(r => ToDto(r, names) with { LastJobState = r.LastJobId is { } id && states.TryGetValue(id, out var state) ? state : null }).ToList();
        var scheduled = (await maintenances.ListAsync(ct)).Where(m => datacenterId is null || m.DatacenterId == datacenterId).ToList();
        var passed = await OnlyPassedAsync(db, [.. states.Where(s => s.Value == JobState.Ok).Select(s => s.Key)], ct);
        planned = [.. planned.Select(s => s with { LastJobOnlyPassed = s.LastJobId is { } id && passed.Contains(id) })];
        var resumed = scheduled.Select(m => new ActionScheduleDto
            {
                Id = m.Id, Source = ActionScheduleSource.Maintenance, DatacenterId = m.DatacenterId, DatacenterName = m.DatacenterName, Name = m.Title,
                // A node, and the date of the schedule, never "VM" nor 01/01/0001.
                TargetKind = PlanTargetKind.Node, TargetId = m.Node, CreatedAt = m.CreatedAt,
                When = new ActionScheduleWhen { Repeat = ActionRepeat.Once, RunAt = m.RunAt },
                // Being started: still planned, nobody paused it.
                Active = m.State is ScheduledMaintenanceState.Pending or ScheduledMaintenanceState.Running,
                Author = m.RequestedBy, NextRunAt = m.State == ScheduledMaintenanceState.Done ? null : m.RunAt, LastMessage = m.Message, Link = MaintenanceLink,
                LastJobState = m.LastJobState, LastJobOnlyPassed = m.LastJobOnlyPassed,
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

    /// <summary>Among these successful jobs, those where a person skipped everything (<see cref="JobRules.OnlyPassed(JobDto)" />).</summary>
    internal static async Task<HashSet<string>> OnlyPassedAsync(WilcoDbContext db, IReadOnlyCollection<string> jobIds, CancellationToken ct)
    {
        if (jobIds.Count == 0)
            return [];
        var rows = await db.Jobs.AsNoTracking().Include(j => j.Steps).Where(j => jobIds.Contains(j.Id) && j.Steps.Any(s => s.State == JobState.Skipped)).ToListAsync(ct);
        return rows.Where(r => JobRules.OnlyPassed(JobRows.ToDto(r))).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
    }

    public async Task<ActionScheduleDto> GetAsync(int id, CancellationToken ct)
    {
        var row = await FindVisibleAsync(id, ct);
        var datacenter = await datacenters.GetAsync(row.DatacenterId, ct);
        return ToDto(row, await NamesAsync(ct)) with
        {
            IsToSave = datacenter is not null && (row.IsStoppedByWilco() || await WaitsAsync(row, datacenter, ct) || !await SameProtectionAsync(row, datacenter, ct))
        };
    }

    public async Task<ActionScheduleDto> CreateAsync(ActionScheduleRequest request, AppUser user, AccessInputs? inputs, CancellationToken ct)
    {
        var datacenter = await CheckAsync(request, ct);
        await EnsureSchedulableAsync(request, user, ct);
        var pbs = await PbsOfAsync(request, ct);
        var preuve = await SignAsync(datacenter, pbs, user, request, ct);
        RequireArmed(datacenter, user, preuve is not null);
        var pbsArmed = RequirePbsArmed(pbs, user, preuve is not null);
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
            // Sealed with its number: both writes, or none.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            db.ActionSchedules.Add(row);
            await db.SaveChangesAsync(ct);
            seals.Seal(row, By(preuve));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        await KeepAsync(row.Id, preuve, ct);

        await LogAsync(user, AuditActions.ActionScheduleCreate, row, datacenter, nameof(Messages.ActionPlanner_Audit_Created),
            row.NextRunAt is { } next ? MaintenanceScheduleRules.When(next) : "-");
        return ToDto(row, await NamesAsync(ct)) with { Warnings = await SameMinuteWarningsAsync(row, datacenter, ct) };
    }

    public async Task<ActionScheduleDto> UpdateAsync(int id, ActionScheduleRequest request, AppUser user, AccessInputs? inputs, CancellationToken ct)
    {
        var current = await FindVisibleAsync(id, ct);
        await RequireManageAsync(current, false, ct);
        var datacenter = await CheckAsync(request, ct);
        if (await IsRenamedAsync(current, request, datacenter, ct))
            return await RenameAsync(current, request.Name.Trim(), user, datacenter, ct);
        await EnsureSchedulableAsync(request, user, ct);
        var pbs = await PbsOfAsync(request, ct);
        var preuve = await SignAsync(datacenter, pbs, user, request, ct);
        RequireArmed(datacenter, user, preuve is not null);
        var pbsArmed = RequirePbsArmed(pbs, user, preuve is not null);
        var hostGone = await LostItsHostAsync(current, request, datacenter, ct);
        // Before the new sequence is saved: cut in between, it is left without a signature, never with that of the former one.
        await KeepAsync(id, null, ct);
        var now = time.GetUtcNow();
        ActionScheduleRow row;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            row = await db.ActionSchedules.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw ApiException.NotFound(Messages.ActionPlanner_NotFound);
            // Stopped by wilco then approved: what it says no longer applies, it goes on at its next time, or it is off because the person wants it so.
            if (row.IsStoppedByWilco() && !hostGone)
                row.ForgetRefusal();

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
            row.Active = request.Active && !hostGone;
            row.NextRunAt = row.Active ? Utc(ActionScheduleRules.Next(request.When, now, time.LocalTimeZone)) : null;
            row.UpdatedAt = now;
            row.Protection = datacenter.Protection;
            // Whoever edits becomes its author: their rights (and their arming) apply at the set time.
            row.UserId = user.Id;
            row.UserEmail = user.Email;
            row.UserRolesJson = Serialize(user.Roles);
            row.AccessJson = Serialize(inputs ?? new AccessInputs(user.Id, user.Email, user.Roles, []));
            // Resumed by someone: no longer a schedule stopped by the departure of the former author.
            row.StoppedByDeparture = null;
            seals.Seal(row, By(preuve));
            await db.SaveChangesAsync(ct);
        }

        // Edited: the previous scope (other sequence, other author) no longer applies, forgotten above; the new signature replaces it.
        if (preuve is not null)
            await KeepAsync(id, preuve, ct);
        await LogAsync(user, AuditActions.ActionScheduleUpdate, row, datacenter, nameof(Messages.ActionPlanner_Audit_Updated));
        return ToDto(row, await NamesAsync(ct)) with { Warnings = await SameMinuteWarningsAsync(row, datacenter, ct) };
    }

    /// <summary>
    ///     Stopped because its Docker host is gone, and saved with the same number: nobody, or another machine, holds it. It stays off, with its reason, until
    ///     another host is chosen or a person resumes it on this one.
    /// </summary>
    private async Task<bool> LostItsHostAsync(ActionScheduleRow row, ActionScheduleRequest request, DatacenterRecord datacenter, CancellationToken ct) =>
        row.IsStoppedByWilco() && row.TargetKind == PlanTargetKind.Docker && request.TargetKind == PlanTargetKind.Docker && row.DatacenterId == datacenter.Id
        && row.TargetId == request.TargetId && int.TryParse(row.TargetId, NumberStyles.None, CultureInfo.InvariantCulture, out var host)
        && ((await inventory.GetGuestsAsync(datacenter, ct)).All(g => g.VmId != host)
            || await runner.IsReplacedAsync(datacenter.Id, host, row.TargetsSetAt ?? row.CreatedAt, ct));

    /// <summary>Before anything is signed: nothing here could go through a module that asks for a passkey at each order.</summary>
    private Task EnsureSchedulableAsync(ActionScheduleRequest request, AppUser user, CancellationToken ct) =>
        keepers?.EnsureSchedulableAsync(user, request.DatacenterId, request.TargetKind, request.TargetId, ct) ?? Task.CompletedTask;

    private static ScheduleArmedBy By(PreuvePortee? preuve) => preuve is null ? ScheduleArmedBy.Code : ScheduleArmedBy.Passkey;

    /// <summary>
    ///     The name alone changes, on a schedule that waits for nobody: one stopped by wilco or that waits to be saved again, or whose servers are no longer protected as when it
    ///     was approved, takes the full way, whatever changes.
    /// </summary>
    private async Task<bool> IsRenamedAsync(ActionScheduleRow row, ActionScheduleRequest request, DatacenterRecord datacenter, CancellationToken ct) =>
        !row.IsStoppedByWilco() && row.Name != request.Name.Trim() && row.DatacenterId == datacenter.Id && row.TargetKind == request.TargetKind && row.TargetId == request.TargetId
        && row.Active == request.Active
        && (Deserialize<List<int>>(row.VmIdsJson) ?? []).ToHashSet().SetEquals(request.VmIds)
        && (Deserialize<List<string>>(row.NodeNamesJson) ?? []).SequenceEqual(request.NodeNames.Distinct(StringComparer.Ordinal), StringComparer.Ordinal)
        && Serialize(Deserialize<List<ActionStepDto>>(row.StepsJson) ?? []) == Serialize(request.Steps.ToList())
        && Serialize(Deserialize<ActionScheduleWhen>(row.WhenJson) ?? new ActionScheduleWhen()) == Serialize(Normalize(request.When))
        && !await WaitsAsync(row, datacenter, ct) && await SameProtectionAsync(row, datacenter, ct);

    /// <summary>Its datacenter and its PBS are protected as when it was approved.</summary>
    private async Task<bool> SameProtectionAsync(ActionScheduleRow row, DatacenterRecord datacenter, CancellationToken ct) =>
        row.Protection == datacenter.Protection && row.PbsArmed == (await PbsOfAsync(row, ct) is { Protection: DatacenterProtection.Production });

    /// <summary>Approved while its datacenter or its PBS was a test one: that says nothing of the production it became.</summary>
    private async Task<bool> BecameProductionAsync(ActionScheduleRow row, CancellationToken ct) =>
        (row.Protection == DatacenterProtection.Test && (await inventory.GetDatacenterAsync(row.DatacenterId, ct)).Protection == DatacenterProtection.Production)
        || (!row.PbsArmed && await PbsOfAsync(row, ct) is { Protection: DatacenterProtection.Production });

    /// <summary>On production, made by a person, and not approved as it is: it starts nothing until it is saved again.</summary>
    private async Task<bool> WaitsAsync(ActionScheduleRow row, DatacenterRecord datacenter, CancellationToken ct) =>
        KeyOf(row) is null && seals.Read(row) is null && (datacenter.Protection == DatacenterProtection.Production || await PbsOfAsync(row, ct) is { Protection: DatacenterProtection.Production });

    private static long? KeyOf(ActionScheduleRow row) => Deserialize<AccessInputs>(row.AccessJson)?.KeyId;

    private async Task<DatacenterRecord?> PbsOfAsync(ActionScheduleRow row, CancellationToken ct) =>
        row.TargetKind == PlanTargetKind.Pbs ? await pbsServers.GetAsync(row.TargetId ?? "", ct) : null;

    /// <summary>The name is not part of what was approved: author, rights, time and approval stay as they are.</summary>
    private async Task<ActionScheduleDto> RenameAsync(ActionScheduleRow row, string name, AppUser user, DatacenterRecord datacenter, CancellationToken ct)
    {
        arming.RequireForKey(user, datacenter);
        var now = time.GetUtcNow();
        await using (var db = await contexts.CreateDbContextAsync(ct))
            if (await db.ActionSchedules.Where(s => s.Id == row.Id && s.UpdatedAt == row.UpdatedAt)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, name).SetProperty(x => x.UpdatedAt, now), ct) == 0)
                throw ApiException.Conflict(Messages.ActionPlanner_ChangedMeanwhile);
        await LogAsync(user, AuditActions.ActionScheduleUpdate, row, datacenter, nameof(Messages.ActionPlanner_Audit_Renamed), name);
        row.Name = name;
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

    /// <summary>Passkey signature of the schedule (its datacenter, or its PBS, is a production under passkey), null otherwise.</summary>
    private Task<PreuvePortee?> SignAsync(DatacenterRecord datacenter, DatacenterRecord? pbs, AppUser user, ActionScheduleRequest request, CancellationToken ct) =>
        passkeys is null
            ? Task.FromResult<PreuvePortee?>(null)
            : PasskeyScheduling.SignAsync(passkeys, settings, datacenter, user, request.Passkey, "plan", ct, pbs,
                PasskeyPlan.ForActionPlanRuns(request.Steps.Select(s => s.Kind)).Gestures);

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
    private bool RequirePbsArmed(DatacenterRecord? server, AppUser user, bool signed)
    {
        if (server is null)
            return false;
        RequireArmed(server, user, signed);
        return server.Protection == DatacenterProtection.Production;
    }

    private async Task<DatacenterRecord?> PbsOfAsync(ActionScheduleRequest request, CancellationToken ct) =>
        request.TargetKind != PlanTargetKind.Pbs ? null
            : await pbsServers.GetAsync(request.TargetId ?? "", ct) ?? throw ApiException.Validation(F(Messages.Error_Pbs_NotFound, request.TargetId ?? ""));

    public async Task DeleteAsync(int id, AppUser user, CancellationToken ct)
    {
        var row = await FindVisibleAsync(id, ct);
        await RequireManageAsync(row, false, ct);
        arming.RequireForKey(user, await inventory.GetDatacenterAsync(row.DatacenterId, ct));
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
            arming.RequireForKey(user, await inventory.GetDatacenterAsync(row.DatacenterId, ct));
        // Before any arming is asked for: a time already passed is not resumed.
        var next = active ? Utc(ActionScheduleRules.Next(Deserialize<ActionScheduleWhen>(row.WhenJson) ?? new ActionScheduleWhen(), time.GetUtcNow(), time.LocalTimeZone)) : null;
        if (active && next is null)
            throw ApiException.Validation(Messages.ActionPlanner_Validation_PastDate);
        var otherAuthor = false;
        if (active)
        {
            // An approval that would be refused at the next time (passkey removed) is asked for again now.
            var approved = await BecameProductionAsync(row, ct) || await WillWaitAsync(row, ct) ? null : seals.Read(row);
            // Emptied of its deleted VMs (reused number): nothing to resume until the person has chosen other VMs.
            if (row.TargetKind == PlanTargetKind.Vm && (Deserialize<List<int>>(row.VmIdsJson) ?? []).Count == 0)
                throw ApiException.Validation(Messages.ActionPlanner_Validation_NoVm);
            // Whoever resumes becomes its author: the sequence never restarts under the identity of whoever paused or created it.
            // The arming given at scheduling, PBS included, was that of the former author: it does not pass to another, nor from a key to its person.
            otherAuthor = row.UserId != user.Id || KeyOf(row) != inputs?.KeyId;
            row.PbsArmed &= !otherAuthor;
            row.UserId = user.Id;
            row.UserEmail = user.Email;
            row.UserRolesJson = Serialize(user.Roles);
            row.AccessJson = Serialize(inputs ?? new AccessInputs(user.Id, user.Email, user.Roles, []));
            if (approved is null || otherAuthor)
            {
                await ApproveResumedAsync(row, user, ct);
                approved = ScheduleArmedBy.Code;
            }

            seals.Seal(row, approved.Value);
        }

        // Resumed, or off by hand: in both cases it no longer waits for anybody.
        row.ForgetRefusal();
        // Passkey scope signed by the former author: it does not pass to another (to be signed again by editing). Forgotten before the
        // resumption is saved: in between, the schedule runs with less, never with the signature of somebody else.
        if (otherAuthor)
            await KeepAsync(id, null, ct);
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            // Pausing always works and changes nothing else. Resuming applies to the content just read and judged: edited meanwhile, it
            // would run what the person has not seen, under their rights.
            var written = active
                ? await db.ActionSchedules.Where(s => s.Id == id && s.UpdatedAt == row.UpdatedAt).ExecuteUpdateAsync(s => s.SetProperty(x => x.Active, true)
                    .SetProperty(x => x.NextRunAt, next).SetProperty(x => x.UpdatedAt, time.GetUtcNow()).SetProperty(x => x.StoppedByDeparture, (string?)null)
                    .SetProperty(x => x.Protection, row.Protection).SetProperty(x => x.PbsArmed, row.PbsArmed).SetProperty(x => x.UserId, row.UserId).SetProperty(x => x.UserEmail, row.UserEmail)
                    .SetProperty(x => x.UserRolesJson, row.UserRolesJson).SetProperty(x => x.AccessJson, row.AccessJson).SetProperty(x => x.Arming, row.Arming)
                    .SetProperty(x => x.LastOutcome, row.LastOutcome).SetProperty(x => x.LastMessage, row.LastMessage), ct)
                : await db.ActionSchedules.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Active, false)
                    .SetProperty(x => x.NextRunAt, (DateTimeOffset?)null).SetProperty(x => x.UpdatedAt, time.GetUtcNow())
                    .SetProperty(x => x.LastMessage, x => x.LastOutcome == ActionRunOutcome.Refused ? null : x.LastMessage)
                    .SetProperty(x => x.LastOutcome, x => x.LastOutcome == ActionRunOutcome.Refused ? null : x.LastOutcome)
                    .SetProperty(x => x.StoppedByDeparture, (string?)null), ct);
            if (written == 0)
                throw ApiException.Conflict(Messages.ActionPlanner_ChangedMeanwhile);
        }

        row.Active = active;
        row.NextRunAt = next;
        row.StoppedByDeparture = null;
        await LogAsync(user, active ? AuditActions.ActionScheduleResume : AuditActions.ActionSchedulePause, row, await inventory.GetDatacenterAsync(row.DatacenterId, ct),
            active ? nameof(Messages.ActionPlanner_Audit_Resumed) : nameof(Messages.ActionPlanner_Audit_Paused));
        return ToDto(row, await NamesAsync(ct));
    }

    /// <summary>
    ///     Resumed by somebody else, or without an approval that holds: on production, whoever resumes gives theirs, as when saving. Under passkey there is nothing
    ///     to sign from a switch: refused, to open and save.
    /// </summary>
    private async Task ApproveResumedAsync(ActionScheduleRow row, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(row.DatacenterId, ct);
        // A key resumes as before: its arming, asked for a moment ago on this datacenter as it is today, is judged again at the set time.
        if (user.TokenId is not null)
        {
            row.Protection = datacenter.Protection;
            return;
        }

        var server = await PbsOfAsync(row, ct);
        foreach (var target in new[] { datacenter, server }.OfType<DatacenterRecord>())
        {
            if (PasskeyScheduling.Required(target, settings))
                throw ApiException.Validation(Messages.ActionPlanner_Resume_ToSave);
            RequireArmed(target, user);
        }

        row.Protection = datacenter.Protection;
        row.PbsArmed = server is { Protection: DatacenterProtection.Production };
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
        var waiting = new List<ActionScheduleRow>();
        try
        {
            foreach (var row in due)
            {
                try
                {
                    if (await RunAsync(row, now, maxLate, ct))
                        waiting.Add(row);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    logger.LogError(ex, "Programmation {Id} ({Name}) : passage en échec", row.Id, row.Name);
                }
            }
        }
        finally
        {
            // Already paused: said even if the API stops here.
            foreach (var author in waiting.GroupBy(r => r.UserId, StringComparer.Ordinal))
                await TellWaitingAsync([.. author]);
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
    ///     "once" paused), then the launch (or the refusal) and its outcome. True: paused, it waits to be saved.
    /// </summary>
    private async Task<bool> RunAsync(ActionScheduleRow row, DateTimeOffset now, TimeSpan maxLate, CancellationToken ct)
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
                return false;
        }

        var user = new AppUser(row.UserId, row.UserEmail, Deserialize<List<string>>(row.UserRolesJson) ?? [], null, null) { Automated = true };
        ActionPlanLaunch launch;
        var refusal = now - dueAt > maxLate ? F(Messages.ActionPlanner_Refused_Late, (int)maxLate.TotalMinutes)
            : await RanSinceAsync(row.Id, dueAt, ct) ? Messages.ActionPlanner_Refused_JustRan
            : null;
        if (refusal is not null)
        {
            launch = new ActionPlanLaunch(null, refusal);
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
                    Deserialize<List<string>>(row.NodeNamesJson) ?? [], row.TargetId, row.PbsArmed, row.TargetsSetAt ?? row.CreatedAt)
                {
                    ApprovedBy = seals.Read(row)
                }, ct);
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
            // Refused after a person switched it off: it stays off, not stopped by wilco. The refusal is in its runs.
            await db.ActionSchedules.Where(s => s.Id == row.Id && (outcome != ActionRunOutcome.Refused || s.Active || s.UpdatedAt == row.UpdatedAt)).ExecuteUpdateAsync(s => s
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
            // Not approved as it is: paused until somebody saves it. Saved meanwhile: approved, it stays as it is.
            return launch.MustBeSaved && await db.ActionSchedules.Where(s => s.Id == row.Id && s.UpdatedAt == row.UpdatedAt)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Active, false).SetProperty(x => x.NextRunAt, (DateTimeOffset?)null), ct) != 0;
        }
    }

    /// <summary>
    ///     One line for their author, with the list. Those that would be refused for the same reason at a later time wait from now on: one message, not one
    ///     at each time.
    /// </summary>
    private async Task TellWaitingAsync(List<ActionScheduleRow> waiting)
    {
        var (userId, email) = (waiting[0].UserId, waiting[0].UserEmail);
        try
        {
            await using var db = await contexts.CreateDbContextAsync();
            foreach (var row in await db.ActionSchedules.AsNoTracking().Where(s => s.UserId == userId && s.Active).OrderBy(s => s.NextRunAt).ToListAsync())
                if (await WillWaitAsync(row, CancellationToken.None)
                    && await db.ActionSchedules.Where(s => s.Id == row.Id && s.Active && s.UpdatedAt == row.UpdatedAt).ExecuteUpdateAsync(s => s.SetProperty(x => x.Active, false)
                        .SetProperty(x => x.NextRunAt, (DateTimeOffset?)null).SetProperty(x => x.LastOutcome, ActionRunOutcome.Refused)
                        .SetProperty(x => x.LastMessage, Messages.ActionPlanner_Refused_ToSave)) != 0)
                    waiting.Add(row);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Programmations de {User} : les suivantes n'ont pas été relues", email);
        }

        try
        {
            await notices.WaitingAsync(userId, email, [.. waiting.Select(r => (r.Name, r.DatacenterId))], false, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Programmations de {User} en attente : avis en échec", email);
        }
    }

    /// <summary>Would its next run be refused until somebody saves it (<see cref="ActionPlanRunner" />)? One made by a key keeps the rule of the keys for its arming.</summary>
    private async Task<bool> WillWaitAsync(ActionScheduleRow row, CancellationToken ct)
    {
        if (await datacenters.GetAsync(row.DatacenterId, ct) is not { } datacenter)
            return false;
        if (row.Protection == DatacenterProtection.Test && datacenter.Protection == DatacenterProtection.Production)
            return true;
        if (people is not null && await people.PersonGoneAsync(row.UserId, ct))
            return true;
        if (KeyOf(row) is not null)
            return false;
        var pbs = await PbsOfAsync(row, ct);
        if (datacenter.Protection != DatacenterProtection.Production && pbs?.Protection != DatacenterProtection.Production)
            return false;
        if (seals.Read(row) is not { } approvedBy)
            return true;
        if (!row.PbsArmed && pbs is { Protection: DatacenterProtection.Production })
            return true;
        return passkeys is not null && await PasskeyScheduling.WillRefuseAsync(passkeys, settings, PasskeyScheduling.Owner("plan", row.Id), approvedBy, datacenter, pbs, ct);
    }

    /// <summary>A run of this schedule (started by hand, or the previous one) started or ended after this set time: it already did the work wanted for it.</summary>
    private async Task<bool> RanSinceAsync(int scheduleId, DateTimeOffset dueAt, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.ActionScheduleRuns.AsNoTracking().Where(r => r.ScheduleId == scheduleId && r.JobId != null)
            .AnyAsync(r => r.RanAt >= dueAt || db.Jobs.Any(j => j.Id == r.JobId && j.EndedAt >= dueAt), ct);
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
        foreach (var capability in steps.SelectMany(s => ActionScheduleRules.Functions(s.Kind)).Distinct(StringComparer.Ordinal))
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
        LastJobId = row.LastJobId, StoppedByWilco = row.IsStoppedByWilco()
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
