namespace Entities.Models;

/// <summary>Operation on checked groups of a PBS datastore's contents (bulk bar, "…" of a row).</summary>
public enum PbsGroupAction
{
    Delete,
    Verify,
    ChangeOwner,
    Protect,
    Unprotect,

    /// <summary>Prune: the retention of the datastore's prune job (namespace of the group), applied right away to this group only.</summary>
    Prune
}

/// <summary>Retention of a PBS prune job (keep-*), to prune a group as the job would.</summary>
public sealed record PbsRetention
{
    public required string Store { get; init; }

    /// <summary>Namespace of the job (empty: the root and everything it contains).</summary>
    public string Ns { get; init; } = "";

    /// <summary>Depth covered under <see cref="Ns" /> (0: this namespace only); null: full depth.</summary>
    public int? MaxDepth { get; init; }

    /// <summary>Job disabled: it prunes nothing, its retention does not apply.</summary>
    public bool Disabled { get; init; }

    public int? KeepLast { get; init; }
    public int? KeepHourly { get; init; }
    public int? KeepDaily { get; init; }
    public int? KeepWeekly { get; init; }
    public int? KeepMonthly { get; init; }
    public int? KeepYearly { get; init; }

    /// <summary>At least one "keep" rule: without one, PBS would keep everything.</summary>
    public bool KeepsSomething => new[] { KeepLast, KeepHourly, KeepDaily, KeepWeekly, KeepMonthly, KeepYearly }.Any(k => k is > 0);
}

/// <summary>A backup group of a datastore: namespace ("": root), type and identifier ("vm/101").</summary>
/// <summary>Reboot or shut down a PBS server (POST /nodes/localhost/status).</summary>
public enum PbsPowerCommand
{
    Reboot,
    Shutdown
}

public sealed record PbsPowerRequest
{
    /// <summary>Required: a body without a command is refused (never a reboot by default).</summary>
    public required PbsPowerCommand Command { get; init; }
}

public sealed record PbsGroupRef
{
    public string Namespace { get; init; } = "";
    public required string BackupType { get; init; }
    public required string BackupId { get; init; }

    /// <summary>Backups shown when the group was chosen, and the date of the last one: a deletion never takes one that was not shown; null: not compared.</summary>
    public int? SeenCount { get; init; }

    public DateTimeOffset? SeenLast { get; init; }
}

/// <summary>
///     Start an operation on groups of a datastore (one job, one step per group). Delete: the group ("vm/101") or the number
///     of groups, retyped.
/// </summary>
public sealed record PbsGroupsRequest
{
    public PbsGroupAction Action { get; init; }
    public IReadOnlyList<PbsGroupRef> Groups { get; init; } = [];
    public string? Confirm { get; init; }
}

/// <summary>Operation on a snapshot (one backup) of a group, from the group detail.</summary>
public enum PbsSnapshotAction
{
    Delete,
    Protect,
    Unprotect,
    Notes
}

/// <summary>A snapshot and the requested operation: the note for "Notes", the group ("vm/101") retyped for "Delete".</summary>
public sealed record PbsSnapshotRequest
{
    public string Namespace { get; init; } = "";
    public required string BackupType { get; init; }
    public required string BackupId { get; init; }
    public DateTimeOffset Time { get; init; }
    public PbsSnapshotAction Action { get; init; }
    public string? Notes { get; init; }
    public string? Confirm { get; init; }
}

/// <summary>A Ctrl+K palette entry coming from the PBS servers: a PBS storage of a datacenter, or a backup group.</summary>
public sealed record PbsSearchItemDto
{
    public required string Label { get; init; }
    public required string Href { get; init; }

    /// <summary>"Stockage PBS" or "Sauvegarde PBS".</summary>
    public required string Kind { get; init; }

    public string? Hint { get; init; }
}

/// <summary>
///     Simulation of "Prune" on a datastore: retentions of the active jobs, backups the prune would remove, and estimated space
///     reclaimed after the next cleanup (removed size divided by the deduplication factor).
/// </summary>
public sealed record PbsPruneSimulationDto
{
    public IReadOnlyList<PbsRetention> Retentions { get; init; } = [];
    public int RemovedCount { get; init; }
    public int GroupCount { get; init; }

    /// <summary>Size of the removed backups, before deduplication.</summary>
    public long RemovedSize { get; init; }

    /// <summary>Estimated space given back at the next cleanup (GC).</summary>
    public long EstimatedFreed { get; init; }

    /// <summary>The groups from which the prune removes something ("Show the list").</summary>
    public IReadOnlyList<PbsPruneGroupDto> Groups { get; init; } = [];

    /// <summary>Preview of a new prune job: protected backups within what it covers, kept no matter what.</summary>
    public int ProtectedKept { get; init; }
}

/// <summary>A backup group in "Show the list" of the prune: the times removed (Unix seconds, most recent first), their size, its protected ones kept.</summary>
public sealed record PbsPruneGroupDto
{
    public string Namespace { get; init; } = "";
    public required string BackupType { get; init; }
    public required string BackupId { get; init; }

    /// <summary>Name read from the comment of a backup (often that of the VM); null without a comment.</summary>
    public string? Name { get; init; }

    public IReadOnlyList<long> Removed { get; init; } = [];
    public long RemovedSize { get; init; }
    public int ProtectedKept { get; init; }

    /// <summary>"vm/101".</summary>
    public string Group => $"{BackupType}/{BackupId}";
}
