using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Services;
using Wilco.Connecteur.Zone.Passkeys;
using PlanJudge = Wilco.Api.Tests.Passkeys.WindowPlansTests.PlanJudge;

namespace Wilco.Api.Tests.Passkeys;

/// <summary>Every fix of the Health page: what its window signs against what the fix really sends, judged by the code of the connector.</summary>
[TestFixture]
public sealed partial class HealthFixSignatureTests
{
    private const string Clear = "bi-eraser", Update = "bi-arrow-repeat", On = "bi-power", Bin = "bi-trash", OsdOut = "bi-box-arrow-right";

    /// <summary>Points that only explain, or whose action has its own window.</summary>
    private static readonly HashSet<string> _NoFix =
        ["host-subscription", "ipmi-unreachable", "pbs-size-drop", "token-expiry", "pbs-unreachable", "shared-storage-inactive"];

    /// <summary>
    ///     Signed under their own number, which the connector does not know, or without any: refused, never replaced by a neighbour that would pass.
    ///     Address paused, address of a PBS changed, Gatus probes read again.
    /// </summary>
    private static readonly HashSet<string> _OutOfTheTable = ["9651", "3175"];

    private static HealthFixDto Fix(string check, string? subject = null, string? icon = null, string? shown = null, string? label = null) =>
        new() { Check = check, Subject = subject, Icon = icon, Shown = shown, TargetLabel = label, Cause = "cause", Gesture = "gesture" };

    private static readonly HealthFixZfsDto _Zfs = new("tank", [], "sdb", true, []);
    private static readonly HealthFixWearDto _Wear = new("sdb", 3, null, null, null, null, [new(DiskFixRules.KindZfs, "tank", null), new(DiskFixRules.KindZfs, "fast", null), new(DiskFixRules.KindLvm, "vg", null)]);
    private static readonly HealthFixCorosyncDto _Link = new(1, "10.2.0.0/24", [], [new("pve2", null, "10.2.0.2", true, null), new("pve1", null, "10.2.0.1", true, null)], []);
    private static readonly HealthFixRealmDto _Realm = new("ad", [], ["a@ad", "b@ad"], ["a@ad", "b@ad"]);

    /// <summary>Signed: <c>numbers [targets] xcount</c>. Code: the job, or null for a call of the request itself. Refused calls start with <c>!</c>.</summary>
    private sealed record Case(HealthFixDto Fix, string Signed, string? Job, string[] Calls, EndpointKind Kind = EndpointKind.Pve);

    private static readonly Case[] _Cases =
    [
        new(Fix("node-boot-space", "pve1", Bin, "6.8.4-2"), "2360 [nodes/pve1] x1", null, ["ssh kernel-purge", "!ssh@pve2 kernel-purge"]),
        new(Fix("node-kernels", "pve1", Bin, "6.8.4-2"), "2360 [nodes/pve1] x1", null, ["ssh kernel-purge"]),
        new(Fix("node-kernels", "pve1", Update, null, "pve1"), "2383 [nodes/pve1] x1", null, ["ssh self-update", "!ssh@pve2 self-update"]),
        new(Fix("node-peak-disk", "pve1", Bin), "2360 [nodes/pve1] x1", null, ["ssh sys-clean 14"]),
        new(Fix("ceph.mon_disk_low", null, Bin, "pve1,pve2"), "2360 [nodes/pve1 nodes/pve2] x4", null, ["ssh sys-clean 14", "ssh@pve2 ceph-mon-compact pve2", "!ssh@pve3 sys-clean 14"]),
        new(Fix("ceph.mon_disk_low", null, Update, null, "pve1\npve2"), "2383 [nodes/pve1 nodes/pve2] x2", null, ["ssh@pve2 self-update"]),
        new(Fix("node-zfs-arc", "pve1", "bi-memory", "8") with { ZfsArc = new("pve1", 1, 1, 1, 1, 8, 8, false) }, "2364 [nodes/pve1] x1", null, ["ssh zfs-arc-max 8589934592"]),
        new(Fix("host-timezones", null, "bi-clock", null, "pve1\npve2"), "2352 [nodes/pve1 nodes/pve2] x2", null, ["ssh ntp Europe/Brussels", "ssh@pve2 ntp Europe/Brussels", "!ssh@pve3 ntp Europe/Brussels"]),
        new(Fix("service-failed", "pve1/pvestatd", Update), "2361 [nodes/pve1] x1", null, ["POST nodes/pve1/services/pvestatd/restart", "!POST nodes/pve2/services/pvestatd/restart"]),
        new(Fix("corosync-link-down", "pve1/1", Update), "2254 [nodes/pve1] x1", null, ["ssh corosync-restart", "!ssh@pve2 corosync-restart"]),
        new(Fix("quorum-qdevice", null, Update, "pve1,pve2"), "2256 [nodes/pve1 nodes/pve2] x2", null, ["ssh@pve2 qdevice-restart"]),
        new(Fix("corosync-single-link", null, "bi-diagram-3", "10.2.0.0/24") with { Corosync = _Link }, "2253 [nodes/pve1] x1", null, ["ssh corosync-link-write", "!ssh@pve2 corosync-link-write"]),
        new(Fix("corosync-missing-link", "pve2", "bi-diagram-3") with { Corosync = _Link with { Nodes = [_Link.Nodes[0]] } }, "2253 [nodes/pve2] x1", null, ["ssh@pve2 corosync-link-write"]),
        new(Fix("corosync-single-link", null, Update, null, "pve2"), "2383 [nodes/pve2] x1", null, ["ssh@pve2 self-update"]),
        new(Fix("network-bridge-mtu", "vmbr0", "bi-ethernet", "9000;pve1:vmbr0,eno1;pve2:vmbr0"), "2350 [nodes/pve1 nodes/pve2] x16", null, ["ssh net-apply 60", "ssh@pve2 net-keep", "ssh net-revert", "!ssh@pve3 net-apply 60"]),
        new(Fix("network-port-mtu", "eno1", "bi-ethernet", "9000;pve1:eno1"), "2350 [nodes/pve1] x8", null, ["ssh net-apply 60"]),
        new(Fix("disk-lvmthin-metadata", "pve1/vg/data", "bi-arrows-angle-expand", "vg/data"), "3362 [nodes/pve1] x1", null, ["ssh lvthin-meta vg/data"]),
        new(Fix("disk-zfs", "pve1/tank", Clear), "3336 3334 [nodes/pve1] x2", null, ["ssh zpool-clear tank", "ssh zpool-scrub tank", "!ssh@pve2 zpool-scrub tank"]),
        new(Fix("disk-zfs", "pve1/tank", "bi-plug", DiskFixRules.Online) with { Zfs = _Zfs }, "3336 [nodes/pve1] x1", null, ["ssh zpool-clear tank", "!ssh zpool-replace tank"]),
        new(Fix("disk-zfs", "pve1/tank", "bi-arrow-left-right", "replace:/dev/disk/by-id/x") with { Zfs = _Zfs }, "2369 [nodes/pve1] x1", null, ["ssh zpool-replace tank"]),
        new(Fix("disk-smart", "pve1/sdb", OsdOut, "osd.3"), "3261 [osd/3] x1", "3261", ["POST nodes/pve1/ceph/osd/3/out", "POST nodes/pve1/ceph/osd/3/in", "!POST nodes/pve1/ceph/osd/4/out"]),
        new(Fix("disk-wearout", "pve1/sdb", "bi-wrench-adjustable", DiskFixRules.Prepare) with { Wear = _Wear }, "2369 2395 [nodes/pve1] x2", null, ["ssh zpool-offline tank:sdb", "ssh smart-test sdb"]),
        new(Fix("disk-smart", "pve1/sdb", "bi-clipboard-pulse", DiskFixRules.Smart) with { Wear = _Wear }, "2395 [nodes/pve1] x1", null, ["ssh smart-test sdb", "!ssh zpool-offline tank:sdb"]),
        new(Fix("dc-quorum", null, Update, "Restart:pve1,pve2"), "2254 [nodes/pve1 nodes/pve2] x2", null, ["ssh@pve2 corosync-restart"]),
        new(Fix("dc-quorum", null, Update, "PowerCycle:pve1"), "2315 [] x1", null, ["board bmc.ipmi.couper"]),
        new(Fix("dc-quorum", null, On, "PowerOn:pve1,pve2"), "2311 [] x2", null, ["board bmc.ipmi.demarrer", "!board bmc.ipmi.couper"]),
        new(Fix("node-offline", "pve1", On, "on"), "2311 [] x1", null, ["board bmc.ipmi.demarrer"]),
        new(Fix("node-offline", "pve1", Update, "cycle"), "2315 [] x1", null, ["board bmc.ipmi.couper"]),
        new(Fix("ha-error", "vm:104", On, "power-on:pve1"), "2311 [] x1", null, ["board bmc.ipmi.demarrer"]),
        new(Fix("dc-unreachable", null, On, "pve1,pve2"), "2311 [] x2", null, ["board bmc.ipmi.demarrer"]),
        new(Fix("entry-point", "https://pve1:8006", "bi-link-45deg", "switch:https://pve2:8006"), "2175 [] x1", null, []),
        new(Fix("dc-unreachable", null, "bi-link-45deg", "switch:https://pbs2:8007"), "3175 [] x1", null, [], EndpointKind.Pbs),
        new(Fix("entry-point", "https://pve1:8006", "bi-pause-circle", "pause:https://pve1:8006"), "9651 [] x1", null, []),
        new(Fix("gatus-down", null, Update), " [] x1", null, []),
        new(Fix("node-cpu", "pve1", "bi-arrow-left-right", "104>pve2|ceph"), "1121 1221 [qemu/104 lxc/104] x1", null, ["POST nodes/pve1/qemu/104/migrate target=pve2&online=1", "POST nodes/pve1/lxc/104/migrate target=pve2&restart=1", "!POST nodes/pve1/qemu/105/migrate target=pve2"]),
        new(Fix("node-ram", "pve1", "bi-arrow-left-right", "104>pve2"), "1121 1221 [qemu/104 lxc/104] x1", null, ["POST nodes/pve1/qemu/104/migrate target=pve2"]),
        new(Fix("node-peak-cpu", "pve1", "bi-arrow-left-right", "104>pve2"), "1121 1221 [qemu/104 lxc/104] x1", null, ["POST nodes/pve1/qemu/104/migrate target=pve2"]),
        new(Fix("node-peak-ram", "pve1", "bi-arrow-left-right", "104>pve2"), "1121 1221 [qemu/104 lxc/104] x1", null, ["POST nodes/pve1/qemu/104/migrate target=pve2"]),
        new(Fix("node-iowait", "pve1", "bi-arrow-left-right", "104>pve2"), "1121 1221 [qemu/104 lxc/104] x1", null, ["POST nodes/pve1/qemu/104/migrate target=pve2&with-local-disks=1&targetstorage=ceph"]),
        new(Fix("guest-left-off", "104", "bi-play-fill"), "1111 1211 [qemu/104 lxc/104] x1", null, ["POST nodes/pve1/qemu/104/status/start", "POST nodes/pve1/lxc/104/status/start", "!POST nodes/pve1/qemu/105/status/start"]),
        new(Fix("snapshot-old", null, Bin, "104:before,104:old,201:x"), "1143 1243 [qemu/104 qemu/201 lxc/104 lxc/201] x3", null, ["DELETE nodes/pve1/qemu/104/snapshot/old", "DELETE nodes/pve1/lxc/201/snapshot/x", "!DELETE nodes/pve1/qemu/105/snapshot/old"]),
        new(Fix("ram-reclaim-inflated", null, "bi-arrow-counterclockwise", "104,105"), "1166 [qemu/104 qemu/105] x2", null, ["vm vm.ballon 104 0"]),
        new(Fix("backups-late", null, "bi-cloud-upload", "104,201"), "1131 1231 [] x2", null, ["POST nodes/pve1/vzdump vmid=104&storage=nas&mode=snapshot"]),
        new(Fix("backups-to-check", null, "bi-cloud-upload", "104"), "1131 1231 [] x1", null, ["POST nodes/pve1/vzdump vmid=104&storage=nas&mode=snapshot"]),
        new(Fix("tasks-failed", null, Update, "Backup:104,Replication:104-0,Start:105"), "1131 1111 1167 1231 1211 1267 [] x3", null, ["POST nodes/pve1/vzdump vmid=104&storage=nas", "POST nodes/pve1/replication/104-0/schedule_now", "POST nodes/pve1/qemu/105/status/start"]),
        new(Fix("tasks-failed", null, Update, "Start:104"), "1111 1211 [qemu/104 lxc/104] x1", null, ["POST nodes/pve1/qemu/104/status/start", "!POST nodes/pve1/qemu/105/status/start"]),
        new(Fix("replication-failed", null, Update, "104-0>pve2,105-0>pve2"), "1167 1267 [] x2", null, ["POST nodes/pve1/replication/104-0/schedule_now"]),
        new(Fix("replication-late", null, Bin, "104:__replicate_104-0_1__"), "1143 1167 1243 1267 [] x2", null, ["ssh@pve2 replicate-snap-del", "POST nodes/pve1/replication/104-0/schedule_now"]),
        new(Fix("ha-error", "vm:104", "bi-shield-check", "repair:104:web"), "1125 1123 [] x2", null, ["DELETE cluster/ha/resources/vm%3A104 purge=0", "POST cluster/ha/resources sid=vm:104&state=started"]),
        new(Fix("ha-put-back", "ct:201", "bi-shield-check"), "1223 [] x1", null, ["POST cluster/ha/resources sid=ct:201&state=started"]),
        new(Fix("storage-full", "pve1/local", Bin) with { Reclaim = new("local", "pve1", true, 9, 10, 80, 1, [], []) }, "3337 [storage/local] x1", "3337",
            ["DELETE nodes/pve1/storage/local/content/local%3Abackup%2Fvzdump-qemu-104-2026_01_01-00_00_00.vma.zst", "!DELETE nodes/pve1/storage/nas/content/nas%3Abackup%2Fvzdump-qemu-104-2026_01_01-00_00_00.vma.zst"]),
        new(Fix("pbs-storage-inactive", "pbs-store", "bi-shield-check", "aa:bb"), "3375 [storage/pbs-store] x1", null, ["PUT storage/pbs-store fingerprint=aa:bb", "PUT storage/pbs-store delete=fingerprint", "!PUT storage/other fingerprint=aa:bb"]),
        new(Fix("temp-storage-left", "wilco-tmp", "bi-x-circle"), "3373 [storage/wilco-tmp] x1", null, ["DELETE storage/wilco-tmp", "!DELETE storage/other"]),
        new(Fix("backup-fleecing", "job-1", "bi-hdd-stack", "ceph"), "2133 [] x1", null, ["PUT cluster/backup/job-1 storage=nas&fleecing=enabled=1,storage=ceph"]),
        new(Fix("backup-fleecing", "job-1", "bi-plus-lg", "fast>pve1,pve2") with { StorageNodes = new("fast", "job-1", ["pve1"], ["pve1", "pve2"]) }, "3371 [storage/fast] x1", null, ["PUT storage/fast nodes=pve1,pve2", "!PUT storage/other nodes=pve1"]),
        new(Fix("ha-crs-basic", null, "bi-sliders"), "2251 [] x1", null, ["PUT cluster/options crs=ha=static"]),
        new(Fix("account-2fa", null, "bi-shield-lock") with { RootTotp = true }, " [] x1", null, []),
        new(Fix("account-2fa", null, "bi-shield-lock", "realm:ad") with { Realm = _Realm }, "2257 [] x1", null, ["PUT access/domains/ad tfa=type=oath", "!PUT access/users/a%40ad enable=0"]),
        new(Fix("account-2fa", null, "bi-shield-lock", "realm:ad|never:a@ad,b@ad") with { Realm = _Realm }, "2257 2278 [] x3", null, ["PUT access/domains/ad tfa=type=oath", "PUT access/users/a%40ad enable=0"]),
        new(Fix("account-2fa", null, "bi-person-x", "a@pve, b@pve"), "2278 [] x2", null, ["PUT access/users/a%40pve enable=0"]),
        new(Fix("certificate", "pve1", Update), "2386 [] x1", "2386", ["question", "POST nodes/pve1/certificates/acme/certificate force=1", "ssh updatecerts"]),
        .. new[] { "host-repo-none", "host-repo-test", "host-repo-enterprise", "host-repos-differ" }
            .Select(check => new Case(Fix(check, null, "bi-box-seam", "pve1"), "2352 [] x1", "2352", ["question", "ssh repos", "POST nodes/pve1/apt/update"])),
        new(Fix("quorum-two-nodes", null, "bi-hdd-network", "pbs-1"), "2255 [] x1", "2255", ["question", "ssh qdevice-install", "ssh@pve2 qdevice-setup"]),
        new(Fix("ipmi-certificate", "pve1", "bi-shield-check", "aa:bb"), "2354 [] x1", null, ["question"]),
        new(Fix("ceph-osd", null, Update, "Restart:osd.3"), "3261 [] x1", "3261", ["PUT cluster/ceph/flags/noout value=1", "POST nodes/pve1/ceph/restart service=osd.3"]),
        new(Fix("ceph-osd", null, "bi-box-arrow-in-left", "BackIn:osd.3"), "3261 [osd/3] x1", "3261", ["POST nodes/pve1/ceph/osd/3/in", "!POST nodes/pve1/ceph/osd/4/in"]),
        new(Fix("ceph-slow-osd", null, OsdOut, "TakeOut:osd.3"), "3261 [osd/3] x1", "3261", ["POST nodes/pve1/ceph/osd/3/out"]),
        new(Fix("ceph.bluestore_slow_op_alert", null, OsdOut, "TakeOut:osd.3"), "3261 [osd/3] x1", "3261", ["POST nodes/pve1/ceph/osd/3/out"]),
        new(Fix("ceph.mon_down", null, Update, "Unblock:mon.pve1"), "3261 [] x1", "3261", ["ssh ceph-unblock mon.pve1"]),
        new(Fix("ceph-status", null, Update, "Unblock:osd.3"), "3261 [] x1", "3261", ["ssh ceph-unblock osd.3"]),
        .. new[] { "ceph-capacity", "ceph.osd_nearfull", "ceph.osd_backfillfull" }
            .Select(check => new Case(Fix(check, null, "bi-plus-circle", "pve1 /dev/sdb"), "3261 [] x1", "3261", ["ssh osd-create", "PUT cluster/ceph/flags/norebalance value=1"])),
        new(Fix("ceph.pool_no_redundancy", null, "bi-files", "rbd"), "3261 [] x1", "3261", ["PUT nodes/pve1/ceph/pool/rbd size=3&min_size=1"]),
        new(Fix("ceph-pool-sites", null, "bi-diagram-3"), "3253 [] x1", "3253", ["ssh crush-rule", "PUT nodes/pve1/ceph/pool/rbd crush_rule=sites"]),
        new(Fix("ceph-pool-quota", "rbd", "bi-arrows-angle-expand", "1099511627776"), "3254 [] x1", null, ["ssh ceph-pool-quota rbd"]),
        new(Fix("ceph-noout-old", null, "bi-flag"), "3251 [] x1", null, ["PUT cluster/ceph/flags noout=0"]),
        new(Fix("ceph-delete-allowed", null, "bi-lock"), "3273 [] x1", null, ["ssh ceph-pool-delete 0"]),
        new(Fix("pbs-job", "verify/v-1", Update), "3134 [] x1", null, ["pbs POST admin/verify/v-1/run"], EndpointKind.Pbs),
        new(Fix("pbs-job", "prune/p-1", Update), "3135 [] x1", null, ["pbs POST admin/prune/p-1/run", "!pbs POST admin/verify/v-1/run"], EndpointKind.Pbs),
        new(Fix("pbs-job", "sync/s-1", Update), "3189 [] x1", null, ["pbs POST admin/sync/s-1/run"], EndpointKind.Pbs),
        new(Fix("pbs-job", "gc/store", Update), "3136 [] x1", null, ["pbs POST admin/datastore/store/gc"], EndpointKind.Pbs),
        new(Fix("pbs-gc", "store", "bi-recycle"), "3136 [] x1", null, ["pbs POST admin/datastore/store/gc"], EndpointKind.Pbs),
        new(Fix("pbs-owner", "store", "bi-person-check", "0a1b"), "3197 [] x1", "3197", ["pbs POST admin/datastore/store/change-owner backup-type=vm&backup-id=104&new-owner=a@pbs"], EndpointKind.Pbs)
    ];

    private static IEnumerable<TestCaseData> Cases() =>
        _Cases.Select((c, i) => new TestCaseData(i).SetArgDisplayNames($"{c.Fix.Check} {c.Fix.Shown?.Split(['>', ';', '\n'])[0] ?? c.Fix.Icon}"));

    [TestCaseSource(nameof(Cases))]
    public void Of_WhenAFixIsShown_ShouldSignItsNumberAndNothingElse(int index)
    {
        var (fix, signed, job, calls, kind) = _Cases[index];
        var plan = HealthFixSignature.Of(fix, fix.Shown, kind);

        bool Judged(string call) => job is null || call == "question" ? PlanJudge.Direct(plan, call) : PlanJudge.InJob(plan, job, call);
        Assert.Multiple(() =>
        {
            Assert.That($"{string.Join(' ', plan.Gestures)} [{string.Join(' ', plan.Targets)}] x{plan.Count}", Is.EqualTo(signed));
            Assert.That(calls.Where(c => c[0] != '!' && !Judged(c)), Is.Empty, "refused");
            Assert.That(calls.Where(c => c[0] == '!' && Judged(c[1..])), Is.Empty, "accepted");
        });
    }

    [Test]
    public void ForRootTotp_WhenTheNodeIsNamed_ShouldSignTheSecondFactorAndItsCodesOnThatNode()
    {
        var plan = HealthFixSignature.ForRootTotp("pve1");

        Assert.That((plan.Gestures.Single(), plan.Count), Is.EqualTo(("2252", 2)));
        Assert.That(new[] { "ssh tfa-root 123456", "ssh tfa-recovery", "ssh@pve2 tfa-root 123456" }.Select(c => PlanJudge.Direct(plan, c)), Is.EqualTo(new[] { true, true, false }));
    }

    /// <summary>A new fix without its line in <see cref="HealthFixSignature" />, or without a case above, fails here.</summary>
    [Test]
    public void Of_WhenAnyFixOfTheRegistryIsShown_ShouldSignNumbersOfTheTable()
    {
        var checks = Checks();
        var known = TableCodes();
        var icons = _Cases.Select(c => c.Fix.Icon).Append(null).Distinct().ToList();

        Assert.Multiple(() =>
        {
            Assert.That(checks, Has.Count.GreaterThan(50));
            Assert.That(checks.Except(_Cases.Select(c => c.Fix.Check)), Is.Empty, "without a case");
            Assert.That(_OutOfTheTable.Intersect(known), Is.Empty, "now in the table");
            // Bare diagnosis too: greyed window, light reading. What names no object then signs nothing.
            foreach (var (check, kind) in checks.SelectMany(c => _Cases.Where(k => k.Fix.Check == c).Select(k => (c, k.Kind)).Distinct()))
            foreach (var gestures in icons.Select(i => HealthFixSignature.Of(Fix(check, icon: i), null, kind).Gestures))
                Assert.That(gestures.Except(known).Except(check is "entry-point" or "dc-unreachable" ? _OutOfTheTable : []), Is.Empty, check);
        });
    }

    /// <summary>An object expected and not chosen, or not read: never the whole datacenter instead.</summary>
    [TestCase("node-kernels")]
    [TestCase("quorum-qdevice")]
    [TestCase("snapshot-old")]
    [TestCase("backups-late")]
    [TestCase("ram-reclaim-inflated")]
    [TestCase("guest-left-off")]
    [TestCase("node-cpu")]
    [TestCase("storage-full")]
    [TestCase("temp-storage-left")]
    [TestCase("pbs-storage-inactive")]
    [TestCase("tasks-failed")]
    [TestCase("replication-late")]
    [TestCase("account-2fa")]
    [TestCase("node-offline")]
    [TestCase("dc-quorum")]
    public void Of_WhenTheObjectIsMissing_ShouldSignNothing(string check) =>
        Assert.That(HealthFixSignature.Of(Fix(check), null).Gestures, Is.Empty);

    [Test]
    public void Of_WhenMoreObjectsThanASignatureNames_ShouldStayWithinItsLimits()
    {
        var plan = HealthFixSignature.Of(Fix("snapshot-old"), string.Join(',', Enumerable.Range(100, 150).Select(id => $"{id}:old")));

        Assert.That((plan.Targets.Count, plan.Count), Is.EqualTo((0, PasskeyPlan.MaxTargets)));
    }

    /// <summary>Checks of every fix of the application that acts in this window, read from the classes: none can be forgotten.</summary>
    private static List<string> Checks() =>
    [
        .. typeof(HealthFixRegistry).Assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(IHealthFix)) && t != typeof(ExistingHealthGestures))
            .Select(Create).SelectMany(f => f.Checks).Except(_NoFix).Distinct().Order(StringComparer.Ordinal)
    ];

    /// <summary>Without its services: only its checks are read.</summary>
    private static IHealthFix Create(Type type)
    {
        var constructor = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).MaxBy(c => c.GetParameters().Length)!;
        return (IHealthFix)constructor.Invoke([.. constructor.GetParameters().Select(p => p.ParameterType.IsValueType ? RuntimeHelpers.GetUninitializedObject(p.ParameterType) : null)]);
    }

    /// <summary>Numbers of the table of the connector: "g11" is a VM and a container.</summary>
    private static HashSet<string> TableCodes() =>
    [
        .. TableGestes.Texte.ReplaceLineEndings("\n").Split('\n').Select(l => CodesOfLine().Match(l)).Where(m => m.Success)
            .SelectMany(m => m.Groups[1].Value.Split(' ')).SelectMany(c => c[0] == 'g' ? new[] { "11" + c[1..], "12" + c[1..] } : [c])
    ];

    [GeneratedRegex(@"^~?((?:g?\d+ ?)+): ")]
    private static partial Regex CodesOfLine();
}
