namespace Entities.Models;

// Health, actions: ZFS replication, retrying a migration, silent PBS.

/// <summary>VM offered for replication: size of the disks, eligible or not (and why), ticked by default if eligible.</summary>
public sealed record ReplicationVmDto(int VmId, string Name, string Node, long Size, bool Eligible, string? Reason);

/// <summary>Target node of the replication: common ZFS storage, free space, enough space for everything that is ticked.</summary>
public sealed record ReplicationTargetDto(string Node, string Storage, long Free, bool Fits);

/// <summary>"Replicate to another node" window: source node, VMs, targets, allowed frequencies (minutes).</summary>
public sealed record ReplicationPlanDto(string Source, IReadOnlyList<ReplicationVmDto> Vms, IReadOnlyList<ReplicationTargetDto> Targets,
    IReadOnlyList<int> Intervals, int DefaultInterval);

/// <summary>Replications to create: one per VM, to the target, every <see cref="IntervalMinutes" /> minutes.</summary>
public sealed record ReplicationRequest
{
    public string DatacenterId { get; init; } = "";
    public IReadOnlyList<int> VmIds { get; init; } = [];
    public string Target { get; init; } = "";
    public int IntervalMinutes { get; init; }
}

/// <summary>Failed migration that Health knows how to retry: task, VM, source node, when, and the error.</summary>
public sealed record FailedMigrationDto(string Upid, int VmId, string VmName, string Source, DateTimeOffset Ended, string? Error);

/// <summary>Check before the retry: <paramref name="Kind" /> "ok", "warn" (warns) or "block" (retry refused).</summary>
public sealed record MigrationCheckDto(string Kind, string Text);

/// <summary>"Rerun the migration" window: task log, target and mode taken from the log, checks, possible nodes.</summary>
public sealed record MigrationRerunPlanDto(FailedMigrationDto Task, IReadOnlyList<string> Log, string? Target, bool Online, bool LocalDisks,
    IReadOnlyList<string> Nodes, IReadOnlyList<MigrationCheckDto> Checks, bool Blocked, string? CurrentNode);

/// <summary>Retry: the failed task targeted, the target and the mode chosen in the window.</summary>
public sealed record MigrationRerunRequest
{
    public string DatacenterId { get; init; } = "";
    public string Upid { get; init; } = "";
    public string Target { get; init; } = "";
    public bool Online { get; init; }
    public bool WithLocalDisks { get; init; }
}

/// <summary>Cause of a silent PBS: dns, port, fingerprint, delay, token or unknown.</summary>
public static class PbsMuteCauses
{
    public const string Dns = "dns";
    public const string Port = "port";
    public const string Fingerprint = "fingerprint";
    public const string Delay = "delay";
    public const string Token = "token";
    public const string Unknown = "unknown";

    public static readonly IReadOnlyList<string> All = [Dns, Port, Fingerprint, Delay, Token];
}

/// <summary>
///     Silent PBS: classified cause, declared management card (without a password), power state read from the card. "Power on" only
///     when the card was read and the host is off; "Restart the service" only when the host is on or its card unknown.
/// </summary>
public sealed record PbsMuteDto
{
    public required string ServerId { get; init; }
    public required string Name { get; init; }
    public string Cause { get; init; } = PbsMuteCauses.Unknown;
    public string? Error { get; init; }
    public ManagementCardDto? Card { get; init; }
    public HostPowerState Power { get; init; }
    public string? CardError { get; init; }
    public bool CanPowerOn { get; init; }
    public bool CanRestartService { get; init; }
}
