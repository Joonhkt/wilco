using System.Text.Json;
using System.Text.Json.Serialization;
using Entities.Services;

namespace Wilco.Api.Proxmox;

// Raw models of the Proxmox VE API answers (/api2/json). Internal: they never leave the API,
// the controllers expose the DTOs of Entities. Proxmox booleans arrive as 0/1 (int).

/// <summary>GET /version.</summary>
internal sealed record PveVersion(string? Version, string? Release, string? RepoId);

/// <summary>Item of GET /cluster/status (cluster or node type).</summary>
internal sealed record PveClusterStatusItem
{
    public string Type { get; init; } = "";
    public string? Name { get; init; }
    public string? Ip { get; init; }
    public int? Online { get; init; }
    public int? Quorate { get; init; }
    public int? Nodes { get; init; }
    public int? Local { get; init; }
}

/// <summary>Element de GET /cluster/resources (node, qemu, lxc, storage...).</summary>
internal sealed record PveResource
{
    public string Id { get; init; } = "";
    public string Type { get; init; } = "";
    public string? Node { get; init; }
    public string? Status { get; init; }
    public int? VmId { get; init; }
    public string? Name { get; init; }
    public double? Cpu { get; init; }
    public double? MaxCpu { get; init; }
    public long? Mem { get; init; }
    public long? MaxMem { get; init; }
    public long? Disk { get; init; }
    public long? MaxDisk { get; init; }
    public long? Uptime { get; init; }
    public int? Template { get; init; }
    public string? HaState { get; init; }
    public string? Tags { get; init; }
    public string? Lock { get; init; }

    /// <summary>Resource pool of the VM / CT (absent if it is in no pool).</summary>
    public string? Pool { get; init; }

    /// <summary>Cumulative counters of a VM since its startup (bytes), read by the live view: the rate is their difference.</summary>
    public long? NetIn { get; init; }

    public long? NetOut { get; init; }
    public long? DiskRead { get; init; }
    public long? DiskWrite { get; init; }

    public string? Storage { get; init; }
    public string? PluginType { get; init; }
    public int? Shared { get; init; }
    public string? Content { get; init; }
}

/// <summary>GET /nodes/{node}/{qemu|lxc}/{vmid}/feature?feature=snapshot: 1 if all disks (and mount points) allow it.</summary>
internal sealed record PveGuestFeature
{
    public int? HasFeature { get; init; }
}

/// <summary>GET /nodes/{node}/{qemu|lxc}/{vmid}/status/current.</summary>
internal sealed record PveGuestStatus
{
    public string? Status { get; init; }
    public string? QmpStatus { get; init; }
    public string? Lock { get; init; }
    public PveHaInfo? Ha { get; init; }

    /// <summary>Balloon statistics (<c>total_mem</c>, <c>free_mem</c>…): present only if the guest driver answers.</summary>
    public System.Text.Json.JsonElement? Ballooninfo { get; init; }

    /// <summary>RAM currently given to the guest by the balloon (bytes).</summary>
    public long? Balloon { get; init; }

    /// <summary>Bytes written to the disks since the QEMU process started.</summary>
    public long? Diskwrite { get; init; }

    /// <summary>Version of the QEMU running the VM ("9.0.2"): present only when the VM is running.</summary>
    [JsonPropertyName("running-qemu")]
    public string? RunningQemu { get; init; }

    /// <summary>Machine of the running process ("pc-i440fx-9.0+pve0"): present only when the VM is running.</summary>
    [JsonPropertyName("running-machine")]
    public string? RunningMachine { get; init; }

    /// <summary>Seconds since the QEMU process started (reset to zero by a live migration).</summary>
    public long? Uptime { get; init; }
}

internal sealed record PveHaInfo
{
    public int? Managed { get; init; }
    public string? State { get; init; }
}

/// <summary>GET /nodes/{node}/tasks/{upid}/status.</summary>
internal sealed record PveTaskStatus
{
    public string? Status { get; init; }
    public string? ExitStatus { get; init => field = ErrorText.Short(value); }
    public string? Type { get; init; }
    public string? Id { get; init; }
    public string? User { get; init; }
    public long? StartTime { get; init; }
}

/// <summary>Item of GET /cluster/tasks or /nodes/{node}/tasks.</summary>
internal sealed record PveTaskListItem
{
    public string? Upid { get; init; }
    public string? Node { get; init; }
    public string? Type { get; init; }
    public string? Id { get; init; }
    public string? User { get; init; }
    public long? StartTime { get; init; }
    public long? EndTime { get; init; }
    public string? Status { get; init => field = ErrorText.Short(value); }
}

/// <summary>Line of GET /nodes/{node}/tasks/{upid}/log: whole, except what <see cref="AiExplainRules.RedactSecrets" /> hides.</summary>
internal sealed record PveTaskLogLine(int N, string? T)
{
    public string? T { get; init; } = T is null ? null : AiExplainRules.RedactSecrets(T);
}

/// <summary>Element de GET /nodes/{node}/{type}/{vmid}/snapshot.</summary>
internal sealed record PveSnapshot
{
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    public long? SnapTime { get; init; }
    public int? VmState { get; init; }
    public string? Parent { get; init; }
}

/// <summary>Element de GET /nodes/{node}/storage.</summary>
internal sealed record PveNodeStorage
{
    public string Storage { get; init; } = "";
    public string? Type { get; init; }
    public string? Content { get; init; }
    public int? Active { get; init; }
    public int? Enabled { get; init; }
    public int? Shared { get; init; }
    public long? Avail { get; init; }
    public long? Total { get; init; }
    public long? Used { get; init; }
}

/// <summary>Item of GET /cluster/backup: scheduled backup job (enabled missing = active).</summary>
internal sealed record PveBackupJob
{
    public string Id { get; init; } = "";
    public int? Enabled { get; init; }
    public string? Storage { get; init; }
    public int? All { get; init; }
    public string? Vmid { get; init; }
    public string? Exclude { get; init; }
    public string? Pool { get; init; }
    public string? Node { get; init; }

    public BackupJobInfo ToInfo() =>
        new(Id, Enabled != 0, Storage, All == 1, BackupJobRules.ParseIds(Vmid), BackupJobRules.ParseIds(Exclude), Pool, Node);
}

/// <summary>Element de GET /nodes/{node}/storage/{storage}/content.</summary>
internal sealed record PveStorageContent
{
    public string VolId { get; init; } = "";
    public long? CTime { get; init; }
    public long? Size { get; init; }
    public string? Format { get; init; }
    public string? Notes { get; init; }
    public int? Protected { get; init; }
    public int? VmId { get; init; }
    public JsonElement? Verification { get; init; }

    /// <summary>PBS: fingerprint of the key of an encrypted backup, or "1"; absent: unencrypted.</summary>
    public JsonElement? Encrypted { get; init; }
}

/// <summary>POST /nodes/{node}/{qemu|lxc}/{vmid}/vncproxy (websocket=1): port and ticket of the VNC session.</summary>
internal sealed record PveVncProxy
{
    // Proxmox returns the port sometimes as a number, sometimes as text.
    [System.Text.Json.Serialization.JsonNumberHandling(System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString)]
    public int Port { get; init; }

    public string Ticket { get; init; } = "";
    public string? Upid { get; init; }
    public string? User { get; init; }

    /// <summary>The ticket is never displayed, even in a log.</summary>
    public override string ToString() => $"{nameof(PveVncProxy)} {{ Port = {Port}, Upid = {Upid}, Ticket = *** }}";
}

/// <summary>GET /nodes/{node}/qemu/{vmid}/migrate (preconditions).</summary>
internal sealed record PveMigratePrecondition
{
    public int? Running { get; init; }

    [JsonPropertyName("allowed_nodes")]
    public List<string>? AllowedNodes { get; init; }

    [JsonPropertyName("not_allowed_nodes")]
    public JsonElement? NotAllowedNodes { get; init; }

    [JsonPropertyName("local_disks")]
    public List<PveLocalDisk>? LocalDisks { get; init; }

    [JsonPropertyName("local_resources")]
    public List<string>? LocalResources { get; init; }
}

internal sealed record PveLocalDisk
{
    public string? VolId { get; init; }
    public string? DriveName { get; init; }
    public long? Size { get; init; }
    public int? Cdrom { get; init; }

    [JsonPropertyName("is_unused")]
    public int? IsUnused { get; init; }

    /// <summary>RAM state of a snapshot: Proxmox does not count it as a disk to copy.</summary>
    [JsonPropertyName("is_vmstate")]
    public int? IsVmState { get; init; }

    /// <summary>0: disk left out of the replication ("replicate=0"); absent on old versions.</summary>
    public int? Replicate { get; init; }

    /// <summary>Snapshots that cover this volume ("{ "avant-maj": 1 }").</summary>
    [JsonPropertyName("referenced_in_snapshot")]
    public Dictionary<string, JsonElement>? ReferencedInSnapshot { get; init; }
}

/// <summary>Element de GET /cluster/ha/resources.</summary>
internal sealed record PveHaResource
{
    public string Sid { get; init; } = "";
    public string? State { get; init; }
    public string? Group { get; init; }
    public string? Comment { get; init; }
    public string? Type { get; init; }

    /// <summary>Absent if not set (Proxmox takes 1).</summary>
    [JsonPropertyName("max_restart")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public int? MaxRestart { get; init; }

    [JsonPropertyName("max_relocate")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public int? MaxRelocate { get; init; }

    /// <summary>PVE 9: return to the preferred node (0/1); absent if not set.</summary>
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public int? Failback { get; init; }
}

/// <summary>Element de GET /cluster/ha/status/current.</summary>
internal sealed record PveHaStatusItem
{
    public string? Id { get; init; }
    public string? Type { get; init; }
    public string? Sid { get; init; }
    public string? Node { get; init; }
    public string? State { get; init; }

    [JsonPropertyName("crm_state")]
    public string? CrmState { get; init; }

    /// <summary>State requested from the manager (started, stopped, disabled…), read again before a removal from HA.</summary>
    [JsonPropertyName("request_state")]
    public string? RequestState { get; init; }

    /// <summary>State text (master, LRM: "pve1 (active, …)").</summary>
    public string? Status { get; init; }

    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public int? Quorate { get; init; }
}

/// <summary>Point de GET /nodes/{node}/{type}/{vmid}/rrddata.</summary>
internal sealed record PveRrdPoint
{
    public long Time { get; init; }
    public double? Cpu { get; init; }
    public double? MaxCpu { get; init; }
    public double? Mem { get; init; }
    public double? MaxMem { get; init; }
    public double? NetIn { get; init; }
    public double? NetOut { get; init; }
    public double? DiskRead { get; init; }
    public double? DiskWrite { get; init; }

    /// <summary>PSI "some" CPU pressure in % of time (pressurecpusome), Proxmox VE 9 only.</summary>
    public double? PressureCpuSome { get; init; }
}

/// <summary>Point of GET /nodes/{node}/rrddata (node: memused / memtotal, not mem / maxmem).</summary>
internal sealed record PveNodeRrdPoint
{
    public long Time { get; init; }
    public double? Cpu { get; init; }
    public double? MaxCpu { get; init; }
    public double? MemUsed { get; init; }
    public double? MemTotal { get; init; }
    public double? RootUsed { get; init; }
    public double? RootTotal { get; init; }

    /// <summary>I/O wait (IO delay), fraction of CPU time.</summary>
    public double? Iowait { get; init; }
}

/// <summary>Point of GET /nodes/{node}/storage/{storage}/rrddata: storage usage (bytes).</summary>
internal sealed record PveStorageRrdPoint
{
    public long Time { get; init; }
    public double? Used { get; init; }
    public double? Total { get; init; }
}

/// <summary>Item of GET /nodes/{node}/apt/update (capitalised fields on the Proxmox side, read case-insensitively).</summary>
internal sealed record PveAptPackage
{
    public string Package { get; init; } = "";
    public string? OldVersion { get; init; }
    public string? Version { get; init; }
    public string? Title { get; init; }

    /// <summary>Origin repository ("Proxmox", "Debian", "trixie-security"): a security repository marks an urgent fix.</summary>
    public string? Origin { get; init; }
}

/// <summary>Element de GET /nodes/{node}/certificates/info.</summary>
internal sealed record PveCertificate
{
    public string? Filename { get; init; }
    public string? Subject { get; init; }
    public long? NotAfter { get; init; }
    public string? Fingerprint { get; init; }
}

/// <summary>Item of GET /nodes/{node}/ceph/pool (autoscaler fields absent if its module is not active).</summary>
internal sealed record PveCephPool
{
    [JsonPropertyName("pool_name")]
    public string Name { get; init; } = "";

    /// <summary>replicated, erasure (Proxmox 7.2 and later).</summary>
    public string? Type { get; init; }

    [JsonPropertyName("crush_rule")]
    public int? CrushRule { get; init; }

    [JsonPropertyName("crush_rule_name")]
    public string? CrushRuleName { get; init; }

    /// <summary>PGs targeted by the autoscaler.</summary>
    [JsonPropertyName("pg_num_final")]
    public int? PgNumFinal { get; init; }

    /// <summary>target_size_bytes of the pool (data before replication).</summary>
    [JsonPropertyName("target_size")]
    public long? TargetSize { get; init; }

    /// <summary>Output of "ceph osd pool autoscale-status" for this pool (raw_used_rate...).</summary>
    [JsonPropertyName("autoscale_status")]
    public JsonElement? AutoscaleStatus { get; init; }

    /// <summary>Applications : objet { "rbd": {} }.</summary>
    [JsonPropertyName("application_metadata")]
    public JsonElement? Applications { get; init; }

    public int? Size { get; init; }

    [JsonPropertyName("min_size")]
    public int? MinSize { get; init; }

    [JsonPropertyName("pg_num")]
    public int? PgNum { get; init; }

    [JsonPropertyName("pg_autoscale_mode")]
    public string? Autoscale { get; init; }

    [JsonPropertyName("bytes_used")]
    public long? BytesUsed { get; init; }

    [JsonPropertyName("percent_used")]
    public double? PercentUsed { get; init; }

    [JsonPropertyName("target_size_ratio")]
    public double? TargetSizeRatio { get; init; }

    /// <summary>Size quota (bytes) read through the SSH key, not through Proxmox: null as long as it is not read, 0: no quota.</summary>
    [JsonIgnore]
    public long? QuotaBytes { get; init; }
}
