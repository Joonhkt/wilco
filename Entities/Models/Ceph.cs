using System.Text.Json.Serialization;
using Entities.Constants;
using Entities.Services;

namespace Entities.Models;

/// <summary>Advice on the PG count of a pool (corrected like the Ceph autoscaler).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CephPgAdvice>))]
public enum CephPgAdvice
{
    /// <summary>pg_num within a factor of 2 of the recommendation.</summary>
    Ok,

    /// <summary>Recommendation at least double pg_num.</summary>
    Increase,

    /// <summary>Recommendation at least quadruple: large backfill, to be done in stages.</summary>
    StrongIncrease,

    /// <summary>Recommendation at most half of pg_num.</summary>
    Decrease,

    /// <summary>No recommendation (internal Ceph pool, no OSD for its CRUSH rule).</summary>
    Unknown
}

/// <summary>Datacenter, presence of Ceph and summary taken from its status (Ceph card of the datacenter page, Datacenters page, widget, palette).</summary>
public sealed record CephDatacenterDto
{
    public required DatacenterRef Datacenter { get; init; }

    /// <summary>Ceph installed and configured by Proxmox (pveceph) on a joined node.</summary>
    public bool Installed { get; init; }

    /// <summary>HEALTH_OK, HEALTH_WARN, HEALTH_ERR (null if Ceph could not be read).</summary>
    public string? Health { get; init; }

    /// <summary>Reason if the presence of Ceph could not be checked (datacenter unreachable, rights).</summary>
    public string? Error { get; init; }

    /// <summary>
    ///     Presence cannot be checked (<see cref="Error" />, entry node rebooted) but Ceph was seen installed at the last successful reading: a
    ///     read error never becomes "no Ceph".
    /// </summary>
    public bool KnownInstalled { get; init; }

    /// <summary>Raw capacity (pgmap of the status), null if Ceph could not be read (Ceph widget of the dashboard).</summary>
    public CephCapacityDto? Capacity { get; init; }

    /// <summary>OSDs up / in out of the total (osdmap of the status), null if Ceph could not be read: Ceph card of the datacenter page.</summary>
    public CephOsdCountsDto? Osds { get; init; }

    /// <summary>Placement groups (pgmap of the status).</summary>
    public int PgsTotal { get; init; }

    /// <summary>"active+clean" placement groups.</summary>
    public int PgsClean { get; init; }

    /// <summary>
    ///     Placement groups that have all their copies (healthy or only misplaced), null in a summary older than this field: the "Degraded"
    ///     health is read from it (<see cref="Entities.Services.CephHealthLevel" />).
    /// </summary>
    public int? PgsComplete { get; init; }

    /// <summary>Monitors out of quorum (health on screen: <see cref="Entities.Services.CephHealthLevel" />).</summary>
    public int MonsDown { get; init; }

    /// <summary>Active checks that are not muted (what Ceph counts in its status).</summary>
    public int Alerts { get; init; }

    /// <summary>Flags set (noout…), mentioned by the OSDMAP_FLAGS alert of the status.</summary>
    public IReadOnlyList<string> Flags { get; init; } = [];
}

/// <summary>Ceph view of a datacenter (Ceph page): status and alerts, capacity, pools, OSDs, MON / MGR, PGs and flags.</summary>
public sealed record CephOverviewDto
{
    public required DatacenterRef Datacenter { get; init; }
    public DateTimeOffset CheckedAt { get; init; }

    /// <summary>False if Proxmox does not have Ceph on this datacenter (external Ceph or none): this is not an error.</summary>
    public bool Installed { get; init; }

    /// <summary>Reason if Ceph is installed but unreadable (datacenter unreachable, token rights, Ceph not responding).</summary>
    public string? Error { get; init; }

    public bool Available => Installed && Error is null;

    /// <summary>Queried node (links to the Proxmox interface).</summary>
    public string? Node { get; init; }

    /// <summary>Version name of the monitors (reef, squid...).</summary>
    public string? Release { get; init; }

    /// <summary>Ceph versions of the hosts: several during an update.</summary>
    public IReadOnlyList<string> Versions { get; init; } = [];

    /// <summary>HEALTH_OK, HEALTH_WARN or HEALTH_ERR.</summary>
    public string? Health { get; init; }

    /// <summary>Active checks (ceph health detail), errors first; the muted ones are marked.</summary>
    public IReadOnlyList<CephCheckDto> Checks { get; init; } = [];

    public CephCapacityDto? Capacity { get; init; }

    /// <summary>All pools, internal ones included (.mgr), with the PG calculation.</summary>
    public IReadOnlyList<CephPoolDto> Pools { get; init; } = [];

    public CephOsdCountsDto Osds { get; init; } = new();
    public IReadOnlyList<CephOsdHostDto> Hosts { get; init; } = [];
    public IReadOnlyList<CephMonDto> Monitors { get; init; } = [];
    public CephManagersDto Managers { get; init; } = new();
    public CephPgSummaryDto Pgs { get; init; } = new();

    /// <summary>Flags set on the cluster (noout, norebalance...).</summary>
    public IReadOnlyList<CephFlagDto> Flags { get; init; } = [];

    /// <summary>Network encryption (msgr2); null: modes not read (old Proxmox, rights).</summary>
    public CephNetworkEncryptionDto? Network { get; init; }

    /// <summary>Target PGs per OSD for the recommendations.</summary>
    public int TargetPgPerOsd { get; init; }

    /// <summary>OSDs counted per CRUSH rule (device class); false: rules or tree unreadable, all OSDs counted.</summary>
    public bool OsdsByRule { get; init; }

    /// <summary>Rules of the CRUSH map (CRUSH rules tab); empty: map unreadable.</summary>
    public IReadOnlyList<CephCrushRuleDto> CrushRules { get; init; } = [];

    /// <summary>Roots of the CRUSH tree, their levels and disk classes; empty: tree unreadable.</summary>
    public IReadOnlyList<CephCrushRootDto> CrushRoots { get; init; } = [];

    /// <summary>Parts not read and why (OSD tree, flags, CRUSH rules): the page says so instead of displaying an empty block.</summary>
    public IReadOnlyList<string> Unread { get; init; } = [];
}

/// <summary>Active Ceph health check (ceph health detail): OSD_DOWN, PG_DEGRADED...</summary>
public sealed record CephCheckDto
{
    public required string Code { get; init; }

    /// <summary>HEALTH_WARN or HEALTH_ERR.</summary>
    public string Severity { get; init; } = CephHealth.Warn;

    /// <summary>Ceph summary message (in English, as Ceph writes it).</summary>
    public required string Message { get; init; }

    /// <summary>Number of items affected (OSDs, PGs...), if Ceph gives it.</summary>
    public int? Count { get; init; }

    public IReadOnlyList<string> Details { get; init; } = [];

    /// <summary>Muted (ceph health mute): Ceph ignores it in its overall status.</summary>
    public bool Muted { get; init; }
}

/// <summary>Raw capacity of the cluster (pgmap of ceph status), replication included.</summary>
public sealed record CephCapacityDto
{
    public long Total { get; init; }
    public long Used { get; init; }
    public long Available { get; init; }

    /// <summary>Stored data, before replication (data_bytes); 0 if Ceph does not give it.</summary>
    public long Stored { get; init; }

    /// <summary>Copies kept of each data item, averaged over the pools by their data; null if the pools are not read.</summary>
    public double? Copies { get; init; }

    /// <summary>"nearfull" threshold of an OSD: Ceph default value (the Proxmox API does not give the cluster's one).</summary>
    public double NearfullRatio { get; init; } = 0.85;

    /// <summary>"backfillfull" threshold (no more rebuild towards the OSD): Ceph default value.</summary>
    public double BackfillfullRatio { get; init; } = 0.90;

    /// <summary>"full" threshold (writes blocked): Ceph default value.</summary>
    public double FullRatio { get; init; } = 0.95;

    public double UsedRatio => Total <= 0 ? 0 : Math.Clamp((double)Used / Total, 0, 1);
}

/// <summary>Compteurs d'OSD (osdmap).</summary>
public sealed record CephOsdCountsDto
{
    public int Total { get; init; }
    public int Up { get; init; }
    public int In { get; init; }
    public int Down => Math.Max(0, Total - Up);
    public int Out => Math.Max(0, Total - In);
}

/// <summary>Host of the CRUSH tree and its OSDs.</summary>
public sealed record CephOsdHostDto
{
    public required string Name { get; init; }

    /// <summary>Ceph version of the host.</summary>
    public string? Version { get; init; }

    /// <summary>Site of the host (CRUSH bucket of type datacenter above it); null: outside any site.</summary>
    public string? Site { get; init; }

    /// <summary>Zone of the host (room, rack: CRUSH bucket of type room above it, under its site); null: none.</summary>
    public string? Zone { get; init; }

    public IReadOnlyList<CephOsdDto> Osds { get; init; } = [];
}

/// <summary>OSD of the tree (GET /nodes/{node}/ceph/osd).</summary>
public sealed record CephOsdDto
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public string? Host { get; init; }

    /// <summary>Device class: ssd, hdd, nvme...</summary>
    public string? DeviceClass { get; init; }

    /// <summary>up, down, destroyed; unknown if Proxmox did not give it.</summary>
    public string Status { get; init; } = "unknown";

    public bool Up => Status == "up";
    public bool In { get; init; }

    /// <summary>Usage, fraction 0..1 (null if Ceph did not give it).</summary>
    public double? UsedRatio { get; init; }

    public long? Total { get; init; }
    public long? Used { get; init; }
    public int? Pgs { get; init; }
    public double? ApplyLatencyMs { get; init; }
    public double? CommitLatencyMs { get; init; }

    /// <summary>
    ///     Stable latency: median of this reading and of the last background readings (a "ceph osd perf" reading jumps by 20 to 60 ms from one
    ///     second to the next); this is the one that Health and the Ceph page compare with the slow OSD threshold. null without a reading.
    /// </summary>
    public double? SteadyLatencyMs { get; init; }

    public double? CrushWeight { get; init; }
    public double? Reweight { get; init; }
    public string? Version { get; init; }

    /// <summary>bluestore or filestore.</summary>
    public string? Store { get; init; }

    /// <summary>bluestore device given by Proxmox (blfsdev: /dev/sdb, or /dev/dm-… behind LVM), null if it does not give it.</summary>
    public string? Device { get; init; }
}

/// <summary>Monitor (MON) and its place in the quorum.</summary>
public sealed record CephMonDto
{
    public required string Name { get; init; }
    public int? Rank { get; init; }
    public string? Address { get; init; }
    public bool InQuorum { get; init; }
}

/// <summary>Managers (MGR): the active one and the standby ones.</summary>
public sealed record CephManagersDto
{
    public string? Active { get; init; }
    public bool Available { get; init; }
    public IReadOnlyList<string> Standbys { get; init; } = [];

    /// <summary>Number of standby MGRs, even when Ceph does not give their name.</summary>
    public int StandbyCount { get; init; }
}

/// <summary>Placement groups: distribution by state, rebuild in progress, client I/O.</summary>
public sealed record CephPgSummaryDto
{
    public int Total { get; init; }

    /// <summary>Distribution by state (active+clean, active+undersized+degraded...), most frequent first.</summary>
    public IReadOnlyList<CephPgStateDto> States { get; init; } = [];

    public long DegradedObjects { get; init; }
    public long DegradedTotal { get; init; }
    public long MisplacedObjects { get; init; }
    public long MisplacedTotal { get; init; }

    /// <summary>Objects with no reachable up-to-date copy ("unfound"): writes to them are blocked.</summary>
    public long UnfoundObjects { get; init; }

    public long RecoveringBytesPerSecond { get; init; }
    public long RecoveringObjectsPerSecond { get; init; }
    public long ReadBytesPerSecond { get; init; }
    public long WriteBytesPerSecond { get; init; }
    public long ReadOpsPerSecond { get; init; }
    public long WriteOpsPerSecond { get; init; }

    /// <summary>Long operations tracked by Ceph (global recovery, OSD evacuation...).</summary>
    public IReadOnlyList<CephProgressDto> Progress { get; init; } = [];

    /// <summary>Healthy PGs: "active+clean", background verification included (scrubbing, deep, snaptrim, see CephPgStates).</summary>
    public int Clean => States.Where(s => CephPgStates.IsClean(s.State)).Sum(s => s.Count);

    /// <summary>PGs that have all their copies: healthy or only misplaced (see <see cref="CephPgStates.IsComplete" />).</summary>
    public int Complete => States.Where(s => CephPgStates.IsComplete(s.State)).Sum(s => s.Count);
}

public sealed record CephPgStateDto
{
    public required string State { get; init; }
    public int Count { get; init; }
}

/// <summary>Operation in progress tracked by Ceph (progress events).</summary>
public sealed record CephProgressDto
{
    public required string Message { get; init; }

    /// <summary>Avancement, fraction 0..1.</summary>
    public double Progress { get; init; }
}

/// <summary>Flag set on the cluster (ceph osd set ...).</summary>
public sealed record CephFlagDto
{
    public required string Name { get; init; }

    /// <summary>Description given by Proxmox (in English), if known.</summary>
    public string? Description { get; init; }
}

/// <summary>"Apply" the suggested PG count of a pool (Ceph and PG report).</summary>
public sealed record CephPgRequest
{
    public int PgNum { get; init; }
}

/// <summary>"Ceph paused" flag: set or not (noout, norebalance; nobackfill, norecover as an advanced option).</summary>
public sealed record CephPauseFlagDto
{
    public required string Name { get; init; }
    public bool Set { get; init; }

    /// <summary>Advanced option (nobackfill, norecover): also stops the rebuild of missing copies.</summary>
    public bool Advanced { get; init; }

    /// <summary>Description given by Proxmox (in English), if known.</summary>
    public string? Description { get; init; }
}

/// <summary>"Ceph paused" for a datacenter: current pause flags, other flags set, what prevents acting.</summary>
public sealed record CephPauseDto
{
    public required DatacenterRef Datacenter { get; init; }
    public bool Installed { get; init; }

    /// <summary>Ceph or its flags unreadable: the reason.</summary>
    public string? Error { get; init; }

    /// <summary>Pause flags, in order (noout, norebalance, nobackfill, norecover).</summary>
    public IReadOnlyList<CephPauseFlagDto> Flags { get; init; } = [];

    /// <summary>At least one pause flag set: banner on the Ceph page, "Resume" offered.</summary>
    public bool Paused { get; init; }

    /// <summary>Other flags set (noscrub…), left as they are.</summary>
    public IReadOnlyList<string> OtherFlags { get; init; } = [];

    /// <summary>Ceph operation in progress (maintenance, OSD, Configure Ceph): nothing can be changed while it holds.</summary>
    public string? Blocked { get; init; }

    /// <summary>noout is set but not by wilco: the end of the maintenance asks whether to keep or remove it.</summary>
    public bool AskNoout { get; init; }

    /// <summary>Wait (seconds) for the keep / remove noout choice before "keep" is assumed (setting <c>ceph.pause.noout-question.attente</c>).</summary>
    public int NooutQuestionSeconds { get; init; }
}

/// <summary>"Pause" (noout + norebalance, and nobackfill + norecover if <see cref="Advanced" />) or "Resume" (all removed).</summary>
public sealed record CephPauseRequest
{
    public bool Pause { get; init; } = true;
    public bool Advanced { get; init; }

    /// <summary>A single flag (noscrub, noup…) set (<see cref="Pause" /> true) or removed (false), instead of the maintenance.</summary>
    public string? Flag { get; init; }

    /// <summary>
    ///     Resume only, when <see cref="CephPauseDto.AskNoout" />: true, noout is removed with the other flags; false or missing, it is
    ///     kept (default); ignored otherwise (noout set by wilco: removed without asking).
    /// </summary>
    public bool? RemoveNoout { get; init; }

    /// <summary>The "keep" comes from the wait having elapsed without a choice (the window sends it): the audit says so.</summary>
    public bool NooutAnsweredByDefault { get; init; }
}

/// <summary>Autoscaler mode of a pool (on, warn, off).</summary>
public sealed record CephAutoscaleRequest
{
    public string Mode { get; init; } = "";
}

/// <summary>Size quota of a pool, in bytes (0: removed).</summary>
public sealed record CephQuotaRequest
{
    public long Bytes { get; init; }
}

/// <summary>Deep scrub of a PG (<see cref="Pg" />) or of all PGs of a pool (<see cref="Pool" />): one of the two.</summary>
public sealed record CephScrubRequest
{
    public string? Pg { get; init; }
    public string? Pool { get; init; }
}

/// <summary>Repair of a damaged PG.</summary>
public sealed record CephPgRepairRequest
{
    public string Pg { get; init; } = "";
}
