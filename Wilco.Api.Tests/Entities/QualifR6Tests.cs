using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Identity of a machine by stable markers only (GuestIdentityRules.Judge): one test line per row of the truth table,
///     then the cases that leaked before (volumes derived from the number, locked container without a card, restore that keeps the markers).
/// </summary>
[TestFixture]
public sealed class GuestIdentityTruthTableTests
{
    private static readonly DateTimeOffset _Ctime = new(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _At = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
    private const string Restore = "UPID:pve1:00000001:00000002:6B000000:qmrestore:105:root@pam:";

    private static GuestIdentity Confirmed(string? fingerprint, DateTimeOffset? ctime = null, string kind = "qemu", string digest = "r1|p1") =>
        new("dc", 105, "web", ctime, fingerprint) { Kind = kind, Digest = digest, CapturedAt = _At, Tasks = [] };

    private static GuestObservation Now(string? fingerprint, DateTimeOffset? ctime = null, string name = "web", string kind = "qemu", string digest = "r1|p1") =>
        new(name, kind, ctime, fingerprint, digest);

    // Row | confirmed (fingerprint, creation) | now (fingerprint, creation, name, type, digest) | recreated since | verdict
    private static IEnumerable<TestCaseData> Rows()
    {
        yield return new TestCaseData(Confirmed("uuid=a"), Now("uuid=a", name: "db"), false, GuestIdentityVerdict.Different).SetName("Judge_Row1_WhenNameDiffers_ShouldBeDifferent");
        yield return new TestCaseData(Confirmed("uuid=a"), Now("uuid=a", kind: "lxc"), false, GuestIdentityVerdict.Different).SetName("Judge_Row2_WhenKindDiffers_ShouldBeDifferent");
        yield return new TestCaseData(Confirmed("net0=AA;uuid=a"), Now("net0=AA;uuid=b"), false, GuestIdentityVerdict.Different).SetName("Judge_Row3_WhenUuidDiffers_ShouldBeDifferent");
        yield return new TestCaseData(Confirmed("net0=AA"), Now("net0=BB"), false, GuestIdentityVerdict.Different).SetName("Judge_Row3_WhenMacDiffers_ShouldBeDifferent");
        yield return new TestCaseData(Confirmed("vmgenid=g1", _Ctime), Now("vmgenid=g2", _Ctime), false, GuestIdentityVerdict.Different).SetName("Judge_Row3_WhenVmgenidDiffers_ShouldBeDifferent");
        yield return new TestCaseData(Confirmed(null, _Ctime), Now(null, _Ctime.AddSeconds(1)), false, GuestIdentityVerdict.Different).SetName("Judge_Row3_WhenCtimeDiffers_ShouldBeDifferent");
        yield return new TestCaseData(Confirmed(null), Now(null), false, GuestIdentityVerdict.Unknown).SetName("Judge_Row4_WhenNoMarkerOnEitherSide_ShouldBeUnknown");
        yield return new TestCaseData(Confirmed(null), Now("net0=AA"), false, GuestIdentityVerdict.Different).SetName("Judge_Row4_WhenNoMarkerAtConfirmButOneNow_ShouldBeDifferent");
        yield return new TestCaseData(Confirmed(null), Now(null, _Ctime), false, GuestIdentityVerdict.Different).SetName("Judge_Row4_WhenACtimeAppeared_ShouldBeDifferent");
        yield return new TestCaseData(Confirmed("uuid=a", _Ctime), Now("uuid=a"), false, GuestIdentityVerdict.Different).SetName("Judge_Row5_WhenTheCtimeVanished_ShouldBeDifferent");
        yield return new TestCaseData(Confirmed("uuid=a"), Now("uuid=a", _Ctime), false, GuestIdentityVerdict.Different).SetName("Judge_Row5_WhenACtimeAppearedBesideMarkers_ShouldBeDifferent");
        yield return new TestCaseData(Confirmed("net0=AA"), Now("net1=BB"), false, GuestIdentityVerdict.Different).SetName("Judge_Row6_WhenNoMarkerInCommon_ShouldBeDifferent");
        yield return new TestCaseData(Confirmed("net0=AA", _Ctime), Now("net0=AA", _Ctime, digest: "r2|p2"), true, GuestIdentityVerdict.Different).SetName("Judge_Row7_WhenRestoredOverKeepingMarkers_ShouldBeDifferent");
        yield return new TestCaseData(Confirmed("net0=AA", _Ctime), Now("net0=AA", _Ctime), true, GuestIdentityVerdict.Same).SetName("Judge_Row7_WhenARestoreTaskFailedAndConfigUnchanged_ShouldBeSame");
        yield return new TestCaseData(Confirmed("net0=AA", _Ctime), Now("net0=AA", _Ctime, digest: "r2|p2"), false, GuestIdentityVerdict.Same).SetName("Judge_Row8_WhenOnlyEditedWithoutRecreation_ShouldBeSame");
        yield return new TestCaseData(Confirmed("net0=AA;uuid=a", _Ctime), Now("net0=AA;uuid=a;vmgenid=g", _Ctime), false, GuestIdentityVerdict.Same).SetName("Judge_Row8_WhenAllCommonMarkersEqual_ShouldBeSame");
    }

    [TestCaseSource(nameof(Rows))]
    public void Judge_TruthTable(GuestIdentity confirmed, GuestObservation now, bool replaced, GuestIdentityVerdict expected) =>
        Assert.That(GuestIdentityRules.Judge(confirmed, now, replaced), Is.EqualTo(expected));

    [TestCase(GuestIdentityVerdict.Same, 9999, true, true)]
    [TestCase(GuestIdentityVerdict.Different, 1, false, false)]
    [TestCase(GuestIdentityVerdict.Unknown, 60, false, true)]
    [TestCase(GuestIdentityVerdict.Unknown, 121, false, false)]
    [TestCase(GuestIdentityVerdict.Unknown, 60, true, false)]
    [TestCase(GuestIdentityVerdict.Unknown, -5, false, false)]
    public void Proceeds_WhenVerdictAndDelay_ShouldFollowTheTable(GuestIdentityVerdict verdict, int seconds, bool replaced, bool expected) =>
        Assert.That(GuestIdentityRules.Proceeds(verdict, Confirmed(null), _At.AddSeconds(seconds), TimeSpan.FromSeconds(120), replaced), Is.EqualTo(expected));

    [Test]
    public void ReplacedSince_WhenANewRestoreTaskOrAnUnreadableList_ShouldBeTrue() =>
        Assert.Multiple(() =>
        {
            Assert.That(GuestIdentityRules.ReplacedSince(["old"], ["old"]), Is.False);
            Assert.That(GuestIdentityRules.ReplacedSince(["old"], ["old", Restore]), Is.True);
            Assert.That(GuestIdentityRules.ReplacedSince(null, []), Is.True);
            Assert.That(GuestIdentityRules.ReplacedSince([], null), Is.True);
        });

    [Test]
    public void ReplacingTasks_WhenTasksOfSeveralKinds_ShouldKeepOnlyThoseThatRecreateThisNumber() =>
        Assert.That(GuestIdentityRules.ReplacingTasks(
        [
            ("qmrestore", "105", Restore, null), ("vzdestroy", "105", "U2", "OK"), ("qmshutdown", "105", "U3", "OK"), ("qmcreate", "106", "U4", "OK"),
            ("vzdump", "105", "U5", "OK"), ("qmcreate", "105", null, "OK")
        ], 105), Is.EqualTo(new[] { Restore, "U2" }));

    // V4A: VM without smbios1, card, vmgenid or creation; a NEW VM with the same name and number has the same volume names.
    [Test]
    public void Judge_WhenVmWithoutUuidNicOrVmgenidIsReplacedBySameNumberAndVolumes_ShouldNeverBeSame()
    {
        var old = new Dictionary<string, string> { ["name"] = "web", ["scsi0"] = "local-lvm:vm-105-disk-0,size=32G", ["digest"] = "aaaa" };
        var neu = new Dictionary<string, string> { ["name"] = "web", ["scsi0"] = "local-lvm:vm-105-disk-0,size=32G", ["digest"] = "bbbb" };
        var confirmed = Capture(old);
        var verdict = GuestIdentityRules.Judge(confirmed, Seen(neu), true);

        Assert.Multiple(() =>
        {
            Assert.That(verdict, Is.EqualTo(GuestIdentityVerdict.Unknown), "les volumes se déduisent du n° : jamais un repère");
            Assert.That(GuestIdentityRules.Proceeds(verdict, confirmed, _At.AddSeconds(30), TimeSpan.FromSeconds(120), true), Is.False, "détruite et recréée depuis");
            Assert.That(GuestIdentityRules.Proceeds(verdict, confirmed, _At.AddSeconds(600), TimeSpan.FromSeconds(120), false), Is.False, "hors fenêtre");
        });
    }

    // V4A: container without network card, locked (backup) at confirmation; another container takes the number, locked or not.
    [TestCase(true, false)]
    [TestCase(false, true)]
    public void Judge_WhenNetlessCtLockedAtConfirmOrStep_ShouldBeUnknownNeverSame(bool lockedAtConfirm, bool lockedAtStep)
    {
        var confirmed = Capture(Ct("a", lockedAtConfirm));

        Assert.That(GuestIdentityRules.Judge(confirmed, Seen(Ct("b", lockedAtStep)), false), Is.EqualTo(GuestIdentityVerdict.Unknown));
    }

    // V4A (minor): container with a card confirmed during its backup (lock), then restored over (pct restore keeps MAC and name).
    [Test]
    public void Judge_WhenCtConfirmedWhileLockedThenRestoredOver_ShouldBeDifferent()
    {
        var confirmed = Capture(Ct("a", locked: true, mac: "BC:24:11:AA:BB:CC", memory: "512"));

        Assert.That(GuestIdentityRules.Judge(confirmed, Seen(Ct("b", locked: false, mac: "BC:24:11:AA:BB:CC", memory: "1024")), true),
            Is.EqualTo(GuestIdentityVerdict.Different));
    }

    [Test]
    public void RefusalMessage_WhenUnknown_ShouldSayItCannotBeProvenAndHowToConfirmAgain() =>
        Assert.That(GuestIdentityRules.RefusalMessage(Confirmed(null), Now(null), GuestIdentityVerdict.Unknown, false),
            Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.GuestIdentity_NoMarker, 105, "web")));

    [Test]
    public void Digest_WhenOnlyTheLockLineChanges_ShouldNotSignalAChange() =>
        Assert.That(GuestIdentityRules.ConfigChanged(GuestIdentityRules.Digest(Ct("a", true)), GuestIdentityRules.Digest(Ct("b", false))), Is.False);

    private static Dictionary<string, string> Ct(string digest, bool locked, string? mac = null, string memory = "512")
    {
        var config = new Dictionary<string, string> { ["hostname"] = "web", ["rootfs"] = "local-lvm:vm-105-disk-0,size=8G", ["digest"] = digest, ["memory"] = memory };
        if (mac is not null)
            config["net0"] = $"name=eth0,bridge=vmbr0,hwaddr={mac},ip=dhcp,type=veth";
        if (locked)
            config["lock"] = "backup";
        return config;
    }

    private static GuestIdentity Capture(Dictionary<string, string> config) =>
        new("dc", 105, config.GetValueOrDefault("name") ?? config["hostname"], null, GuestIdentityRules.Fingerprint(config))
        {
            Kind = GuestIdentityRules.Kind(config), Digest = GuestIdentityRules.Digest(config), CapturedAt = _At, Tasks = []
        };

    private static GuestObservation Seen(Dictionary<string, string> config) =>
        new(config.GetValueOrDefault("name") ?? config["hostname"], GuestIdentityRules.Kind(config), null, GuestIdentityRules.Fingerprint(config),
            GuestIdentityRules.Digest(config));
}

/// <summary>Backup of a shared storage without a proven owner: "to check", never protected (V4A).</summary>
[TestFixture]
public sealed class BackupToCheckTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    private static GuestSummary Vm(string dc, int id, string name) => new()
    {
        DatacenterId = dc, DatacenterName = dc, VmId = id, Name = name, Node = "pve1", Status = "running", Type = GuestType.Qemu
    };

    [Test]
    public void Build_WhenAnotherClusterArchiveWithoutNotesIsTheOnlyCopy_ShouldBeToCheckNotProtected()
    {
        var at = _Now.AddHours(-2);
        const string vol = "nas:backup/vzdump-qemu-100.vma.zst";
        var report = BackupsReportRules.Build(new BackupsReportInput
        {
            ReadAt = _Now, Datacenters = [new ReportPlaceDto("dcA", "dcA", false), new ReportPlaceDto("dcB", "dcB", false)],
            Guests = [Vm("dcA", 100, "web"), Vm("dcB", 100, "db")],
            Copies = [new BackupCopyDto("dcA", 100, at, 1000, "nas", vol), new BackupCopyDto("dcB", 100, at, 1000, "nas", vol)],
            Jobs =
            [
                new BackupPlannerJobDto { DatacenterId = "dcA", Job = new BackupJobDto { Id = "j", Enabled = true, Schedule = "daily", Storage = "nas", Selection = BackupSelection.All } },
                new BackupPlannerJobDto { DatacenterId = "dcB", Job = new BackupJobDto { Id = "j", Enabled = true, Schedule = "daily", Storage = "nas", Selection = BackupSelection.All } }
            ]
        }, _Now, TimeZoneInfo.Utc, 24, 5, 14);
        var protection = BackupProtectionRules.Of(report);

        Assert.Multiple(() =>
        {
            Assert.That(report.Protected, Is.Zero, "ni web (dcA) ni db (dcB) n'ont une archive prouvée la leur");
            Assert.That(report.UncertainOwner.Select(u => u.Name), Is.EquivalentTo(new[] { "web", "db" }));
            Assert.That(report.LateGuests, Is.Empty);
            Assert.That(BackupProtectionRules.Text(protection), Does.Contain(BackupProtectionRules.UncertainText(2)));
        });
    }

    [Test]
    public void Build_WhenAProvenCopyIsInThePeriod_ShouldStayProtectedDespiteANewerUncertainOne()
    {
        BackupCopyDto[] copies =
        [
            new("dcA", 100, _Now.AddHours(-1), 1000, "nas", "nas:new.vma.zst"), new("dcB", 100, _Now.AddHours(-1), 1000, "nas", "nas:new.vma.zst"),
            new("dcA", 100, _Now.AddHours(-5), 1000, "local", "local:own.vma.zst")
        ];
        var report = BackupsReportRules.Build(new BackupsReportInput
        {
            ReadAt = _Now, Datacenters = [new ReportPlaceDto("dcA", "dcA", false), new ReportPlaceDto("dcB", "dcB", false)], Guests = [Vm("dcA", 100, "web")],
            Copies = copies,
            Jobs = [new BackupPlannerJobDto { DatacenterId = "dcA", Job = new BackupJobDto { Id = "j", Enabled = true, Schedule = "daily", Storage = "nas", Selection = BackupSelection.All } }]
        }, _Now, TimeZoneInfo.Utc, 24, 5, 14);

        Assert.Multiple(() =>
        {
            Assert.That(report.Protected, Is.EqualTo(1));
            Assert.That(report.UncertainOwner, Is.Empty);
        });
    }
}

/// <summary>Cluster firewall: the whole OSD range (6800-7300), not only its first port (V4A).</summary>
[TestFixture]
public sealed class FirewallOsdRangeTests
{
    private const string Mgmt = "10.0.0.0/24";
    private static readonly string[] _Nodes = ["10.0.0.1", "10.0.0.2", "10.0.0.3"];

    private static readonly FirewallInterface[] _If =
    [
        .. Enumerable.Range(1, 3).SelectMany(n => new[]
        {
            new FirewallInterface("vmbr0", $"10.0.0.{n}/24"), new FirewallInterface("vmbr2", $"10.10.10.{n}/24"), new FirewallInterface("vmbr3", $"10.30.0.{n}/24")
        })
    ];

    private static readonly FirewallRuleDto[] _Access =
    [
        new() { Pos = 0, Type = "in", Action = "ACCEPT", Enabled = true, Source = "192.168.50.10", Proto = "tcp", Dport = "8006" },
        new() { Pos = 1, Type = "in", Action = "ACCEPT", Enabled = true, Source = "192.168.50.10", Proto = "tcp", Dport = "22" }
    ];

    private static FirewallRuleDto R(int pos, string src, string dport) =>
        new() { Pos = pos, Type = "in", Action = "ACCEPT", Enabled = true, Source = src, Proto = "tcp", Dport = dport };

    private static IReadOnlyList<string> Lost(FirewallRuleDto[] extra)
    {
        var before = new FirewallState(true, "ACCEPT", [.. _Access, .. extra], [], [], new Dictionary<string, IReadOnlyList<FirewallRuleDto>>(), Mgmt, true, "ACCEPT", [],
            false, _Nodes, _If, ["10.10.10.0/24"], null, Mgmt, ["10.30.0.0/24"]);
        return ClusterFirewallRules.ClusterFlowsLost(before, before with { PolicyIn = "DROP" });
    }

    [Test]
    public void ClusterFlowsLost_WhenOnlyTheFirstOsdPortIsOpen_ShouldReportCeph() =>
        Assert.That(Lost([R(2, "10.10.10.0/24", "3300"), R(3, "10.10.10.0/24", "6789"), R(4, "10.10.10.0/24", "6800"), R(5, "10.30.0.0/24", "6800")]),
            Does.Contain(Messages.Firewall_Flow_Ceph));

    [Test]
    public void ClusterFlowsLost_WhenTheWholeOsdRangeIsOpenInTwoRules_ShouldNotReportCeph() =>
        Assert.That(Lost([R(2, "10.10.10.0/24", "3300"), R(3, "10.10.10.0/24", "6789"), R(4, "10.10.10.0/24", "6800:7000"), R(5, "10.10.10.0/24", "7001:7300"),
            R(6, "10.30.0.0/24", "6800:7300")]), Does.Not.Contain(Messages.Firewall_Flow_Ceph));
}
