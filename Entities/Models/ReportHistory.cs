namespace Entities.Models;

/// <summary>Report whose every run is kept in the database.</summary>
public enum ReportHistoryKind
{
    Vulnerabilities,
    Backups,
    Updates,
    Capacity,
    Ceph
}

/// <summary>Outcome of a run of a report on a datacenter.</summary>
public enum ReportRunStatus
{
    Ok,
    Failed
}

/// <summary>Backup coverage of a VM: up to date, late (covered by a scheduled backup), covered by none.</summary>
public enum BackupCoverageState
{
    Protected,
    Late,
    Uncovered
}

/// <summary>A counter of a run ("guests" → 12): stable key, label translated by the page.</summary>
public sealed record ReportCounterDto(string Key, int Value);

/// <summary>A kept run of a report on a datacenter: first run, last run with the same result, outcome, counters.</summary>
public sealed record ReportRunDto
{
    public long Id { get; init; }
    public ReportHistoryKind Kind { get; init; }
    public string DatacenterId { get; init; } = "";
    public string DatacenterName { get; init; } = "";
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset ConfirmedAt { get; init; }

    /// <summary>Runs with the same result.</summary>
    public int Reads { get; init; }

    public ReportRunStatus Status { get; init; }
    public string? Error { get; init; }
    public IReadOnlyList<ReportCounterDto> Counters { get; init; } = [];
}

/// <summary>A row of a kept run: VM or node, state (stable key), dated detail.</summary>
public sealed record ReportRunItemDto
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";

    /// <summary>State ("protected", "late", "uncovered", "critical"…), label translated by the page.</summary>
    public string State { get; init; } = "";

    /// <summary>Attached number (vulnerabilities of a VM), null: none.</summary>
    public int? Count { get; init; }

    /// <summary>Attached date (last backup), null: none.</summary>
    public DateTimeOffset? At { get; init; }

    /// <summary>Attached reason (VM whose packages could not be read), null: none.</summary>
    public string? Reason { get; init; }
}

/// <summary>A kept run and its rows ("History" of a report, a click on a run).</summary>
public sealed record ReportRunDetailDto
{
    public ReportRunDto Run { get; init; } = new();
    public IReadOnlyList<ReportRunItemDto> Items { get; init; } = [];
}

/// <summary>Fixed vulnerability (gone from a VM read again): shown as "fixed on" in Reports › Vulnerabilities.</summary>
public sealed record FixedFindingDto
{
    public string DatacenterId { get; init; } = "";
    public int VmId { get; init; }
    public string GuestName { get; init; } = "";
    public string VulnerabilityId { get; init; } = "";
    public string? Cve { get; init; }
    public string Package { get; init; } = "";
    public string Version { get; init; } = "";
    public VulnerabilitySeverity Severity { get; init; }
    public DateTimeOffset FirstSeen { get; init; }
    public DateTimeOffset FixedAt { get; init; }
}

/// <summary>First time an open vulnerability was seen on a VM ("new since").</summary>
public sealed record OpenFindingDto(string DatacenterId, int VmId, string VulnerabilityId, DateTimeOffset FirstSeen);

/// <summary>Vulnerability history of the visible VMs: open (first seen on) and recently fixed.</summary>
public sealed record VulnerabilityHistoryDto
{
    public IReadOnlyList<OpenFindingDto> Open { get; init; } = [];
    public IReadOnlyList<FixedFindingDto> Fixed { get; init; } = [];

    /// <summary>Oldest kept run, null: nothing in the database yet.</summary>
    public DateTimeOffset? Since { get; init; }
}
