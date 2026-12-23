namespace Entities.Models;

/// <summary>Outcome of one day of a scheduled backup, cell of the "Runs of the week" grid (Reports › Backups).</summary>
public enum BackupDayState
{
    /// <summary>No run planned that day (or not run yet).</summary>
    None,
    Ok,
    Warning,

    /// <summary>Failure, or planned run not started.</summary>
    Failed,

    /// <summary>Run planned later today ("planned at 21:00").</summary>
    Planned
}

/// <summary>
///     Reports › Backups: VM coverage, runs of the week, volume written, PBS datastores, overdue VMs and largest
///     backups, from the last background reading (never on opening). Templates and VMs of a PBS not counted.
/// </summary>
public sealed record BackupsReportDto
{
    /// <summary>Time of the background reading; null: not read yet since startup.</summary>
    public DateTimeOffset? ReadAt { get; init; }

    /// <summary>"No backup for more than" threshold (setting shared with the report mail), in hours.</summary>
    public int NoBackupHours { get; init; } = 24;

    /// <summary>VMs counted (excluding templates and VMs of a PBS; <see cref="Services.BackupProtectionRules" />).</summary>
    public int Guests { get; init; }

    /// <summary>Protected: at least one successful backup within the last <see cref="NoBackupHours" /> (<see cref="Services.BackupProtectionRules" />).</summary>
    public int Protected { get; init; }

    /// <summary>VMs whose last run failed (same rule).</summary>
    public int Failed { get; init; }

    /// <summary>Covered by a scheduled backup, but without a recent backup (failed run).</summary>
    public int Late { get; init; }

    /// <summary>Without a recent backup and in no scheduled backup.</summary>
    public int Uncovered { get; init; }

    /// <summary>Successful scheduled runs over the last 7 days (PBS syncs and verifications included).</summary>
    public int RunsOk { get; init; }

    /// <summary>Scheduled runs over the last 7 days (successful, warnings, failures, not started).</summary>
    public int RunsTotal { get; init; }

    /// <summary>The 7 days of the grid, oldest first (today last).</summary>
    public IReadOnlyList<DateOnly> Days { get; init; } = [];

    /// <summary>One row per active scheduled backup, one cell per day of <see cref="Days" />.</summary>
    public IReadOnlyList<BackupJobWeekDto> Jobs { get; init; } = [];

    /// <summary>Volume written per day (run logs), oldest first.</summary>
    public IReadOnlyList<BackupVolumeDayDto> Volume { get; init; } = [];

    /// <summary>Volume written over the last 7 days.</summary>
    public long WrittenWeek { get; init; }

    /// <summary>Volume written over the previous 7 days; null if the history does not go back that far.</summary>
    public long? WrittenPreviousWeek { get; init; }

    public IReadOnlyList<BackupDatastoreDto> Datastores { get; init; } = [];

    /// <summary>VMs without a backup for longer than the threshold, oldest first (never backed up at the top).</summary>
    public IReadOnlyList<BackupLateGuestDto> LateGuests { get; init; } = [];

    /// <summary>
    ///     VMs tagged "labo": grey group "Lab, not backed up on purpose", outside the rates ("and N from the Lab, separately"), by name. Their
    ///     owner and the end of their environment are added by the API when the Lab knows them.
    /// </summary>
    public IReadOnlyList<BackupLaboGuestDto> Labo { get; init; } = [];

    /// <summary>Last copy of the largest VMs, largest first.</summary>
    public IReadOnlyList<BackupBiggestDto> Biggest { get; init; } = [];

    /// <summary>
    ///     VMs counted in <see cref="Guests" /> (datacenter, number): the Client filter counts only those of the client;
    ///     null: unknown list (report older than this field).
    /// </summary>
    public IReadOnlyList<BackupGuestKeyDto>? Counted { get; init; }

    /// <summary>Datacenters or PBS servers not read at the last reading (their name).</summary>
    public IReadOnlyList<string> Unreadable { get; init; } = [];

    /// <summary>
    ///     VMs "to check": backed up only by an archive with an uncertain owner (shared storage, note that does not settle it), neither protected
    ///     nor overdue.
    /// </summary>
    public IReadOnlyList<BackupUncertainGuestDto> UncertainOwner { get; init; } = [];
}

/// <summary>
///     Row of the grid: a scheduled backup, its readable name, its VMs and its 7 days; <paramref name="Pbs" />: the "PBS: syncs
///     and verifications" row of a PBS server (<paramref name="DatacenterId" />: the server), last run of each of its jobs.
/// </summary>
public sealed record BackupJobWeekDto(string DatacenterId, string DatacenterName, string JobId, string Name, int Guests, IReadOnlyList<BackupDayCellDto> Cells,
    bool Pbs = false);

/// <summary>Last run of a sync or verification job of a PBS server (PBS only knows the last one).</summary>
/// <summary>A VM counted by the backup report: datacenter and number.</summary>
public sealed record BackupGuestKeyDto(string DatacenterId, int VmId);

public sealed record BackupPbsJobRunDto(string ServerId, string ServerName, string Type, string Id, DateTimeOffset At, bool Failed, bool Warned = false);

/// <summary>Cell of a day: the outcome of the day's worst run, its page and its planned time.</summary>
public sealed record BackupDayCellDto(BackupDayState State, string? Link = null, DateTimeOffset? At = null);

/// <summary>Volume written in a day (server time).</summary>
public sealed record BackupVolumeDayDto(DateOnly Day, long Bytes);

/// <summary>Datastore of a PBS: usage, date when it will be full (estimated by PBS), last verification and last cleanup.</summary>
public sealed record BackupDatastoreDto
{
    public required string ServerId { get; init; }
    public required string ServerName { get; init; }
    public required string Store { get; init; }
    public long Used { get; init; }
    public long Total { get; init; }
    public DateTimeOffset? FullAt { get; init; }
    public DateTimeOffset? LastVerify { get; init; }
    public DateTimeOffset? LastGc { get; init; }

    /// <summary>Protection of the PBS server (arming before the "Check" action of the tile).</summary>
    public DatacenterProtection Protection { get; init; } = DatacenterProtection.Production;
}

/// <summary>VM without a recent backup: its last one (null: never), the scheduled backup that covers it (null: none) and its last failure.</summary>
public sealed record BackupLateGuestDto
{
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public int VmId { get; init; }
    public required string Name { get; init; }

    /// <summary>Pool of the VM (right granted by pool: "Back up now" set according to the VM of the row).</summary>
    public string? Pool { get; init; }

    public DateTimeOffset? LastBackup { get; init; }

    /// <summary>Readable name of the scheduled backup that covers it; null: in none.</summary>
    public string? Job { get; init; }

    /// <summary>Last failed (or not started) run of this backup since the last copy of the VM.</summary>
    public DateTimeOffset? FailedAt { get; init; }
}

/// <summary>Lab VM (grey group of the backups): its last copy (null: never), the owner of its environment and the end of that environment.</summary>
public sealed record BackupLaboGuestDto
{
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public int VmId { get; init; }
    public required string Name { get; init; }
    public DateTimeOffset? LastBackup { get; init; }

    /// <summary>Owner of the Lab environment; null: unknown environment.</summary>
    public string? Owner { get; init; }

    /// <summary>End of the environment (expiry), null if it has none or if it is unknown.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}

/// <summary>Last copy of a VM and its growth over 30 days (fraction; null: no copy old enough).</summary>
public sealed record BackupBiggestDto
{
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public int VmId { get; init; }
    public required string Name { get; init; }
    public long SizeBytes { get; init; }
    public double? Growth { get; init; }

    /// <summary>Date of the reference copy for the growth (30 days at most).</summary>
    public DateTimeOffset? GrowthSince { get; init; }
}

/// <summary>
///     A backup of a VM on a backup storage of the datacenter (PBS included), as listed by Proxmox; <c>Notes</c>: its notes
///     (often the VM name), last known name of a deleted VM.
/// </summary>
public sealed record BackupCopyDto(string DatacenterId, int VmId, DateTimeOffset At, long? Size, string Storage, string? VolId = null, string? Notes = null,
    bool UncertainOwner = false);

/// <summary>VM counted as protected by an archive on a shared storage whose owning datacenter is not proven.</summary>
public sealed record BackupUncertainGuestDto(string DatacenterId, string DatacenterName, int VmId, string Name, DateTimeOffset At);

/// <summary>What the background process reads for Reports › Backups, before rights filtering and calculation (<c>BackupsReportRules</c>).</summary>
public sealed record BackupsReportInput
{
    public DateTimeOffset ReadAt { get; init; }
    public IReadOnlyList<ReportPlaceDto> Datacenters { get; init; } = [];

    /// <summary>VMs of the datacenters read (templates included: excluded during the calculation).</summary>
    public IReadOnlyList<GuestSummary> Guests { get; init; } = [];

    public IReadOnlyList<BackupCopyDto> Copies { get; init; } = [];
    public IReadOnlyList<BackupPlannerJobDto> Jobs { get; init; } = [];

    /// <summary>Backups of a datacenter not readable in full that cover a visible VM: they count in the coverage, never shown (no row in the grid either).</summary>
    public IReadOnlyList<BackupPlannerJobDto> CoverageJobs { get; init; } = [];

    public IReadOnlyList<BackupRunDto> Runs { get; init; } = [];

    /// <summary>Outcome recorded by the run mail (warnings included), by run key (<c>BackupMailRules.Key</c>).</summary>
    public IReadOnlyDictionary<string, ReportRunResult> Results { get; init; } = new Dictionary<string, ReportRunResult>();

    public IReadOnlyList<BackupDatastoreDto> Datastores { get; init; } = [];

    /// <summary>Last run of the syncs and verifications of the PBS servers.</summary>
    public IReadOnlyList<BackupPbsJobRunDto> PbsJobs { get; init; } = [];

    /// <summary>Names of the PBS servers: a VM bearing one of them is the PBS itself, never counted.</summary>
    public IReadOnlyList<string> PbsNames { get; init; } = [];

    /// <summary>Prefixes excluded from the coverage (Settings): a VM whose name starts with one of them is a test VM, never reported.</summary>
    public IReadOnlyList<string> SkippedPrefixes { get; init; } = [];

    /// <summary>Datacenters not read (identifiers): shown only to those who can read them in full.</summary>
    public IReadOnlyList<string> UnreadableDatacenters { get; init; } = [];

    /// <summary>
    ///     Datacenters whose scheduled backups were not read (identifiers; planner in error): their VMs are not
    ///     counted, rather than all being "in no scheduled backup".
    /// </summary>
    public IReadOnlyList<string> UnplannedDatacenters { get; init; } = [];

    /// <summary>PBS servers not read (names): shown only to those who see all PBS servers.</summary>
    public IReadOnlyList<string> UnreadablePbs { get; init; } = [];
}
