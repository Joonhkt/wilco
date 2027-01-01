using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     SDN page: pending changes, bridges present everywhere, refusal to apply (missing bridge, unreachable node, nothing to do),
///     "New VNet" (existing or new zone, number already taken, overlapping network, gateway outside the network, proposals), deletion,
///     and field validation.
/// </summary>
[TestFixture]
public sealed class SdnRulesTests
{
    private static SdnNodeDto Node(string name, params string[] bridges) => new() { Name = name, Online = true, Bridges = bridges };

    private static SdnPageDto Page(IReadOnlyList<SdnZoneDto>? zones = null, IReadOnlyList<SdnVnetDto>? vnets = null, IReadOnlyList<SdnNodeDto>? nodes = null,
        IReadOnlyList<SdnSubnetDto>? subnets = null) => new()
    {
        Datacenter = new DatacenterRef("dc", "DC", DatacenterProtection.Test),
        Zones = zones ?? [new SdnZoneDto { Name = "vlans", Type = "vlan", Bridge = "vmbr0" }],
        Vnets = vnets ?? [new SdnVnetDto { Name = "vnet20", Zone = "vlans", Tag = 20 }],
        Subnets = subnets ?? [],
        Nodes = nodes ?? [Node("pve-1", "vmbr0", "vmbr1"), Node("pve-2", "vmbr0", "vmbr1")]
    };

    private static void NodeNetworkRefusals_WhenANodeIsBeingChanged_ShouldRefuseApplyAndNewVnetAndNameIt()
    {
        var pending = Page(nodes: [Node("pve-1", "vmbr0") with { NetworkPending = true }, Node("pve-2", "vmbr0")]);
        var guarded = Page(nodes: [Node("pve-1", "vmbr0"), Node("pve-2", "vmbr0") with { NetworkGuarded = true }]);

        Assert.Multiple(() =>
        {
            Assert.That(SdnRules.NodeNetworkRefusals(Page()), Is.Empty);
            Assert.That(SdnRules.ApplyRefusals(pending), Has.Some.Contains("pve-1"));
            Assert.That(SdnRules.NewVnetRefusals(pending, new SdnNewVnetRequest()), Has.Some.Contains("pve-1"));
            Assert.That(SdnRules.NodeNetworkRefusals(guarded).Single(), Does.Contain("pve-2").And.Not.Contain("pve-1"));
            Assert.That(SdnRules.NodeNetworkRefusals(Page() with { NetworkJobTitle = "Maintenance de pve-1" }).Single(), Does.Contain("Maintenance de pve-1"));
        });
    }

    private static void PendingFingerprint_WhenAPendingChangeDiffers_ShouldDiffer()
    {
        static SdnPageDto With(int tag, string? alias = null) => Page(vnets:
        [
            new SdnVnetDto { Name = "vnet20", Zone = "vlans", Tag = 20, Alias = alias }, new SdnVnetDto { Name = "vnet30", Zone = "vlans", Tag = tag, Change = SdnChange.New }
        ]);

        Assert.Multiple(() =>
        {
            Assert.That(SdnRules.PendingFingerprint(With(30)), Is.EqualTo(SdnRules.PendingFingerprint(With(30, "déjà appliqué"))), "seuls les changements en attente comptent");
            Assert.That(SdnRules.PendingFingerprint(With(31)), Is.Not.EqualTo(SdnRules.PendingFingerprint(With(30))));
        });
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NodeNetworkRefusals_WhenANodeIsBeingChanged_ShouldRefuseApplyAndNewVnetAndNameIt", NodeNetworkRefusals_WhenANodeIsBeingChanged_ShouldRefuseApplyAndNewVnetAndNameIt),
            ("PendingFingerprint_WhenAPendingChangeDiffers_ShouldDiffer", PendingFingerprint_WhenAPendingChangeDiffers_ShouldDiffer),
            ("Proposals_ShouldFollowTheNeighbours", Proposals_ShouldFollowTheNeighbours),
            ("TagOwner_WhenAQinqZoneSharesTheBridge_ShouldOnlyCompareInsideTheSameZone", TagOwner_WhenAQinqZoneSharesTheBridge_ShouldOnlyCompareInsideTheSameZone),
            ("SubnetRefusal_WhenOverlappingOrDhcpOutsideASimpleZone_ShouldRefuse", SubnetRefusal_WhenOverlappingOrDhcpOutsideASimpleZone_ShouldRefuse),
            ("ZoneError_WhenANewZoneTakesABridgeMissingOnANode_ShouldRefuseAndNameTheNode", ZoneError_WhenANewZoneTakesABridgeMissingOnANode_ShouldRefuseAndNameTheNode),
            ("ZoneBridgeConflict_WhenAVnetNumberIsTakenOnTheNewBridge_ShouldRefuse", ZoneBridgeConflict_WhenAVnetNumberIsTakenOnTheNewBridge_ShouldRefuse),
            ("VnetName_WhenTheDatacenterNamesItsVnetsVnetN_ShouldFollowThatPattern", VnetName_WhenTheDatacenterNamesItsVnetsVnetN_ShouldFollowThatPattern),
            ("ZoneUnusable_WhenTheBridgeOfAZoneIsMissingOnANode_ShouldGreyItOut", ZoneUnusable_WhenTheBridgeOfAZoneIsMissingOnANode_ShouldGreyItOut),
            ("ExistingVnet_WhenASubnetIsAdded_ShouldOnlyCheckTheSubnet", ExistingVnet_WhenASubnetIsAdded_ShouldOnlyCheckTheSubnet),
            ("AllocateMissing_WhenTheTokenLacksSdnAllocate_ShouldSaySo", AllocateMissing_WhenTheTokenLacksSdnAllocate_ShouldSaySo),
            ("Zone_WhenVlanWithoutBridgeOrVxlanWithoutPeers_ShouldRefuse", Zone_WhenVlanWithoutBridgeOrVxlanWithoutPeers_ShouldRefuse),
            ("VnetErrors_WhenTheTagIsTakenOnTheBridge_ShouldSaySoUnderTheField", VnetErrors_WhenTheTagIsTakenOnTheBridge_ShouldSaySoUnderTheField),
            ("SubnetErrors_WhenTheNetworkOverlapsSubnetsOfTheDatacenter_ShouldNameThem", SubnetErrors_WhenTheNetworkOverlapsSubnetsOfTheDatacenter_ShouldNameThem),
            ("DeleteRefusal_WhenAZoneHasVnetsOrAVnetHasSubnets_ShouldRefuse", DeleteRefusal_WhenAZoneHasVnetsOrAVnetHasSubnets_ShouldRefuse),
            ("SubnetExample_ShouldTakeTheDatacenterStartAndTheVlan", SubnetExample_ShouldTakeTheDatacenterStartAndTheVlan),
            ("SubnetErrors_WhenDhcpIsAskedInAVlanZone_ShouldRefuseButAcceptItInASimpleZone", SubnetErrors_WhenDhcpIsAskedInAVlanZone_ShouldRefuseButAcceptItInASimpleZone),
            ("ApplyRefusals_WhenANodeIsBehind_ShouldAllowApplyingWithoutPendingChanges", ApplyRefusals_WhenANodeIsBehind_ShouldAllowApplyingWithoutPendingChanges),
            ("RollbackRefusal_WhenNothingIsPending_ShouldRefuseEvenIfANodeIsBehind", RollbackRefusal_WhenNothingIsPending_ShouldRefuseEvenIfANodeIsBehind),
            ("PendingCount_WhenObjectsAreNewChangedOrDeleted_ShouldCountThemAll", PendingCount_WhenObjectsAreNewChangedOrDeleted_ShouldCountThemAll),
            ("VnetErrors_WhenTheNameIsTakenOrInvalid_ShouldRefuseTheName", VnetErrors_WhenTheNameIsTakenOrInvalid_ShouldRefuseTheName),
            ("NewVnetRefusals_WhenAnotherPendingZoneUsesABridgeMissingOnANode_ShouldRefuse", NewVnetRefusals_WhenAnotherPendingZoneUsesABridgeMissingOnANode_ShouldRefuse),
            ("ApplyRefusals_WhenABridgeIsMissingOnANode_ShouldNameTheBridgeAndTheNode", ApplyRefusals_WhenABridgeIsMissingOnANode_ShouldNameTheBridgeAndTheNode),
            ("CommonBridges_WhenNodesDiffer_ShouldKeepThoseOnEveryReadableNode", CommonBridges_WhenNodesDiffer_ShouldKeepThoseOnEveryReadableNode),
            ("ApplyRefusals_WhenANodeIsOfflineAndNothingIsPending_ShouldGiveBothReasons", ApplyRefusals_WhenANodeIsOfflineAndNothingIsPending_ShouldGiveBothReasons),
            ("TagOwner_WhenANewVlanZoneIsOnAnotherBridge_ShouldLetTheSameTagThrough", TagOwner_WhenANewVlanZoneIsOnAnotherBridge_ShouldLetTheSameTagThrough),
            ("NewVnetRefusals_WhenTheTokenLacksAudit_ShouldRefuse", NewVnetRefusals_WhenTheTokenLacksAudit_ShouldRefuse),
            ("NewVnet_WhenEverythingIsFree_ShouldHaveNoRefusal", NewVnet_WhenEverythingIsFree_ShouldHaveNoRefusal),
            ("SubnetErrors_WhenTheGatewayIsOutsideTheNetwork_ShouldRefuseTheGateway", SubnetErrors_WhenTheGatewayIsOutsideTheNetwork_ShouldRefuseTheGateway),
            ("SubnetErrors_WhenTheSubnetIsMissing_ShouldRefuseIt", SubnetErrors_WhenTheSubnetIsMissing_ShouldRefuseIt),
            ("""IsConfirmed_WhenNameIsTyped_ShouldCompareTrimmed (" vlans ", "vlans", true)""", () => IsConfirmed_WhenNameIsTyped_ShouldCompareTrimmed(" vlans ", "vlans", true)),
            ("""IsConfirmed_WhenNameIsTyped_ShouldCompareTrimmed ("VLANS", "vlans", true)""", () => IsConfirmed_WhenNameIsTyped_ShouldCompareTrimmed("VLANS", "vlans", true)),
            ("""IsConfirmed_WhenNameIsTyped_ShouldCompareTrimmed ("vlan", "vlans", false)""", () => IsConfirmed_WhenNameIsTyped_ShouldCompareTrimmed("vlan", "vlans", false)),
            ("""IsConfirmed_WhenNameIsTyped_ShouldCompareTrimmed (null, "vlans", false)""", () => IsConfirmed_WhenNameIsTyped_ShouldCompareTrimmed(null, "vlans", false)),
            ("""Name_WhenProxmoxRuleApplies_ShouldAcceptOnlyValidNames ("vlans", true)""", () => Name_WhenProxmoxRuleApplies_ShouldAcceptOnlyValidNames("vlans", true)),
            ("""Name_WhenProxmoxRuleApplies_ShouldAcceptOnlyValidNames ("v1", true)""", () => Name_WhenProxmoxRuleApplies_ShouldAcceptOnlyValidNames("v1", true)),
            ("""Name_WhenProxmoxRuleApplies_ShouldAcceptOnlyValidNames ("vlan4094", true)""", () => Name_WhenProxmoxRuleApplies_ShouldAcceptOnlyValidNames("vlan4094", true)),
            ("""Name_WhenProxmoxRuleApplies_ShouldAcceptOnlyValidNames ("vlan40940", false)""", () => Name_WhenProxmoxRuleApplies_ShouldAcceptOnlyValidNames("vlan40940", false)),
            ("""Name_WhenProxmoxRuleApplies_ShouldAcceptOnlyValidNames ("1vlan", false)""", () => Name_WhenProxmoxRuleApplies_ShouldAcceptOnlyValidNames("1vlan", false)),
            ("""Name_WhenProxmoxRuleApplies_ShouldAcceptOnlyValidNames ("Vlan", false)""", () => Name_WhenProxmoxRuleApplies_ShouldAcceptOnlyValidNames("Vlan", false)),
            ("""Name_WhenProxmoxRuleApplies_ShouldAcceptOnlyValidNames ("v", false)""", () => Name_WhenProxmoxRuleApplies_ShouldAcceptOnlyValidNames("v", false)),
            ("""Tag_WhenZoneTypeChanges_ShouldApplyItsRange ("vlan", 0, false)""", () => Tag_WhenZoneTypeChanges_ShouldApplyItsRange("vlan", 0, false)),
            ("""Tag_WhenZoneTypeChanges_ShouldApplyItsRange ("vlan", 4094, true)""", () => Tag_WhenZoneTypeChanges_ShouldApplyItsRange("vlan", 4094, true)),
            ("""Tag_WhenZoneTypeChanges_ShouldApplyItsRange ("vlan", 4095, false)""", () => Tag_WhenZoneTypeChanges_ShouldApplyItsRange("vlan", 4095, false)),
            ("""Tag_WhenZoneTypeChanges_ShouldApplyItsRange ("vxlan", 100000, true)""", () => Tag_WhenZoneTypeChanges_ShouldApplyItsRange("vxlan", 100000, true)),
            ("""Tag_WhenZoneTypeChanges_ShouldApplyItsRange ("simple", 10, false)""", () => Tag_WhenZoneTypeChanges_ShouldApplyItsRange("simple", 10, false)),
            ("""Subnet_WhenNetworkGatewayAndRangeAreChecked_ShouldStayInsideTheNetwork ("10.0.40.0/24", null, null, null, true)""", () => Subnet_WhenNetworkGatewayAndRangeAreChecked_ShouldStayInsideTheNetwork("10.0.40.0/24", null, null, null, true)),
            ("""Subnet_WhenNetworkGatewayAndRangeAreChecked_ShouldStayInsideTheNetwork ("10.0.40.5/24", null, null, null, false)""", () => Subnet_WhenNetworkGatewayAndRangeAreChecked_ShouldStayInsideTheNetwork("10.0.40.5/24", null, null, null, false)),
            ("""Subnet_WhenNetworkGatewayAndRangeAreChecked_ShouldStayInsideTheNetwork ("10.0.40.0", null, null, null, false)""", () => Subnet_WhenNetworkGatewayAndRangeAreChecked_ShouldStayInsideTheNetwork("10.0.40.0", null, null, null, false)),
            ("""Subnet_WhenNetworkGatewayAndRangeAreChecked_ShouldStayInsideTheNetwork ("10.0.40.0/24", "10.0.41.1", null, null, false)""", () => Subnet_WhenNetworkGatewayAndRangeAreChecked_ShouldStayInsideTheNetwork("10.0.40.0/24", "10.0.41.1", null, null, false)),
            ("""Subnet_WhenNetworkGatewayAndRangeAreChecked_ShouldStayInsideTheNetwork ("10.0.40.0/24", "10.0.40.1", "10.0.40.10", "10.0.40.99", true)""", () => Subnet_WhenNetworkGatewayAndRangeAreChecked_ShouldStayInsideTheNetwork("10.0.40.0/24", "10.0.40.1", "10.0.40.10", "10.0.40.99", true)),
            ("""Subnet_WhenNetworkGatewayAndRangeAreChecked_ShouldStayInsideTheNetwork ("10.0.40.0/24", "10.0.40.1", "10.0.40.99", "10.0.40.10", false)""", () => Subnet_WhenNetworkGatewayAndRangeAreChecked_ShouldStayInsideTheNetwork("10.0.40.0/24", "10.0.40.1", "10.0.40.99", "10.0.40.10", false)),
            ("""Subnet_WhenNetworkGatewayAndRangeAreChecked_ShouldStayInsideTheNetwork ("10.0.40.0/24", null, "10.0.40.10", null, false)""", () => Subnet_WhenNetworkGatewayAndRangeAreChecked_ShouldStayInsideTheNetwork("10.0.40.0/24", null, "10.0.40.10", null, false)));

        void Proposals_ShouldFollowTheNeighbours()
        {
            var page = Paris();
            var vlans = page.Zones[0];

            Assert.Multiple(() =>
            {
                Assert.That(SdnRules.ProposedTag(page, vlans), Is.EqualTo(40), "20 et 30 → 40");
                Assert.That(SdnRules.ProposedTag(page, new SdnZoneDto { Name = "vlans2", Type = "vlan", Bridge = "vmbr1" }), Is.EqualTo(10), "pont libre");
                Assert.That(SdnRules.ProposedVnet(page, 40), Is.EqualTo("vnet40"));
                Assert.That(SdnRules.ProposedVnet(page, 20), Is.EqualTo("vlan20"), "vnet20 est pris");
                Assert.That(SdnRules.ProposedSubnet(page, 40), Is.EqualTo(new SdnSubnetProposal("10.0.40.0/24", "10.0.40.1", ["vnet20", "vnet30"]))
                    .Using<SdnSubnetProposal>((a, b) => a.Cidr == b.Cidr && a.Gateway == b.Gateway && a.From.SequenceEqual(b.From)));
                Assert.That(SdnRules.ProposedSubnet(page, 20)?.Cidr, Is.EqualTo("10.0.21.0/24"), "10.0.20.0/24 est pris, le prochain /24 libre");
                Assert.That(SdnRules.FirstHost("10.0.40.0/24"), Is.EqualTo("10.0.40.1"));
                Assert.That(SdnRules.DhcpExample("10.0.50.0/24"), Is.EqualTo(("10.0.50.100", "10.0.50.199")));
                Assert.That(SdnRules.ProposedBridge(Page()), Is.EqualTo("vmbr1"), "vmbr0 porte déjà la zone vlans");
                Assert.That(SdnRules.FreeZoneName(["vlans"]), Is.EqualTo("vlans2"));
                Assert.That(SdnRules.TakenTags(page, vlans), Is.EqualTo(new[] { 20, 30 }));
            });
        }

        void TagOwner_WhenAQinqZoneSharesTheBridge_ShouldOnlyCompareInsideTheSameZone()
        {
            // QinQ: the VNet number is inner, under the service VLAN of its zone; the same number elsewhere on the bridge does not take it.
            var zones = new[]
            {
                new SdnZoneDto { Name = "vlans", Type = "vlan", Bridge = "vmbr0" }, new SdnZoneDto { Name = "cli100", Type = "qinq", Bridge = "vmbr0" },
                new SdnZoneDto { Name = "cli200", Type = "qinq", Bridge = "vmbr0" }
            };
            var page = Page(zones: zones, vnets: [new SdnVnetDto { Name = "a10", Zone = "cli100", Tag = 10 }, new SdnVnetDto { Name = "vnet20", Zone = "vlans", Tag = 20 }]);

            Assert.Multiple(() =>
            {
                Assert.That(SdnRules.TagOwner(page, zones[2], 10), Is.Null, "autre zone QinQ : autre VLAN de service");
                Assert.That(SdnRules.TagOwner(page, zones[0], 10), Is.Null, "zone VLAN : le numéro intérieur d'une zone QinQ ne la gêne pas");
                Assert.That(SdnRules.TagOwner(page, zones[1], 10)?.Name, Is.EqualTo("a10"), "même zone QinQ : pris");
                Assert.That(SdnRules.TagOwner(page, zones[1], 10, except: "a10"), Is.Null, "le VNet modifié garde son numéro");
                Assert.That(SdnRules.TagOwner(page, zones[0], 20)?.Name, Is.EqualTo("vnet20"));
            });
        }

        void SubnetRefusal_WhenOverlappingOrDhcpOutsideASimpleZone_ShouldRefuse()
        {
            var page = Page([new SdnZoneDto { Name = "vlans", Type = "vlan", Bridge = "vmbr0" }],
                [new SdnVnetDto { Name = "vnet20", Zone = "vlans", Tag = 20 }, new SdnVnetDto { Name = "vnet30", Zone = "vlans", Tag = 30 }],
                subnets: [new SdnSubnetDto { Id = "s20", Vnet = "vnet20", Cidr = "10.0.20.0/24" }]);

            Assert.Multiple(() =>
            {
                Assert.That(SdnRules.SubnetRefusal(page, "vnet30", null, new SdnSubnetRequest { Cidr = "10.0.20.128/25" }), Does.Contain("10.0.20.0/24"), "chevauchement");
                Assert.That(SdnRules.SubnetRefusal(page, "vnet20", "s20", new SdnSubnetRequest { Cidr = "10.0.20.0/24" }), Is.Null, "le sous-réseau modifié ne se chevauche pas");
                Assert.That(SdnRules.SubnetRefusal(page, "vnet30", null, new SdnSubnetRequest { Cidr = "10.0.30.0/24", DhcpStart = "10.0.30.10", DhcpEnd = "10.0.30.20" }), Is.Not.Null,
                    "DHCP hors zone simple");
            });
        }

        void ZoneError_WhenANewZoneTakesABridgeMissingOnANode_ShouldRefuseAndNameTheNode()
        {
            var page = Paris([Node("pve-1", "vmbr0", "vmbr1"), Node("pve-2", "vmbr0")]);
            var request = Vnet40 with { Zone = null, NewZone = new SdnZoneRequest { Name = "vlans2", Type = "vlan", Bridge = "vmbr1" } };

            Assert.Multiple(() =>
            {
                Assert.That(SdnRules.ZoneError(page, request), Is.EqualTo("vmbr1 absent de : pve-2"));
                Assert.That(SdnRules.ZoneError(page, request with { NewZone = request.NewZone! with { Bridge = "vmbr0" } }), Is.Null);
                Assert.That(SdnRules.ZoneError(page, request with { NewZone = request.NewZone! with { Name = "vlans" } }), Is.EqualTo("vlans existe déjà."));
                Assert.That(SdnRules.ZoneError(page, request with { NewZone = new SdnZoneRequest { Name = "lab", Type = "simple" } }), Is.Null, "zone simple : pas de pont");
            });
        }

        void ZoneBridgeConflict_WhenAVnetNumberIsTakenOnTheNewBridge_ShouldRefuse()
        {
            var page = Page([new SdnZoneDto { Name = "za", Type = "vlan", Bridge = "vmbr0" }, new SdnZoneDto { Name = "zb", Type = "vlan", Bridge = "vmbr1" }],
                [new SdnVnetDto { Name = "a20", Zone = "za", Tag = 20 }, new SdnVnetDto { Name = "b20", Zone = "zb", Tag = 20 }]);
            var moved = page.Zones[1] with { Bridge = "vmbr0" };
            var elsewhere = page.Zones[1] with { Bridge = "vmbr2" };

            Assert.Multiple(() =>
            {
                Assert.That(SdnRules.ZoneBridgeConflict(page, moved), Does.Contain("a20"), "le n° 20 est déjà pris sur le pont d'arrivée");
                Assert.That(SdnRules.ZoneBridgeConflict(page, elsewhere), Is.Null);
            });
        }

        void VnetName_WhenTheDatacenterNamesItsVnetsVnetN_ShouldFollowThatPattern() =>
            Assert.Multiple(() =>
            {
                Assert.That(SdnRules.VnetName(40, ["vnet20", "vnet30"]), Is.EqualTo("vnet40"));
                Assert.That(SdnRules.VnetName(40, ["dmz"]), Is.EqualTo("vlan40"));
                Assert.That(SdnRules.VnetName(40), Is.EqualTo("vlan40"));
                Assert.That(SdnRules.VnetName(150, ["vnet140", "vnet141", "vnet142"]), Is.EqualTo("vnet150"), "le motif du datacenter, pas toujours « vlan »");
                Assert.That(SdnRules.VnetName(150, ["dmz", "vnet140", "vlan20", "vnet142"]), Is.EqualTo("vnet150"), "le préfixe le plus employé");
                Assert.That(SdnRules.VnetName(150, ["sitedemo140"]), Is.EqualTo("vlan150"), "un nom SDN tient en 8 caractères");
            });

        void ZoneUnusable_WhenTheBridgeOfAZoneIsMissingOnANode_ShouldGreyItOut()
        {
            var page = Paris([Node("pve-1", "vmbr0"), Node("pve-2", "vmbr1")]);

            Assert.Multiple(() =>
            {
                Assert.That(SdnRules.ZoneUnusable(page, page.Zones[0]), Is.EqualTo("vmbr0 absent de : pve-2"));
                Assert.That(SdnRules.ZoneUnusable(page, page.Zones[1]), Is.Null, "zone simple");
                Assert.That(SdnRules.CommonBridges(page.Nodes), Is.Empty);
                Assert.That(SdnRules.MissingBridges(SdnRules.AllBridges(page.Nodes), page.Nodes), Is.EqualTo(new[] { "vmbr0 absent de : pve-2", "vmbr1 absent de : pve-1" }));
            });
        }

        void ExistingVnet_WhenASubnetIsAdded_ShouldOnlyCheckTheSubnet()
        {
            var page = Page(vnets: [new SdnVnetDto { Name = "v200", Zone = "vlans", Tag = 200 }]);
            var request = new SdnNewVnetRequest { Vnet = "v200", ExistingVnet = true, Cidr = "172.17.0.0/24" };

            Assert.Multiple(() =>
            {
                Assert.That(SdnRules.NewVnetRefusals(page, request), Is.Empty);
                Assert.That(SdnRules.TargetZone(page, request)?.Name, Is.EqualTo("vlans"));
                Assert.That(SdnRules.NewVnetRefusals(page, request with { Vnet = "v999" }), Is.Not.Empty, "VNet inconnu");
            });
        }

        void AllocateMissing_WhenTheTokenLacksSdnAllocate_ShouldSaySo() =>
            Assert.Multiple(() =>
            {
                Assert.That(SdnRules.AllocateMissing(new HashSet<string> { "SDN.Audit" }), Is.True);
                Assert.That(SdnRules.AllocateMissing(new HashSet<string> { "SDN.Audit", "SDN.Allocate" }), Is.False);
                Assert.That(SdnRules.AllocateMissing(null), Is.False, "privilèges illisibles : rien n'est affirmé");
                Assert.That(TokenCommands.PveRolePrivileges.Split(','), Does.Contain(SdnRules.AllocatePrivilege), "rôle conseillé");
            });

        void Zone_WhenVlanWithoutBridgeOrVxlanWithoutPeers_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SdnValidator.Zone(new SdnZoneRequest { Name = "vlans", Type = "vlan" }, true), Is.Not.Null);
                Assert.That(SdnValidator.Zone(new SdnZoneRequest { Name = "vx", Type = "vxlan", Peers = "10.0.0.1, x" }, true), Is.Not.Null);
                Assert.That(SdnValidator.Zone(new SdnZoneRequest { Name = "vx", Type = "vxlan", Peers = "10.0.0.1, 10.0.0.2" }, true), Is.Null);
                Assert.That(SdnValidator.Zone(new SdnZoneRequest { Name = "q", Type = "qinq", Bridge = "vmbr0" }, true), Is.Not.Null, "qinq : montré, pas créé");
            });
        }

        void VnetErrors_WhenTheTagIsTakenOnTheBridge_ShouldSaySoUnderTheField()
        {
            var errors = SdnRules.VnetErrors(Paris(), Vnet40 with { Tag = 20, Vnet = "vlan20" });

            Assert.Multiple(() =>
            {
                Assert.That(errors.Tag, Is.EqualTo("VLAN 20 déjà pris par vnet20 (zone vlans)."));
                Assert.That(errors.Name, Is.Null);
                Assert.That(SdnRules.NewVnetRefusals(Paris(), Vnet40 with { Tag = 20, Vnet = "vlan20" }), Has.Member(errors.Tag));
            });
        }

        void SubnetErrors_WhenTheNetworkOverlapsSubnetsOfTheDatacenter_ShouldNameThem()
        {
            var errors = SdnRules.SubnetErrors(Paris(), Vnet40 with { Cidr = "10.0.16.0/20", Gateway = "10.0.16.1" });

            Assert.Multiple(() =>
            {
                Assert.That(errors.Cidr, Is.EqualTo("Chevauche 10.0.20.0/24 (vnet20) et 10.0.30.0/24 (vnet30)."));
                Assert.That(errors.Gateway, Is.Null);
                Assert.That(SdnRules.SubnetErrors(Paris(), Vnet40).Any, Is.False);
            });
        }

        void DeleteRefusal_WhenAZoneHasVnetsOrAVnetHasSubnets_ShouldRefuse()
        {
            var page = Page(subnets: [new SdnSubnetDto { Id = "vlans-10.0.20.0-24", Vnet = "vnet20", Cidr = "10.0.20.0/24" }]);

            Assert.Multiple(() =>
            {
                Assert.That(SdnRules.DeleteRefusal(page, SdnKind.Zone, "vlans"), Does.Contain("vnet20"));
                Assert.That(SdnRules.DeleteRefusal(page, SdnKind.Vnet, "vnet20"), Does.Contain("10.0.20.0/24"));
                Assert.That(SdnRules.DeleteRefusal(page, SdnKind.Subnet, "vlans-10.0.20.0-24"), Is.Null);
            });
        }

        void SubnetExample_ShouldTakeTheDatacenterStartAndTheVlan()
        {
            var page = Page(vnets: [new SdnVnetDto { Name = "vnet20", Zone = "vlans", Tag = 20 }, new SdnVnetDto { Name = "vnet40", Zone = "vlans", Tag = 40 }],
                subnets: [new SdnSubnetDto { Vnet = "vnet20", Cidr = "172.22.20.0/24" }]);

            Assert.Multiple(() =>
            {
                Assert.That(SdnRules.SubnetExample(page, "vnet40"), Is.EqualTo(("172.22.40.0/24", "172.22.40.1")));
                Assert.That(SdnRules.SubnetExample(Page(), "vnet20"), Is.Null, "aucun sous-réseau à imiter");
            });
        }

        void SubnetErrors_WhenDhcpIsAskedInAVlanZone_ShouldRefuseButAcceptItInASimpleZone() =>
            Assert.Multiple(() =>
            {
                Assert.That(SdnRules.SubnetErrors(Paris(), Vnet40 with { DhcpStart = "10.0.40.100", DhcpEnd = "10.0.40.199" }).Dhcp, Does.StartWith("DHCP : zones Simple seulement ; Proxmox ne sert pas de DHCP d"));
                var simple = new SdnNewVnetRequest { Zone = "isole", Vnet = "vnet50", Cidr = "10.0.50.0/24", Gateway = "10.0.50.1", DhcpStart = "10.0.50.100", DhcpEnd = "10.0.50.199" };
                Assert.That(SdnRules.NewVnetRefusals(Paris(), simple), Is.Empty);
                Assert.That(SdnRules.VnetErrors(Paris(), simple with { Tag = 50 }).Tag, Is.Not.Null, "pas de numéro dans une zone simple");
            });

        void ApplyRefusals_WhenANodeIsBehind_ShouldAllowApplyingWithoutPendingChanges()
        {
            var page = Page(nodes: [Node("pve-1", "vmbr0"), Node("pve-2", "vmbr0") with { PendingZones = ["vlans"] }]);

            Assert.Multiple(() =>
            {
                Assert.That(SdnRules.NodesBehind(page), Is.EqualTo(new[] { "pve-2" }));
                Assert.That(SdnRules.ApplyRefusals(page), Is.Empty);
            });
        }

        void RollbackRefusal_WhenNothingIsPending_ShouldRefuseEvenIfANodeIsBehind()
        {
            var behind = Page(nodes: [Node("pve-1", "vmbr0"), Node("pve-2", "vmbr0") with { PendingZones = ["vlans"] }]);
            var pending = Page(vnets: [new SdnVnetDto { Name = "vnet30", Zone = "vlans", Tag = 30, Change = SdnChange.New }]);

            Assert.Multiple(() =>
            {
                Assert.That(SdnRules.RollbackRefusal(behind), Is.EqualTo(global::Entities.Resources.Messages.Sdn_NothingToRollback), "un nœud en retard n'est pas un changement en attente");
                Assert.That(SdnRules.RollbackRefusal(pending), Is.Null);
                Assert.That(SdnRules.RollbackRefusal(pending with { Error = "illisible" }), Is.EqualTo("illisible"));
            });
        }

        void PendingCount_WhenObjectsAreNewChangedOrDeleted_ShouldCountThemAll()
        {
            var page = Page(
                [new SdnZoneDto { Name = "vlans", Type = "vlan", Bridge = "vmbr0" }, new SdnZoneDto { Name = "lab", Type = "simple", Change = SdnChange.New }],
                [new SdnVnetDto { Name = "vnet20", Zone = "vlans", Tag = 20, Change = SdnChange.Changed }],
                subnets: [new SdnSubnetDto { Id = "s", Vnet = "vnet20", Cidr = "10.0.0.0/24", Change = SdnChange.Deleted }]);

            Assert.That(SdnRules.PendingCount(page), Is.EqualTo(3));
        }

        void VnetErrors_WhenTheNameIsTakenOrInvalid_ShouldRefuseTheName() =>
            Assert.Multiple(() =>
            {
                Assert.That(SdnRules.VnetErrors(Paris(), Vnet40 with { Vnet = "vnet20" }).Name, Is.EqualTo("Le VNet vnet20 existe déjà."));
                Assert.That(SdnRules.VnetErrors(Paris(), Vnet40 with { Vnet = "clients-a" }).Name, Is.Not.Null, "plus de 8 caractères");
            });

        void NewVnetRefusals_WhenAnotherPendingZoneUsesABridgeMissingOnANode_ShouldRefuse()
        {
            var page = Page([new SdnZoneDto { Name = "vlans", Type = "vlan", Bridge = "vmbr0" }, new SdnZoneDto { Name = "zb", Type = "vlan", Bridge = "vmbr9", Change = SdnChange.Changed }],
                nodes: [Node("pve-1", "vmbr0", "vmbr9"), Node("pve-2", "vmbr0")]);
            var request = new SdnNewVnetRequest { Zone = "vlans", Vnet = "vnet40", Tag = 40 };

            Assert.That(SdnRules.NewVnetRefusals(page, request), Has.Some.Contain("vmbr9"), "Appliquer pousserait vmbr9 sur pve-2");
        }

        void ApplyRefusals_WhenABridgeIsMissingOnANode_ShouldNameTheBridgeAndTheNode()
        {
            var page = Page([new SdnZoneDto { Name = "vlans", Type = "vlan", Bridge = "vmbr1" }], nodes: [Node("pve-1", "vmbr0", "vmbr1"), Node("pve-2", "vmbr0")],
                vnets: [new SdnVnetDto { Name = "v40", Zone = "vlans", Tag = 40, Change = SdnChange.New }]);

            Assert.That(SdnRules.ApplyRefusals(page), Is.EqualTo(new[] { "vmbr1 absent de : pve-2" }));
        }

        void CommonBridges_WhenNodesDiffer_ShouldKeepThoseOnEveryReadableNode()
        {
            var nodes = new[] { Node("pve-1", "vmbr0", "vmbr1"), Node("pve-2", "vmbr0"), new SdnNodeDto { Name = "pve-3", Online = true, Error = "x" } };

            Assert.That(SdnRules.CommonBridges(nodes), Is.EqualTo(new[] { "vmbr0" }));
        }

        void ApplyRefusals_WhenANodeIsOfflineAndNothingIsPending_ShouldGiveBothReasons()
        {
            var page = Page(nodes: [Node("pve-1", "vmbr0"), new SdnNodeDto { Name = "pve-2" }]);

            Assert.That(SdnRules.ApplyRefusals(page), Is.EqualTo(new[] { "pve-2 hors ligne", "Rien à appliquer." }));
        }

        void TagOwner_WhenANewVlanZoneIsOnAnotherBridge_ShouldLetTheSameTagThrough()
        {
            var request = Vnet40 with { Zone = null, Tag = 20, Vnet = "vlan20", NewZone = new SdnZoneRequest { Name = "vlans2", Type = "vlan", Bridge = "vmbr1" } };

            Assert.That(SdnRules.VnetErrors(Paris(), request).Tag, Is.Null, "vmbr1 n'a pas de VLAN 20");
        }

        void NewVnetRefusals_WhenTheTokenLacksAudit_ShouldRefuse() =>
            Assert.That(SdnRules.NewVnetRefusals(Page(zones: [], vnets: []) with { AuditMissing = true }, new SdnNewVnetRequest { Zone = "vlans", Vnet = "vnet40", Tag = 40 }),
                Has.Member(global::Entities.Resources.Messages.Sdn_AuditMissing), "jeton sans droit d'audit");

        void NewVnet_WhenEverythingIsFree_ShouldHaveNoRefusal() =>
            Assert.That(SdnRules.NewVnetRefusals(Paris(), Vnet40), Is.Empty);

        void SubnetErrors_WhenTheGatewayIsOutsideTheNetwork_ShouldRefuseTheGateway() =>
            Assert.That(SdnRules.SubnetErrors(Paris(), Vnet40 with { Gateway = "10.0.41.1" }).Gateway, Is.EqualTo(Messages.Validation_Sdn_Gateway));

        void SubnetErrors_WhenTheSubnetIsMissing_ShouldRefuseIt() =>
            Assert.That(SdnRules.SubnetErrors(Paris(), Vnet40 with { Cidr = "", Gateway = null }).Cidr, Is.EqualTo("Réseau attendu (ex. 10.0.140.0/24)."), "sous-réseau obligatoire");

        void IsConfirmed_WhenNameIsTyped_ShouldCompareTrimmed(string? typed, string name, bool expected) =>
            Assert.That(SdnRules.IsConfirmed(typed, name), Is.EqualTo(expected));

        void Name_WhenProxmoxRuleApplies_ShouldAcceptOnlyValidNames(string name, bool valid) =>
            Assert.That(SdnValidator.Name(name) is null, Is.EqualTo(valid));

        void Tag_WhenZoneTypeChanges_ShouldApplyItsRange(string zoneType, int tag, bool valid) =>
            Assert.That(SdnValidator.Tag(tag, zoneType) is null, Is.EqualTo(valid));

        void Subnet_WhenNetworkGatewayAndRangeAreChecked_ShouldStayInsideTheNetwork(string cidr, string? gateway, string? start, string? end, bool valid) =>
            Assert.That(SdnValidator.Subnet(new SdnSubnetRequest { Cidr = cidr, Gateway = gateway, DhcpStart = start, DhcpEnd = end }) is null, Is.EqualTo(valid));
    }

    /// <summary>Test datacenter: vlans zone (vmbr0) with vnet20 and vnet30 and their subnets, simple zone "isole".</summary>
    private static SdnPageDto Paris(IReadOnlyList<SdnNodeDto>? nodes = null) => Page(
        [new SdnZoneDto { Name = "vlans", Type = "vlan", Bridge = "vmbr0" }, new SdnZoneDto { Name = "isole", Type = "simple", Dhcp = true }],
        [new SdnVnetDto { Name = "vnet20", Zone = "vlans", Tag = 20 }, new SdnVnetDto { Name = "vnet30", Zone = "vlans", Tag = 30 }],
        nodes,
        [new SdnSubnetDto { Id = "a", Vnet = "vnet20", Cidr = "10.0.20.0/24" }, new SdnSubnetDto { Id = "b", Vnet = "vnet30", Cidr = "10.0.30.0/24" }]);

    private static SdnNewVnetRequest Vnet40 => new() { Zone = "vlans", Vnet = "vnet40", Tag = 40, Alias = "clients", Cidr = "10.0.40.0/24", Gateway = "10.0.40.1" };
}
