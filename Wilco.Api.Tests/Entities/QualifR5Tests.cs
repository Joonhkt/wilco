using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Cluster firewall and Ceph according to its doc: monitors and MGR on the public network only, OSD (6800-7300) on the public and
///     replication networks.
/// </summary>
[TestFixture]
public sealed class FirewallCephDocsFlowsTests
{
    private const string Mgmt = "10.0.0.0/24";
    private const string Wilco = "192.168.50.10";
    private const string Public = "10.10.10.0/24";
    private const string Cluster = "10.30.0.0/24";
    private static readonly string[] _Nodes = ["10.0.0.1", "10.0.0.2", "10.0.0.3"];

    private static readonly FirewallInterface[] _If =
    [
        .. Enumerable.Range(1, 3).SelectMany(n => new[]
        {
            new FirewallInterface("vmbr0", $"10.0.0.{n}/24"), new FirewallInterface("vmbr2", $"10.10.10.{n}/24"),
            new FirewallInterface("vmbr3", $"10.30.0.{n}/24")
        })
    ];

    private static readonly FirewallRuleDto[] _Access =
    [
        new() { Pos = 0, Type = "in", Action = "ACCEPT", Enabled = true, Source = Wilco, Proto = "tcp", Dport = "8006" },
        new() { Pos = 1, Type = "in", Action = "ACCEPT", Enabled = true, Source = Wilco, Proto = "tcp", Dport = "22" }
    ];

    private static readonly FirewallRuleDto _PublicCeph = new() { Pos = 2, Type = "in", Action = "ACCEPT", Enabled = true, Source = Public, Macro = "Ceph" };

    private static readonly FirewallRuleDto _ClusterOsd =
        new() { Pos = 3, Type = "in", Action = "ACCEPT", Enabled = true, Source = Cluster, Proto = "tcp", Dport = "6800:7300" };

    private static FirewallState State(bool enabled, string policyIn, IReadOnlyList<FirewallRuleDto> rules) =>
        new(enabled, policyIn, rules, [], [], new Dictionary<string, IReadOnlyList<FirewallRuleDto>>(), Mgmt, true, "ACCEPT", [], false,
            _Nodes, _If, [Public], null, Mgmt, [Cluster]);

    [Test]
    public void ClusterFlowsLost_WhenTurningOnWithCephDocsRules_ShouldNotReportCeph()
    {
        var on = State(true, "DROP", [.. _Access, _PublicCeph, _ClusterOsd]);

        Assert.That(ClusterFirewallRules.ClusterFlowsLost(on with { Enabled = false }, on), Does.Not.Contain(Messages.Firewall_Flow_Ceph),
            "les moniteurs n'écoutent jamais sur cluster_network");
    }

    [Test]
    public void ClusterFlowsLost_WhenPolicyInGoesToDropWithCephDocsRules_ShouldNotReportCeph()
    {
        var before = State(true, "ACCEPT", [.. _Access, _PublicCeph, _ClusterOsd]);

        Assert.That(ClusterFirewallRules.ClusterFlowsLost(before, before with { PolicyIn = "DROP" }), Does.Not.Contain(Messages.Firewall_Flow_Ceph));
    }

    [Test]
    public void ClusterFlowsLost_WhenTheReplicationNetworkLosesItsOsdPorts_ShouldReportCeph()
    {
        var on = State(true, "DROP", [.. _Access, _PublicCeph]);

        Assert.That(ClusterFirewallRules.ClusterFlowsLost(on with { Enabled = false }, on), Does.Contain(Messages.Firewall_Flow_Ceph), "OSD ↔ OSD coupés");
    }

    [Test]
    public void ClusterFlowsLost_WhenThePublicNetworkLosesTheMonitors_ShouldReportCeph()
    {
        FirewallRuleDto osdOnly = new() { Pos = 2, Type = "in", Action = "ACCEPT", Enabled = true, Source = Public, Proto = "tcp", Dport = "6800:7300" };
        var on = State(true, "DROP", [.. _Access, osdOnly, _ClusterOsd]);

        Assert.That(ClusterFirewallRules.ClusterFlowsLost(on with { Enabled = false }, on), Does.Contain(Messages.Firewall_Flow_Ceph), "3300/6789 coupés");
    }

    [Test]
    public void ClusterFlowsLost_WhenThePublicNetworkLosesTheOsdPorts_ShouldReportCeph()
    {
        FirewallRuleDto monsOnly = new() { Pos = 2, Type = "in", Action = "ACCEPT", Enabled = true, Source = Public, Proto = "tcp", Dport = "3300,6789" };
        var on = State(true, "DROP", [.. _Access, monsOnly, _ClusterOsd]);

        Assert.That(ClusterFirewallRules.ClusterFlowsLost(on with { Enabled = false }, on), Does.Contain(Messages.Firewall_Flow_Ceph), "clients ↔ OSD coupés");
    }

    [Test]
    public void CephNetworks_WhenConfHasBothNetworks_ShouldSplitPublicAndReplication()
    {
        const string conf = "[global]\n\tpublic_network = 10.10.10.0/24\n\tcluster network = 10.30.0.0/24\n";

        Assert.Multiple(() =>
        {
            Assert.That(ClusterFirewallRules.CephPublicNetworks(conf), Is.EqualTo(new[] { Public }));
            Assert.That(ClusterFirewallRules.CephClusterNetworks(conf), Is.EqualTo(new[] { Cluster }));
            Assert.That(ClusterFirewallRules.CephNetworks(conf), Is.EqualTo(new[] { Public, Cluster }));
        });
    }
}

/// <summary>Identity of a container queued during a lock: the "lock:" line (and the digest it changes) does not count.</summary>
[TestFixture]
public sealed class GuestIdentityLockedTests
{
    private static Dictionary<string, string> Ct(string digest, bool locked, string mac = "BC:24:11:AA:BB:CC", bool net = true)
    {
        var config = new Dictionary<string, string>
        {
            ["hostname"] = "web1", ["rootfs"] = "local-lvm:vm-200-disk-0,size=8G", ["digest"] = digest, ["memory"] = "512"
        };
        if (net)
            config["net0"] = $"name=eth0,bridge=vmbr0,hwaddr={mac},ip=dhcp";
        if (locked)
            config["lock"] = "backup";
        return config;
    }

    private static GuestIdentity Confirmed(IReadOnlyDictionary<string, string> config) =>
        new("dc", 200, "web1", null, GuestIdentityRules.Fingerprint(config))
        {
            Kind = GuestIdentityRules.Kind(config), Digest = GuestIdentityRules.Digest(config), CapturedAt = _At, Tasks = []
        };

    private static readonly DateTimeOffset _At = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    private static GuestObservation Seen(IReadOnlyDictionary<string, string> config) =>
        new(config["hostname"], GuestIdentityRules.Kind(config), null, GuestIdentityRules.Fingerprint(config), GuestIdentityRules.Digest(config));

    [Test]
    public void Judge_WhenCtQueuedWhileLockedThenUnlocked_ShouldBeSame()
    {
        var confirmed = Confirmed(Ct(new string('a', 40), locked: true));

        Assert.That(GuestIdentityRules.Judge(confirmed, Seen(Ct(new string('b', 40), locked: false)), false),
            Is.EqualTo(GuestIdentityVerdict.Same), "même CT, seule la ligne lock est partie");
    }

    // Before R6: "Same" (digest skipped during the lock, rootfs taken as a marker); V4A proved that another CT without a card
    // passed too. Without a marker: Unknown, the action only goes shortly after the confirmation.
    [Test]
    public void Judge_WhenNetlessCtQueuedWhileLockedThenUnlocked_ShouldBeUnknownAndProceedOnlyInTheWindow()
    {
        var confirmed = Confirmed(Ct(new string('a', 40), locked: true, net: false));
        var verdict = GuestIdentityRules.Judge(confirmed, Seen(Ct(new string('b', 40), locked: false, net: false)), false);

        Assert.Multiple(() =>
        {
            Assert.That(verdict, Is.EqualTo(GuestIdentityVerdict.Unknown));
            Assert.That(GuestIdentityRules.Proceeds(verdict, confirmed, _At.AddSeconds(60), TimeSpan.FromSeconds(120), false), Is.True);
            Assert.That(GuestIdentityRules.Proceeds(verdict, confirmed, _At.AddSeconds(600), TimeSpan.FromSeconds(120), false), Is.False);
        });
    }

    [Test]
    public void Judge_WhenAnotherCtWithTheSameNameTookTheIdDuringTheLock_ShouldBeDifferent()
    {
        var confirmed = Confirmed(Ct(new string('a', 40), locked: true));

        Assert.That(GuestIdentityRules.Judge(confirmed, Seen(Ct(new string('b', 40), locked: false, mac: "BC:24:11:00:00:01")), false),
            Is.EqualTo(GuestIdentityVerdict.Different));
    }

    [Test]
    public void RefusalMessage_WhenSameNameButRestored_ShouldNameWhatChangedNotTheNameTwice()
    {
        var confirmed = Confirmed(Ct("aaa", locked: false));

        var message = GuestIdentityRules.RefusalMessage(confirmed, Seen(Ct("bbb", locked: false)), GuestIdentityVerdict.Different, replacedSince: true);

        Assert.Multiple(() =>
        {
            Assert.That(message, Does.Contain(Messages.GuestIdentity_Diff_Config));
            Assert.That(message, Does.Not.Contain("« web1 » trouvée"));
        });
    }

    [Test]
    public void RefusalMessage_WhenAnotherName_ShouldKeepExpectedAndFound() =>
        Assert.That(GuestIdentityRules.RefusalMessage(Confirmed(Ct("aaa", locked: false)), Seen(Ct("aaa", locked: false)) with { Name = "db1" },
                GuestIdentityVerdict.Different, false),
            Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.GuestIdentity_Changed, 200, "web1", "db1")));
}

/// <summary>Archive of a storage shared by two datacenters whose owner is not proven: counted, marked "owner uncertain".</summary>
[TestFixture]
public sealed class BackupUncertainOwnerTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    private static GuestSummary Vm(string dc, int id = 100, string name = "web1") => new()
    {
        DatacenterId = dc, DatacenterName = dc, VmId = id, Name = name, Node = "pve1", Status = "running", Type = GuestType.Qemu
    };

    private static BackupsReportDto Build(IReadOnlyList<GuestSummary> guests, IReadOnlyList<BackupCopyDto> copies) => BackupsReportRules.Build(
        new BackupsReportInput
        {
            ReadAt = _Now, Datacenters = [new ReportPlaceDto("dcA", "dcA", false), new ReportPlaceDto("dcB", "dcB", false)], Guests = guests,
            Copies = copies,
            Jobs = [new BackupPlannerJobDto { DatacenterId = "dcA", Job = new BackupJobDto { Id = "j", Enabled = true, Schedule = "daily", Storage = "nas", Selection = BackupSelection.All } }]
        }, _Now, TimeZoneInfo.Utc, 24, 5, 14);

    [TestCase(null)]
    [TestCase("web1 (pve1)")]
    public void Owned_WhenSharedArchiveNotesDoNotDecide_ShouldStayWithTheDatacenterThatHasTheVmMarkedUncertain(string? notes)
    {
        var at = _Now.AddHours(-10);
        BackupCopyDto[] copies =
        [
            new("dcA", 100, at, 1000, "nas", "nas:backup/vzdump-qemu-100.vma.zst", notes), new("dcB", 100, at, 1000, "nas", "nas:backup/vzdump-qemu-100.vma.zst", notes)
        ];

        var owned = BackupProtectionRules.Owned(copies, (dc, vm) => dc == "dcA" && vm == 100 ? "web1" : null);

        Assert.That(owned.Select(c => (c.DatacenterId, c.UncertainOwner)), Is.EqualTo(new[] { ("dcA", true) }), "dcB n'a pas de VM 100");
    }

    [Test]
    public void Owned_WhenNotesProveTheOtherDatacenter_ShouldExcludeIt()
    {
        var at = _Now.AddHours(-10);
        BackupCopyDto[] copies = [new("dcA", 100, at, 1000, "nas", "nas:f.vma.zst", "db"), new("dcB", 100, at, 1000, "nas", "nas:f.vma.zst", "db")];

        var owned = BackupProtectionRules.Owned(copies, (dc, _) => dc == "dcA" ? "web1" : "db");

        Assert.That(owned.Select(c => (c.DatacenterId, c.UncertainOwner)), Is.EqualTo(new[] { ("dcB", false) }));
    }

    [Test]
    public void Owned_WhenSingleDatacenter_ShouldBeUnchanged()
    {
        BackupCopyDto[] copies = [new("dcA", 100, _Now, 1000, "nas", "nas:f.vma.zst")];

        Assert.That(BackupProtectionRules.Owned(copies, (_, _) => "web1"), Is.SameAs(copies));
    }

    [Test]
    // Before R6: counted as protected (false green proven by V4A); R6 decision: "to check", neither protected nor late.
    public void Build_WhenTheOnlyArchiveHasAnUncertainOwner_ShouldMarkTheVmToCheckAndListIt()
    {
        var at = _Now.AddHours(-10);
        var report = Build([Vm("dcA")], [new("dcA", 100, at, 1000, "nas", "nas:f.vma.zst"), new("dcB", 100, at, 1000, "nas", "nas:f.vma.zst")]);

        Assert.Multiple(() =>
        {
            Assert.That(report.Protected, Is.Zero, "jamais vert sans preuve que l'archive est la sienne");
            Assert.That(report.LateGuests, Is.Empty, "ni « sans sauvegarde » sans preuve non plus");
            Assert.That(report.UncertainOwner.Select(u => (u.DatacenterId, u.VmId, u.Name)), Is.EqualTo(new[] { ("dcA", 100, "web1") }));
            Assert.That(BackupProtectionRules.Of(report).Uncertain, Is.EqualTo(1));
            Assert.That(ReportClientScope.Backups(report, new HashSet<(string, int)> { ("dcA", 101) }).UncertainOwner, Is.Empty, "hors périmètre du client");
        });
    }

    [Test]
    public void Text_WhenSomeProtectionIsUncertain_ShouldSayIt() =>
        Assert.That(BackupProtectionRules.Text(new BackupProtection(2, 1, 0, 24, 1)), Does.Contain("1 à vérifier").And.Contain("sans propriétaire"));
}
