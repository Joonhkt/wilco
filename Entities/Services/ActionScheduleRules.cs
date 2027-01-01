using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>
///     Action scheduler, pure core: next run (once, day, week, month; short month: its last day), runs within an interval (calendar),
///     validation of a schedule, snapshot name and function required per action.
/// </summary>
public static class ActionScheduleRules
{
    /// <summary>Start of the UPCOMING runs shown in the calendar: never before now (the past comes from the runs actually processed).</summary>
    /// <summary>
    ///     Row of the "Kind" filter for a schedule, based on its target and not its origin: a node maintenance created from the
    ///     scheduler goes under "Maintenances and evacuations".
    /// </summary>
    public static ActionScheduleSource Genre(ActionScheduleSource source, PlanTargetKind target) =>
        source == ActionScheduleSource.Maintenance || target == PlanTargetKind.Node ? ActionScheduleSource.Maintenance : ActionScheduleSource.Planner;

    public static DateTimeOffset FutureFrom(DateTimeOffset from, DateTimeOffset now) => from > now ? from : now;

    /// <summary>Retention limit for runs: those processed before it are deleted (retention in days, at least 1).</summary>
    public static DateTimeOffset RunRetentionLimit(DateTimeOffset now, int days) => now.AddDays(-Math.Max(1, days));

    public const int MaxNameLength = 80;

    /// <summary>Bounded search (a malformed recurrence never loops).</summary>
    private const int MaxSearchDays = 800;

    /// <summary>First run strictly after <paramref name="after" />; null if none (one-off already past, incomplete recurrence).</summary>
    public static DateTimeOffset? Next(ActionScheduleWhen when, DateTimeOffset after, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(when);
        ArgumentNullException.ThrowIfNull(zone);
        if (when.Repeat == ActionRepeat.Once)
            return when.RunAt is { } once && once > after ? once : null;
        if (when.Time is not { } time)
            return null;
        var start = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(after, zone).DateTime);
        for (var i = 0; i <= MaxSearchDays; i++)
        {
            var day = start.AddDays(i);
            if (!Matches(when, day))
                continue;
            var at = At(day, time, zone);
            if (at > after)
                return at;
        }

        return null;
    }

    /// <summary>Next run once this one has started: none for "once" (the schedule pauses itself).</summary>
    public static DateTimeOffset? AfterRun(ActionScheduleWhen when, DateTimeOffset dueAt, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(when);
        return when.Repeat == ActionRepeat.Once ? null : Next(when, dueAt > now ? dueAt : now, zone);
    }

    /// <summary>Do two schedules fall on the same minute within the <paramref name="days" /> days following <paramref name="from" />?</summary>
    public static bool SameMinute(ActionScheduleWhen a, ActionScheduleWhen b, DateTimeOffset from, TimeZoneInfo zone, int days = 62)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var to = from.AddDays(days);
        var minutes = Occurrences(a, from, to, zone).Select(Minute).ToHashSet();
        return minutes.Count > 0 && Occurrences(b, from, to, zone).Any(at => minutes.Contains(Minute(at)));
    }

    private static long Minute(DateTimeOffset at) => at.ToUnixTimeSeconds() / 60;

    /// <summary>Runs in [<paramref name="from" />, <paramref name="to" />[ (calendar), at most <paramref name="max" />.</summary>
    public static IReadOnlyList<DateTimeOffset> Occurrences(ActionScheduleWhen when, DateTimeOffset from, DateTimeOffset to, TimeZoneInfo zone,
        int max = 500)
    {
        var list = new List<DateTimeOffset>();
        var cursor = from.AddTicks(-1);
        while (list.Count < max && Next(when, cursor, zone) is { } next && next < to)
        {
            list.Add(next);
            cursor = next;
        }

        return list;
    }

    /// <summary>First error of a schedule (readable message), or null; limits: catalog settings (10 actions, 200 VMs).</summary>
    /// <summary>"Shut down the node": a single node, as the last action; refusal message, or null.</summary>
    public static string? ShutdownRefusal(ActionScheduleRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var index = request.Steps.Select((step, i) => step.Kind == ActionStepKind.NodeShutdown ? i : -1).FirstOrDefault(i => i >= 0, -1);
        return index >= 0 && (index != request.Steps.Count - 1 || request.TargetKind != PlanTargetKind.Node
                                                             || request.NodeNames.Distinct(StringComparer.Ordinal).Count() != 1)
            ? Messages.ActionPlanner_Validation_ShutdownAlone
            : null;
    }

    public static string? Validate(ActionScheduleRequest request, DateTimeOffset now, int maxSteps = 10, int maxVms = 200)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > MaxNameLength || HiddenCharacters.In(request.Name))
            return Messages.ActionPlanner_Validation_Name;
        if (string.IsNullOrWhiteSpace(request.DatacenterId))
            return Messages.ActionPlanner_Validation_Datacenter;
        if (PlanTargetRules.Validate(request.TargetKind, request.VmIds, request.NodeNames, request.TargetId, request.DatacenterId) is { } target)
            return target;
        if (request.VmIds.Distinct().Count() > maxVms || request.NodeNames.Distinct(StringComparer.Ordinal).Count() > maxVms)
            return Text.F(Messages.ActionPlanner_Validation_TooManyVms, maxVms);
        if (request.Steps.Count == 0)
            return Messages.ActionPlanner_Validation_NoStep;
        if (request.Steps.Count > maxSteps)
            return Text.F(Messages.ActionPlanner_Validation_TooManySteps, maxSteps);
        if (request.Steps.FirstOrDefault(step => !PlanTargetRules.Allows(request.TargetKind, step.Kind)) is { } refused)
            return Text.F(Messages.ActionPlanner_Validation_ActionNotForTarget, Label(refused.Kind));
        // Datacenter: a backup mixed with a datacenter action cannot run (the run is a single object action).
        if (request.TargetKind == PlanTargetKind.Datacenter && request.Steps.Any(step => PlanTargetRules.IsDatacenterGesture(step.Kind))
            && request.Steps.FirstOrDefault(step => step.Kind is ActionStepKind.Backup or ActionStepKind.BackupUncovered) is { } mixed)
            return Text.F(Messages.ActionPlanner_Validation_ActionNotForTarget, Label(mixed.Kind));
        // Shut down the node: its maintenance stays in progress until it is powered back on by hand; a 2nd node or an action after it would fail.
        if (ShutdownRefusal(request) is { } shutdown)
            return shutdown;
        var snapshotTaken = false;
        var dated = DatedSnapshot(request.When, request.Steps);
        foreach (var step in request.Steps)
        {
            var error = step.Kind switch
            {
                // Name dated at run time (recurrence without deletion): the full name, suffix included, must stay valid.
                ActionStepKind.Snapshot => string.IsNullOrWhiteSpace(step.SnapshotName)
                    ? null
                    : ProxmoxValidator.SnapshotName(dated ? step.SnapshotName.Trim() + "-" + DateSuffix(now, TimeZoneInfo.Utc) : step.SnapshotName.Trim()),
                ActionStepKind.DeleteSnapshot when !snapshotTaken => Messages.ActionPlanner_Validation_DeleteWithoutSnapshot,
                ActionStepKind.Migrate => string.IsNullOrWhiteSpace(step.TargetNode)
                    ? Messages.ActionPlanner_Validation_MigrateNode
                    : ProxmoxValidator.NodeName(step.TargetNode) ?? (string.IsNullOrWhiteSpace(step.Storage) ? null : ProxmoxValidator.StorageId(step.Storage)),
                ActionStepKind.BackupJobSwitch => string.IsNullOrWhiteSpace(step.BackupJob) ? Messages.ActionPlanner_Validation_BackupJob : null,
                ActionStepKind.Backup or ActionStepKind.BackupUncovered => string.IsNullOrWhiteSpace(step.Storage)
                    ? Messages.ActionPlanner_Validation_BackupStorage
                    : ProxmoxValidator.StorageId(step.Storage),
                ActionStepKind.NodeGovernor => NodeTuningRules.KnownGovernors.Contains(step.Governor ?? "", StringComparer.Ordinal)
                    ? null
                    : Messages.ActionPlanner_Validation_Governor,
                ActionStepKind.MoveDisks => string.IsNullOrWhiteSpace(step.Storage)
                    ? Messages.ActionPlanner_Validation_DiskStorage
                    : ProxmoxValidator.StorageId(step.Storage),
                ActionStepKind.PbsVerifyGroups => string.IsNullOrWhiteSpace(step.Storage) || step.Groups is not { Count: > 0 }
                    ? Messages.ActionPlanner_Validation_PbsGroups
                    : PbsValidator.Datastore(step.Storage),
                _ => Enum.IsDefined(step.Kind) ? null : Messages.Error_Validation_Data
            };
            if (error is not null)
                return error;
            snapshotTaken |= step.Kind == ActionStepKind.Snapshot;
        }

        return ValidateWhen(request.When, now);
    }

    private static string? ValidateWhen(ActionScheduleWhen when, DateTimeOffset now) => when.Repeat switch
    {
        ActionRepeat.Once => when.RunAt is { } at && at > now ? null : Messages.ActionPlanner_Validation_PastDate,
        _ when when.Time is null => Messages.ActionPlanner_Validation_Time,
        ActionRepeat.Weekly when when.Days.Count == 0 || when.Days.Any(d => !Enum.IsDefined(d)) => Messages.ActionPlanner_Validation_Days,
        ActionRepeat.Monthly when when.DayOfMonth is not (>= 1 and <= 31) => Messages.ActionPlanner_Validation_DayOfMonth,
        ActionRepeat.Daily or ActionRepeat.Weekly or ActionRepeat.Monthly => null,
        _ => Messages.Error_Validation_Data
    };

    /// <summary>
    ///     Name of the snapshot taken by the sequence: the requested one, otherwise "planif_YYYYMMDD_HHMM" at the planned time (server time).
    ///     Dated fixed name (<paramref name="dated" />, see <see cref="DatedSnapshot" />): "name-YYYYMMDD-HHMM", otherwise the 2nd run would
    ///     find the snapshot already there.
    /// </summary>
    public static string SnapshotName(string? requested, DateTimeOffset dueAt, TimeZoneInfo zone, bool dated = false) =>
        string.IsNullOrWhiteSpace(requested)
            ? "planif_" + TimeZoneInfo.ConvertTime(dueAt, zone).ToString("yyyyMMdd_HHmm", CultureInfo.InvariantCulture)
            : dated
                ? requested.Trim() + "-" + DateSuffix(dueAt, zone)
                : requested.Trim();

    /// <summary>Recurring schedule whose sequence does not delete its snapshot: a fixed name is dated on each run.</summary>
    public static bool DatedSnapshot(ActionScheduleWhen when, IEnumerable<ActionStepDto> steps)
    {
        ArgumentNullException.ThrowIfNull(when);
        return when.Repeat != ActionRepeat.Once && !steps.Any(s => s.Kind == ActionStepKind.DeleteSnapshot);
    }

    private static string DateSuffix(DateTimeOffset at, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(at, zone).ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);

    /// <summary>Displayed state: "Done" for a "once" that ran successfully (not "Paused"), "Refused" if the run was refused.</summary>
    public static ActionScheduleState State(ActionScheduleDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item switch
        {
            { LastOutcome: ActionRunOutcome.Refused, Active: false, When.Repeat: ActionRepeat.Once } => ActionScheduleState.Refused,
            // Paused after it was given a later time: that one is still to come.
            { LastOutcome: ActionRunOutcome.Started, Active: false, NextRunAt: null, When.Repeat: ActionRepeat.Once } when !(item.When.RunAt > item.LastRunAt) => ActionScheduleState.Done,
            { Active: false } => ActionScheduleState.Paused,
            _ when item.When.Repeat == ActionRepeat.Once => ActionScheduleState.Scheduled,
            _ => ActionScheduleState.Active
        };
    }

    /// <summary>
    ///     Job of each started maintenance that did not keep it (started by an older version): the first scheduled one of the same node launched in the
    ///     <paramref name="window" /> of its time, each job for one schedule only. Never by its whole title: the job is named in the language of the
    ///     installation, the schedule in that of its author. A schedule without a job found is left out.
    /// </summary>
    public static IReadOnlyDictionary<int, string> MaintenanceJobs(IEnumerable<ScheduledMaintenanceDto> started,
        IEnumerable<(string Id, string DatacenterId, string Title, DateTimeOffset StartedAt)> jobs, TimeSpan window)
    {
        var left = jobs.OrderBy(j => j.StartedAt).ToList();
        var found = new Dictionary<int, string>();
        foreach (var schedule in started.OrderBy(m => m.RunAt))
        {
            var at = left.FindIndex(j => j.DatacenterId == schedule.DatacenterId && JobRules.NamesNode(j.Title, schedule.Node)
                                                                                && j.StartedAt >= schedule.RunAt && j.StartedAt <= schedule.RunAt + window);
            if (at < 0)
                continue;
            found[schedule.Id] = left[at].Id;
            left.RemoveAt(at);
        }

        return found;
    }

    /// <summary>How long after its time a maintenance may start: it may be late, then refused and tried again. All in minutes, but the planned hours.</summary>
    public static TimeSpan MaintenanceWindow(long plannedHours, long maxLate, long retry, long retryEvery) =>
        TimeSpan.FromMinutes((double)Math.Max(60 * plannedHours, maxLate + retry + retryEvery));

    /// <summary>"Pause" / "Resume" only makes sense for a schedule that can still run: not for a "Done" one (date past).</summary>
    public static bool CanToggleActive(ActionScheduleDto item) => State(item) != ActionScheduleState.Done;

    /// <summary>Functions (rights) needed to schedule and run an action, all of them: a rebalancing also asks for the tools, like its own page.</summary>
    public static IReadOnlyList<string> Functions(ActionStepKind kind) =>
        kind == ActionStepKind.ClusterRebalance ? [Capability(kind), Capabilities.Tools] : [Capability(kind)];

    /// <summary>Main function (right) needed on the datacenter to schedule and run an action (all of them: <see cref="Functions" />).</summary>
    public static string Capability(ActionStepKind kind) => kind switch
    {
        ActionStepKind.Snapshot => Capabilities.VmSnapshots,
        ActionStepKind.DeleteSnapshot => Capabilities.VmSnapshotsDelete,
        ActionStepKind.Backup or ActionStepKind.BackupUncovered or ActionStepKind.BackupJobsCleanup or ActionStepKind.BackupJobSwitch => Capabilities.VmBackups,
        ActionStepKind.ReportSend or ActionStepKind.VulnerabilityScan or ActionStepKind.ServicesDetect or ActionStepKind.ConnectionTest
            or ActionStepKind.TokenRights => Capabilities.IntegrationsManage,
        ActionStepKind.Migrate => Capabilities.VmMigrate,
        ActionStepKind.PackagesUpdate or ActionStepKind.Protect or ActionStepKind.Unprotect or ActionStepKind.NicUnplug or ActionStepKind.NicPlug
            or ActionStepKind.EjectCds => Capabilities.VmConfig,
        ActionStepKind.RollbackLast => Capabilities.VmSnapshots,
        ActionStepKind.RollbackLastDelete => Capabilities.VmSnapshotsDelete,
        ActionStepKind.MoveDisks => Capabilities.VmDisks,
        ActionStepKind.HaAdd or ActionStepKind.HaRemove => Capabilities.VmHa,
        ActionStepKind.NodeRefreshPackages => Capabilities.NodesUpdate,
        ActionStepKind.NodeSshScript => Capabilities.IntegrationsManage,
        ActionStepKind.ClusterRebalance => Capabilities.VmMigrate,
        ActionStepKind.ClusterSshScript or ActionStepKind.PbsSshScript => Capabilities.IntegrationsManage,
        ActionStepKind.DockerUpdate => Capabilities.VmConfig,
        _ when PlanTargetRules.IsPbsGesture(kind) => Capabilities.PbsOperate,
        _ when PlanTargetRules.IsNodeGesture(kind) || PlanTargetRules.IsClusterGesture(kind) => Capabilities.NodesMaintenance,
        _ => Capabilities.VmPower
    };

    /// <summary>Does a schedule target this VM? Only when its target is VMs and it lists this one (VM page).</summary>
    public static bool TargetsVm(PlanTargetKind kind, IReadOnlyList<int> vmIds, int vmId) => kind == PlanTargetKind.Vm && vmIds.Contains(vmId);

    /// <summary>
    ///     The VMs of a run progress several at a time ("planificateur.actions.paralleles"), each with its own sequence, a failure stopping only
    ///     its VM: "VM" target, or "Datacenter" without a datacenter action. Nodes, cluster, PBS, Docker: one at a time, stop at the first error.
    /// </summary>
    public static bool RunsVmChains(PlanTargetKind kind, IEnumerable<ActionStepKind> steps) =>
        kind == PlanTargetKind.Vm || (kind == PlanTargetKind.Datacenter && !steps.Any(PlanTargetRules.IsDatacenterGesture));

    /// <summary>Short label of an action.</summary>
    public static string Label(ActionStepKind kind) => kind switch
    {
        ActionStepKind.Snapshot => Messages.ActionPlanner_Step_Snapshot,
        ActionStepKind.PackagesUpdate => Messages.ActionPlanner_Step_PackagesUpdate,
        ActionStepKind.DeleteSnapshot => Messages.ActionPlanner_Step_DeleteSnapshot,
        ActionStepKind.Backup => Messages.ActionPlanner_Step_Backup,
        ActionStepKind.Migrate => Messages.ActionPlanner_Step_Migrate,
        ActionStepKind.Reboot => Messages.ActionPlanner_Step_Reboot,
        ActionStepKind.Start => Messages.ActionPlanner_Step_Start,
        ActionStepKind.ForceStop => Messages.ActionPlanner_Step_ForceStop,
        ActionStepKind.Reset => Messages.ActionPlanner_Step_Reset,
        ActionStepKind.Suspend => Messages.ActionPlanner_Step_Suspend,
        ActionStepKind.Resume => Messages.ActionPlanner_Step_Resume,
        ActionStepKind.Protect => Messages.ActionPlanner_Step_Protect,
        ActionStepKind.Unprotect => Messages.ActionPlanner_Step_Unprotect,
        ActionStepKind.RollbackLast => Messages.ActionPlanner_Step_RollbackLast,
        ActionStepKind.RollbackLastDelete => Messages.ActionPlanner_Step_RollbackLastDelete,
        ActionStepKind.MoveDisks => Messages.ActionPlanner_Step_MoveDisks,
        ActionStepKind.HaAdd => Messages.ActionPlanner_Step_HaAdd,
        ActionStepKind.HaRemove => Messages.ActionPlanner_Step_HaRemove,
        ActionStepKind.NicUnplug => Messages.ActionPlanner_Step_NicUnplug,
        ActionStepKind.NicPlug => Messages.ActionPlanner_Step_NicPlug,
        ActionStepKind.EjectCds => Messages.ActionPlanner_Step_EjectCds,
        ActionStepKind.NodeStart => Messages.ActionPlanner_Step_NodeStart,
        ActionStepKind.NodeShutdown => Messages.ActionPlanner_Step_NodeShutdown,
        ActionStepKind.NodeReboot => Messages.ActionPlanner_Step_NodeReboot,
        ActionStepKind.NodeMaintenance => Messages.ActionPlanner_Step_NodeMaintenance,
        ActionStepKind.NodeEvacuate => Messages.ActionPlanner_Step_NodeEvacuate,
        ActionStepKind.NodeReturn => Messages.ActionPlanner_Step_NodeReturn,
        ActionStepKind.NodeUpdate => Messages.ActionPlanner_Step_NodeUpdate,
        ActionStepKind.NodeRefreshPackages => Messages.ActionPlanner_Step_NodeRefreshPackages,
        ActionStepKind.NodeSshScript => Messages.ActionPlanner_Step_NodeSshScript,
        ActionStepKind.NodeGovernor => Messages.ActionPlanner_Step_NodeGovernor,
        ActionStepKind.NodeHostBackup => Messages.ActionPlanner_Step_NodeHostBackup,
        ActionStepKind.ClusterReboot => Messages.ActionPlanner_Step_ClusterReboot,
        ActionStepKind.ClusterShutdown => Messages.ActionPlanner_Step_ClusterShutdown,
        ActionStepKind.ClusterStart => Messages.ActionPlanner_Step_ClusterStart,
        ActionStepKind.ClusterMaintenance => Messages.ActionPlanner_Step_ClusterMaintenance,
        ActionStepKind.ClusterUpdate => Messages.ActionPlanner_Step_ClusterUpdate,
        ActionStepKind.ClusterRebalance => Messages.ActionPlanner_Step_ClusterRebalance,
        ActionStepKind.ClusterSshScript => Messages.ActionPlanner_Step_ClusterSshScript,
        ActionStepKind.ClusterCertificates => Messages.ActionPlanner_Step_ClusterCertificates,
        ActionStepKind.CephCleanAlerts => Messages.ActionPlanner_Step_CephCleanAlerts,
        ActionStepKind.CephPastEvents => Messages.ActionPlanner_Step_CephPastEvents,
        ActionStepKind.PbsVerify => Messages.ActionPlanner_Step_PbsVerify,
        ActionStepKind.PbsPrune => Messages.ActionPlanner_Step_PbsPrune,
        ActionStepKind.PbsGarbageCollect => Messages.ActionPlanner_Step_PbsGarbageCollect,
        ActionStepKind.PbsSshScript => Messages.ActionPlanner_Step_PbsSshScript,
        ActionStepKind.PbsReboot => Messages.ActionPlanner_Step_PbsReboot,
        ActionStepKind.PbsShutdown => Messages.ActionPlanner_Step_PbsShutdown,
        ActionStepKind.PbsUpdate => Messages.ActionPlanner_Step_PbsUpdate,
        ActionStepKind.PbsTestConnection => Messages.ActionPlanner_Step_PbsTestConnection,
        ActionStepKind.PbsVerifyGroups => Messages.ActionPlanner_Step_PbsVerifyGroups,
        ActionStepKind.DockerStart => Messages.ActionPlanner_Step_DockerStart,
        ActionStepKind.DockerStop => Messages.ActionPlanner_Step_DockerStop,
        ActionStepKind.DockerRestart => Messages.ActionPlanner_Step_DockerRestart,
        ActionStepKind.DockerUpdate => Messages.ActionPlanner_Step_DockerUpdate,
        ActionStepKind.NodeCertificate => Messages.ActionPlanner_Step_NodeCertificate,
        ActionStepKind.NodeFirmware => Messages.ActionPlanner_Step_NodeFirmware,
        ActionStepKind.CephAlign => Messages.ActionPlanner_Step_CephAlign,
        ActionStepKind.BackupUncovered => Messages.ActionPlanner_Step_BackupUncovered,
        ActionStepKind.BackupJobsCleanup => Messages.ActionPlanner_Step_BackupJobsCleanup,
        ActionStepKind.BackupJobSwitch => Messages.ActionPlanner_Step_BackupJobSwitch,
        ActionStepKind.ReportSend => Messages.ActionPlanner_Step_ReportSend,
        ActionStepKind.VulnerabilityScan => Messages.ActionPlanner_Step_VulnerabilityScan,
        ActionStepKind.ServicesDetect => Messages.ActionPlanner_Step_ServicesDetect,
        ActionStepKind.ConnectionTest => Messages.ActionPlanner_Step_ConnectionTest,
        ActionStepKind.TokenRights => Messages.ActionPlanner_Step_TokenRights,
        ActionStepKind.DockerForceRestart => Messages.ActionPlanner_Step_DockerForceRestart,
        ActionStepKind.DockerKill => Messages.ActionPlanner_Step_DockerKill,
        _ => Messages.ActionPlanner_Step_Shutdown
    };

    private static bool Matches(ActionScheduleWhen when, DateOnly day) => when.Repeat switch
    {
        ActionRepeat.Daily => true,
        ActionRepeat.Weekly => when.Days.Contains(day.DayOfWeek),
        ActionRepeat.Monthly => when.DayOfMonth is { } wanted && day.Day == Math.Min(wanted, DateTime.DaysInMonth(day.Year, day.Month)),
        _ => false
    };

    /// <summary>Server local time; a time skipped by the switch to daylight saving time: one hour later.</summary>
    internal static DateTimeOffset At(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(time, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
            local = local.AddHours(1);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    /// <summary>
    ///     State of a calendar run based on its job: upcoming, refused, failed, with a warning (job finished as "Partial failures" or
    ///     "With warnings", never presented as a failure), successful or in progress.
    /// </summary>
    public static ActionPassageState PassageState(ActionAgendaItemDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item switch
        {
            { Outcome: null } => ActionPassageState.Planned,
            { Outcome: ActionRunOutcome.Refused } => ActionPassageState.Refused,
            { JobState: JobState.Error } => ActionPassageState.Failed,
            { JobState: JobState.Warning } => ActionPassageState.Warning,
            { JobState: JobState.Ok } => ActionPassageState.Succeeded,
            { JobState: JobState.Cancelled or JobState.Interrupted or JobState.Skipped } => ActionPassageState.Interrupted,
            { JobState: JobState.Waiting } => ActionPassageState.Waiting,
            // Its job is no longer kept: started, its outcome is not known anymore, but it is not running.
            { JobState: null } => ActionPassageState.Started,
            _ => ActionPassageState.Running
        };
    }
}

/// <summary>State of a run in the scheduler calendar (VM page › Tasks, scheduler page).</summary>
public enum ActionPassageState
{
    Planned,
    Refused,
    Failed,
    Warning,
    Succeeded,
    Running,

    /// <summary>Stopped on request, or by a restart of wilco: what followed was not started.</summary>
    Interrupted,

    /// <summary>Waits for a person.</summary>
    Waiting,

    /// <summary>Old run whose job is no longer kept: started, outcome unknown.</summary>
    Started
}
