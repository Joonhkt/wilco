using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>An action of the sequence being entered (action scheduler): its kind and its parameters.</summary>
public sealed class ActionStepEdit
{
    public ActionStepKind Kind { get; set; }
    public string? SnapshotName { get; set; }
    public bool IncludeRam { get; set; }
    public string? TargetNode { get; set; }
    public bool Online { get; set; } = true;
    public string? Storage { get; set; }
    public BackupMode? BackupMode { get; set; }
    public bool Reboot { get; set; }
    public string? Governor { get; set; }
    public string? BackupJob { get; set; }
    public bool JobEnabled { get; set; } = true;

    /// <summary>Verify groups of a PBS: the checked groups.</summary>
    public List<PbsGroupRef> Groups { get; set; } = [];

    public ActionStepDto ToDto() => new()
    {
        Kind = Kind,
        SnapshotName = Kind == ActionStepKind.Snapshot ? SnapshotName?.Trim() : null,
        IncludeRam = Kind == ActionStepKind.Snapshot && IncludeRam,
        TargetNode = Kind == ActionStepKind.Migrate ? TargetNode : null,
        Online = Kind != ActionStepKind.Migrate || Online,
        Storage = Kind is ActionStepKind.Backup or ActionStepKind.BackupUncovered or ActionStepKind.MoveDisks or ActionStepKind.PbsVerifyGroups or ActionStepKind.Migrate ? Storage : null,
        BackupMode = Kind is ActionStepKind.Backup or ActionStepKind.BackupUncovered ? BackupMode : null,
        Reboot = Kind == ActionStepKind.PackagesUpdate && Reboot,
        Governor = Kind == ActionStepKind.NodeGovernor ? Governor : null,
        BackupJob = Kind == ActionStepKind.BackupJobSwitch ? BackupJob : null,
        JobEnabled = JobEnabled,
        Groups = Kind == ActionStepKind.PbsVerifyGroups ? [.. Groups] : null
    };

    public static ActionStepEdit From(ActionStepDto dto) => new()
    {
        Kind = dto.Kind,
        SnapshotName = dto.SnapshotName,
        IncludeRam = dto.IncludeRam,
        TargetNode = dto.TargetNode,
        Online = dto.Online,
        Storage = dto.Storage,
        BackupMode = dto.BackupMode,
        Reboot = dto.Reboot,
        Governor = dto.Governor,
        BackupJob = dto.BackupJob,
        JobEnabled = dto.JobEnabled,
        Groups = [.. dto.Groups ?? []]
    };
}

/// <summary>
///     Input of an action schedule ("New schedule" page), pure core: kept in the circuit's memory (draft),
///     becomes the API request and is read back from an existing schedule. Order of the actions: move up / move down.
/// </summary>
public sealed class ActionPlannerForm
{
    public string Name { get; set; } = "";
    public string DatacenterId { get; set; } = "";
    public HashSet<int> VmIds { get; } = [];

    /// <summary>Target type: only one per schedule.</summary>
    public PlanTargetKind TargetKind { get; set; }

    /// <summary>Chosen object: number of the PBS server, or number of the Docker host VM; cluster and datacenter: that of the schedule.</summary>
    public string? TargetId { get; set; }

    /// <summary>Checked nodes (Node type).</summary>
    public HashSet<string> NodeNames { get; } = new(StringComparer.Ordinal);

    /// <summary>Changes the target type: the target and the actions impossible on the new type are removed.</summary>
    public void SetTarget(PlanTargetKind kind)
    {
        if (TargetKind == kind)
            return;
        TargetKind = kind;
        VmIds.Clear();
        NodeNames.Clear();
        TargetId = null;
        Steps.RemoveAll(s => !PlanTargetRules.Allows(kind, s.Kind));
    }
    public List<ActionStepEdit> Steps { get; } = [];
    public ActionRepeat Repeat { get; set; } = ActionRepeat.Once;

    /// <summary>Once: day and time.</summary>
    public DateOnly? Day { get; set; }

    public TimeOnly? RunTime { get; set; }

    /// <summary>Repetition: time.</summary>
    public TimeOnly? Time { get; set; }

    public HashSet<DayOfWeek> Days { get; } = [];
    public int? DayOfMonth { get; set; }
    public bool Active { get; set; } = true;

    /// <summary>The VMs of an address "?vms=101,102" (invalid values and duplicates left out).</summary>
    public static IReadOnlyList<int> ParseVmIds(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : [.. text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : 0)
                .Where(id => id > 0).Distinct()];

    /// <summary>Request to send; the "once" time is that of the given time zone (the browser's or the server's).</summary>
    public ActionScheduleRequest ToRequest(TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        DateTimeOffset? runAt = null;
        if (Repeat == ActionRepeat.Once && Day is { } day && RunTime is { } at)
        {
            var local = day.ToDateTime(at, DateTimeKind.Unspecified);
            runAt = new DateTimeOffset(local, zone.GetUtcOffset(local));
        }

        return new ActionScheduleRequest
        {
            DatacenterId = DatacenterId,
            Name = Name.Trim(),
            TargetKind = TargetKind,
            VmIds = TargetKind == PlanTargetKind.Vm ? [.. VmIds.Order()] : [],
            NodeNames = TargetKind == PlanTargetKind.Node ? [.. NodeNames.Order(StringComparer.Ordinal)] : [],
            TargetId = TargetKind switch
            {
                PlanTargetKind.Vm or PlanTargetKind.Node => null,
                PlanTargetKind.Pbs or PlanTargetKind.Docker => TargetId,
                _ => DatacenterId
            },
            Steps = [.. Steps.Select(s => s.ToDto())],
            When = new ActionScheduleWhen
            {
                Repeat = Repeat,
                RunAt = runAt,
                Time = Repeat == ActionRepeat.Once ? null : Time,
                Days = Repeat == ActionRepeat.Weekly ? [.. OrderedDays(Days)] : [],
                DayOfMonth = Repeat == ActionRepeat.Monthly ? DayOfMonth : null
            },
            Active = Active
        };
    }

    /// <summary>Input from an existing schedule (edit).</summary>
    public static ActionPlannerForm From(ActionScheduleDto dto, TimeZoneInfo zone, DateTimeOffset now)
    {
        var form = new ActionPlannerForm
        {
            Name = dto.Name,
            DatacenterId = dto.DatacenterId,
            Repeat = dto.When.Repeat,
            Time = dto.When.Time,
            DayOfMonth = dto.When.DayOfMonth,
            // Stopped by wilco: whoever saves it with their approval wants it to go on. Its only time is over: it is saved for another one, or to repeat.
            Active = dto.Active || dto.StoppedByWilco || (dto.When is { Repeat: ActionRepeat.Once, RunAt: { } over } && over <= now)
        };
        form.VmIds.UnionWith(dto.VmIds);
        form.TargetKind = dto.TargetKind;
        form.NodeNames.UnionWith(dto.NodeNames);
        form.TargetId = dto.TargetId;
        form.Steps.AddRange(dto.Steps.Select(ActionStepEdit.From));
        form.Days.UnionWith(dto.When.Days);
        if (dto.When.RunAt is { } runAt)
        {
            var local = TimeZoneInfo.ConvertTime(runAt, zone);
            (form.Day, form.RunTime) = (DateOnly.FromDateTime(local.DateTime), TimeOnly.FromDateTime(local.DateTime));
        }

        return form;
    }

    /// <summary>Monday first, Sunday last.</summary>
    public static IEnumerable<DayOfWeek> OrderedDays(IEnumerable<DayOfWeek> days) => days.Distinct().OrderBy(d => ((int)d + 6) % 7);

    /// <summary>"Delete the snapshot" only makes sense after a "Snapshot" in the sequence.</summary>
    public bool CanAdd(ActionStepKind kind) => kind != ActionStepKind.DeleteSnapshot || Steps.Any(s => s.Kind == ActionStepKind.Snapshot);

    /// <summary>Moves the action <paramref name="index" /> by one position (-1: earlier, +1: later); false if it is already at the end.</summary>
    public bool Move(int index, int direction)
    {
        var target = index + direction;
        if (index < 0 || index >= Steps.Count || target < 0 || target >= Steps.Count)
            return false;
        (Steps[index], Steps[target]) = (Steps[target], Steps[index]);
        return true;
    }

    /// <summary>Color (theme token) of a schedule in the agenda: that of its first action.</summary>
    public static string ToneVar(ActionStepKind kind) => kind switch
    {
        ActionStepKind.Snapshot => "var(--info)",
        ActionStepKind.Backup or ActionStepKind.PackagesUpdate => "var(--primary)",
        ActionStepKind.Start => "var(--success)",
        ActionStepKind.Shutdown or ActionStepKind.DeleteSnapshot => "var(--danger)",
        ActionStepKind.Migrate => "var(--channel-violet-text)",
        _ => "var(--primary-dark)"
    };
}
