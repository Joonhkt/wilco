using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wilco.Api.Proxmox;

// Raw answers of the Proxmox Backup Server API (/api2/json, port 8007). PBS field names
// use hyphens (backup-type, last-run-state...): hence the JsonPropertyName.

/// <summary>Point of GET /admin/datastore/{store}/rrd (usage, bytes) or of GET /nodes/localhost/rrd (cpu, memused, memtotal).</summary>
internal sealed record PbsRrdPoint
{
    public long Time { get; init; }
    public double? Total { get; init; }
    public double? Used { get; init; }
    public double? Cpu { get; init; }
    public double? MemUsed { get; init; }
    public double? MemTotal { get; init; }
    public double? Netin { get; init; }
    public double? Netout { get; init; }

    [JsonPropertyName("read_bytes")]
    public double? ReadBytes { get; init; }

    [JsonPropertyName("write_bytes")]
    public double? WriteBytes { get; init; }
}

/// <summary>Element de GET /status/datastore-usage.</summary>
internal sealed record PbsDatastoreUsage
{
    public string Store { get; init; } = "";
    public long? Total { get; init; }
    public long? Used { get; init; }
    public long? Avail { get; init; }

    [JsonPropertyName("estimated-full-date")]
    public long? EstimatedFullDate { get; init; }

    public string? Error { get; init; }
}

/// <summary>GET /nodes/localhost/status.</summary>
internal sealed record PbsNodeStatus
{
    public double? Cpu { get; init; }
    public PbsMemory? Memory { get; init; }
    public long? Uptime { get; init; }

    /// <summary>Running kernel, uname text ("Linux 6.14.8-2-pve #1 SMP…").</summary>
    public string? Kversion { get; init; }

    /// <summary>Running kernel, detailed (recent PBS versions).</summary>
    [JsonPropertyName("current-kernel")]
    public PbsKernel? CurrentKernel { get; init; }

    /// <summary>Processor: number of cores (Network report).</summary>
    public PbsCpuInfo? Cpuinfo { get; init; }
}

internal sealed record PbsCpuInfo(int? Cpus);

internal sealed record PbsKernel(string? Release);

internal sealed record PbsMemory(long? Total, long? Used);

/// <summary>Item of GET /admin/prune: a prune job and its retention (keep-*).</summary>
internal sealed record PbsPruneJob
{
    public string? Id { get; init; }
    public string? Store { get; init; }
    public string? Ns { get; init; }

    [JsonPropertyName("max-depth")]
    public int? MaxDepth { get; init; }

    public bool? Disable { get; init; }

    [JsonPropertyName("keep-last")]
    public int? KeepLast { get; init; }

    [JsonPropertyName("keep-hourly")]
    public int? KeepHourly { get; init; }

    [JsonPropertyName("keep-daily")]
    public int? KeepDaily { get; init; }

    [JsonPropertyName("keep-weekly")]
    public int? KeepWeekly { get; init; }

    [JsonPropertyName("keep-monthly")]
    public int? KeepMonthly { get; init; }

    [JsonPropertyName("keep-yearly")]
    public int? KeepYearly { get; init; }
}

/// <summary>Element de GET /admin/verify, /admin/prune, /admin/sync, /admin/gc (jobs planifies).</summary>
internal sealed record PbsJob
{
    public string? Id { get; init; }
    public string? Store { get; init; }
    public string? Schedule { get; init; }
    public string? Comment { get; init; }

    [JsonPropertyName("last-run-state")]
    public string? LastRunState { get; init; }

    [JsonPropertyName("last-run-endtime")]
    public long? LastRunEndTime { get; init; }

    [JsonPropertyName("last-run-upid")]
    public string? LastRunUpid { get; init; }

    [JsonPropertyName("next-run")]
    public long? NextRun { get; init; }

    /// <summary>Targeted namespace (prune, verify and sync jobs).</summary>
    public string? Ns { get; init; }

    /// <summary>Job disabled in PBS ("disable", prune jobs).</summary>
    public bool? Disable { get; init; }

    /// <summary>Depth covered under <see cref="Ns" /> (prune jobs); null: the whole depth.</summary>
    [JsonPropertyName("max-depth")]
    public int? MaxDepth { get; init; }

    [JsonPropertyName("keep-last")]
    public int? KeepLast { get; init; }

    [JsonPropertyName("keep-hourly")]
    public int? KeepHourly { get; init; }

    [JsonPropertyName("keep-daily")]
    public int? KeepDaily { get; init; }

    [JsonPropertyName("keep-weekly")]
    public int? KeepWeekly { get; init; }

    [JsonPropertyName("keep-monthly")]
    public int? KeepMonthly { get; init; }

    [JsonPropertyName("keep-yearly")]
    public int? KeepYearly { get; init; }
}

/// <summary>Element de GET /admin/datastore/{store}/groups.</summary>
internal sealed record PbsGroup
{
    [JsonPropertyName("backup-type")]
    public string BackupType { get; init; } = "";

    [JsonPropertyName("backup-id")]
    public string BackupId { get; init; } = "";

    [JsonPropertyName("last-backup")]
    public long? LastBackup { get; init; }

    [JsonPropertyName("backup-count")]
    public int? BackupCount { get; init; }

    public string? Owner { get; init; }
    public string? Comment { get; init; }
}

/// <summary>Item of GET /admin/datastore/{store}/snapshots.</summary>
/// <summary>File of a PBS snapshot ("files" of the snapshot list).</summary>
internal sealed record PbsSnapshotFile
{
    public string? Filename { get; init; }

    [JsonPropertyName("crypt-mode")]
    public string? CryptMode { get; init; }
}

internal sealed record PbsSnapshot
{
    [JsonPropertyName("backup-type")]
    public string BackupType { get; init; } = "";

    [JsonPropertyName("backup-id")]
    public string BackupId { get; init; } = "";

    [JsonPropertyName("backup-time")]
    public long BackupTime { get; init; }

    public long? Size { get; init; }
    public bool? Protected { get; init; }
    public string? Comment { get; init; }
    public JsonElement? Verification { get; init; }
    public string? Owner { get; init; }

    /// <summary>Fingerprint of the key of an encrypted snapshot; absent when unencrypted.</summary>
    public string? Fingerprint { get; init; }

    /// <summary>Files of the snapshot and their "crypt-mode" (none, encrypt, sign-only).</summary>
    public List<PbsSnapshotFile>? Files { get; init; }
}

/// <summary>Element de GET /nodes/localhost/tasks.</summary>
internal sealed record PbsTaskListItem
{
    public string? Upid { get; init; }
    public string? Node { get; init; }

    [JsonPropertyName("worker_type")]
    public string? WorkerType { get; init; }

    [JsonPropertyName("worker_id")]
    public string? WorkerId { get; init; }

    public string? User { get; init; }
    public long? StartTime { get; init; }
    public long? EndTime { get; init; }
    public string? Status { get; init; }
}

/// <summary>Item of GET /admin/datastore: datastores visible to the token, comment, maintenance mode.</summary>
internal sealed record PbsDatastoreListItem
{
    public string Store { get; init; } = "";
    public string? Comment { get; init; }

    /// <summary>Maintenance mode in the configuration format ("type=read-only,message=…"), absent outside maintenance.</summary>
    public string? Maintenance { get; init; }
}

/// <summary>GET /admin/datastore/{store}/status?verbose=true: usage, last GC, counters by type.</summary>
internal sealed record PbsDatastoreStatus
{
    public long? Total { get; init; }
    public long? Used { get; init; }
    public long? Avail { get; init; }

    [JsonPropertyName("gc-status")]
    public PbsGcStatus? GcStatus { get; init; }

    public PbsDatastoreCounts? Counts { get; init; }
}

/// <summary>Statistics of the last GC: ratio between the data referenced by the indexes and the bytes on disk (deduplication).</summary>
internal sealed record PbsGcStatus
{
    public string? Upid { get; init; }

    [JsonPropertyName("index-data-bytes")]
    public long? IndexDataBytes { get; init; }

    [JsonPropertyName("disk-bytes")]
    public long? DiskBytes { get; init; }
}

internal sealed record PbsDatastoreCounts
{
    public PbsTypeCounts? Ct { get; init; }
    public PbsTypeCounts? Vm { get; init; }
    public PbsTypeCounts? Host { get; init; }
    public PbsTypeCounts? Other { get; init; }

    public IEnumerable<PbsTypeCounts> All => new[] { Ct, Vm, Host, Other }.OfType<PbsTypeCounts>();
}

internal sealed record PbsTypeCounts(long? Groups, long? Snapshots);

/// <summary>Item of GET /admin/datastore/{store}/namespace (the root is written "").</summary>
internal sealed record PbsNamespaceItem
{
    public string? Ns { get; init; }
    public string? Comment { get; init; }
}

/// <summary>Item of GET /storage on the PVE side (configuration of a storage); the PBS fields only apply to the "pbs" type.</summary>
internal sealed record PveStorageConfig
{
    public string Storage { get; init; } = "";
    public string? Type { get; init; }
    public string? Content { get; init; }
    public string? Server { get; init; }
    public int? Port { get; init; }
    public string? Datastore { get; init; }

    /// <summary>NFS share exported by the server.</summary>
    public string? Export { get; init; }

    /// <summary>Partage CIFS.</summary>
    public string? Share { get; init; }

    /// <summary>Subfolder of the CIFS share.</summary>
    public string? Subdir { get; init; }

    [JsonPropertyName("namespace")]
    public string? Namespace { get; init; }

    public string? Username { get; init; }
    public string? Fingerprint { get; init; }

    /// <summary>Nodes where the storage exists ("pve1,pve2"), absent: all.</summary>
    public string? Nodes { get; init; }

    public int? Disable { get; init; }
    public int? Shared { get; init; }

    public bool Accepts(string content) => (Content ?? "").Split(',', StringSplitOptions.TrimEntries).Contains(content, StringComparer.Ordinal);
}
