namespace Entities.Models;

/// <summary>Type of a PBS job created from wilco: sync from a remote, prune, verification.</summary>
public enum PbsJobKind
{
    Sync,
    Prune,
    Verify
}

/// <summary>Configuration of a PBS job (GET /config/sync|prune|verify): what the job window reads back in order to edit it.</summary>
public sealed record PbsJobConfigDto
{
    public PbsJobKind Kind { get; init; }
    public required string Id { get; init; }
    public required string Store { get; init; }

    /// <summary>Target local namespace ("": root).</summary>
    public string Ns { get; init; } = "";

    public string? Schedule { get; init; }
    public string? Comment { get; init; }
    public bool Disabled { get; init; }
    public int? MaxDepth { get; init; }

    // Synchronisation
    public string? Remote { get; init; }
    public string? RemoteStore { get; init; }
    public string RemoteNs { get; init; } = "";
    public bool RemoveVanished { get; init; }

    /// <summary>Inbound rate limit (MiB/s), null: no limit.</summary>
    public int? RateIn { get; init; }

    // Purge
    public int? KeepLast { get; init; }
    public int? KeepHourly { get; init; }
    public int? KeepDaily { get; init; }
    public int? KeepWeekly { get; init; }
    public int? KeepMonthly { get; init; }
    public int? KeepYearly { get; init; }

    // Verification
    public bool IgnoreVerified { get; init; }

    /// <summary>Does not re-verify a backup verified less than N days ago.</summary>
    public int? OutdatedAfter { get; init; }
}

/// <summary>Remote of a PBS (GET /config/remote): never its password.</summary>
public sealed record PbsRemoteDto
{
    public required string Name { get; init; }
    public required string Host { get; init; }
    public int? Port { get; init; }
    public string? AuthId { get; init; }
    public string? Fingerprint { get; init; }
    public string? Comment { get; init; }
}

/// <summary>Datastore declared in the PBS (GET /config/datastore): path and scheduled cleanup.</summary>
public sealed record PbsDatastoreConfigDto
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public string? GcSchedule { get; init; }
    public string? Comment { get; init; }
}

/// <summary>Partition of a PBS disk (disks/list with include-partitions).</summary>
public sealed record PbsPartitionDto
{
    public required string Name { get; init; }
    public long Size { get; init; }
    public string? Used { get; init; }
    public string? Filesystem { get; init; }
    public bool Mounted { get; init; }
}

/// <summary>Disk of the PBS server (GET /nodes/localhost/disks/list): what must be seen before formatting it.</summary>
public sealed record PbsDiskDto
{
    /// <summary>Short name ("sdc"), the one to retype before formatting.</summary>
    public required string Name { get; init; }

    public string? DevPath { get; init; }
    public long Size { get; init; }
    public string? Model { get; init; }
    public string? Vendor { get; init; }
    public string? Serial { get; init; }

    /// <summary>Usage according to PBS: "unused", "mounted", "lvm", "zfs", "devicemapper", "partitions", "filesystem".</summary>
    public string Used { get; init; } = "";

    /// <summary>hdd, ssd, usb…</summary>
    public string? DiskType { get; init; }

    /// <summary>SMART status ("passed", "failed", "unknown").</summary>
    public string? Smart { get; init; }

    public bool Gpt { get; init; }
    public IReadOnlyList<PbsPartitionDto> Partitions { get; init; } = [];

    /// <summary>Datastore whose path is mounted on this disk ("/mnt/datastore/name"), if there is one.</summary>
    public string? Datastore { get; init; }
}

/// <summary>Configuration of a PBS read for the Jobs and Datastores tabs; an unreadable part carries its reason, never a misleading empty list.</summary>
public sealed record PbsConfigDto
{
    public IReadOnlyList<PbsJobConfigDto> Jobs { get; init; } = [];
    public string? JobsError { get; init; }
    public IReadOnlyList<PbsRemoteDto> Remotes { get; init; } = [];
    public string? RemotesError { get; init; }
    public IReadOnlyList<PbsDatastoreConfigDto> Datastores { get; init; } = [];
    public string? DatastoresError { get; init; }
    public IReadOnlyList<PbsDiskDto> Disks { get; init; } = [];
    public string? DisksError { get; init; }
}

/// <summary>Create (<see cref="Existing" /> false) or edit a PBS job; the job name retyped if "remove what has vanished" is checked.</summary>
public sealed record PbsJobRequest
{
    public PbsJobKind Kind { get; init; }
    public string Id { get; init; } = "";
    public bool Existing { get; init; }
    public string Store { get; init; } = "";
    public string Ns { get; init; } = "";
    public string Schedule { get; init; } = "";
    public string? Comment { get; init; }
    public int? MaxDepth { get; init; }
    public string? Remote { get; init; }
    public string? RemoteStore { get; init; }
    public string RemoteNs { get; init; } = "";
    public bool RemoveVanished { get; init; }
    public int? RateIn { get; init; }
    public int? KeepLast { get; init; }
    public int? KeepHourly { get; init; }
    public int? KeepDaily { get; init; }
    public int? KeepWeekly { get; init; }
    public int? KeepMonthly { get; init; }
    public int? KeepYearly { get; init; }
    public bool IgnoreVerified { get; init; }
    public int? OutdatedAfter { get; init; }
    public string? Confirm { get; init; }
}

/// <summary>Add a remote: the secret of the remote token never comes back out (neither in the response nor in the audit).</summary>
public sealed record PbsRemoteRequest
{
    public string Name { get; init; } = "";
    public string Host { get; init; } = "";
    public int? Port { get; init; }
    public string AuthId { get; init; } = "";
    public string Password { get; init; } = "";
    public string? Fingerprint { get; init; }
    public string? Comment { get; init; }

    public override string ToString() => $"PbsRemoteRequest {{ Name = {Name}, Host = {Host}, Port = {Port}, AuthId = {AuthId} }}";
}

/// <summary>Fingerprint of the certificate presented by a remote PBS (read by wilco, to compare with the screen of the remote PBS).</summary>
public sealed record PbsRemoteFingerprintDto
{
    public string? Fingerprint { get; init; }

    /// <summary>Pinned fingerprint of a PBS declared in wilco (trusted), not merely read.</summary>
    public bool FromWilco { get; init; }

    public string? Error { get; init; }
}

/// <summary>Where to create a datastore: a free disk formatted for the occasion, or a folder on an already mounted disk.</summary>
public enum PbsDatastoreSource
{
    Disk,
    Directory
}

/// <summary>Create a datastore; on a disk, its name retyped (the disk is erased).</summary>
public sealed record PbsDatastoreRequest
{
    public string Name { get; init; } = "";
    public PbsDatastoreSource Source { get; init; }
    public string? Disk { get; init; }

    /// <summary>Serial number shown with the disk: refused if another disk now has this name; null: not compared.</summary>
    public string? DiskSerial { get; init; }

    /// <summary>ext4 (recommended) or xfs.</summary>
    public string Filesystem { get; init; } = "ext4";

    public string? Path { get; init; }
    public string? GcSchedule { get; init; }
    public string? Comment { get; init; }
    public string? Confirm { get; init; }
}

/// <summary>Create a namespace under <see cref="Parent" /> ("": datastore root).</summary>
public sealed record PbsNamespaceRequest
{
    public string Parent { get; init; } = "";
    public string Name { get; init; } = "";
}

/// <summary>Preview of a prune job not saved yet: its retention applied to the datastore's backups (nothing is written).</summary>
public sealed record PbsPrunePreviewRequest
{
    public string Store { get; init; } = "";
    public string Ns { get; init; } = "";
    public int? MaxDepth { get; init; }
    public int? KeepLast { get; init; }
    public int? KeepHourly { get; init; }
    public int? KeepDaily { get; init; }
    public int? KeepWeekly { get; init; }
    public int? KeepMonthly { get; init; }
    public int? KeepYearly { get; init; }
}

/// <summary>Direction of a sync between two PBS known to wilco, seen from the page of the open PBS.</summary>
public enum PbsSyncDirection
{
    /// <summary>This PBS is the source: its backups are copied to the other one.</summary>
    To,

    /// <summary>This PBS is the target: it copies the backups of the other one.</summary>
    From
}

/// <summary>
///     "Sync to / from another PBS": the other PBS is chosen from wilco's list; wilco itself creates the read
///     account and its token on the source, the remote and the sync job on the target. No secret in the request.
/// </summary>
public sealed record PbsSyncPairRequest
{
    public string OtherServerId { get; init; } = "";
    public PbsSyncDirection Direction { get; init; }
    public string SourceStore { get; init; } = "";
    public string SourceNs { get; init; } = "";
    public string TargetStore { get; init; } = "";
    public string TargetNs { get; init; } = "";
    public string JobId { get; init; } = "";
    public string Schedule { get; init; } = "";
    public bool RemoveVanished { get; init; }

    /// <summary>Job name retyped when "remove what has vanished" is checked.</summary>
    public string? Confirm { get; init; }
}

/// <summary>One run of a sync job (PBS "syncjob" task): when, how long, outcome, copied volume read from its log.</summary>
public sealed record PbsSyncRunDto
{
    public required string Upid { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>"OK", "WARNINGS: n" or the reason of the failure; null while it is running.</summary>
    public string? State { get; init; }

    public bool Running => EndedAt is null;
    public bool Failed => !Running && PbsJobDto.IsFailure(State);
    public TimeSpan? Duration => EndedAt - StartedAt;

    /// <summary>Copied volume ("sync job pulled 1.2 GiB in 300 chunks"); null if the log does not say.</summary>
    public long? TransferredBytes { get; init; }

    public int? Chunks { get; init; }
}
