using System.Text.Json.Serialization;

namespace Entities.Models;

// ------------------------------------------------------------------ HA: groups (PVE 8) and node affinity rules (PVE 9)

/// <summary>HA groups (PVE 8) or node affinity rules (PVE 9) of a datacenter, and its HA resources (VMs concerned in PVE 9).</summary>
public sealed record HaRulesDto
{
    /// <summary>PVE 9: affinity rules (/cluster/ha/rules); false: groups (PVE 8, /cluster/ha/groups).</summary>
    public bool UsesRules { get; init; }

    /// <summary>Groups or rules, with nodes and priorities; in PVE 9, NoFailback is true if none of its VMs comes back by itself.</summary>
    public IReadOnlyList<HaPlacementDto> Placements { get; init; } = [];

    /// <summary>HA resources of the datacenter ("vm:101"), offered as the VMs concerned by a rule.</summary>
    public IReadOnlyList<string> Resources { get; init; } = [];
}

/// <summary>Creation or change of an HA group (PVE 8) or a node affinity rule (PVE 9).</summary>
public sealed record HaRuleRequest
{
    public string Name { get; init; } = "";

    /// <summary>Selected nodes and their priority (higher = preferred).</summary>
    public IReadOnlyList<HaNodePriorityDto> Nodes { get; init; } = [];

    /// <summary>Restricted group (PVE 8) or strict rule (PVE 9): only on these nodes.</summary>
    public bool Strict { get; init; }

    /// <summary>Automatic return to the preferred node (PVE 8: no nofailback; PVE 9: failback of each VM of the rule).</summary>
    public bool Failback { get; init; } = true;

    /// <summary>PVE 9: HA resources of the rule ("vm:101").</summary>
    public IReadOnlyList<string> Resources { get; init; } = [];

    /// <summary>PVE 9: "node-affinity" (preferred nodes) or "resource-affinity" (keep together, separate); does not change after creation.</summary>
    public string Kind { get; init; } = HaRuleKinds.Node;

    /// <summary>Rule between resources: "positive" (keep together) or "negative" (separate). No "strict": Proxmox does not offer it.</summary>
    public string? Affinity { get; init; }

    /// <summary>PVE 9: comment of the rule (empty: removed).</summary>
    public string? Comment { get; init; }

    /// <summary>PVE 9: rule active; false: kept but without effect (disable=1).</summary>
    public bool Enabled { get; init; } = true;
}

/// <summary>Types of HA rules (PVE 9) and direction of a rule between resources, as Proxmox writes them.</summary>
public static class HaRuleKinds
{
    public const string Group = "group";
    public const string Node = "node-affinity";
    public const string Resource = "resource-affinity";
    public const string Together = "positive";
    public const string Apart = "negative";
}

// ------------------------------------------------------------------ Scheduled backups (/cluster/backup)

/// <summary>Which VMs a scheduled backup covers.</summary>
public enum BackupSelection
{
    /// <summary>All VMs (except excluded ones).</summary>
    All,

    /// <summary>A list of VMs.</summary>
    VmIds,

    /// <summary>The VMs of a pool.</summary>
    Pool
}

/// <summary>Scheduled backup of a datacenter (GET /cluster/backup).</summary>
public sealed record BackupJobDto
{
    public required string Id { get; init; }
    public bool Enabled { get; init; } = true;

    /// <summary>Proxmox calendar ("21:00", "mon..fri 02:30").</summary>
    public string? Schedule { get; init; }

    public string? Storage { get; init; }

    /// <summary>snapshot, suspend or stop; null: missing, the node's one (vzdump.conf, otherwise snapshot).</summary>
    public string? Mode { get; init; }

    /// <summary>0, gzip, lzo or zstd; null: missing, the node's one (vzdump.conf, otherwise none).</summary>
    public string? Compress { get; init; }

    public BackupSelection Selection { get; init; }
    public IReadOnlyList<int> VmIds { get; init; } = [];
    public IReadOnlyList<int> Excluded { get; init; } = [];
    public string? Pool { get; init; }

    /// <summary>Node the backup is limited to (null: all).</summary>
    public string? Node { get; init; }

    /// <summary>Retention (prune-backups); all null: the storage's one.</summary>
    public int? KeepLast { get; init; }

    public int? KeepDaily { get; init; }
    public int? KeepWeekly { get; init; }
    public int? KeepMonthly { get; init; }

    /// <summary>Retention read that the form does not show ("keep-hourly=24,keep-yearly=2", "keep-all=1"): kept when editing.</summary>
    public string? OtherRetention { get; init; }

    public string? NotesTemplate { get; init; }
    public string? Comment { get; init; }

    /// <summary>
    ///     Fleecing (PVE 8.2+, "fleecing: enabled=1,storage=…"): local storage the VM writes to during its backup, which slows it down less
    ///     (especially towards a distant PBS); null: without.
    /// </summary>
    public string? FleecingStorage { get; init; }

    /// <summary>
    ///     Address of the Proxmox email ("mailto"): in "auto" or "legacy-sendmail" mode, Proxmox sends it itself after each run, duplicating
    ///     wilco's backup email; null: without.
    /// </summary>
    public string? MailTo { get; init; }

    /// <summary>"notification-mode": auto, notification-system or legacy-sendmail; null: missing (auto).</summary>
    public string? NotificationMode { get; init; }

    /// <summary>Maximum rate in KiB/s ("bwlimit"); null: the node's one.</summary>
    public long? BwLimitKib { get; init; }

    /// <summary>"repeat-missed": a missed run (node powered off) is caught up at startup.</summary>
    public bool RepeatMissed { get; init; }

    /// <summary>Hourly retention ("keep-hourly" of prune-backups); null: without.</summary>
    public int? KeepHourly { get; init; }

    /// <summary>Next run announced by Proxmox.</summary>
    public DateTimeOffset? NextRun { get; init; }
}

/// <summary>Scheduled backups of a datacenter, with the backup storages and the pools offered in the form.</summary>
public sealed record BackupJobsDto
{
    public IReadOnlyList<BackupJobDto> Jobs { get; init; } = [];

    /// <summary>Storages that accept backups ("backup" content).</summary>
    public IReadOnlyList<string> Storages { get; init; } = [];

    public IReadOnlyList<string> Pools { get; init; } = [];

    /// <summary>Names of the declared PBS servers that are a VM of this datacenter: the PBS itself, never "not covered".</summary>
    public IReadOnlyList<string> PbsNames { get; init; } = [];

    /// <summary>Prefixes excluded from the coverage (Settings): a VM whose name starts with one of them is a test VM, never reported.</summary>
    public IReadOnlyList<string> SkippedPrefixes { get; init; } = [];

    /// <summary>Storages for VM disks ("images" content): fleecing writes to one of them.</summary>
    public IReadOnlyList<string> ImageStorages { get; init; } = [];

    /// <summary>The same ones, with their nodes and whether they are shared: only those present on all the hosts concerned are offered.</summary>
    public IReadOnlyList<FleecingStorageDto> FleecingStorages { get; init; } = [];

    /// <summary>Reading refused or impossible (token rights): the list is empty, this message says why.</summary>
    public string? Error { get; init; }
}

/// <summary>Creation or change of a scheduled backup.</summary>
public sealed record BackupJobRequest
{
    /// <summary>Identifier (creation only): letters, digits, hyphens.</summary>
    public string Id { get; init; } = "";

    public bool Enabled { get; init; } = true;
    public string Schedule { get; init; } = "";
    public string Storage { get; init; } = "";
    /// <summary>snapshot, suspend or stop; empty: not written, the node's one (vzdump.conf) applies.</summary>
    public string Mode { get; init; } = "snapshot";

    /// <summary>0, gzip, lzo or zstd; empty: not written, the node's one (vzdump.conf) applies.</summary>
    public string Compress { get; init; } = "zstd";

    public BackupSelection Selection { get; init; }
    public IReadOnlyList<int> VmIds { get; init; } = [];
    public IReadOnlyList<int> Excluded { get; init; } = [];
    public string? Pool { get; init; }
    public string? Node { get; init; }
    public int? KeepLast { get; init; }
    public int? KeepDaily { get; init; }
    public int? KeepWeekly { get; init; }
    public int? KeepMonthly { get; init; }
    public string? NotesTemplate { get; init; }
    public string? Comment { get; init; }

    /// <summary>Fleecing storage; null: without.</summary>
    public string? FleecingStorage { get; init; }

    /// <summary>Folder to create for fleecing (dir storage limited to the hosts concerned), just before the backup; null: none.</summary>
    public FleecingFolderRequest? NewFleecingFolder { get; init; }

    /// <summary>Removes the Proxmox email ("mailto", "mailnotification"): it duplicated wilco's (change only).</summary>
    public bool DropProxmoxMail { get; init; }

    /// <summary>"notification-mode": auto, notification-system or legacy-sendmail; empty: removed (auto); null: unchanged.</summary>
    public string? NotificationMode { get; init; }

    /// <summary>Maximum rate in KiB/s; 0: removed (the node's one); null: unchanged.</summary>
    public long? BwLimitKib { get; init; }

    /// <summary>Catch up a missed run; null: unchanged.</summary>
    public bool? RepeatMissed { get; init; }

    /// <summary>Hourly retention; 0: removed; null: unchanged (kept in the retention that the form does not show).</summary>
    public int? KeepHourly { get; init; }

    /// <summary>
    ///     Version of the backup this change starts from (<see cref="Services.BackupJobRules.Digest" />): refused if it was changed since; null: not
    ///     checked.
    /// </summary>
    public string? Digest { get; init; }
}

// ------------------------------------------------------------------ Datacenter options (/cluster/options)

/// <summary>
///     Cluster options (datacenter.cfg), as Proxmox keeps them; null (or empty list): missing, Proxmox uses its default
///     (ClusterOptionsRules.Defaults). Rates in KiB/s, like Proxmox.
/// </summary>
public sealed record ClusterOptionsValues
{
    /// <summary>"secure" (SSH tunnel), "insecure", null: default (secure).</summary>
    public string? MigrationType { get; init; }

    /// <summary>Network dedicated to migrations (CIDR), null: the cluster's one.</summary>
    public string? MigrationNetwork { get; init; }

    /// <summary>Rate limits in KiB/s (null: none).</summary>
    public long? BwDefault { get; init; }

    public long? BwMigration { get; init; }
    public long? BwMove { get; init; }
    public long? BwRestore { get; init; }
    public long? BwClone { get; init; }

    /// <summary>"ha": shutdown_policy (conditional, freeze, failover, migrate).</summary>
    public string? HaShutdownPolicy { get; init; }

    /// <summary>"crs": placement of HA VMs (basic, static, dynamic in PVE 9.1+); null: basic.</summary>
    public string? CrsHa { get; init; }

    /// <summary>"crs": ha-auto-rebalance (0/1, PVE 9.1+): HA moves VMs continuously when a node is too loaded.</summary>
    public bool? CrsAutoRebalance { get; init; }

    /// <summary>"crs": ha-rebalance-on-start (0/1).</summary>
    public bool? CrsRebalanceOnStart { get; init; }

    /// <summary>
    ///     "crs": sub-keys that wilco does not manage (ha-auto-rebalance*, future keys), sorted "key=value,…"; sent back as is when writing
    ///     (Proxmox replaces the whole property); null: none.
    /// </summary>
    public string? CrsOther { get; init; }

    /// <summary>"fencing": watchdog, hardware, both.</summary>
    public string? Fencing { get; init; }

    /// <summary>"next-id": lower (included), upper (excluded).</summary>
    public int? NextIdLower { get; init; }

    public int? NextIdUpper { get; init; }

    /// <summary>"tag-style": shape (full, circle, dense, none), ordering (config, alphabetical), case-sensitive, color-map (kept as is).</summary>
    public string? TagShape { get; init; }

    public string? TagOrdering { get; init; }
    public bool? TagCaseSensitive { get; init; }
    public string? TagColorMap { get; init; }

    /// <summary>"registered-tags": declared tags.</summary>
    public IReadOnlyList<string> RegisteredTags { get; init; } = [];

    /// <summary>"user-tag-access": user-allow (none, list, existing, free) and user-allow-list (kept as is).</summary>
    public string? UserTagAllow { get; init; }

    public IReadOnlyList<string> UserTagAllowList { get; init; } = [];

    /// <summary>"console": applet, vv, html5, xtermjs; null: automatic.</summary>
    public string? Console { get; init; }

    /// <summary>"keyboard": layout (fr, de-ch…); null: automatic.</summary>
    public string? Keyboard { get; init; }

    /// <summary>"email_from"; null: root@hostname.</summary>
    public string? EmailFrom { get; init; }

    /// <summary>"mac_prefix"; null: BC:24:11.</summary>
    public string? MacPrefix { get; init; }

    /// <summary>"max_workers"; null: 4.</summary>
    public int? MaxWorkers { get; init; }

    /// <summary>"description": cluster notes.</summary>
    public string? Description { get; init; }

    /// <summary>"http_proxy": proxy for Proxmox downloads (packages, images, ACME), "http://host:port"; null: without.</summary>
    public string? HttpProxy { get; init; }

    /// <summary>"replication": network (CIDR) for disk replication; null: the migration one.</summary>
    public string? ReplicationNetwork { get; init; }

    /// <summary>"replication": type (secure, insecure), read and kept as is (not shown).</summary>
    public string? ReplicationType { get; init; }
}

/// <summary>The seven groups of the Options tab: one card and one window each.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClusterOptionsGroup>))]
public enum ClusterOptionsGroup
{
    Migration,
    Bandwidth,
    Ha,
    NextId,
    Tags,
    Console,
    Misc
}

/// <summary>Options read, and the networks (CIDR) present on all online nodes: choices for the migration network.</summary>
public sealed record ClusterOptionsDto
{
    public ClusterOptionsValues Values { get; init; } = new();

    public IReadOnlyList<string> Networks { get; init; } = [];
}

/// <summary>
///     A group to write: the wanted values (those of the other groups are ignored); the API compares them with the options read again and
///     only sends the changed keys, "delete" for those reset to the default.
/// </summary>
public sealed record ClusterOptionsRequest
{
    public ClusterOptionsGroup Group { get; init; }

    public ClusterOptionsValues Values { get; init; } = new();

    /// <summary>
    ///     Values read when the window opened (optional): if the group has changed since (another tab, another person, Proxmox), the API refuses
    ///     instead of overwriting that change with a stale value.
    /// </summary>
    public ClusterOptionsValues? Seen { get; init; }
}
