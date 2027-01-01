using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class CephCleanupRulesTests
{
    private static CephOverviewDto Overview(params CephCheckDto[] checks) => new()
    {
        Datacenter = new DatacenterRef("dc", "dc-a", DatacenterProtection.Test), Installed = true, Health = "HEALTH_WARN",
        Capacity = new CephCapacityDto { Total = 100, Used = 60 },
        Hosts = [new CephOsdHostDto { Name = "pve1", Osds = [Osd(4, 0.91), Osd(7, 0.87), Osd(8, 0.40)] }],
        Pools = [new CephPoolDto { Name = "vm-pool", PercentUsed = 0.5, BytesUsed = 900, QuotaBytes = 1000 }, new CephPoolDto { Name = ".mgr", System = true, PercentUsed = 0.99 }],
        Checks = checks
    };

    private static CephOsdDto Osd(int id, double ratio, bool up = true, bool isIn = true, string? cls = null) =>
        new() { Id = id, Name = $"osd.{id}", UsedRatio = ratio, Status = up ? "up" : "down", In = isIn, DeviceClass = cls };

    [Test]
    public void Signals_WhenOsdsAndAPoolQuotaPassNearfull_ShouldListThemWithTheCephThresholdAndSkipSystemPools()
    {
        var signals = CephCleanupRules.Signals(Overview(new CephCheckDto { Code = "OSD_NEARFULL", Message = "2 nearfull osd(s)" },
            new CephCheckDto { Code = "MON_DISK_LOW", Message = "mon pve2 is low on available space" }));

        Assert.Multiple(() =>
        {
            Assert.That(signals, Has.Count.EqualTo(3));
            Assert.That(signals[0].Text, Does.Contain("osd.4 91").And.Contain("osd.7 87").And.Not.Contain("osd.8"));
            Assert.That(signals[1].Text, Does.Contain("vm-pool 90").And.Not.Contain(".mgr"), "quota 900/1000 compté");
            Assert.That(signals[2].Text, Does.Contain("MON_DISK_LOW"));
            Assert.That(signals.Any(s => s.Text.Contains("OSD_NEARFULL", StringComparison.Ordinal)), Is.False, "déjà dit par la ligne des OSD");
            Assert.That(signals.All(s => !s.Danger), Is.True);
        });
    }

    [Test]
    public void PoolRatio_WhenThePoolIsReplicated_ShouldCompareTheQuotaWithTheDataBeforeReplication()
    {
        var pool = new CephPoolDto { Name = "vm-pool", Size = 3, PercentUsed = 0.1, BytesUsed = 1200, QuotaBytes = 1000 };

        Assert.That(CephCleanupRules.PoolRatio(pool), Is.EqualTo(0.4).Within(0.001), "1200 octets bruts / 3 copies = 400 sur un quota de 1000, pas 120 %");
    }

    [Test]
    public void Signals_WhenAMonitorDiskIsCritical_ShouldPutItFirstInRed()
    {
        var signals = CephCleanupRules.Signals(Overview(new CephCheckDto { Code = "MON_DISK_CRIT", Message = "mon pve2 is very low", Severity = "HEALTH_ERR" }));

        Assert.That(signals[0], Has.Property(nameof(CephCleanupSignalDto.Danger)).True.And.Property(nameof(CephCleanupSignalDto.Text)).Contains("MON_DISK_CRIT"));
    }

    [Test]
    public void ParseSpace_WhenTheScriptAnswers_ShouldReadEachLineAndIgnoreBrokenOnes()
    {
        var read = CephCleanupRules.ParseSpace("ceph-space-begin\nmon-store=pve2:18874368\nmon-disk=78\njournal=1843200\nbalancer=crush-compat:0\ntrash=vm-pool:3\ntrash=bad\nmon-disk=x\nceph-space-end\n");

        Assert.Multiple(() =>
        {
            Assert.That(read.Stores, Is.EqualTo(new[] { ("pve2", 18874368L) }));
            Assert.That(read.MonDiskPercent, Is.EqualTo(78));
            Assert.That(read.JournalKb, Is.EqualTo(1843200));
            Assert.That((read.BalancerMode, read.BalancerActive), Is.EqualTo(("crush-compat", (bool?)false)));
            Assert.That(read.Trash, Is.EquivalentTo(new Dictionary<string, int> { ["vm-pool"] = 3 }));
        });
    }

    private static readonly CephCleanupPoolDto[] Pools = [new() { Name = "vm-pool", TrashImages = 3 }, new() { Name = "backup", TrashImages = 0 }];

    private static readonly CephCleanupMonDto[] Mons =
        [new() { Name = "pve2", Node = "pve2", StoreBytes = 18L << 30, JournalBytes = 2L << 30 }, new() { Name = "pve9", Error = "introuvable" }];

    [Test]
    public void Gestures_WhenCephIsHealthy_ShouldProposeEachUsefulGestureUncheckedWithItsRisk()
    {
        var gestures = CephCleanupRules.Gestures(Pools, "none", false, Mons, CephLevel.Ok, null);

        Assert.Multiple(() =>
        {
            Assert.That(gestures.Select(g => g.Id), Is.EqualTo(new[] { "trash:vm-pool", "balancer", "compact:pve2", "logs:pve2" }));
            Assert.That(gestures.Single(g => g.Kind == CephCleanupKind.TrashPurge).Definitive, Is.True, "corbeille vidée : définitif");
            Assert.That(gestures.Where(g => g.Kind != CephCleanupKind.TrashPurge).All(g => !g.Definitive), Is.True);
            Assert.That(gestures.All(g => g.DisabledReason is null), Is.True);
        });
    }

    [Test]
    public void Gestures_WhenCephIsDegradedOrBusy_ShouldGreyTheRebalanceOrEverything()
    {
        var degraded = CephCleanupRules.Gestures(Pools, "none", false, Mons, CephLevel.Degraded, null);
        var busy = CephCleanupRules.Gestures(Pools, "none", false, Mons, CephLevel.Ok, "Recréer osd.4");
        var upmap = CephCleanupRules.Gestures(Pools, "upmap", true, Mons, CephLevel.Ok, null);

        Assert.Multiple(() =>
        {
            Assert.That(degraded.Single(g => g.Id == CephCleanupRules.BalancerId).DisabledReason, Is.Not.Null);
            Assert.That(degraded.Where(g => g.Id != CephCleanupRules.BalancerId).All(g => g.DisabledReason is null), Is.True);
            Assert.That(busy.All(g => g.DisabledReason?.Contains("Recréer osd.4", StringComparison.Ordinal) == true), Is.True);
            Assert.That(upmap.Select(g => g.Id), Has.No.Member(CephCleanupRules.BalancerId), "balancer déjà en upmap et actif");
        });
    }

    [Test]
    public void Refusal_WhenTheRequestIsEmptyChangedOrGreyed_ShouldSayWhy()
    {
        var gestures = CephCleanupRules.Gestures(Pools, "none", false, Mons, CephLevel.Degraded, null);

        Assert.Multiple(() =>
        {
            Assert.That(CephCleanupRules.Refusal([], gestures, out var empty), Is.Not.Null);
            Assert.That(empty, Is.False);
            Assert.That(CephCleanupRules.Refusal(["trash:backup"], gestures, out var changed), Is.Not.Null);
            Assert.That(changed, Is.True, "corbeille vide : plus proposé, 409");
            Assert.That(CephCleanupRules.Refusal([CephCleanupRules.BalancerId], gestures, out _), Is.Not.Null, "grisé : Ceph pas sain");
            Assert.That(CephCleanupRules.Refusal(["trash:vm-pool", "compact:pve2"], gestures, out _), Is.Null);
        });
    }

    [Test]
    public void OutReasons_WhenAnOsdIsAlreadyDownOrTheOthersWouldPassNearfull_ShouldRefuseLikeTheHealth()
    {
        CephPoolDto[] pools = [new() { Name = "vm", Size = 3, MinSize = 2 }];
        CephOsdDto[] oneDown = [Osd(1, 0.1), Osd(2, 0.1), Osd(3, 0.1, up: false), Osd(4, 0.1)];
        CephOsdDto[] full = [.. new[] { 1, 2, 3 }.Select(id => Osd(id, 0.8) with { Total = 100, Used = 80 })];

        Assert.Multiple(() =>
        {
            Assert.That(CephSetupRules.OutReasons(4, oneDown, pools, true, 0.85).Single(), Does.Contain("vm"), "3 copies, 2 au moins : un OSD hors service plus la cible");
            Assert.That(CephSetupRules.OutReasons(4, [Osd(1, 0.1), Osd(2, 0.1), Osd(4, 0.1)], pools, true, 0.85), Is.Empty);
            Assert.That(CephSetupRules.OutReasons(3, full, [], true, 0.85), Has.Count.EqualTo(1), "les deux autres pleins à 120 %");
            Assert.That(CephSetupRules.OutReasons(3, full, [], true, 0.85).Single(), Is.EqualTo(CephSetupRules.RemoveReasons([], [], CephSetupRules.FillAfterOut(full, 3), 0.85).Single()));
        });
    }

    [Test]
    public void OutReasons_WhenAPoolWouldFallUnderItsMinSize_ShouldRefuseAndCountOnlyItsDeviceClass()
    {
        CephOsdDto[] osds = [Osd(1, 0.1, cls: "ssd"), Osd(2, 0.1, cls: "ssd"), Osd(3, 0.1, cls: "hdd"), Osd(4, 0.1, cls: "hdd"), Osd(5, 0.1, up: false, cls: "hdd")];
        CephPoolDto[] pools = [new() { Name = "fast", MinSize = 2, DeviceClass = "ssd" }, new() { Name = "bulk", MinSize = 2, DeviceClass = "hdd" }];

        Assert.Multiple(() =>
        {
            Assert.That(CephSetupRules.OutReasons(1, osds, pools, true, 0.85), Has.Count.EqualTo(1).And.Some.Contains("fast"), "1 ssd resterait, min_size 2");
            Assert.That(CephSetupRules.OutReasons(3, osds, pools, true, 0.85).Single(), Does.Contain("bulk"), "l'OSD arrêté ne compte pas");
            Assert.That(CephSetupRules.OutReasons(1, osds, [new CephPoolDto { Name = "all", MinSize = 2 }], true, 0.85), Is.Empty, "sans classe : tous les OSD");
            Assert.That(CephSetupRules.OutReasons(1, [Osd(1, 0.1, isIn: false)], pools, true, 0.85).Single(), Does.Contain("sorti"));
            Assert.That(CephSetupRules.OutReasons(1, osds, [], false, 0.85), Has.Count.EqualTo(1), "pools illisibles : refusé");
            Assert.That(CephSetupRules.InReasons(true), Has.Count.EqualTo(1));
            Assert.That(CephSetupRules.InReasons(false), Is.Empty);
        });
    }

    [TestCase(3, 3, true)]
    [TestCase(3, 1, true)]
    [TestCase(3, 4, false)]
    [TestCase(3, 0, false)]
    [TestCase(3, null, false)]
    public void TrashAsShown_WhenReadAgainBeforeEmptying_ShouldRefuseMoreImagesOrAnUnreadTrash(int shown, int? now, bool expected) =>
        Assert.That(CephCleanupRules.TrashAsShown([new CephCleanupPoolDto { Name = "vm", TrashImages = shown }],
            [new CephCleanupPoolDto { Name = "bulk", TrashImages = 1 }, new CephCleanupPoolDto { Name = "vm", TrashImages = now }], "vm"), Is.EqualTo(expected));

    [TestCase("pve1", "pve1 : la commande « ceph-space » a fini en erreur (code 3).", "la commande « ceph-space » a fini en erreur (code 3).")]
    [TestCase("pve1", "pve1: command \"ceph-space\" ended in error (code 3).", "command \"ceph-space\" ended in error (code 3).")]
    [TestCase("pve1", "Clé SSH de maintenance absente.", "Clé SSH de maintenance absente.")]
    public void MonitorError_WhenTheMessageStartsWithTheNode_ShouldDropIt(string node, string error, string expected) =>
        Assert.That(CephCleanupRules.MonitorError(node, error), Is.EqualTo(expected));
}
