using Entities.Localization;

namespace Entities.Models;

/// <summary>
///     View of a Proxmox Backup Server: state, datastores, jobs. A read refused or emptied by the token's rights is
///     never returned as a zero: the <c>*Readable</c> indicators and <see cref="Access" /> tell what the token does not see.
/// </summary>
public sealed record PbsOverviewDto
{
    public required DatacenterDto Server { get; init; }

    /// <summary>Processor cores (server state), null if not readable.</summary>
    public int? CpuCount { get; init; }

    /// <summary>Running kernel ("6.14.11-3-pve"), null if not readable.</summary>
    public string? Kernel { get; init; }
    public bool Reachable { get; init; }
    /// <summary>Time of the reading served (read in the background, read again by Refresh).</summary>
    public DateTimeOffset? ReadAt { get; init; }

    public ErrorDetail? Error { get; init; }
    public string? Version { get; init; }
    public long UptimeSeconds { get; init; }

    /// <summary>Charge CPU, fraction 0..1.</summary>
    public double CpuUsage { get; init; }

    public long MemUsed { get; init; }
    public long MemTotal { get; init; }

    /// <summary>Highest CPU and RAM of the server over the peak period (fractions 0..1), null if they are not read (yet).</summary>
    public double? CpuPeak { get; init; }

    public double? MemPeak { get; init; }

    /// <summary>Server state (CPU, RAM, uptime) read: false when the token does not have Sys.Audit on /system/status (PBS answers 403).</summary>
    public bool StatusReadable { get; init; } = true;

    /// <summary>Scheduled jobs readable: false without Datastore.Audit (PBS then returns an empty list, which does not mean "no job").</summary>
    public bool JobsReadable { get; init; } = true;

    /// <summary>All tasks readable (Sys.Audit on /system/tasks): otherwise PBS only returns the tasks started by the token.</summary>
    public bool TasksReadable { get; init; } = true;

    public IReadOnlyList<PbsDatastoreDto> Datastores { get; init; } = [];
    public IReadOnlyList<PbsJobDto> Jobs { get; init; } = [];

    /// <summary>Effective rights of the token and what it is missing (null: server unreachable).</summary>
    public PbsAccessDto? Access { get; init; }

    /// <summary>PVE storages of the datacenters that back up to this server (matched by address or certificate fingerprint).</summary>
    public IReadOnlyList<PbsWriterDto> Writers { get; init; } = [];
}

/// <summary>PBS datastore: usage, deduplication, last GC, maintenance, namespaces.</summary>
/// <summary>History of a PBS (page, Summary tab): the server over 24 h (averages), the usage of each datastore over 30 days.</summary>
public sealed record PbsHistoryDto
{
    public IReadOnlyList<PbsLoadPointDto> Points { get; init; } = [];

    /// <summary>Server history readable; false: charts replaced by the reason (<see cref="Error" />).</summary>
    public bool Readable { get; init; } = true;

    /// <summary>Why the server history is not readable: Sys.Audit right missing, or server unreachable (its message).</summary>
    public string? Error { get; init; }

    public IReadOnlyList<PbsStoreHistoryDto> Stores { get; init; } = [];
}

/// <summary>A step of the server history: CPU (0..1), RAM (bytes), network and disk (bytes per second).</summary>
public sealed record PbsLoadPointDto
{
    public DateTimeOffset Time { get; init; }
    public double? Cpu { get; init; }
    public double? MemUsed { get; init; }
    public double? MemTotal { get; init; }
    public double? NetIn { get; init; }
    public double? NetOut { get; init; }
    public double? DiskRead { get; init; }
    public double? DiskWrite { get; init; }
}

/// <summary>Usage of a datastore over 30 days (one point per step, bytes).</summary>
public sealed record PbsStoreHistoryDto
{
    public required string Store { get; init; }
    public IReadOnlyList<PbsUsagePointDto> Points { get; init; } = [];
}

public sealed record PbsUsagePointDto(DateTimeOffset Time, double? Used, double? Total);

public sealed record PbsDatastoreDto
{
    public required string Name { get; init; }
    public long Total { get; init; }
    public long Used { get; init; }
    public long Available { get; init; }

    /// <summary>
    ///     Usage read. False when the token only has rights on one namespace of the datastore: PBS then lists it without figures, which must
    ///     not be shown as "0 B".
    /// </summary>
    public bool UsageReadable { get; init; } = true;

    /// <summary>Highest usage over the peak period (fraction 0..1), null if the history is not read (yet).</summary>
    public double? UsedPeak { get; init; }

    /// <summary>Estimated saturation date (computed by PBS from the usage history).</summary>
    public DateTimeOffset? EstimatedFull { get; init; }

    public string? Error { get; init; }
    public DateTimeOffset? LastGc { get; init; }

    /// <summary>Outcome of the last GC (OK, error message), null if unknown.</summary>
    public string? LastGcStatus { get; init; }

    public string? LastGcUpid { get; init; }

    /// <summary>Next scheduled GC, if there is one.</summary>
    public DateTimeOffset? NextGc { get; init; }

    public string? Comment { get; init; }

    /// <summary>Maintenance mode ("read-only", "offline", with its message), null outside maintenance.</summary>
    public string? Maintenance { get; init; }

    /// <summary>Deduplication factor (index data / bytes on disk, according to the last GC), null if unknown.</summary>
    public double? DedupFactor { get; init; }

    /// <summary>Namespaces visible to the token ("" = root), in order; empty if unreadable.</summary>
    public IReadOnlyList<string> Namespaces { get; init; } = [];

    /// <summary>Number of groups and snapshots (datastore counters), null if unreadable.</summary>
    public int? GroupCount { get; init; }

    public int? SnapshotCount { get; init; }
}

/// <summary>Job planifie PBS (verify, prune, sync, gc).</summary>
public sealed record PbsJobDto
{
    public required string Id { get; init; }
    public required string Type { get; init; }
    public string? Store { get; init; }
    public string? Schedule { get; init; }
    public string? LastRunState { get; init; }
    public DateTimeOffset? LastRunEnd { get; init; }
    public DateTimeOffset? NextRun { get; init; }
    public string? Comment { get; init; }

    /// <summary>Targeted namespace (prune, verification, synchronization), null = root or the whole datastore.</summary>
    public string? Namespace { get; init; }

    /// <summary>Job disabled in PBS: "Prune" does not start it.</summary>
    public bool Disabled { get; init; }

    /// <summary>Prune job: depth covered under <see cref="Namespace" /> (0: this namespace only); null: the full depth.</summary>
    public int? MaxDepth { get; init; }

    /// <summary>Prune job: at least one "keep" rule (without one it does not apply, as for the API).</summary>
    public bool KeepsSomething { get; init; } = true;

    /// <summary>Last run failed: neither "OK" nor "WARNINGS: n" (successful run with warnings, orange).</summary>
    public bool Failed => IsFailure(LastRunState);

    /// <summary>Last run succeeded with warnings ("WARNINGS: n"): orange, not a failure.</summary>
    public bool Warned => IsWarning(LastRunState);

    /// <summary>PBS outcome "WARNINGS: n": run succeeded with warnings.</summary>
    public static bool IsWarning(string? state) => state?.TrimStart().StartsWith("WARNINGS", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Failed PBS outcome: known, neither "OK" nor warnings.</summary>
    public static bool IsFailure(string? state) =>
        state is { Length: > 0 } && !state.Trim().Equals("OK", StringComparison.OrdinalIgnoreCase) && !IsWarning(state);
}

/// <summary>Backup group (vm/100, ct/200, host/...), matched to the datacenter VM that fills it.</summary>
public sealed record PbsGroupDto
{
    public required string BackupType { get; init; }
    public required string BackupId { get; init; }
    public DateTimeOffset? LastBackup { get; init; }
    public int Count { get; init; }
    public string? Owner { get; init; }
    public string? Comment { get; init; }

    /// <summary>Namespace of the group ("" = root).</summary>
    public string Namespace { get; init; } = "";

    /// <summary>Size of the latest snapshot (null: snapshots not read).</summary>
    public long? LastSize { get; init; }

    /// <summary>Size of the second latest snapshot (null: only one snapshot, or snapshots not read).</summary>
    public long? PreviousSize { get; init; }

    /// <summary>Sum of the snapshot sizes (before deduplication).</summary>
    public long? TotalSize { get; init; }

    /// <summary>Verification of the latest snapshot: ok, failed, or null (never verified, or snapshots not read).</summary>
    public string? LastVerification { get; init; }

    /// <summary>Snapshots whose verification failed.</summary>
    public int FailedVerifications { get; init; }

    public int ProtectedCount { get; init; }

    /// <summary>Snapshot details (size, verification) read for this group.</summary>
    public bool SnapshotsRead { get; init; }

    /// <summary>Before this instant, a backup belongs to a previous VM with the same number (never counted in sizes or tests); null: unknown.</summary>
    public DateTimeOffset? OwnSince { get; init; }

    /// <summary>Datacenter VM or CT that matches this group.</summary>
    public PbsGuestMatchDto Match { get; init; } = new();

    /// <summary>Inconsistent owner: the next backups of this group will fail.</summary>
    public PbsOwnerAlertDto? OwnerAlert { get; init; }

    /// <summary>Last failure of a vzdump backup of this VM seen on the PVE side, if recent.</summary>
    public PbsBackupFailureDto? LastFailure { get; init; }

    /// <summary>Unique key within a datastore: namespace and group.</summary>
    public string Key => $"{Namespace}|{BackupType}/{BackupId}";
}

/// <summary>Kind of match between a PBS group and a VM.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<PbsMatchKind>))]
public enum PbsMatchKind
{
    /// <summary>Certain match: the VM exists on the datacenter that writes to this namespace.</summary>
    Matched,

    /// <summary>By VMID alone: no known PVE storage writes to this namespace.</summary>
    Probable,

    /// <summary>Several VMs have this VMID on datacenters that write here: their backups get mixed.</summary>
    Ambiguous,

    /// <summary>No VM with this number (and type) on the datacenters concerned: orphaned backups.</summary>
    Orphan,

    /// <summary>Host group (proxmox-backup-client): no VM to match.</summary>
    Host,

    /// <summary>Inventory of a datacenter concerned is unreadable: the VM may exist, the group is not reported as orphaned.</summary>
    Unread
}

/// <summary>Result of matching a PBS group to a datacenter VM.</summary>
public sealed record PbsGuestMatchDto
{
    public PbsMatchKind Kind { get; init; } = PbsMatchKind.Orphan;
    public string? DatacenterId { get; init; }
    public string? DatacenterName { get; init; }
    public int? VmId { get; init; }
    public string? Name { get; init; }
    public GuestType? Type { get; init; }
    public string? Node { get; init; }
    public string? Status { get; init; }

    /// <summary>The group is a template's (9001…): matched, never orphaned.</summary>
    public bool IsTemplate { get; init; }

    /// <summary>Orphan whose VMID has been taken over by another machine: no "Recover the VM".</summary>
    public bool VmIdReused { get; init; }

    /// <summary>
    ///     Group of a former VM with the same number: the VM with that number is matched (<see cref="DatacenterId" />, <see cref="VmId" />) but these
    ///     backups predate it; <see cref="Name" /> is then the name of the former one, read from the notes, or null. Never an orphan.
    /// </summary>
    public bool OfEarlierGuest { get; init; }

    /// <summary>Candidates in case of a VMID collision: "datacenter : VM name".</summary>
    public IReadOnlyList<string> Candidates { get; init; } = [];

    /// <summary>Readable explanation (why orphaned, why ambiguous).</summary>
    public string? Note { get; init; }

    /// <summary>Pool of the matched VM: used to check the rights of the reader, never sent.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Pool { get; init; }

    /// <summary>Matched VM outside the reader's rights: named, without a link to a page they could not see.</summary>
    public bool OutOfScope { get; init; }
}

/// <summary>
///     Group whose owner is not the user of the PVE storage that backs up into it: PBS will refuse the next
///     backups ("backup owner check failed").
/// </summary>
public sealed record PbsOwnerAlertDto
{
    public required string Owner { get; init; }
    public required string ExpectedOwner { get; init; }
    public string? Storage { get; init; }
    public string? DatacenterId { get; init; }
    public string? DatacenterName { get; init; }

    /// <summary>Fix command (proxmox-backup-client change-owner), to run with an account that has Datastore.Modify; empty if <see cref="Contested" />.</summary>
    public required string ChangeOwnerCommand { get; init; }

    /// <summary>
    ///     Why the owner must not be changed: another datacenter writes this VM number (or may) into the same space, and its backups would go to
    ///     the retention of this one. Null: the group is known to belong to this VM.
    /// </summary>
    public string? Contested { get; init; }

    /// <summary>Confirmed by the recent failure of a vzdump task on the PVE side.</summary>
    public bool ConfirmedByTask { get; init; }
}

/// <summary>Backup failure read from the log of a PVE vzdump task ("ERROR: Backup of VM 990115 failed - …").</summary>
public sealed record PbsBackupFailureDto
{
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public required int VmId { get; init; }
    public required string Message { get; init; }
    public DateTimeOffset Time { get; init; }
    public string? Upid { get; init; }

    /// <summary>PBS refusal due to an inconsistent owner ("backup owner check failed").</summary>
    public bool OwnerCheck { get; init; }
}

/// <summary>Contents of a datastore: its groups (all namespaces), matched to VMs, with the owner alerts.</summary>
public sealed record PbsDatastoreContentDto
{
    public required string Store { get; init; }

    /// <summary>Namespaces read ("" = root).</summary>
    public IReadOnlyList<string> Namespaces { get; init; } = [];

    public IReadOnlyList<PbsGroupDto> Groups { get; init; } = [];

    /// <summary>PVE storages that write to this datastore.</summary>
    public IReadOnlyList<PbsWriterDto> Writers { get; init; } = [];

    /// <summary>What could not be read (namespace refused, storage configuration of a datacenter…), with the reason.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>The token sees nothing of this datastore (empty list caused by rights): to be explained, not shown as "empty".</summary>
    public bool AccessLimited { get; init; }

    public DateTimeOffset ReadAt { get; init; }
}

/// <summary>PVE storage of type "pbs": who writes to which datastore and namespace, with which user.</summary>
public sealed record PbsWriterDto
{
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public required string Storage { get; init; }
    public required string Datastore { get; init; }

    /// <summary>PBS namespace ("" = root).</summary>
    public string Namespace { get; init; } = "";

    /// <summary>User (or token) PVE backs up with: the expected owner of the groups it creates.</summary>
    public string? Username { get; init; }

    /// <summary>PBS address in the storage definition.</summary>
    public string Server { get; init; } = "";

    /// <summary>PBS port in the storage definition (null: 8007).</summary>
    public int? Port { get; init; }

    /// <summary>Storage disabled on the PVE side.</summary>
    public bool Disabled { get; init; }
}

/// <summary>Effective rights of a PBS token (GET /access/permissions) compared with what the application needs.</summary>
public sealed record PbsAccessDto
{
    /// <summary>Token identifier (user@realm!name).</summary>
    public required string TokenId { get; init; }

    /// <summary>Rights read; false: diagnosis impossible (old version, error), only the refused reads give information.</summary>
    public bool PermissionsRead { get; init; }

    public string? PermissionsError { get; init; }

    /// <summary><see cref="PermissionsError" /> rendered in the reader's language (Health, written in the background); never sent.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Entities.Localization.LocalText? PermissionsErrorText { get; init; }

    public IReadOnlyList<PbsPrivilegeCheckDto> Checks { get; init; } = [];

    /// <summary>Commands to run on the PBS (root shell) to grant what is missing, to the token and to its user.</summary>
    public IReadOnlyList<string> FixCommands { get; init; } = [];

    /// <summary>Command that checks the token's effective rights.</summary>
    public string CheckCommand { get; init; } = "";

    /// <summary>A right essential for reading is missing (datastores, status, tasks).</summary>
    public bool MissingRequired => Checks.Any(c => c is { Granted: false, Optional: false });

    /// <summary>A right for actions (GC, verification) or for secondary reads (syncs) is missing.</summary>
    public bool MissingOptional => Checks.Any(c => c is { Granted: false, Optional: true });
}

/// <summary>An application feature and the PBS privilege it requires, granted to the token or not.</summary>
public sealed record PbsPrivilegeCheckDto
{
    /// <summary>
    ///     What the application does with it ("Read datastore backups: usage, contents, jobs"), read in the viewer's language: the
    ///     diagnosis is computed once by the API (otherwise it would stay in the language of the computation).
    /// </summary>
    public required string Function { get => ResourceTexts.Pick(field, FunctionTexts); init; }

    /// <summary>Feature in each language ("fr", "en"), written with the diagnosis; null: the same everywhere.</summary>
    public IReadOnlyDictionary<string, string>? FunctionTexts { get; init; }

    public required string Path { get; init; }
    public required string Privilege { get; init; }
    public bool Granted { get; init; }

    /// <summary>Useful but not essential (actions, syncs): its absence is only informational.</summary>
    public bool Optional { get; init; }
}

/// <summary>PBS backups of a VM, seen from the PBS (namespace, group owner), per PBS storage of its datacenter.</summary>
public sealed record GuestPbsBackupsDto
{
    public IReadOnlyList<GuestPbsGroupDto> Groups { get; init; } = [];

    /// <summary>What could not be read (PBS not declared in the application, rights, unreachable server).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>Group of a VM on a PBS, as written by a PVE storage of its datacenter.</summary>
public sealed record GuestPbsGroupDto
{
    public required string Storage { get; init; }
    public string? ServerId { get; init; }
    public string? ServerName { get; init; }
    public required string Datastore { get; init; }
    public string Namespace { get; init; } = "";
    public string? Username { get; init; }

    /// <summary>"vm/100", "ct/200".</summary>
    public required string Group { get; init; }

    /// <summary>The group exists on the PBS (at least one backup).</summary>
    public bool Exists { get; init; }

    public string? Owner { get; init; }
    /// <summary>Backups of the current VM (without those of a previous VM with the same number).</summary>
    public int Count { get; init; }

    public DateTimeOffset? LastBackup { get; init; }

    /// <summary>Backups of a previous VM that had this number (taken before the current one was created): in the group, never counted.</summary>
    public int EarlierCount { get; init; }

    /// <summary>Creation date of the VM unknown: its backups are counted (as before) but never deleted with it.</summary>
    public bool CreationUnknown { get; init; }

    /// <summary>Backups proven to be of the current VM, not protected (<c>GuestCreationRules.Deletable</c>): the only ones deleted with it.</summary>
    public IReadOnlyList<DateTimeOffset> Deletable { get; init; } = [];

    public PbsOwnerAlertDto? OwnerAlert { get; init; }

    /// <summary>Other datacenters that write to the same namespace and have a VM with the same VMID (mixed backups).</summary>
    public IReadOnlyList<string> Collisions { get; init; } = [];

    /// <summary>
    ///     Other datacenters that write to the same namespace, even without a VM with this VMID today: the group may keep the backups of a VM
    ///     that they have deleted, nothing is deleted with the VM.
    /// </summary>
    public IReadOnlyList<string> SharedWith { get; init; } = [];

    public string? Error { get; init; }
}

/// <summary>Backup snapshot of a group.</summary>
public sealed record PbsSnapshotDto
{
    public required string BackupType { get; init; }
    public required string BackupId { get; init; }
    public DateTimeOffset Time { get; init; }
    public long Size { get; init; }
    public bool Protected { get; init; }
    public string? Comment { get; init; }

    /// <summary>ok, failed, or null if never verified.</summary>
    public string? Verification { get; init; }

    public string? Owner { get; init; }
    public string Namespace { get; init; } = "";

    /// <summary>Encrypted: key fingerprint, or "1"; null: in clear.</summary>
    public string? Encrypted { get; init; }
}

/// <summary>Action on a PBS datastore.</summary>
public sealed record PbsDatastoreActionRequest
{
    /// <summary>Verify: do not re-verify snapshots already verified successfully.</summary>
    public bool IgnoreVerified { get; init; } = true;
}

