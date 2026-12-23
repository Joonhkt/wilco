using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class CephSiteRulesTests
{
    private static readonly IReadOnlyList<CephOsdHostDto> _Hosts = [Host("pve1"), Host("pve2"), Host("pve3")];

    private static readonly IReadOnlyList<CephPoolDto> _Pools =
    [
        Pool(".mgr", "replicated_rule", bytes: 10), Pool("ceph-vm", "replicated_rule", bytes: 300), Pool("ec", "ec_rule", type: "erasure")
    ];

    private static readonly (string site, bool expected)[] IsSiteName_ShouldAcceptOnlyWhatTheScriptAcceptsCases =
    [
        ("paris", true),
        ("site_b2", true),
        ("zone-c", true),
        ("Paris", true),
        ("2paris", true),
        ("dc1.rack2", true),
        ("abcdefghijklmnopqrstuvwxyz0123456", true),
        ("-x", false),
        ("_x", false),
        ("a b", false),
        ("a;b", false),
        ("a/b", false),
        ("a\nb", false),
        ("", false),
        ("default", false),
        (new string('a', 64), true),
        (new string('a', 65), false),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("HealthReasons_ShouldRefuseAnErrorUnhealthyPgsDownOsdsAndRecoveryFlags", HealthReasons_ShouldRefuseAnErrorUnhealthyPgsDownOsdsAndRecoveryFlags),
            ("Plan_WhenBackToOneSiteOrNone_ShouldPutTheSitePoolsBackOnAPerNodeRuleBeforeMovingTheNodes", Plan_WhenBackToOneSiteOrNone_ShouldPutTheSitePoolsBackOnAPerNodeRuleBeforeMovingTheNodes),
            ("SitesAndFourCopiesRefusal_WhenFourCopiesIsInvalid_ShouldStillCountTheSitesAndSayWhyFourIsGreyed", SitesAndFourCopiesRefusal_WhenFourCopiesIsInvalid_ShouldStillCountTheSitesAndSayWhyFourIsGreyed),
            ("LeavesOwnRule_WhenAPoolLeavesAWilcoRule_ShouldAskToPruneTheUnusedRules", LeavesOwnRule_WhenAPoolLeavesAWilcoRule_ShouldAskToPruneTheUnusedRules),
            ("Validate_ShouldRefuseBadZonesZonesWithoutSiteAndTakenZoneNames", Validate_ShouldRefuseBadZonesZonesWithoutSiteAndTakenZoneNames),
            ("Plan_WhenTwoSites_ShouldMoveTheNodesAndSpreadTheReplicatedPoolsWithTheTwoPerSiteRule", Plan_WhenTwoSites_ShouldMoveTheNodesAndSpreadTheReplicatedPoolsWithTheTwoPerSiteRule),
            ("IsSiteName_ShouldAcceptOnlyWhatTheScriptAccepts", IsSiteName_ShouldAcceptOnlyWhatTheScriptAccepts),
            ("FinalPlaces_WhenANameIsAlreadyInTheMap_ShouldKeepItAsItIs", FinalPlaces_WhenANameIsAlreadyInTheMap_ShouldKeepItAsItIs),
            ("PerSiteAndCopies_ShouldGiveTwoPerSiteForTwoSitesAndOneFromThree", PerSiteAndCopies_ShouldGiveTwoPerSiteForTwoSitesAndOneFromThree),
            ("ByZone_ShouldNeedTwoPerSiteAZoneOnEveryNodeAndTwoZonesInEverySite", ByZone_ShouldNeedTwoPerSiteAZoneOnEveryNodeAndTwoZonesInEverySite),
            ("Plan_WhenEveryNodeHasAZoneAndEachSiteTwo_ShouldUseTheZoneRule", Plan_WhenEveryNodeHasAZoneAndEachSiteTwo_ShouldUseTheZoneRule),
            ("NeedsSpread_ShouldFlagReplicatedPoolsWhoseRuleIgnoresTheSitesOnlyFromTwoSites", NeedsSpread_ShouldFlagReplicatedPoolsWhoseRuleIgnoresTheSitesOnlyFromTwoSites),
            ("Place_WhenSitesAreZoneOrOtherBuckets_ShouldReadAnyLevelUnderTheRoot", Place_WhenSitesAreZoneOrOtherBuckets_ShouldReadAnyLevelUnderTheRoot),
            ("Validate_ShouldRefuseUnknownNodesBadNamesNodeNamesAndNodesLeftOutOfTheSites", Validate_ShouldRefuseUnknownNodesBadNamesNodeNamesAndNodesLeftOutOfTheSites),
            ("ValidateAndPlan_ShouldIgnoreTheOsdsWithoutHostGroup", ValidateAndPlan_ShouldIgnoreTheOsdsWithoutHostGroup),
            ("Validate_WhenGoingFromTwoToThreeSitesWithFourCopies_ShouldAcceptAndPlanThreeCopies", Validate_WhenGoingFromTwoToThreeSitesWithFourCopies_ShouldAcceptAndPlanThreeCopies),
            ("Copies_WhenThreeSitesOrMore_ShouldKeepThePoolCopiesButNoMoreThanTheSitesNorThree", Copies_WhenThreeSitesOrMore_ShouldKeepThePoolCopiesButNoMoreThanTheSitesNorThree),
            ("Validate_WhenFourCopiesButASiteHasOneNode_ShouldRefuse", Validate_WhenFourCopiesButASiteHasOneNode_ShouldRefuse),
            ("Plan_WhenEverythingIsAlreadyInPlace_ShouldBeEmpty", Plan_WhenEverythingIsAlreadyInPlace_ShouldBeEmpty),
            ("Plan_WhenASiteHasOneZoneOnly_ShouldKeepTheTwoNodesRule", Plan_WhenASiteHasOneZoneOnly_ShouldKeepTheTwoNodesRule),
            ("Plan_WhenAPoolTargetsADeviceClass_ShouldKeepItWithARulePerClass", Plan_WhenAPoolTargetsADeviceClass_ShouldKeepItWithARulePerClass),
            ("Plan_WhenANodeLeavesItsSiteWithoutSpreading_ShouldOnlyMoveIt", Plan_WhenANodeLeavesItsSiteWithoutSpreading_ShouldOnlyMoveIt),
            ("Plan_WhenOnlyTheZoneChanges_ShouldMoveTheNodeAndLeaversGoFirst", Plan_WhenOnlyTheZoneChanges_ShouldMoveTheNodeAndLeaversGoFirst),
            ("Validate_WhenAPoolClassCannotBeARuleName_ShouldRefuse", Validate_WhenAPoolClassCannotBeARuleName_ShouldRefuse),
            ("Spread_WhenTheRuleSplitsAtOrAboveTheSites_ShouldSpread", Spread_WhenTheRuleSplitsAtOrAboveTheSites_ShouldSpread),
            ("Spread_WhenTheRuleSplitsByRoom_ShouldSpreadOnlyWithOneRoomPerSite", Spread_WhenTheRuleSplitsByRoom_ShouldSpreadOnlyWithOneRoomPerSite),
            ("Spread_WhenStretchOrUnreadable_ShouldSpreadOrSayNothing", Spread_WhenStretchOrUnreadable_ShouldSpreadOrSayNothing),
            ("SpreadPlanAndRefusal_ShouldReuseASpreadingRuleOrCreateTheSiteRuleAndRefuseWhenUnsafe", SpreadPlanAndRefusal_ShouldReuseASpreadingRuleOrCreateTheSiteRuleAndRefuseWhenUnsafe),
            ("SpreadWait_ShouldNeverTrustACleanReadBeforeCephTookTheRuleAndStopOnErrorOrInactivePgs",
                SpreadWait_ShouldNeverTrustACleanReadBeforeCephTookTheRuleAndStopOnErrorOrInactivePgs));

        void SpreadWait_ShouldNeverTrustACleanReadBeforeCephTookTheRuleAndStopOnErrorOrInactivePgs()
        {
            CephOverviewDto Read(params (string State, int Count)[] states) => new()
            {
                Datacenter = new DatacenterRef("dc", "Labo", DatacenterProtection.Test), Installed = true, Health = "HEALTH_OK",
                Pgs = new CephPgSummaryDto { States = states.Select(s => new CephPgStateDto { State = s.State, Count = s.Count }).ToList() }
            };
            var clean = Read(("active+clean", 32));
            var moving = Read(("active+clean", 30), ("active+remapped+backfilling", 2));
            var peering = Read(("active+clean", 30), ("remapped+peering", 2));
            var settle = TimeSpan.FromSeconds(120);
            CephSpreadWaitState State(CephOverviewDto o, bool seen, TimeSpan elapsed, TimeSpan? inactiveFor = null) =>
                CephSiteRules.SpreadWait(o, seen, inactiveFor, elapsed, settle).State;
            Assert.Multiple(() =>
            {
                Assert.That(State(clean, false, TimeSpan.FromSeconds(10)), Is.EqualTo(CephSpreadWaitState.Waiting), "propre lu avant la prise de la règle");
                Assert.That(State(moving, false, TimeSpan.FromSeconds(10)), Is.EqualTo(CephSpreadWaitState.Moving));
                Assert.That(State(clean with { Pgs = clean.Pgs with { MisplacedObjects = 5 } }, false, TimeSpan.FromSeconds(10)), Is.EqualTo(CephSpreadWaitState.Moving));
                Assert.That(State(clean, true, TimeSpan.FromSeconds(10)), Is.EqualTo(CephSpreadWaitState.Clean), "déplacement vu puis fini");
                Assert.That(State(clean, false, settle), Is.EqualTo(CephSpreadWaitState.Clean), "rien à déplacer après le délai");
                Assert.That(State(clean with { Health = CephHealth.Err }, true, settle), Is.EqualTo(CephSpreadWaitState.Stop));
                Assert.That(CephSiteRules.SpreadWait(peering, false, null, TimeSpan.FromSeconds(5), settle) is { State: CephSpreadWaitState.Moving, Inactive: true },
                    "peering passager : on attend");
                Assert.That(CephSiteRules.SpreadWait(peering, true, settle, settle, settle),
                    Is.EqualTo(new CephSpreadWait(CephSpreadWaitState.Stop, "2 PG inactifs depuis 120 s au moins", true)));
                Assert.That(State(clean with { Error = "timeout" }, true, settle), Is.EqualTo(CephSpreadWaitState.Waiting), "Ceph illisible : on relit");
            });
        }

        void Spread_WhenTheRuleSplitsAtOrAboveTheSites_ShouldSpread()
        {
            IReadOnlyList<CephOsdChain> osds =
            [
                Osd(0, ("region", "eu"), ("datacenter", "dc1"), ("host", "pve1")), Osd(1, ("region", "eu"), ("datacenter", "dc1"), ("host", "pve2")),
                Osd(2, ("region", "eu"), ("datacenter", "dc2"), ("host", "pve3"))
            ];
            IReadOnlyList<CephOsdChain> zones = [Osd(0, ("zone", "z1"), ("host", "pve1")), Osd(1, ("zone", "z2"), ("host", "pve2")), Osd(2, ("zone", "z3"), ("host", "pve3"))];
            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.Spread("r", [new CephRuleTake("default", null, "datacenter")], osds), Is.EqualTo(new CephSpreadVerdict(true)));
                Assert.That(CephSiteRules.Spread("r", [new CephRuleTake("default", null, "region")], osds), Is.EqualTo(new CephSpreadVerdict(true)), "au-dessus du site");
                Assert.That(CephSiteRules.Spread("s2", [new CephRuleTake("default", null, "datacenter") { PerBucket = 2 }], osds, 2),
                    Is.EqualTo(new CephSpreadVerdict(false, "La règle s2 met jusqu'à 2 copies par datacenter : les 2 copies du pool restent dans un même site")),
                    "2 copies par site, pool à 2 copies : toutes dans le premier site");
                Assert.That(CephSiteRules.Spread("s2", [new CephRuleTake("default", null, "datacenter") { PerBucket = 2 }], osds, 3)!.Spreads, Is.True);
                Assert.That(CephSiteRules.Spread("r", [new CephRuleTake("default", "ssd", "datacenter")], osds)!.Spreads, Is.True,
                    "choose datacenter puis chooseleaf host : le premier niveau compte");
                Assert.That(CephSiteRules.Spread("rep-zone", [new CephRuleTake("default", null, "zone")], zones)!.Spreads, Is.True,
                    "sites rangés en « zone » sous la racine, règle par zone");
                Assert.That(CephSiteRules.Spread("r", [new CephRuleTake("default", null, "host")], osds),
                    Is.EqualTo(new CephSpreadVerdict(false, "La règle r répartit par host ; le site dc1 contient 2 hosts (pve1, pve2)")));
            });
        }

        void Spread_WhenTheRuleSplitsByRoom_ShouldSpreadOnlyWithOneRoomPerSite()
        {
            IReadOnlyList<CephOsdChain> one = [Osd(0, ("datacenter", "dc1"), ("room", "a"), ("host", "pve1")), Osd(1, ("datacenter", "dc2"), ("room", "b"), ("host", "pve2")),
                Osd(2, ("datacenter", "dc2"), ("room", "b"), ("host", "pve3"))];
            IReadOnlyList<CephOsdChain> two = [.. one.Take(1), Osd(4, ("datacenter", "dc1"), ("room", "c"), ("host", "pve4")), .. one.Skip(1)];
            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.Spread("rep-zone", [new CephRuleTake("default", null, "room")], one), Is.EqualTo(new CephSpreadVerdict(true)));
                Assert.That(CephSiteRules.Spread("rep-zone", [new CephRuleTake("default", null, "room")], two),
                    Is.EqualTo(new CephSpreadVerdict(false, "La règle rep-zone répartit par room ; le site dc1 contient 2 rooms (a, c)")));
                Assert.That(CephSiteRules.Spread("rep-zone", [new CephRuleTake("default", "nvme", "room")], [.. two, Osd(5, ("datacenter", "dc1"), ("room", "c"), ("host", "pve4")) with { DeviceClass = "nvme" },
                        Osd(6, ("datacenter", "dc2"), ("room", "b"), ("host", "pve2")) with { DeviceClass = "nvme" }])!.Spreads, Is.True,
                    "seuls les disques de la classe de la règle comptent");
                Assert.That(CephSiteRules.Spread("r", [new CephRuleTake("dc1", null, "host")], two),
                    Is.EqualTo(new CephSpreadVerdict(false, "La règle r ne prend que le site dc1")));
            });
        }

        void Spread_WhenStretchOrUnreadable_ShouldSpreadOrSayNothing()
        {
            IReadOnlyList<CephOsdChain> osds = [Osd(0, ("datacenter", "dc1"), ("host", "pve1")), Osd(1, ("datacenter", "dc1"), ("host", "pve2")), Osd(2, ("datacenter", "dc2"), ("host", "pve3"))];
            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.Spread("stretch", [new CephRuleTake("dc1", null, "host"), new CephRuleTake("dc2", null, "host")], osds)!.Spreads, Is.True);
                Assert.That(CephSiteRules.Spread("r", [new CephRuleTake("default", null, null)], osds), Is.Null, "pas d'étape choose");
                Assert.That(CephSiteRules.Spread("r", [], osds), Is.Null, "pas de step take");
                Assert.That(CephSiteRules.Spread("r", [new CephRuleTake("default", null, "host")], []), Is.Null, "arbre vide");
                Assert.That(CephSiteRules.Spread("r", [new CephRuleTake("default", null, "pod")], osds), Is.Null, "niveau absent de la carte");
            });
        }

        void SpreadPlanAndRefusal_ShouldReuseASpreadingRuleOrCreateTheSiteRuleAndRefuseWhenUnsafe()
        {
            CephOsdHostDto Up(string name, string site, string? deviceClass = "ssd") =>
                Host(name, site) with { Osds = [new CephOsdDto { Id = name[^1] - '0', Name = "osd", Status = "up", In = true, DeviceClass = deviceClass }] };
            IReadOnlyList<CephOsdHostDto> hosts = [Up("pve1", "dc1"), Up("pve2", "dc2"), Up("pve3", "dc3")];
            IReadOnlyList<CephPoolDto> pools =
            [
                Pool("a", "rep-zone", 100) with { SpreadsSites = false }, Pool("b", "rep-zone", 50) with { SpreadsSites = false },
                Pool("ec", "ec_rule", 9) with { Type = "erasure", SpreadsSites = false }, Pool("ok", "custom_sites") with { SpreadsSites = true, DeviceClass = "ssd" },
                Pool("s", "rep-zone", 7) with { SpreadsSites = false, DeviceClass = "ssd" }
            ];
            var overview = new CephOverviewDto
            {
                Datacenter = new DatacenterRef("dc", "Labo", DatacenterProtection.Test), Installed = true, Health = "HEALTH_OK", Hosts = hosts, Pools = pools,
                Pgs = new CephPgSummaryDto { Total = 32, States = [new CephPgStateDto { State = "active+clean", Count = 32 }] }
            };
            var plan = CephSiteRules.SpreadPlan(hosts, pools);
            Assert.Multiple(() =>
            {
                Assert.That(plan.Pools.Select(p => (p.Pool, p.Rule, p.Size)),
                    Is.EqualTo(new[] { ("a", "wilco_sites_1", 3), ("b", "wilco_sites_1", 3), ("s", "custom_sites", 3) }), "erasure gardé, règle de la classe reprise");
                Assert.That(plan.RulesToCreate, Is.EqualTo(new[] { "wilco_sites_1" }));
                Assert.That(plan.Bytes, Is.EqualTo(157));
                Assert.That(CephSiteRules.SpreadRefusal(overview, plan), Is.Null);
                Assert.That(CephSiteRules.SpreadRefusal(overview with { Hosts = [.. hosts.Take(2), Up("pve3", "dc3", "hdd")] }, plan),
                    Is.EqualTo("Le site dc3 n'a aucun disque ssd en service : le pool s n'y aurait pas de copie."));
                Assert.That(CephSiteRules.SpreadRefusal(overview with { Health = CephHealth.Err }, plan), Does.StartWith("Répartition refusée : "));
                Assert.That(CephSiteRules.SpreadRefusal(overview, new CephSpreadPlan([], [])), Is.EqualTo(Messages.CephFix_SpreadNothing));
            });
        }

        void HealthReasons_ShouldRefuseAnErrorUnhealthyPgsDownOsdsAndRecoveryFlags()
        {
            var datacenter = new DatacenterRef("dc", "Labo", DatacenterProtection.Test);
            var sane = new CephOverviewDto
            {
                Datacenter = datacenter, Installed = true, Health = "HEALTH_OK", Hosts = [Host("pve1") with { Osds = [new CephOsdDto { Id = 0, Name = "osd.0", Status = "up", In = true }] }],
                Pgs = new CephPgSummaryDto { Total = 32, States = [new CephPgStateDto { State = "active+clean", Count = 32 }] }
            };
            var sick = sane with
            {
                Health = "HEALTH_ERR", Flags = [new CephFlagDto { Name = "norebalance" }],
                Pgs = new CephPgSummaryDto { Total = 32, States = [new CephPgStateDto { State = "active+undersized+degraded", Count = 5 }] }
            };

            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.HealthReasons(sane), Is.Empty);
                Assert.That(CephSiteRules.HealthReasons(sick), Is.EqualTo(new[]
                {
                    "Ceph en erreur (HEALTH_ERR)", "5 groupes de données pas sains", "Flags norebalance posés : reconstruction suspendue"
                }));
            });
        }

        void Plan_WhenBackToOneSiteOrNone_ShouldPutTheSitePoolsBackOnAPerNodeRuleBeforeMovingTheNodes()
        {
            IReadOnlyList<CephOsdHostDto> hosts = [Host("pve1", "a"), Host("pve2", "a"), Host("pve3", "b"), Host("pve4", "b")];
            IReadOnlyList<CephPoolDto> pools =
            [
                Pool("ceph-vm", "wilco_sites_2") with { Size = 4 }, Pool("ceph-bulk", "wilco_sites_2_ssd") with { DeviceClass = "ssd" },
                Pool("other", "replicated_rule")
            ];

            var none = CephSiteRules.Plan(Request(("pve1", null), ("pve2", null), ("pve3", null), ("pve4", null)) with { SpreadPools = false }, hosts, pools);
            var one = CephSiteRules.Plan(Request(("pve3", "a"), ("pve4", "a")), hosts, pools);

            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.Validate(Request(("pve3", "a"), ("pve4", "a")), hosts, pools), Is.Null);
                Assert.That(none.PoolsFirst, Is.True, "les pools d'abord : sinon leurs PG n'ont plus d'OSD");
                Assert.That(none.Pools.Select(p => (p.Pool, p.Rule, p.Size, p.MinSize)),
                    Is.EqualTo(new[] { ("ceph-vm", "replicated_rule", 3, 2), ("ceph-bulk", "wilco_hosts_ssd", 3, 2) }), "classe gardée, 3 copies au plus");
                Assert.That((one.PoolsFirst, one.Pools.Count, one.Moves.Count), Is.EqualTo((true, 2, 2)));
                Assert.That(CephSiteRules.RuleArgument("wilco_hosts_ssd"), Is.EqualTo("h_ssd"));
                Assert.That(CephSiteRules.RuleArgument("replicated_rule"), Is.Null);
            });
        }

        void SitesAndFourCopiesRefusal_WhenFourCopiesIsInvalid_ShouldStillCountTheSitesAndSayWhyFourIsGreyed()
        {
            var oneNode = Request(("pve1", "a"), ("pve2", "a"), ("pve3", "b")) with { FourCopies = true };
            var twoNodes = Request(("pve1", "a"), ("pve2", "b"), ("pve3", "b"));
            var hosts = _Hosts.Append(Host("pve4")).ToList();
            var four = twoNodes with { Nodes = [.. twoNodes.Nodes, new CephSiteAssignment { Node = "pve4", Site = "a" }] };

            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.Validate(oneNode, _Hosts, _Pools), Is.Not.Null, "4 copies refusées");
                Assert.That(CephSiteRules.Sites(oneNode, _Hosts), Is.EqualTo(2), "les deux choix restent affichés");
                Assert.That(CephSiteRules.FourCopiesRefusal(oneNode, _Hosts, _Pools), Is.EqualTo(".mgr : pas assez de nœuds par site pour 4 copies."));
                Assert.That(CephSiteRules.FourCopiesRefusal(twoNodes, _Hosts, _Pools), Is.Not.Null, "3 nœuds : 4 copies impossibles");
                Assert.That(CephSiteRules.FourCopiesRefusal(four, hosts, _Pools), Is.Null, "2 nœuds par site");
            });
        }

        void LeavesOwnRule_WhenAPoolLeavesAWilcoRule_ShouldAskToPruneTheUnusedRules()
        {
            IReadOnlyList<CephOsdHostDto> hosts = [Host("pve1", "a"), Host("pve2", "a"), Host("pve3", "b"), Host("pve4", "b")];
            IReadOnlyList<CephPoolDto> sited = [Pool("ceph-vm", "wilco_sites_2"), Pool("other", "replicated_rule")];
            IReadOnlyList<CephPoolDto> plain = [Pool("ceph-vm", "replicated_rule")];

            var back = CephSiteRules.Plan(Request(("pve1", null), ("pve2", null), ("pve3", null), ("pve4", null)) with { SpreadPools = false }, hosts, sited);
            var spread = CephSiteRules.Plan(Request(("pve1", "a"), ("pve2", "a"), ("pve3", "b"), ("pve4", "b")), [Host("pve1"), Host("pve2"), Host("pve3"), Host("pve4")], plain);

            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.LeavesOwnRule(back, sited), Is.True, "retour à moins de 2 sites : wilco_sites_2 n'a plus de pool");
                Assert.That(CephSiteRules.LeavesOwnRule(spread, plain), Is.False, "vers une règle de sites : rien à retirer");
                Assert.That(CephSiteRules.IsOwnRule("wilco_hosts_ssd") && CephSiteRules.IsOwnRule("wilco_sites_2z"), Is.True);
                Assert.That(CephSiteRules.IsOwnRule("replicated_rule") || CephSiteRules.IsOwnRule(null), Is.False);
            });
        }

        void Validate_ShouldRefuseBadZonesZonesWithoutSiteAndTakenZoneNames()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.Validate(Request(("pve1", "a", "s;1")), _Hosts, _Pools), Does.Contain("nom de zone invalide"));
                Assert.That(CephSiteRules.Validate(Request(("pve1", null, "s1")), _Hosts, _Pools), Is.EqualTo("pve1 : une zone demande un site."));
                Assert.That(CephSiteRules.Validate(Request(("pve1", "a", "pve2")), _Hosts, _Pools), Does.Contain("nom d'un nœud"));
                Assert.That(CephSiteRules.Validate(Request(("pve1", "a", "b"), ("pve2", "b", null), ("pve3", "b", null)), _Hosts, _Pools), Does.StartWith("« b » : nom déjà pris"),
                    "une zone ne porte pas le nom d'un site");
                Assert.That(CephSiteRules.Validate(Request(("pve1", "a", "s1"), ("pve2", "b", "s1"), ("pve3", "b", null)), _Hosts, _Pools), Does.StartWith("« s1 » : nom déjà pris"),
                    "une zone n'est que dans un site");
                Assert.That(CephSiteRules.Validate(Request(("pve1", "a", "s1"), ("pve2", "a", "s1"), ("pve3", "b", null)), _Hosts, _Pools), Is.Null, "zone partagée dans un site");
            });
        }

        void Plan_WhenTwoSites_ShouldMoveTheNodesAndSpreadTheReplicatedPoolsWithTheTwoPerSiteRule()
        {
            var request = Request(("pve1", "Paris "), ("pve2", "paris"), ("pve3", "lyon"));

            var plan = CephSiteRules.Plan(request, _Hosts, _Pools);

            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.Validate(request, _Hosts, _Pools), Is.Null);
                Assert.That(plan.Moves.Select(m => (m.Node, m.To)), Is.EqualTo(new[] { ("pve1", "Paris"), ("pve2", "Paris"), ("pve3", "lyon") }), "même nom à la casse près : la première écriture, casse gardée");
                Assert.That((plan.Sites, plan.PerSite), Is.EqualTo((2, (int?)2)));
                Assert.That(plan.Pools.Select(p => (p.Pool, p.Rule, p.Size, p.MinSize)),
                    Is.EqualTo(new[] { (".mgr", "wilco_sites_2", 3, 2), ("ceph-vm", "wilco_sites_2", 3, 2) }), "le pool erasure garde sa règle");
                Assert.That(plan.BytesMoved, Is.EqualTo(310));
            });
        }

        void FinalPlaces_WhenANameIsAlreadyInTheMap_ShouldKeepItAsItIs()
        {
            // A name already in the map ("zone-c") is never refused or renamed.
            IReadOnlyList<CephOsdHostDto> hosts = [Host("pve1", "zone-c", "Rack.A"), Host("pve2", "Zone-D"), Host("pve3")];
            var request = Request(("pve1", "zone-c", "rack.a"), ("pve2", "Zone-D", null), ("pve3", "zone-d", null));

            var final = CephSiteRules.FinalPlaces(request, hosts);

            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.Validate(request, hosts, []), Is.Null);
                Assert.That(final["pve1"], Is.EqualTo(((string?)"zone-c", (string?)"Rack.A")));
                Assert.That(final["pve3"], Is.EqualTo(((string?)"Zone-D", (string?)null)), "tapé autrement : le nom de la carte");
            });
        }

        void IsSiteName_ShouldAcceptOnlyWhatTheScriptAccepts()
        {
            var fautes = new List<string>();
            foreach (var (site, expected) in IsSiteName_ShouldAcceptOnlyWhatTheScriptAcceptsCases)
            {
                try { Check(site, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({site}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string site, bool expected)
            {
                Assert.That(CephSiteRules.IsSiteName(site), Is.EqualTo(expected));
            }
        }

        void PerSiteAndCopies_ShouldGiveTwoPerSiteForTwoSitesAndOneFromThree()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.PerSite(1), Is.Null, "un seul site : rien à répartir");
                Assert.That(CephSiteRules.PerSite(2), Is.EqualTo(2));
                Assert.That(CephSiteRules.PerSite(3), Is.EqualTo(1));
                Assert.That(CephSiteRules.Copies(2, fourCopies: false, 3, 2), Is.EqualTo((3, 2)), "2 + 1");
                Assert.That(CephSiteRules.Copies(2, fourCopies: true, 3, 2), Is.EqualTo((4, 2)), "2 par site");
                Assert.That(CephSiteRules.Copies(3, fourCopies: true, 3, 2), Is.EqualTo((3, 2)), "trois sites : les copies du pool");
                Assert.That(CephSiteRules.RuleName(2), Is.EqualTo("wilco_sites_2"));
            });
        }

        void ByZone_ShouldNeedTwoPerSiteAZoneOnEveryNodeAndTwoZonesInEverySite()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.ByZone(2, [("a", "s1"), ("a", "s2"), ("b", "s3"), ("b", "s4")]), Is.True);
                Assert.That(CephSiteRules.ByZone(1, [("a", "s1"), ("b", "s2"), ("c", "s3")]), Is.False, "une copie par site : pas besoin des zones");
                Assert.That(CephSiteRules.ByZone(2, [("a", "s1"), ("a", null), ("b", "s3"), ("b", "s4")]), Is.False, "un nœud sans zone");
                Assert.That(CephSiteRules.ByZone(2, [("a", "s1"), ("a", "s1"), ("b", "s3"), ("b", "s4")]), Is.False, "une seule zone dans le site a");
                Assert.That(CephSiteRules.ByZone(2, []), Is.False);
                Assert.That(CephSiteRules.RuleName(2, byZone: true), Is.EqualTo("wilco_sites_2z"));
                Assert.That(CephSiteRules.RuleName(1, byZone: true), Is.EqualTo("wilco_sites_1"));
            });
        }

        void Plan_WhenEveryNodeHasAZoneAndEachSiteTwo_ShouldUseTheZoneRule()
        {
            IReadOnlyList<CephOsdHostDto> hosts = [Host("pve1"), Host("pve2"), Host("pve3"), Host("pve4")];
            var request = Request(("pve1", "paris", "s1"), ("pve2", "paris", " S2"), ("pve3", "lyon", "s3"), ("pve4", "lyon", "s4"));

            var plan = CephSiteRules.Plan(request, hosts, _Pools);

            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.Validate(request, hosts, _Pools), Is.Null);
                Assert.That(plan.ByZone, Is.True);
                Assert.That(plan.Moves.Select(m => (m.Node, m.To, m.ToZone)), Does.Contain(("pve2", (string?)"paris", (string?)"S2")), "casse gardée, espaces retirés");
                Assert.That(plan.Pools.Select(p => p.Rule).Distinct(), Is.EqualTo(new[] { "wilco_sites_2z" }));
            });
        }

        void NeedsSpread_ShouldFlagReplicatedPoolsWhoseRuleIgnoresTheSitesOnlyFromTwoSites()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.NeedsSpread(Pool("a", "replicated_rule") with { SpreadsSites = false }, 2), Is.True);
                Assert.That(CephSiteRules.NeedsSpread(Pool("a", "replicated_rule") with { SpreadsSites = false }, 1), Is.False, "un seul site");
                Assert.That(CephSiteRules.NeedsSpread(Pool("a", "wilco_sites_2") with { SpreadsSites = true }, 2), Is.False);
                Assert.That(CephSiteRules.NeedsSpread(Pool("a", "x") with { SpreadsSites = null }, 2), Is.False, "règles non lues : rien à dire");
                Assert.That(CephSiteRules.NeedsSpread(Pool("e", "ec", type: "erasure") with { SpreadsSites = false }, 2), Is.False);
                Assert.That(CephSiteRules.SiteCount([Host("a", "x"), Host("b", "x"), Host("c", "y"), Host("d")]), Is.EqualTo(2));
            });
        }

        void Place_WhenSitesAreZoneOrOtherBuckets_ShouldReadAnyLevelUnderTheRoot()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.Place([]), Is.EqualTo(((string?)null, (string?)null)), "nœud sous la racine");
                Assert.That(CephSiteRules.Place([("zone", "paris")]), Is.EqualTo(((string?)"paris", (string?)null)), "site en « zone »");
                Assert.That(CephSiteRules.Place([("zone", "paris"), ("rack", "r1")]), Is.EqualTo(((string?)"paris", (string?)"r1")), "zone au niveau suivant");
                Assert.That(CephSiteRules.Place([("datacenter", "paris"), ("room", "s1")]), Is.EqualTo(((string?)"paris", (string?)"s1")));
                Assert.That(CephSiteRules.Place([("region", "fr"), ("datacenter", "paris"), ("rack", "r1"), ("room", "s2")]),
                    Is.EqualTo(((string?)"paris", (string?)"s2")), "datacenter et room d'abord");
            });
        }

        void Validate_ShouldRefuseUnknownNodesBadNamesNodeNamesAndNodesLeftOutOfTheSites()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.Validate(Request(("pve9", "a")), _Hosts, _Pools), Does.Contain("pve9"));
                Assert.That(CephSiteRules.Validate(Request(("pve1", "pa ris")), _Hosts, _Pools), Does.Contain("pa ris").And.Contain("invalide"));
                Assert.That(CephSiteRules.Validate(Request(("pve1", "pve2")), _Hosts, _Pools), Does.Contain("nom d'un nœud"));
                Assert.That(CephSiteRules.Validate(Request(("pve1", "a"), ("pve2", "b")), _Hosts, _Pools), Does.StartWith("pve3 n'a pas de site"),
                    "la règle part des sites : un nœud hors site ne recevrait plus rien");
                Assert.That(CephSiteRules.Validate(Request(("pve1", "a"), ("pve2", "b")) with { SpreadPools = false }, _Hosts, _Pools), Is.Null);
            });
        }

        void ValidateAndPlan_ShouldIgnoreTheOsdsWithoutHostGroup()
        {
            IReadOnlyList<CephOsdHostDto> hosts = [Host("pve1"), Host("pve2"), Host("pve3"), Host(Messages.Ceph_NoHost)];
            var request = Request(("pve1", "a"), ("pve2", "a"), ("pve3", "b"));

            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.Validate(request, hosts, _Pools), Is.Null, "le groupe des OSD hors hôte n'est pas un nœud sans site");
                Assert.That(CephSiteRules.Plan(request, hosts, _Pools).Moves.Select(m => m.Node), Does.Not.Contain(Messages.Ceph_NoHost));
                Assert.That(CephSiteRules.Validate(Request((Messages.Ceph_NoHost, "a")), hosts, _Pools), Does.Contain("nœud Ceph inconnu"));
            });
        }

        void Validate_WhenGoingFromTwoToThreeSitesWithFourCopies_ShouldAcceptAndPlanThreeCopies()
        {
            IReadOnlyList<CephOsdHostDto> hosts = [Host("pve1", "a"), Host("pve2", "a"), Host("pve3", "b"), Host("pve4", "b")];
            IReadOnlyList<CephPoolDto> pools = [Pool("ceph-vm", "wilco_sites_2") with { Size = 4 }];
            var request = Request(("pve1", "a"), ("pve2", "c"), ("pve3", "b"), ("pve4", "b"));

            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.Validate(request, hosts, pools), Is.Null);
                Assert.That(CephSiteRules.Plan(request, hosts, pools).Pools.Single(), Is.EqualTo(new CephPoolSpread("ceph-vm", "wilco_sites_1", 3, 2, 0)));
            });
        }

        void Copies_WhenThreeSitesOrMore_ShouldKeepThePoolCopiesButNoMoreThanTheSitesNorThree()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.Copies(3, fourCopies: true, 4, 2), Is.EqualTo((3, 2)), "de 2 à 3 sites avec 4 copies : 3, pas un refus");
                Assert.That(CephSiteRules.Copies(4, fourCopies: false, 4, 2), Is.EqualTo((3, 2)), "3 au plus");
                Assert.That(CephSiteRules.Copies(3, fourCopies: false, 2, 1), Is.EqualTo((2, 1)), "jamais min_size = size : la perte d'un site garde les écritures");
            });
        }

        void Validate_WhenFourCopiesButASiteHasOneNode_ShouldRefuse()
        {
            var request = Request(("pve1", "a"), ("pve2", "a"), ("pve3", "b"));

            Assert.Multiple(() =>
            {
                Assert.That(CephSiteRules.Validate(request, _Hosts, _Pools), Is.Null, "3 copies : 2 + 1");
                Assert.That(CephSiteRules.Validate(request with { FourCopies = true }, _Hosts, _Pools), Is.EqualTo(".mgr : pas assez de nœuds par site pour 4 copies."));
            });
        }

        void Plan_WhenEverythingIsAlreadyInPlace_ShouldBeEmpty()
        {
            IReadOnlyList<CephOsdHostDto> hosts = [Host("pve1", "a"), Host("pve2", "b"), Host("pve3", "c")];
            IReadOnlyList<CephPoolDto> pools = [Pool("ceph-vm", "wilco_sites_1")];

            var plan = CephSiteRules.Plan(Request(("pve1", "a")), hosts, pools);

            Assert.That(plan.IsEmpty, Is.True);
        }

        void Plan_WhenASiteHasOneZoneOnly_ShouldKeepTheTwoNodesRule()
        {
            IReadOnlyList<CephOsdHostDto> hosts = [Host("pve1"), Host("pve2"), Host("pve3"), Host("pve4")];
            var request = Request(("pve1", "paris", "s1"), ("pve2", "paris", "s2"), ("pve3", "lyon", "s3"), ("pve4", "lyon", "s3"));

            var plan = CephSiteRules.Plan(request, hosts, _Pools);

            Assert.That((plan.ByZone, plan.Pools.Select(p => p.Rule).Distinct().Single()), Is.EqualTo((false, "wilco_sites_2")));
        }

        void Plan_WhenAPoolTargetsADeviceClass_ShouldKeepItWithARulePerClass()
        {
            IReadOnlyList<CephPoolDto> pools = [Pool("ceph-vm", "replicated_rule"), Pool("ceph-bulk", "replicated_ssd") with { DeviceClass = "ssd" }];

            var plan = CephSiteRules.Plan(Request(("pve1", "a"), ("pve2", "a"), ("pve3", "b")), _Hosts, pools);

            Assert.That(plan.Pools.Select(p => (p.Pool, p.Rule)), Is.EqualTo(new[] { ("ceph-vm", "wilco_sites_2"), ("ceph-bulk", "wilco_sites_2_ssd") }),
                "les données SSD restent sur SSD");
        }

        void Plan_WhenANodeLeavesItsSiteWithoutSpreading_ShouldOnlyMoveIt()
        {
            IReadOnlyList<CephOsdHostDto> hosts = [Host("pve1", "a"), Host("pve2"), Host("pve3")];

            var plan = CephSiteRules.Plan(Request(("pve1", " ")) with { SpreadPools = false }, hosts, _Pools);

            Assert.That((plan.Moves.Single(), plan.Pools.Count), Is.EqualTo((new CephSiteMove("pve1", "a", null), 0)));
        }

        void Plan_WhenOnlyTheZoneChanges_ShouldMoveTheNodeAndLeaversGoFirst()
        {
            IReadOnlyList<CephOsdHostDto> hosts = [Host("pve1", "a", "x"), Host("pve2", "a"), Host("pve3", "b")];

            var plan = CephSiteRules.Plan(Request(("pve1", "a", null), ("pve2", "a", "y")) with { SpreadPools = false }, hosts, _Pools);

            Assert.That(plan.Moves, Is.EqualTo(new[] { new CephSiteMove("pve1", "a", "a", "x", null), new CephSiteMove("pve2", "a", "a", null, "y") }));
        }

        void Validate_WhenAPoolClassCannotBeARuleName_ShouldRefuse()
        {
            IReadOnlyList<CephPoolDto> pools = [Pool("ceph-vm", "fast") with { DeviceClass = "Fast-1" }];

            Assert.That(CephSiteRules.Validate(Request(("pve1", "a"), ("pve2", "a"), ("pve3", "b")), _Hosts, pools),
                Is.EqualTo("ceph-vm : classe de disques « Fast-1 » non prise en charge."));
        }
    }

    private static CephSitesRequest Request(params (string Node, string? Site)[] nodes) =>
        new() { Nodes = nodes.Select(n => new CephSiteAssignment { Node = n.Node, Site = n.Site }).ToList() };

    private static CephSitesRequest Request(params (string Node, string? Site, string? Zone)[] nodes) =>
        new() { Nodes = nodes.Select(n => new CephSiteAssignment { Node = n.Node, Site = n.Site, Zone = n.Zone }).ToList() };

    private static CephOsdChain Osd(int id, params (string Type, string Name)[] path) => new("ssd", [("root", "default"), .. path, ("osd", $"osd.{id}")]);

    private static CephOsdHostDto Host(string name, string? site = null, string? zone = null) => new() { Name = name, Site = site, Zone = zone };

    private static CephPoolDto Pool(string name, string rule, long bytes = 0, string type = "replicated") =>
        new() { Name = name, CrushRule = rule, Type = type, Size = 3, MinSize = 2, BytesUsed = bytes };
}
