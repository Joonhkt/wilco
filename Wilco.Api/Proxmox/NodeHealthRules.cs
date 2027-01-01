using System.Text.Json;
using System.Text.Json.Serialization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Proxmox;

/// <summary>pvesr replication job: item of GET /cluster/replication (configuration) or of GET /nodes/{node}/replication (state).</summary>
internal sealed record PveReplicationJob
{
    /// <summary>"100-0": VMID and job number.</summary>
    public string Id { get; init; } = "";

    public int? Guest { get; init; }
    public string? Target { get; init; }
    public string? Source { get; init; }
    public string? Schedule { get; init; }

    [JsonPropertyName("disable")]
    public int? Disabled { get; init; }

    [JsonPropertyName("last_sync")]
    public long? LastSync { get; init; }

    [JsonPropertyName("last_try")]
    public long? LastTry { get; init; }

    [JsonPropertyName("fail_count")]
    public int? FailCount { get; init; }

    public string? Error { get; init => field = ErrorText.Short(value); }

    /// <summary>Maximum rate in MB/s (configuration).</summary>
    public double? Rate { get; init; }

    public string? Comment { get; init; }

    [JsonPropertyName("next_sync")]
    public long? NextSync { get; init; }

    /// <summary>Duration of the last run, in seconds.</summary>
    public double? Duration { get; init; }

    /// <summary>Process of the run in progress; absent: none.</summary>
    public int? Pid { get; init; }

    /// <summary>Removal requested ("local" or "full"): the job disappears at the next run.</summary>
    [JsonPropertyName("remove_job")]
    public string? RemoveJob { get; init; }
}

/// <summary>GET /nodes/{node}/disks/zfs/{pool}: the device tree of the pool, with their read, write and checksum errors.</summary>
internal sealed record PveZfsDetail
{
    public List<PveZfsVdev> Children { get; init; } = [];
}

internal sealed record PveZfsVdev
{
    /// <summary>Name as zpool status gives it (pool, mirror-0, sdb, ata-…-part3).</summary>
    public string? Name { get; init; }

    /// <summary>ONLINE, DEGRADED, FAULTED, UNAVAIL, OFFLINE, REMOVED.</summary>
    public string? State { get; init; }

    /// <summary>Note from zpool status ("too many errors", "was /dev/sdc").</summary>
    public string? Msg { get; init; }

    public long? Read { get; init; }
    public long? Write { get; init; }
    public long? Cksum { get; init; }
    public List<PveZfsVdev> Children { get; init; } = [];
}

/// <summary>Item of GET /nodes/{node}/disks/zfs.</summary>
internal sealed record PveZfsPool
{
    public string Name { get; init; } = "";

    /// <summary>ONLINE, DEGRADED, FAULTED, UNAVAIL, SUSPENDED…</summary>
    public string? Health { get; init; }

    // Page of a node: size, usage, fragmentation (%) and deduplication of the pool.
    public long? Size { get; init; }
    public long? Alloc { get; init; }
    public long? Free { get; init; }
    public int? Frag { get; init; }
    public double? Dedup { get; init; }
}

/// <summary>Item of GET /nodes/{node}/disks/list.</summary>
internal sealed record PveDisk
{
    public string DevPath { get; init; } = "";
    public string? Model { get; init; }
    public string? Serial { get; init; }

    /// <summary>hdd, ssd, nvme, usb, unknown.</summary>
    public string? Type { get; init; }

    /// <summary>SMART result: PASSED (ATA), OK (SCSI, NVMe), UNKNOWN (no SMART), otherwise a failure.</summary>
    public string? Health { get; init; }

    /// <summary>Remaining lifetime in % (100 = new; the Proxmox interface shows 100 - this value), or "N/A".</summary>
    public JsonElement? Wearout { get; init; }

    // Page of a node: size (bytes), manufacturer, usage seen by Proxmox (ZFS, LVM, partitions…), Ceph OSD (-1: none), rotation speed.
    public long? Size { get; init; }
    public string? Vendor { get; init; }
    public string? Used { get; init; }

    /// <summary>Stable name of the disk (/dev/disk/by-id/…), absent on an old Proxmox.</summary>
    [JsonPropertyName("by_id_link")]
    public string? ByIdLink { get; init; }

    [JsonPropertyName("osdid")]
    public int? OsdId { get; init; }

    /// <summary>OSDs held by the disk (null if none); numbers or text depending on the version, read without failing the list.</summary>
    [JsonPropertyName("osdid-list")]
    public JsonElement? OsdIdList { get; init; }

    /// <summary>WWN ("unknown" if Proxmox does not know it): with the serial number, identifies a same disk seen by several nodes.</summary>
    public string? Wwn { get; init; }

    /// <summary><see cref="OsdIdList" /> read: null if absent or empty.</summary>
    [JsonIgnore]
    public IReadOnlyList<int>? OsdIds => OsdIdList is { ValueKind: JsonValueKind.Array } list
        ? list.EnumerateArray()
            .Select(e => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var n) ? n
                : e.ValueKind == JsonValueKind.String && int.TryParse(e.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : -1)
            .Where(i => i >= 0).ToList() is { Count: > 0 } ids ? ids : null
        : null;

    /// <summary>Revolutions per minute (0 for an SSD); text or number depending on the version, read without failing the list.</summary>
    public JsonElement? Rpm { get; init; }

    /// <summary>OSD encrypted by Ceph (dm-crypt, ceph.encrypted tag of ceph-volume): 0 or 1, absent from a disk without an OSD.</summary>
    [JsonPropertyName("osdencrypted")]
    public JsonElement? OsdEncrypted { get; init; }
}

/// <summary>GET /nodes/{node}/disks/smart?disk=…: attributes (ATA) or text output (NVMe, SCSI) of smartctl.</summary>
internal sealed record PveDiskSmart
{
    public string? Type { get; init; }
    public string? Text { get; init; }
    public List<PveSmartAttribute> Attributes { get; init; } = [];
}

internal sealed record PveSmartAttribute
{
    public string? Name { get; init; }
    public string? Raw { get; init; }
}

/// <summary>Item of GET /nodes/{node}/disks/lvmthin (sizes in bytes).</summary>
internal sealed record PveLvmThinPool
{
    public string Lv { get; init; } = "";
    public string? Vg { get; init; }

    [JsonPropertyName("lv_size")]
    public long? LvSize { get; init; }

    public long? Used { get; init; }

    [JsonPropertyName("metadata_size")]
    public long? MetadataSize { get; init; }

    [JsonPropertyName("metadata_used")]
    public long? MetadataUsed { get; init; }
}

/// <summary>
///     Thresholds of a node's disks (SSD wear in % remaining, LVM-thin metadata from 0 to 1), read from the Health settings: the Health
///     page and the Disks tab of a node's page apply the same ones. The critical one is never less severe than the warning.
/// </summary>
internal sealed record DiskHealthThresholds(int WearoutWarning, int WearoutCritical, double MetadataWarning, double MetadataCritical)
{
    public static DiskHealthThresholds From(Func<SettingDefinition, long> integer)
    {
        var wearWarning = (int)integer(HealthSettings.SsdWearoutWarningPercent);
        var metadataWarning = integer(HealthSettings.LvmThinMetadataWarningPercent) / 100.0;
        return new DiskHealthThresholds(wearWarning, Math.Min(wearWarning, (int)integer(HealthSettings.SsdWearoutCriticalPercent)),
            metadataWarning, Math.Max(metadataWarning, integer(HealthSettings.LvmThinMetadataCriticalPercent) / 100.0));
    }

    /// <summary>Default values of the settings.</summary>
    public static DiskHealthThresholds Default { get; } = From(setting => SettingRules.AsInteger(setting, setting.Default));

    public HealthSeverity? Wearout(int? remaining) => NodeHealthRules.WearoutSeverity(remaining, WearoutWarning, WearoutCritical);

    public HealthSeverity? Metadata(double? ratio) => NodeHealthRules.MetadataSeverity(ratio, MetadataWarning, MetadataCritical);
}

/// <summary>
///     Node health checks (pure core, tested): pvesr replication, ZFS pools, SMART and disk wear, LVM-thin
///     metadata. Thresholds listed in docs/sante.md, given by the caller (Health settings, HealthSettings).
/// </summary>
internal static class NodeHealthRules
{
    /// <summary>Failed replications (consecutive failures or error), and active replications that are late (last sync too old); a job marked
    /// for removal no longer has to sync.</summary>
    public static (IReadOnlyList<PveReplicationJob> Failed, IReadOnlyList<PveReplicationJob> Late) Replication(IEnumerable<PveReplicationJob> jobs,
        DateTimeOffset now, int lateHours)
    {
        var active = jobs.Where(j => j.Disabled != 1).ToList();
        var failed = active.Where(j => j.FailCount > 0 || !string.IsNullOrWhiteSpace(j.Error)).ToList();
        var cutoff = now.AddHours(-lateHours).ToUnixTimeSeconds();
        var late = active.Except(failed).Where(j => string.IsNullOrEmpty(j.RemoveJob) && j.LastSync is > 0 && j.LastSync < cutoff).ToList();
        return (failed, late);
    }

    /// <summary>Targets where a replication of this VM has already synced (a copy exists), excluding its own node.</summary>
    public static IReadOnlyList<string> ReplicaTargets(IEnumerable<PveReplicationJob> jobs, int vmId, string guestNode) =>
        jobs.Where(j => j.Guest == vmId && j.Disabled != 1 && j.LastSync is > 0 && j.Target is { Length: > 0 } && j.Target != guestNode)
            .Select(j => j.Target!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>Has the pool counted read, write or checksum errors (one device of the tree is enough)?</summary>
    public static bool ZfsHasErrors(PveZfsDetail? detail) => detail is not null && detail.Children.Any(HasErrors);

    private static bool HasErrors(PveZfsVdev vdev) => vdev.Read > 0 || vdev.Write > 0 || vdev.Cksum > 0 || vdev.Children.Any(HasErrors);

    /// <summary>ONLINE: nothing; DEGRADED (redundancy lost): warning; any other state: critical.</summary>
    public static HealthSeverity? ZfsPool(string? health) => health?.Trim().ToUpperInvariant() switch
    {
        null or "" or "ONLINE" => null,
        "DEGRADED" => HealthSeverity.Warning,
        _ => HealthSeverity.Critical
    };

    /// <summary>PASSED / OK: nothing; UNKNOWN or absent (no SMART: virtual disk, RAID controller): nothing; otherwise critical.</summary>
    public static HealthSeverity? Smart(string? health) => health?.Trim().ToUpperInvariant() switch
    {
        null or "" or "PASSED" or "OK" or "UNKNOWN" => null,
        _ => HealthSeverity.Critical
    };

    /// <summary>Remaining lifetime (%), null if "N/A" or absent.</summary>
    public static int? Wearout(JsonElement? value) => Entities.Services.JsonRead.Double(value) is { } percent ? (int)Math.Round(percent) : null;

    /// <summary>Remaining lifetime at most <paramref name="critical" /> %: critical; at most <paramref name="warning" /> %: warning.</summary>
    public static HealthSeverity? WearoutSeverity(int? remaining, int warning, int critical) => remaining switch
    {
        null or < 0 => null,
        { } left when left <= critical => HealthSeverity.Critical,
        { } left when left <= warning => HealthSeverity.Warning,
        _ => null
    };

    /// <summary>Metadata fill of an LVM-thin pool (0..1), null if the size is unknown.</summary>
    public static double? MetadataRatio(PveLvmThinPool pool) =>
        pool.MetadataSize is > 0 ? (double)(pool.MetadataUsed ?? 0) / pool.MetadataSize.Value : null;

    /// <summary>
    ///     Average I/O wait (0..1) of the history points (rrddata "hour") since <paramref name="since" /> (Unix seconds); points
    ///     without a value (node off, collection gap) ignored; null if none.
    /// </summary>
    public static double? AverageIoWait(IEnumerable<PveNodeRrdSample> samples, long since)
    {
        var values = samples.Where(s => s.Time >= since && s.IoWait is { } v && double.IsFinite(v)).Select(s => s.IoWait!.Value).ToList();
        return values.Count == 0 ? null : values.Average();
    }

    /// <summary>Average I/O wait (0..1) of at least <paramref name="warning" />: warning; unknown: nothing.</summary>
    public static HealthSeverity? IoWaitSeverity(double? average, double warning) =>
        average is { } value && value >= warning ? HealthSeverity.Warning : null;

    /// <summary>
    ///     Share of swap used (0..1) at the last history point (rrddata "hour") that has a swap size; null: no swap or
    ///     no readable point.
    /// </summary>
    public static double? SwapRatio(IEnumerable<PveNodeRrdSample> samples) =>
        samples.Where(s => s.SwapTotal is > 0 && s.SwapUsed is { } used && double.IsFinite(used) && double.IsFinite(s.SwapTotal.Value))
            .OrderByDescending(s => s.Time).Select(s => s.SwapUsed!.Value / s.SwapTotal!.Value).Cast<double?>().FirstOrDefault();

    /// <summary>Swap used at least <paramref name="warning" /> (0..1): warning; unknown: nothing.</summary>
    public static HealthSeverity? SwapSeverity(double? ratio, double warning) =>
        ratio is { } value && value >= warning ? HealthSeverity.Warning : null;

    /// <summary>Fill (0..1) of at least <paramref name="critical" />: critical; of at least <paramref name="warning" />: warning.</summary>
    public static HealthSeverity? MetadataSeverity(double? ratio, double warning, double critical) => ratio switch
    {
        null => null,
        { } filled when filled >= critical => HealthSeverity.Critical,
        { } filled when filled >= warning => HealthSeverity.Warning,
        _ => null
    };
}
