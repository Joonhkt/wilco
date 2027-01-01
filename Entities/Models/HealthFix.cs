using Entities.Localization;

namespace Entities.Models;

/// <summary>
///     Diagnosis of a Health finding, read when the "Fix" window opens (<c>GET api/health/fix/{check}/{subject}</c>): the cause
///     found and the action wilco will take to fix it. Without an action (<see cref="Gesture" /> null), the window shows the cause and the explanation.
/// </summary>
public sealed record HealthFixDto
{
    public required string Check { get; init; }
    public string? Subject { get; init; }

    /// <summary>Datacenter or PBS of the finding (identifier of the Health block).</summary>
    public string? TargetId { get; init; }

    /// <summary>Cause found by the diagnosis, in one sentence.</summary>
    public required string Cause { get => ResourceTexts.InViewerLanguage(field)!; init; }

    /// <summary>Verb on the button ("Restart the OSD"); null: no action for this cause.</summary>
    public string? Gesture { get => ResourceTexts.InViewerLanguage(field); init; }

    public string? Icon { get; init; }

    /// <summary>What the action targets, repeated in the target card ("OSD 3 on pve2").</summary>
    public string? TargetLabel { get; init; }

    /// <summary>Reason that greys out the button (task still running, missing right); null: the action can go ahead.</summary>
    public string? Blocker { get => ResourceTexts.InViewerLanguage(field); init; }

    /// <summary>
    ///     The action already exists elsewhere in the application ("E" findings): the page opens its window directly, this response is only used
    ///     for the diagnosis. False: the action goes through <c>POST api/health/fix/{check}/{subject}</c>.
    /// </summary>
    public bool Existing { get; init; }

    /// <summary>The action deletes something: never done on its own, always ticked by hand.</summary>
    public bool Deletion { get; init; }

    /// <summary>Safe and reversible action, done on its own upon detection when "Safe actions done on their own" is on.</summary>
    public bool SafeAuto { get; init; }

    /// <summary>"Set up root 2FA": the window runs its three steps (QR code, verified code, recovery codes) through <c>api/health/root-totp</c>.</summary>
    public bool RootTotp { get; init; }

    /// <summary>"Accounts without 2FA" while root@pam has none: other accounts can be disabled (the window offers it next to the 2FA for root).</summary>
    public bool OtherAccounts { get; init; }

    /// <summary>
    ///     "Set up root 2FA" requires the maintenance SSH key and no online node has it: the row puts forward "Enforce 2FA on the
    ///     realm", which does not need it.
    /// </summary>
    public bool NoMaintenanceKey { get; init; }

    /// <summary>Number of accounts without 2FA other than root@pam (the "Set up root 2FA" action does not cover them); 0 outside this action.</summary>
    public int OtherAccountsCount { get; init; }

    /// <summary>
    ///     What the window showed (free disks, presented fingerprint), sent back as is with the action: the API refuses if the situation has
    ///     changed since. Null: the action does not depend on what was seen.
    /// </summary>
    public string? Shown { get; init; }

    /// <summary>Values to compare side by side before the action (stored and presented fingerprints of an IPMI); empty: nothing to compare.</summary>
    public IReadOnlyList<HealthFixComparisonDto> Comparisons { get; init; } = [];

    /// <summary>
    ///     Time zones tied for first place ("host-timezones") among which the window lets the person choose the target; <see cref="Shown" /> is the
    ///     one retained. Empty: a single majority time zone, nothing to choose.
    /// </summary>
    public IReadOnlyList<string> Zones { get; init; } = [];

    /// <summary>"Add the link" window: candidate networks, address of each node, preview of corosync.conf; null for the other actions.</summary>
    public HealthFixCorosyncDto? Corosync { get; init; }

    /// <summary>"Start" window (guest-left-off): the VM, since when it is off and during which operation; null for the other actions.</summary>
    public HealthFixLeftOffDto? LeftOff { get; init; }

    /// <summary>"Free up" window (storage-full): the storage and its old backups to tick; null for the other actions.</summary>
    public HealthFixReclaimDto? Reclaim { get; init; }

    /// <summary>Degraded ZFS pool: the pool tree, the faulted disk and the free disks; null for the other actions.</summary>
    public HealthFixZfsDto? Zfs { get; init; }

    /// <summary>Worn disk outside Ceph: attributes, estimated end and what "Prepare" will do; null for the other actions.</summary>
    public HealthFixWearDto? Wear { get; init; }

    /// <summary>"Enforce 2FA on the realm": realms to choose from, accounts of the realm without 2FA; null for the other actions.</summary>
    public HealthFixRealmDto? Realm { get; init; }

    /// <summary>"Add the node to the storage": the fleecing storage kept and its node list; null for the other actions.</summary>
    public HealthFixStorageNodesDto? StorageNodes { get; init; }

    /// <summary>Repositories node by node: current, target and subscription; empty for the other actions.</summary>
    public IReadOnlyList<HealthFixRepoRowDto> Repos { get; init; } = [];

    /// <summary>"Add a QDevice": hosts offered and nodes of the cluster; null for the other actions.</summary>
    public HealthFixQDeviceDto? QDevice { get; init; }

    /// <summary>"tasks-failed": failed migrations that can be retried; the page adds "Rerun the migration" when there are any.</summary>
    public int Migrations { get; init; }

    /// <summary>
    ///     Migrate a VM (busy node, iowait) with a local disk on a storage missing from the target: possible destination storages, to
    ///     choose in the window (sent back in <see cref="Shown" /> by <c>HealthFixArrival</c>); null: nothing to choose.
    /// </summary>
    public HealthFixArrivalDto? Arrival { get; init; }

    /// <summary>
    ///     "Spread the pools across sites": pools (one row each), rules to create, volume to move; the pace (one pool at a
    ///     time or all at once) is sent back in <see cref="Shown" />. Null: another action.
    /// </summary>
    public HealthFixPoolSitesDto? PoolSites { get; init; }

    /// <summary>"Reduce the ZFS ARC": current size and maximum, RAM, bounds and proposed maximum (GB, sent back in <see cref="Shown" />); null: another action.</summary>
    public HealthFixZfsArcDto? ZfsArc { get; init; }
}

/// <summary>
///     Realm on which to enforce 2FA: the chosen <paramref name="Realm" />, the realms offered (those of the accounts without 2FA), the
///     accounts of the realm without 2FA and, among them, those the log read never shows logged in (<paramref name="Never" />, to disable if ticked).
/// </summary>
public sealed record HealthFixRealmDto(string Realm, IReadOnlyList<HealthFixRealmChoiceDto> Realms, IReadOnlyList<string> Accounts, IReadOnlyList<string> Never);

/// <summary>Realm offered: name, type (pve, pam, ldap, ad) and Proxmox comment.</summary>
public sealed record HealthFixRealmChoiceDto(string Realm, string Type, string? Comment);

/// <summary>
///     Nodes added to a fleecing storage: the storage kept, the job, the list before and after (preview of storage.cfg).
/// </summary>
public sealed record HealthFixStorageNodesDto(string Storage, string Job, IReadOnlyList<string> Before, IReadOnlyList<string> After)
{
    /// <summary>Nodes that the action adds.</summary>
    public IReadOnlyList<string> Added => [.. After.Except(Before, StringComparer.Ordinal)];
}

/// <summary>
///     Degraded ZFS pool: the tree read by GET …/disks/zfs/{pool}, the faulted disk by name (<paramref name="Faulted" />), whether "Bring back
///     online" is possible (<paramref name="CanOnline" />: disk faulted by errors, zpool clear reopens it) and the free disks of the node.
/// </summary>
public sealed record HealthFixZfsDto(string Pool, IReadOnlyList<ZfsDeviceDto> Devices, string? Faulted, bool CanOnline, IReadOnlyList<ZfsSpareDto> Spares);

/// <summary>Row of a pool tree: name as given by zpool status, state, depth (0: the pool), errors (read + write + checksum).</summary>
public sealed record ZfsDeviceDto(string Name, string State, int Depth, long Errors, string? Detail);

/// <summary>Free disk offered as the new one: short name (sdg), stable by-id path, size, model; <paramref name="Refusal" />: greyed out and why.</summary>
public sealed record ZfsSpareDto(string Name, string? Path, long? Size, string? Model, string? Refusal);

/// <summary>
///     Worn disk outside Ceph: remaining life (%), reallocated sectors, writes (bytes), power-on hours (SMART, null if unreadable),
///     estimated end of life and steps of "Prepare the replacement" (nothing is erased or stopped).
/// </summary>
public sealed record HealthFixWearDto(string Disk, int? Life, long? Reallocated, long? Written, long? Hours, DateOnly? EndOfLife, IReadOnlyList<DiskPrepDto> Steps);

/// <summary>Step of "Prepare the replacement": ZFS pool (taken offline) or LVM volume; <paramref name="Refusal" />: impossible and why.</summary>
public sealed record DiskPrepDto(string Kind, string Name, string? Refusal);

/// <summary>
///     Full storage to free up: usage, warning threshold, space to free to get back below it
///     (<paramref name="Need" />, bytes), backups that can be deleted (<paramref name="Items" />, oldest first) and those kept
///     (<paramref name="Kept" />: the most recent of each VM, the protected ones), never offered. <paramref name="Backups" />: backup storage.
/// </summary>
public sealed record HealthFixReclaimDto(string Storage, string Node, bool Backups, long Used, long Total, int WarningPercent, long Need,
    IReadOnlyList<ReclaimBackupDto> Items, IReadOnlyList<ReclaimBackupDto> Kept);

/// <summary>
///     A backup of the storage: volume, VM (null: unknown), VM name, date (epoch), size (bytes), protected, and why it is
///     kept (<see cref="Entities.Services.StorageReclaimRules" />: the most recent, protected, without a VM; null: can be deleted).
/// </summary>
public sealed record ReclaimBackupDto(string VolId, int? VmId, string? Name, long CTime, long Size, bool Protected, string? Kept = null);

/// <summary>
///     Second corosync link chosen: the link added, the network selected among <paramref name="Networks" /> (common to all
///     the targeted nodes, excluding that of link 0), one row per node and the preview of what changes in corosync.conf (empty while an address is refused).
/// </summary>
public sealed record HealthFixCorosyncDto(int Link, string Network, IReadOnlyList<CorosyncNetworkDto> Networks, IReadOnlyList<CorosyncNodeDto> Nodes,
    IReadOnlyList<CorosyncDiffLineDto> Diff);

/// <summary>Candidate network: interface of the first node, network ("10.20.0.0/24"), interface comment and proposed address per node.</summary>
public sealed record CorosyncNetworkDto(string Interface, string Network, string? Comment, IReadOnlyDictionary<string, string> Addresses);

/// <summary>
///     A node: address of link 0, address of the added link, <paramref name="Reached" /> (answers from the other nodes; null: not tested) and
///     the reason for the refusal.
/// </summary>
public sealed record CorosyncNodeDto(string Node, string? Link0, string Address, bool? Reached, string? Refusal);

/// <summary>Line of the preview: <paramref name="Kind" /> "+" added, "-" removed, " " context, "~" break between two passages.</summary>
public sealed record CorosyncDiffLineDto(string Kind, string Text);

/// <summary>
///     A fingerprint in the "Accept the new certificate" window: <paramref name="Value" /> against <paramref name="Against" /> (the bytes that
///     differ are marked), at the date <paramref name="At" /> (pinning, or last seen for the new one, <paramref name="IsPresented" />).
/// </summary>
public sealed record HealthFixComparisonDto(string Label, string Value, string Against, DateTimeOffset? At, bool IsPresented);

/// <summary>
///     Body of a finding's action (<c>POST api/health/fix/{check}/{subject}</c>): what the window showed. In the body and not in the URL:
///     the ticked list of "Free up" (one volume per line) exceeds the URL length limit on a large storage.
/// </summary>
public sealed record HealthFixRequest
{
    public string? Shown { get; init; }
}

/// <summary>
///     ZFS ARC of a node to reduce: current size, allowed maximum and RAM (bytes), bounds of the chosen maximum and proposed maximum (whole GB),
///     root on ZFS (initramfs rebuilt).
/// </summary>
public sealed record HealthFixZfsArcDto(string Node, long Size, long CMax, long MemTotal, long MinGib, long MaxGib, long ProposedGib, bool RootOnZfs);

/// <summary>
///     VM left off by the application: its name, since when, and the operation that stopped it ("Restore no. 26C-42"; null: unknown). Rolled back
///     halfway: its disks may be from two different dates, to say before "Start".
/// </summary>
public sealed record HealthFixLeftOffDto(string Name, DateTimeOffset Since, string? During, bool RollbackHalfway = false);

/// <summary>Pools to spread across sites: each with its target rule and its volume, application rules to create, total volume to move.</summary>
public sealed record HealthFixPoolSitesDto(IReadOnlyList<CephPoolSpread> Pools, IReadOnlyList<string> Create, long Bytes);

/// <summary>Destination storage of a Health migration: target node, source storages missing from the target, possible storages (most free space first).</summary>
public sealed record HealthFixArrivalDto(string Node, IReadOnlyList<string> Missing, IReadOnlyList<StorageSummary> Storages);

/// <summary>"Add a QDevice": hosts offered for the qnetd and nodes of the cluster.</summary>
public sealed record HealthFixQDeviceDto(IReadOnlyList<HealthFixQHostDto> Hosts, IReadOnlyList<string> Nodes);

/// <summary>A host offered for the qnetd: identifier, name, kind ("PBS"), address, reason that greys it out (null: selectable).</summary>
public sealed record HealthFixQHostDto(string Id, string Name, string Kind, string Address, string? Blocker);

/// <summary>
///     A node in the repositories view: active repositories, target ("": unchanged, null: subscription unreadable, left as is), active subscription
///     (null: unreadable) and lines of the preview ("-" disabled, "+" enabled).
/// </summary>
public sealed record HealthFixRepoRowDto(string Node, string Current, string? Target, bool? Subscription, IReadOnlyList<string> Changes);
