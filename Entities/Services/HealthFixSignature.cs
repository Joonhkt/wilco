using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     What the passkey signs for one fix of the Health page: the number of this fix alone, on the objects it names. Deduced from the diagnosis
///     (<see cref="HealthFixDto" />: check, icon, what the window sends back), never from its texts, which are translated.
/// </summary>
public static class HealthFixSignature
{
    /// <summary>"net-keep" is asked again while the node still applies its network: apply, then these.</summary>
    private const int MtuCallsPerNode = 8;

    private const string UpdateIcon = "bi-arrow-repeat";

    /// <summary>Signs nothing, hence refused: a fix unknown here, or an object expected and not chosen or not read, never the whole datacenter instead.</summary>
    private static readonly PasskeyPlan _Nothing = new([], [], 1);

    /// <summary><paramref name="shown" />: what the window sends back with the action (choice of disk, ticked accounts…).</summary>
    public static PasskeyPlan Of(HealthFixDto fix, string? shown, EndpointKind kind = EndpointKind.Pve)
    {
        ArgumentNullException.ThrowIfNull(fix);
        var subject = fix.Subject ?? "";
        // "pve1/tank": the node, when the point names one.
        var node = subject.Split('/')[0];
        return fix.Check switch
        {
            // Key script too old: the action shown is its update, whatever the point.
            "node-boot-space" or "node-kernels" or "node-peak-disk" or "node-zfs-arc" or "corosync-single-link" or "corosync-missing-link" or "ceph.mon_disk_low"
                when fix.Icon == UpdateIcon => OnNodes(AuditActions.NodeSshScript, Lines(fix.TargetLabel)),

            "node-boot-space" or "node-kernels" or "node-peak-disk" => OnNodes(AuditActions.NodeDiskClean, [subject]),
            // Cleaned, then its monitor compacted.
            "ceph.mon_disk_low" => OnNodes(AuditActions.NodeDiskClean, Items(shown), 2),
            "node-zfs-arc" => OnNodes(AuditActions.NodeZfsArc, [subject]),
            "host-timezones" => OnNodes(AuditActions.NodeSetup, Lines(fix.TargetLabel)),
            "service-failed" => OnNodes(AuditActions.NodeServiceRestart, [node]),
            "corosync-link-down" => OnNodes(AuditActions.CorosyncRestart, [node]),
            "quorum-qdevice" => OnNodes(AuditActions.QDeviceRestart, Items(shown)),
            // Written on the first node, Proxmox copies it to the others.
            "corosync-single-link" or "corosync-missing-link" =>
                OnNodes(AuditActions.CorosyncLink, (fix.Corosync?.Nodes ?? []).Select(n => n.Node).Order(StringComparer.Ordinal).Take(1)),
            // "9000;pve1:vmbr0;pve2:vmbr0"
            "network-bridge-mtu" or "network-port-mtu" => OnNodes(AuditActions.NodeMtu, (shown ?? "").Split(';').Skip(1).Select(c => c.Split(':')[0]), MtuCallsPerNode),
            "disk-lvmthin-metadata" => OnNodes(AuditActions.LvmThinMeta, [node]),
            "disk-zfs" when fix.Zfs is null => OnNodes([AuditActions.ZfsClear, AuditActions.ZfsScrub], [node], 2),
            "disk-zfs" => OnNodes(shown == DiskFixRules.Online ? AuditActions.ZfsClear : AuditActions.ZfsDiskReplace, [node]),
            "disk-smart" or "disk-wearout" when fix.Icon == "bi-box-arrow-right" => OnOsd(shown),
            // Two buttons in this window: take the disk out of its pools, or test it.
            "disk-smart" or "disk-wearout" when fix.Shown == DiskFixRules.Prepare =>
                OnNodes([AuditActions.ZfsDiskReplace, AuditActions.NodeSmartTest], [node], fix.Wear?.Steps.Count(s => s.Kind == DiskFixRules.KindZfs) ?? 1),
            "disk-smart" or "disk-wearout" => OnNodes(AuditActions.NodeSmartTest, [node]),

            // "Restart:pve1,pve2"
            "dc-quorum" when fix.Icon != "bi-power" && shown?.StartsWith("PowerCycle:", StringComparison.Ordinal) != true =>
                OnNodes(AuditActions.CorosyncRestart, Items(shown?.Split(':', 2)[^1])),
            // The order of a management card names no node: it cannot be bounded to one.
            "dc-quorum" or "node-offline" => ForCard(fix.Icon == "bi-power", Items(shown).Count),
            "ha-error" or "entry-point" or "dc-unreachable" when fix.Icon == "bi-power" => ForCard(true, Items(shown).Count),
            // Nothing leaves for Proxmox. The connector knows neither the pause nor "modify a PBS": refused until its table does.
            "entry-point" or "dc-unreachable" when fix.Icon == "bi-pause-circle" => PasskeyPlan.ForAudit(AuditActions.HealthIgnore),
            "entry-point" or "dc-unreachable" => PasskeyPlan.ForAudit(AuditActions.Update, kind: kind),

            "node-cpu" or "node-ram" or "node-peak-cpu" or "node-peak-ram" or "node-iowait" => OnGuests([AuditActions.Migrate], Ids([(shown ?? "").Split('>')[0]])),
            "guest-left-off" => OnGuests([AuditActions.Start], Ids([subject])),
            // "101:before,102:old"
            "snapshot-old" => OnGuests([AuditActions.SnapshotDelete], Ids(Items(shown).Select(s => s.Split(':')[0]))),
            "ram-reclaim-inflated" => OnGuests([AuditActions.BalloonNow], Ids(Items(shown)), GuestType.Qemu),
            "backups-late" or "backups-to-check" => OnGuests([AuditActions.Backup], Ids(Items(shown))),
            "tasks-failed" => ForTasks(shown),
            // The snapshot on the target, then the replication on the source, which nothing here names.
            "replication-failed" or "replication-late" when fix.Icon == "bi-trash" => WithoutObjects([AuditActions.SnapshotDelete, AuditActions.ReplicationRun], 2),
            "replication-failed" or "replication-late" => WithoutObjects([AuditActions.ReplicationRun], Items(shown).Count),
            // Out of HA, then back: the second call names no resource in its path.
            "ha-error" => ForHa([AuditActions.HaRemove, AuditActions.HaAdd], subject),
            "ha-put-back" => ForHa([AuditActions.HaAdd], subject),

            "storage-full" => OnStorage(fix.Reclaim?.Storage, targets => PasskeyPlan.ForTool(ToolIds.StorageReclaim, targets)),
            "pbs-storage-inactive" => OnStorage(subject, targets => PasskeyPlan.ForAudit(AuditActions.StorageEdit, targets: targets)),
            "temp-storage-left" => OnStorage(subject, targets => PasskeyPlan.ForAudit(AuditActions.StorageRemove, targets: targets)),
            "backup-fleecing" when fix.StorageNodes is { } nodes => OnStorage(nodes.Storage, targets => PasskeyPlan.ForAudit(AuditActions.StorageAdd, targets: targets)),
            "backup-fleecing" => PasskeyPlan.ForAudit(AuditActions.BackupJob),
            "ha-crs-basic" => PasskeyPlan.ForAudit(AuditActions.ClusterOptions),

            // Accounts and realms: no kind of target names them.
            "account-2fa" when fix.RootTotp => ForRootTotp(null),
            "account-2fa" when fix.Realm is { } realm => ForRealm(shown?.Contains("|never:", StringComparison.Ordinal) == true ? realm.Never.Count : 0),
            "account-2fa" => Items(shown) is { Count: > 0 } accounts ? PasskeyPlan.ForAudit(AuditActions.ProxmoxUserDisable, count: Cap(accounts.Count)) : _Nothing,

            // These ask the connector whether it is armed before they start: a signature with targets does not answer that question.
            "certificate" => PasskeyPlan.ForTool(ToolIds.ClusterCertificates),
            "host-repo-none" or "host-repo-test" or "host-repo-enterprise" or "host-repos-differ" => PasskeyPlan.ForTool(ToolIds.RepositoriesSafe),
            "quorum-two-nodes" => PasskeyPlan.ForTool(ToolIds.QDeviceAdd),
            "ipmi-certificate" => PasskeyPlan.ForAudit(AuditActions.NodeIpmiCertificate),

            "ceph-osd" or "ceph-slow-osd" or "ceph-status" or "ceph.bluestore_slow_op_alert" or "ceph.mon_down" => OnOsd(shown),
            "ceph-capacity" or "ceph.osd_nearfull" or "ceph.osd_backfillfull" or "ceph.pool_no_redundancy" => PasskeyPlan.ForTool(ToolIds.CephOsd),
            "ceph-pool-sites" => PasskeyPlan.ForTool(ToolIds.CephSites),
            "ceph-pool-quota" => PasskeyPlan.ForAudit(AuditActions.CephPool),
            "ceph-noout-old" => PasskeyPlan.ForAudit(AuditActions.CephFlag),
            "ceph-delete-allowed" => PasskeyPlan.ForAudit(AuditActions.CephPoolDestroy),

            "pbs-job" => PasskeyPlan.ForAudit(node switch
            {
                "verify" => AuditActions.PbsVerify,
                "prune" => AuditActions.PbsPrune,
                "sync" => AuditActions.PbsSyncRun,
                _ => AuditActions.PbsGarbageCollect
            }, kind: EndpointKind.Pbs),
            "pbs-gc" => PasskeyPlan.ForAudit(AuditActions.PbsGarbageCollect, kind: EndpointKind.Pbs),
            "pbs-owner" => PasskeyPlan.ForTool(ToolIds.PbsGroups, kind: EndpointKind.Pbs),

            // A fix without a line here, or without a number ("gatus-down": probes read again), signs nothing and is refused.
            _ => _Nothing
        };
    }

    /// <summary>2FA of root: written, then its recovery codes, on the node the window names.</summary>
    public static PasskeyPlan ForRootTotp(string? node) => OnNodes(AuditActions.RootTwoFactor, [node ?? ""], 2);

    private static PasskeyPlan ForCard(bool on, int nodes) => nodes == 0 ? _Nothing : PasskeyPlan.ForAudit(on ? AuditActions.NodePowerOn : AuditActions.NodePowerCycle, count: Cap(nodes));

    private static PasskeyPlan ForRealm(int never) => never == 0
        ? PasskeyPlan.ForAudit(AuditActions.ProxmoxRealmTfa)
        : PasskeyPlan.ForAudits([AuditActions.ProxmoxRealmTfa, AuditActions.ProxmoxUserDisable], count: Cap(1 + never));

    /// <summary>"vm:104", "ct:201".</summary>
    private static PasskeyPlan ForHa(IReadOnlyList<string> audits, string sid) =>
        PasskeyPlan.ForAudits(audits, sid.StartsWith("ct:", StringComparison.Ordinal) ? AuditEntityTypes.Container : AuditEntityTypes.VirtualMachine);

    /// <summary>"Backup:101,Replication:102-0,Start:103": each one is an operation; only starts carry their guest in their path.</summary>
    private static PasskeyPlan ForTasks(string? shown)
    {
        var rows = Items(shown).Select(r => r.Split(':', 2)).Where(r => r.Length == 2).ToList();
        var audits = new[] { ("Backup", AuditActions.Backup), ("Start", AuditActions.Start), ("Replication", AuditActions.ReplicationRun) }
            .Where(k => rows.Any(r => r[0] == k.Item1)).Select(k => k.Item2).ToList();
        return audits is [AuditActions.Start] ? OnGuests(audits, Ids(rows.Select(r => r[1]))) : WithoutObjects(audits, rows.Count);
    }

    /// <summary>Out or back in ("TakeOut:osd.3", "osd.3"): this OSD alone. A restart also sets "noout" and an unblock runs on its node: not bounded.</summary>
    private static PasskeyPlan OnOsd(string? shown) => PasskeyPlan.ForTool(ToolIds.CephOsd,
        (shown ?? "").Split(':') is [.. var gesture, var service] && gesture is [] or [nameof(CephOsdGesture.TakeOut)] or [nameof(CephOsdGesture.BackIn)]
        && service.StartsWith("osd.", StringComparison.Ordinal)
            ? ["osd/" + service["osd.".Length..]]
            : null);

    private static PasskeyPlan OnNodes(string audit, IEnumerable<string> nodes, int each = 1) => OnNodes([audit], nodes, each);

    private static PasskeyPlan OnNodes(IReadOnlyList<string> audits, IEnumerable<string> nodes, int each)
    {
        var names = nodes.Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        return names.Count == 0 ? _Nothing : PasskeyPlan.ForAudits(audits, targets: names.Select(PasskeyPlan.NodeTarget), count: Cap(names.Count * each));
    }

    private static PasskeyPlan OnStorage(string? storage, Func<IEnumerable<string>, PasskeyPlan> plan) =>
        string.IsNullOrEmpty(storage) ? _Nothing : plan([PasskeyPlan.StorageTarget(storage)]);

    private static PasskeyPlan OnGuests(IReadOnlyList<string> audits, IReadOnlyList<int> ids, GuestType? type = null) =>
        ids.Count == 0 ? _Nothing : Guests(audits, ids, type);

    /// <summary>The diagnosis gives the number of a guest, not its type: the number exists only once, both forms name the same guest.</summary>
    private static PasskeyPlan Guests(IReadOnlyList<string> audits, IReadOnlyList<int> ids, GuestType? type = null)
    {
        GuestType[] types = type is { } one ? [one] : [GuestType.Qemu, GuestType.Lxc];
        var plans = types.Select(t => PasskeyPlan.ForAudits(audits, t == GuestType.Lxc ? AuditEntityTypes.Container : AuditEntityTypes.VirtualMachine,
            ids.Select(id => PasskeyPlan.GuestTarget(t, id)), Cap(ids.Count))).ToList();
        List<string> targets = [.. plans.SelectMany(p => p.Targets)];
        return plans[0] with { Gestures = [.. plans.SelectMany(p => p.Gestures)], Targets = targets.Count > PasskeyPlan.MaxTargets ? [] : targets };
    }

    private static PasskeyPlan WithoutObjects(IReadOnlyList<string> audits, int count) =>
        count == 0 ? _Nothing : Guests(audits, []) with { Count = Cap(count) };

    /// <summary>A signature covers at least one operation, and no more than its limit.</summary>
    private static int Cap(int count) => Math.Clamp(count, 1, PasskeyPlan.MaxTargets);

    private static IReadOnlyList<string> Items(string? shown) => (shown ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IReadOnlyList<string> Lines(string? label) =>
        (label ?? "").Split(ObjectList.Separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IReadOnlyList<int> Ids(IEnumerable<string> numbers) =>
        [.. numbers.Select(n => int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0).Where(id => id > 0)];
}
