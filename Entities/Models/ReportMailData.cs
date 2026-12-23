namespace Entities.Models;

/// <summary>History point: average and peak over the step (CPU: fraction from 0 to 1; RAM and storage: bytes).</summary>
public sealed record ReportSample(long Time, double Avg, double Max);

/// <summary>History of a node or VM over a period: CPU, used RAM, total RAM.</summary>
public sealed record ReportUsage
{
    public IReadOnlyList<ReportSample> Cpu { get; init; } = [];
    public IReadOnlyList<ReportSample> Mem { get; init; } = [];
    public double MemTotal { get; init; }

    /// <summary>Disk reads and writes (bytes per second), VMs only.</summary>
    public IReadOnlyList<ReportSample> Disk { get; init; } = [];
}

public sealed record ReportNodeData
{
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public required string Name { get; init; }
    public bool Online { get; init; }
    public long UptimeSeconds { get; init; }
    public IReadOnlyDictionary<ReportPeriod, ReportUsage> Usage { get; init; } = new Dictionary<ReportPeriod, ReportUsage>();
}

public sealed record ReportGuestData
{
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public int VmId { get; init; }
    public required string Name { get; init; }
    public IReadOnlyDictionary<ReportPeriod, ReportUsage> Usage { get; init; } = new Dictionary<ReportPeriod, ReportUsage>();
}

/// <summary>Kind of a storage in the report.</summary>
public enum ReportStorageKind
{
    Proxmox,
    Ceph,
    Pbs
}

/// <summary>Storage of a datacenter (once if shared) or datastore of a PBS: current usage and history.</summary>
public sealed record ReportStorageData
{
    /// <summary>Datacenter or PBS server.</summary>
    public required string PlaceId { get; init; }
    public required string PlaceName { get; init; }
    public required string Name { get; init; }
    public ReportStorageKind Kind { get; init; }
    public double Used { get; init; }
    public double Total { get; init; }
    /// <summary>Date full as estimated by the server (PBS datastore), null otherwise.</summary>
    public DateTimeOffset? FullAt { get; init; }

    public string? Link { get; init; }

    /// <summary>Usage in bytes (Avg = Max), per period.</summary>
    public IReadOnlyDictionary<ReportPeriod, IReadOnlyList<ReportSample>> History { get; init; } =
        new Dictionary<ReportPeriod, IReadOnlyList<ReportSample>>();
}

/// <summary>Outcome of a scheduled backup run.</summary>
public enum ReportRunResult
{
    Ok,
    Warning,
    Failed,
    Missed
}

/// <summary>Backup run of the period (collected by the run mail).</summary>
public sealed record ReportRunData(string DatacenterId, string DatacenterName, string Job, DateTimeOffset ScheduledAt, ReportRunResult Result, string? Link);

/// <summary>VM without a recent backup: last backup (null: none); <c>Covered</c>: an active scheduled backup covers it.</summary>
public sealed record ReportNoBackupData(string DatacenterId, string DatacenterName, int VmId, string Name, DateTimeOffset? LastBackup, bool Covered = true);

/// <summary>Pending packages of a PBS server.</summary>
public sealed record ReportPbsUpdatesData(string ServerId, string Name, int Packages);

/// <summary>Health item, with the event of Parameters › Notifications that carries it (null: none).</summary>
/// <summary>Health item of the report; <paramref name="Finding" />: the item itself, title translated into each recipient's language.</summary>
public sealed record ReportFindingData(HealthSeverity Severity, string Title, string? DatacenterName, string? Link, string? Check, string? EventId,
    HealthFindingDto? Finding = null)
{
    /// <summary>Title in the current language (that of the mail being written).</summary>
    public string LocalTitle => Finding is { } f ? Services.HealthTexts.InLanguage(f, Services.HealthTexts.Current).Title : Title;
}

/// <summary>Ready lab environment and its expiry date.</summary>
public sealed record ReportLaboData(string Name, string Owner, DateTimeOffset ExpiresAt, string Link, string? DatacenterId = null);

/// <summary>A capacity axis of a datacenter (Load report, month in MAX): p95 in %, shortage, months before full (null: unknown trend).</summary>
public sealed record ReportCapacityAxis(LoadAxis Axis, double? P95Percent, bool Short, double? MonthsToFull);

/// <summary>Capacity of a datacenter: CPU, RAM and storage.</summary>
public sealed record ReportCapacityData(string DatacenterId, IReadOnlyList<ReportCapacityAxis> Axes);

/// <summary>Figures of the report mail, read in the background (never when a page opens) from the datacenters and PBS servers.</summary>
public sealed record ReportDataDto
{
    public DateTimeOffset ReadAt { get; init; }

    /// <summary>Datacenters read (id, name); an unreadable datacenter stays in it, without its figures.</summary>
    public IReadOnlyList<ReportPlaceDto> Datacenters { get; init; } = [];

    public IReadOnlyList<ReportPlaceDto> PbsServers { get; init; } = [];
    public IReadOnlyList<ReportNodeData> Nodes { get; init; } = [];
    public IReadOnlyList<ReportGuestData> Guests { get; init; } = [];

    /// <summary>VMs and containers (excluding templates), per datacenter.</summary>
    public IReadOnlyDictionary<string, int> GuestCounts { get; init; } = new Dictionary<string, int>();

    public IReadOnlyList<ReportStorageData> Storages { get; init; } = [];
    public IReadOnlyList<ReportRunData> Runs { get; init; } = [];
    public IReadOnlyList<ReportNoBackupData> NoBackup { get; init; } = [];

    /// <summary>Backup figures from Reports › Backups (same rule everywhere); null: not read yet, the runs are used.</summary>
    public Services.BackupProtection? Protection { get; init; }
    public IReadOnlyList<ReportFindingData> Findings { get; init; } = [];
    public IReadOnlyList<ReportLaboData> Labo { get; init; } = [];

    /// <summary>Capacity per datacenter, read only if the mail has the "Capacity" object (empty otherwise).</summary>
    public IReadOnlyList<ReportCapacityData> Capacity { get; init; } = [];

    /// <summary>A datacenter did not give its capacity (error or nothing to read): to read again before the next mail.</summary>
    public bool CapacityIncomplete { get; init; }

    /// <summary>Journal operations over the period (week) and people who performed them.</summary>
    public int Operations { get; init; }

    public int Operators { get; init; }

    /// <summary>Journal operations per period (day, week, month).</summary>
    public IReadOnlyDictionary<ReportPeriod, int> OperationsByPeriod { get; init; } = new Dictionary<ReportPeriod, int>();

    /// <summary>Pending packages (all nodes) and nodes to reboot for a new kernel.</summary>
    public int Packages { get; init; }

    public IReadOnlyList<string> RebootNodes { get; init; } = [];

    /// <summary>Pending packages and nodes to reboot, per datacenter (filter of the mail's datacenters).</summary>
    public IReadOnlyDictionary<string, int> PackagesByDatacenter { get; init; } = new Dictionary<string, int>();

    public IReadOnlyDictionary<string, IReadOnlyList<string>> RebootByDatacenter { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>Pending packages of each PBS server.</summary>
    public IReadOnlyList<ReportPbsUpdatesData> PbsUpdates { get; init; } = [];

    /// <summary>Per datacenter, an active scheduled backup to which the VMs covered by none can be added (AI recommendation).</summary>
    public IReadOnlyDictionary<string, string> BackupJobs { get; init; } = new Dictionary<string, string>();

    /// <summary>Recommendation written by the AI on these figures (null: without AI, the rule).</summary>
    public string? AiRecommendation { get; init; }
}
