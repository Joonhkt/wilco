using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Copies placeable by a CRUSH rule (failure domains with OSDs in service), min_size protected (editing a pool, spreading across
///     sites), noup / nodown / noin flags before a restart or an OSD addition, Ceph daemons on node removal, parts of Ceph not read
///     in Health.
/// </summary>
[TestFixture]
[SetCulture("fr-FR")]
[SetUICulture("fr-FR")]
public sealed class CephCopiesQualifTests
{
    private static readonly DatacenterRef _Dc = new("dc1", "dc1", DatacenterProtection.Test);

    private static CephOsdChain Chain(string cls, string host, int id, bool places = true) =>
        new(cls, [("root", "default"), ("host", host), ("osd", $"osd.{id}")]) { Places = places };

    private static CephCrushRuleDto Rule(string name, string? cls) =>
        new() { Name = name, Root = "default", Domain = "host", DeviceClass = cls, Simple = true, Readable = true };

    private static CephOsdDto Osd(int id, string host) => new() { Id = id, Name = $"osd.{id}", Host = host, DeviceClass = "ssd", Status = "up", In = true };

    private static CephOverviewDto Healthy(params string[] flags) => new()
    {
        Datacenter = _Dc, Installed = true, Health = CephHealth.Ok, Node = "pve1",
        Hosts =
        [
            new CephOsdHostDto { Name = "pve1", Osds = [Osd(0, "pve1")] },
            new CephOsdHostDto { Name = "pve2", Osds = [Osd(1, "pve2")] },
            new CephOsdHostDto { Name = "pve3", Osds = [Osd(2, "pve3")] }
        ],
        Monitors = [new CephMonDto { Name = "pve1", InQuorum = true }, new CephMonDto { Name = "pve2", InQuorum = true }, new CephMonDto { Name = "pve3", InQuorum = true }],
        Managers = new CephManagersDto { Active = "pve1", Available = true },
        Pgs = new CephPgSummaryDto { Total = 128, States = [new CephPgStateDto { State = "active+clean", Count = 128 }] },
        Flags = [.. flags.Select(f => new CephFlagDto { Name = f })]
    };

    [Test]
    public void PlaceTooFew_WhenTheRuleClassIsOnTwoHostsOfThree_ShouldRefuseThreeCopies()
    {
        var roots = CephCrushRuleRules.Roots([Chain("ssd", "pve1", 0), Chain("ssd", "pve2", 1), Chain("hdd", "pve3", 2)]);
        IReadOnlyList<CephCrushRuleDto> rules = [Rule("replicated_rule", null), Rule("ssd-host", "ssd")];

        Assert.Multiple(() =>
        {
            Assert.That(CephCrushRuleRules.PlaceTooFew("vm-ssd", 3, "ssd-host", rules, roots), Does.Contain("ne place que 2 copies"));
            Assert.That(CephCrushRuleRules.PlaceTooFew("vm-ssd", 2, "ssd-host", rules, roots), Is.Null);
            Assert.That(CephCrushRuleRules.PlaceTooFew("vm", 3, null, rules, roots), Is.Null, "règle par défaut : 3 hôtes");
        });
    }

    [Test]
    public void MaxCopies_WhenEveryOsdOfAHostIsDownOutOrEmptied_ShouldNotCountThatHost()
    {
        var roots = CephCrushRuleRules.Roots(
        [
            Chain("ssd", "pve1", 0), Chain("ssd", "pve2", 1), Chain("ssd", "pve3", 2, places: false), Chain("ssd", "pve3", 3, places: false)
        ]);

        Assert.Multiple(() =>
        {
            Assert.That(CephCrushRuleRules.MaxCopies(Rule("replicated_rule", null), roots), Is.EqualTo(2));
            Assert.That(CephCrushRuleRules.MaxCopies(Rule("ssd-host", "ssd"), roots), Is.EqualTo(2));
            Assert.That(roots.Single().Levels.Single().Count, Is.EqualTo(3), "l'hôte reste dans l'arbre (choix d'une règle)");
        });
    }

    [Test]
    public void Copies_WhenThreeSitesOrMoreAndThePoolKeepsTwoCopies_ShouldNeverRaiseMinSizeToSize()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CephSiteRules.Copies(3, false, 2, 1), Is.EqualTo((2, 1)));
            Assert.That(CephSiteRules.Copies(4, false, 2, 1), Is.EqualTo((2, 1)));
            Assert.That(CephSiteRules.Copies(3, false, 3, 2), Is.EqualTo((3, 2)));
            Assert.That(CephSiteRules.Copies(3, false, 1, 1), Is.EqualTo((1, 1)));
        });
    }

    [Test]
    public void EditError_WhenMinSizeIsRaisedToSize_ShouldRefuse()
    {
        var current = new CephPoolDto { Name = "vm", Type = "replicated", Size = 3, MinSize = 2, Autoscale = "on", CrushRule = "replicated_rule" };
        var already = current with { MinSize = 3 };

        Assert.Multiple(() =>
        {
            Assert.That(CephManageRules.EditError(new CephPoolEditRequest { Size = 3, MinSize = 3, Autoscale = "on" }, current), Does.Contain("figerait les écritures"));
            Assert.That(CephManageRules.EditError(new CephPoolEditRequest { Size = 2, MinSize = 2, Autoscale = "on" }, current), Does.Contain("figerait les écritures"));
            Assert.That(CephManageRules.EditError(new CephPoolEditRequest { Size = 1, MinSize = 1, Autoscale = "on" }, current), Is.Null, "une seule copie : avertie");
            Assert.That(CephManageRules.EditError(new CephPoolEditRequest { Size = 3, MinSize = 3, Autoscale = "warn" }, already), Is.Null,
                "pool déjà à 3/3 : un autre réglage reste permis");
        });
    }

    [Test]
    public void RestartRefusals_WhenNoupOrNodownIsSet_ShouldRefuse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CephAlignRules.RestartRefusals(Healthy("noup"), "pve1", []), Has.Some.Contains("noup"));
            Assert.That(CephAlignRules.RestartRefusals(Healthy("nodown"), "pve1", []), Has.Some.Contains("nodown"));
            Assert.That(CephAlignRules.RestartRefusals(Healthy("noout"), "pve1", []), Is.Empty);
        });
    }

    [Test]
    public void OsdBatchRefusals_WhenNoupOrNoinIsSet_ShouldRefuse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CephOsdBatchRules.Refusals(Healthy("noup")), Has.Some.Contains("noup"));
            Assert.That(CephOsdBatchRules.Refusals(Healthy("noin")), Has.Some.Contains("noin"));
            Assert.That(CephOsdBatchRules.Refusals(Healthy()), Is.Empty);
        });
    }

    [Test]
    public void CephPrecheck_WhenNoupIsSetAndTheNodeGoesDown_ShouldBlock()
    {
        IReadOnlyList<CephCheckDto> checks = [new CephCheckDto { Code = "OSDMAP_FLAGS", Message = "noout,noup flag(s) set" }];
        var pgs = new CephPgSummaryDto { Total = 64, States = [new CephPgStateDto { State = "active+clean", Count = 64 }] };
        var osds = new CephOsdCountsDto { Total = 6, Up = 6, In = 6 };

        var (down, message) = MaintenancePlanner.CephPrecheck("HEALTH_WARN", checks, pgs, osds, nodeGoesDown: true);
        var (stays, _) = MaintenancePlanner.CephPrecheck("HEALTH_WARN", [checks[0] with { Message = "noout flag(s) set" }], pgs, osds, nodeGoesDown: true);

        Assert.Multiple(() =>
        {
            Assert.That((down, message), Is.EqualTo((MaintenanceCheckStatus.Blocking, Messages.CephOsd_StuckFlags.Replace("{0}", "noup", StringComparison.Ordinal))));
            Assert.That(stays, Is.Not.EqualTo(MaintenanceCheckStatus.Blocking), "noout seul : posé par la maintenance elle-même");
        });
    }

    private static NodeRemovalFacts Removal(NodeRemovalCeph ceph, bool online = true) => new()
    {
        DatacenterId = "dc1", Node = "pve3", Online = online, ClusterNodes = 3, OnlineOthers = 2, Quorate = true, QDevice = QDeviceState.Absent,
        Runner = "pve1", Ceph = ceph
    };

    private static NodeRemovalCeph Daemons() => new()
    {
        Installed = true, Monitor = true, Manager = true, Mds = true, Monitors = 3, MonitorsInQuorum = 3, MonitorInQuorum = true, ManagersAfter = 1,
        MdsActive = true, MdsUpAfter = 1, HostsAfter = 3, OsdsAfter = 3, MaxPoolSize = 3, BiggestPool = "vm"
    };

    [Test]
    public void Refusals_WhenTheNodeHoldsTheLastManagerOrTheOnlyRunningMds_ShouldRefuse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(NodeRemovalRules.Refusals(Removal(Daemons())), Is.Empty, "un autre manager et un MDS en secours");
            Assert.That(NodeRemovalRules.Refusals(Removal(Daemons() with { ManagersAfter = 0 })), Has.Some.Contains("seul manager"));
            Assert.That(NodeRemovalRules.Refusals(Removal(Daemons() with { MdsUpAfter = 0 })), Has.Some.Contains("seul MDS"));
            Assert.That(NodeRemovalRules.Refusals(Removal(Daemons() with { MdsUpAfter = 0, MdsActive = false })), Is.Empty, "MDS en secours seulement");
            Assert.That(NodeRemovalRules.Refusals(Removal(Daemons() with { ManagersAfter = 0, MdsUpAfter = 0 }, online: false)), Is.Empty,
                "nœud mort : rien de plus n'est perdu");
        });
    }

    [Test]
    public void Refusals_WhenRemovingTheMonitorLeavesNoMajorityInQuorum_ShouldRefuse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(NodeRemovalRules.Refusals(Removal(Daemons() with { MonitorsInQuorum = 2 })), Has.Some.Contains("perdrait son quorum"),
                "3 moniteurs dont un arrêté : 1 sur 2 après");
            Assert.That(NodeRemovalRules.Refusals(Removal(Daemons() with { MonitorsInQuorum = 2, MonitorInQuorum = false })), Is.Empty,
                "le moniteur arrêté est celui du nœud : 2 sur 2 après");
            Assert.That(NodeRemovalRules.Refusals(Removal(Daemons() with { Monitors = 1, MonitorsInQuorum = 1 })), Has.Some.Contains("dernier moniteur"));
        });
    }

    [Test]
    public void CephUnreadSkipped_WhenPoolsAndOsdTreeAreUnread_ShouldListThemAsChecksNotDone()
    {
        var ceph = new CephOverviewDto
        {
            Datacenter = _Dc, Installed = true, Health = CephHealth.Ok, Node = "pve1",
            Unread = ["Pools : lecture impossible (Permission check failed)", "Arbre des OSD : lecture impossible (délai dépassé)"]
        };

        var skipped = HealthService.CephUnreadSkipped("dc1", ceph).Select(t => t.ToString()).ToList();

        Assert.That(skipped, Is.EqualTo(new[]
        {
            "dc1 — Ceph : Pools : lecture impossible (Permission check failed)", "dc1 — Ceph : Arbre des OSD : lecture impossible (délai dépassé)"
        }));
    }
}
