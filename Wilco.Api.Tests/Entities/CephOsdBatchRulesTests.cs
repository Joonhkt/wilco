using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Add disks": refusal when Ceph is not healthy or paused, request revalidated against the plan, creation order.</summary>
[TestFixture]
public sealed class CephOsdBatchRulesTests
{
    private static readonly DatacenterRef _Dc = new("dc", "Paris", DatacenterProtection.Test);

    private static CephOverviewDto Overview(string health = "HEALTH_OK", string[]? flags = null, int unclean = 0) => new()
    {
        Datacenter = _Dc, Installed = true, Health = health,
        Flags = [.. (flags ?? []).Select(f => new CephFlagDto { Name = f })],
        Pgs = new CephPgSummaryDto
        {
            States = unclean == 0
                ? [new CephPgStateDto { State = "active+clean", Count = 128 }]
                : [new CephPgStateDto { State = "active+clean", Count = 100 }, new CephPgStateDto { State = "active+undersized+degraded", Count = unclean }]
        }
    };

    private static CephSetupPlanDto Plan() => new()
    {
        Datacenter = _Dc,
        Initialized = true,
        Nodes =
        [
            new CephSetupNodeDto { Name = "pve-02", State = CephNodeState.Ready, FreeDisks = [new CephFreeDiskDto { DevPath = "/dev/sdc" }], OsdBySsh = true },
            new CephSetupNodeDto { Name = "pve-01", State = CephNodeState.Ready, FreeDisks = [new CephFreeDiskDto { DevPath = "/dev/sdd" }, new CephFreeDiskDto { DevPath = "/dev/sdc" }] },
            new CephSetupNodeDto { Name = "pve-03", State = CephNodeState.Offline }
        ]
    };

    private static CephOsdBatchRequest Request(string? deviceClass = null, params (string Node, string Dev)[] disks) => new()
    {
        Disks = [.. disks.Select(d => new CephDiskRef { Node = d.Node, DevPath = d.Dev })], DeviceClass = deviceClass
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Validate_WhenNothingIsChosenTwiceOrTheClassIsUnknown_ShouldRefuse", Validate_WhenNothingIsChosenTwiceOrTheClassIsUnknown_ShouldRefuse),
            ("WayNote_WhenANodeHasNoSshKey_ShouldNameItForAManualStep", WayNote_WhenANodeHasNoSshKey_ShouldNameItForAManualStep),
            ("Order_ShouldGoNodeAfterNodeThenDiskAfterDisk", Order_ShouldGoNodeAfterNodeThenDiskAfterDisk),
            ("Refusals_WhenCephIsPaused_ShouldNameThePauseFlagsOnce", Refusals_WhenCephIsPaused_ShouldNameThePauseFlagsOnce),
            ("Refusals_WhenCephIsInErrorWithUncleanPgs_ShouldGiveEveryReason", Refusals_WhenCephIsInErrorWithUncleanPgs_ShouldGiveEveryReason),
            ("Refusals_WhenCephIsUnreadable_ShouldRefuse", Refusals_WhenCephIsUnreadable_ShouldRefuse),
            ("Validate_WhenEveryDiskIsFreeOnAReadyNode_ShouldAccept", Validate_WhenEveryDiskIsFreeOnAReadyNode_ShouldAccept),
            ("""Validate_WhenADiskCannotTakeAnOsd_ShouldSayWhy ("pve-01", "/dev/sda", "n'est plus libre")""", () => Validate_WhenADiskCannotTakeAnOsd_ShouldSayWhy("pve-01", "/dev/sda", "n'est plus libre")),
            ("""Validate_WhenADiskCannotTakeAnOsd_ShouldSayWhy ("pve-03", "/dev/sdc", "pas prêt sur pve-03")""", () => Validate_WhenADiskCannotTakeAnOsd_ShouldSayWhy("pve-03", "/dev/sdc", "pas prêt sur pve-03")),
            ("""Validate_WhenADiskCannotTakeAnOsd_ShouldSayWhy ("pve-09", "/dev/sdc", "pas prêt sur pve-09")""", () => Validate_WhenADiskCannotTakeAnOsd_ShouldSayWhy("pve-09", "/dev/sdc", "pas prêt sur pve-09")),
            ("Nodes_ShouldKeepReadyNodesWithAFreeDiskByName", Nodes_ShouldKeepReadyNodesWithAFreeDiskByName),
            ("Refusals_WhenCephIsHealthy_ShouldBeEmpty", Refusals_WhenCephIsHealthy_ShouldBeEmpty));

        void Validate_WhenNothingIsChosenTwiceOrTheClassIsUnknown_ShouldRefuse() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephOsdBatchRules.Validate(Request(), Plan()), Is.EqualTo("Aucun disque choisi."));
                Assert.That(CephOsdBatchRules.Validate(Request(null, ("pve-01", "/dev/sdc"), ("pve-01", "/dev/sdc")), Plan()), Does.Contain("deux fois"));
                Assert.That(CephOsdBatchRules.Validate(Request("rapide", ("pve-01", "/dev/sdc")), Plan()), Does.Contain("rapide"));
            });

        void WayNote_WhenANodeHasNoSshKey_ShouldNameItForAManualStep() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephOsdBatchRules.WayNote(Request(null, ("pve-02", "/dev/sdc")).Disks, Plan()), Does.Contain("clé SSH de maintenance"));
                Assert.That(CephOsdBatchRules.WayNote(Request(null, ("pve-01", "/dev/sdc"), ("pve-02", "/dev/sdc")).Disks, Plan()), Does.Contain("pve-01"));
                Assert.That(CephOsdBatchRules.WayNote([], Plan()), Is.Null);
            });

        void Order_ShouldGoNodeAfterNodeThenDiskAfterDisk() =>
            Assert.That(CephOsdBatchRules.Order(Request(null, ("pve-02", "/dev/sdc"), ("pve-01", "/dev/sdd"), ("pve-01", "/dev/sdc")).Disks)
                .Select(d => $"{d.Node} {d.DevPath}"), Is.EqualTo(new[] { "pve-01 /dev/sdc", "pve-01 /dev/sdd", "pve-02 /dev/sdc" }));

        void Refusals_WhenCephIsPaused_ShouldNameThePauseFlagsOnce() =>
            Assert.That(CephOsdBatchRules.Refusals(Overview(flags: ["noout", "norebalance", "noscrub"])), Is.EqualTo(new[] { "Ceph en maintenance (noout, norebalance)" }));

        void Refusals_WhenCephIsInErrorWithUncleanPgs_ShouldGiveEveryReason() =>
            Assert.That(CephOsdBatchRules.Refusals(Overview("HEALTH_ERR", unclean: 3)), Has.Count.EqualTo(2));

        void Refusals_WhenCephIsUnreadable_ShouldRefuse() =>
            Assert.That(CephOsdBatchRules.Refusals(Overview() with { Error = "timeout" }), Has.Count.EqualTo(1));

        void Validate_WhenEveryDiskIsFreeOnAReadyNode_ShouldAccept() =>
            Assert.That(CephOsdBatchRules.Validate(Request("ssd", ("pve-01", "/dev/sdc"), ("pve-02", "/dev/sdc")), Plan()), Is.Null);

        void Validate_WhenADiskCannotTakeAnOsd_ShouldSayWhy(string node, string dev, string expected) =>
            Assert.That(CephOsdBatchRules.Validate(Request(null, (node, dev)), Plan()), Does.Contain(expected));

        void Nodes_ShouldKeepReadyNodesWithAFreeDiskByName() =>
            Assert.That(CephOsdBatchRules.Nodes(Plan()).Select(n => n.Name), Is.EqualTo(new[] { "pve-01", "pve-02" }));

        void Refusals_WhenCephIsHealthy_ShouldBeEmpty() => Assert.That(CephOsdBatchRules.Refusals(Overview("HEALTH_WARN")), Is.Empty);
    }

    [Test]
    public void ShouldLoadPlan_WhenTheWindowWaitsForCephToBeHealthy_ShouldLoadOnceNothingRefusesAnymore()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CephOsdBatchRules.ShouldLoadPlan(open: true, refused: false, planRead: false, failed: false, reading: false), Is.True, "Ceph est redevenu sain : le plan se lit");
            Assert.That(CephOsdBatchRules.ShouldLoadPlan(open: true, refused: true, planRead: false, failed: false, reading: false), Is.False, "toujours refusé");
            Assert.That(CephOsdBatchRules.ShouldLoadPlan(open: false, refused: false, planRead: false, failed: false, reading: false), Is.False, "fenêtre fermée");
            Assert.That(CephOsdBatchRules.ShouldLoadPlan(open: true, refused: false, planRead: true, failed: false, reading: false), Is.False, "plan déjà lu");
            Assert.That(CephOsdBatchRules.ShouldLoadPlan(open: true, refused: false, planRead: false, failed: true, reading: false), Is.False, "erreur affichée : « Réessayer » relit");
            Assert.That(CephOsdBatchRules.ShouldLoadPlan(open: true, refused: false, planRead: false, failed: false, reading: true), Is.False, "lecture en cours");
        });
    }
}
