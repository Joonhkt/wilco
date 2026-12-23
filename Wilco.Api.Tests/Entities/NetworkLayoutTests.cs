using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Network diagram of a node's page: cards, bonds then bridges and VLANs, each aligned on what carries it.</summary>
[TestFixture]
public sealed class NetworkLayoutTests
{
    /// <summary>The fake Proxmox network: bond0 (eno1, eno2) under vmbr0, VLAN 20 on vmbr0, eno3 under vmbr1, eno4 free.</summary>
    private static readonly NodeInterfaceDto[] _Network =
    [
        new() { Name = "eno4", Type = "eth" },
        new() { Name = "eno1", Type = "eth", Active = true },
        new() { Name = "eno2", Type = "eth", Active = true },
        new() { Name = "eno3", Type = "eth", Active = true },
        new() { Name = "bond0", Type = "bond", Active = true, Slaves = ["eno1", "eno2"], BondMode = "802.3ad" },
        new() { Name = "vmbr1", Type = "bridge", Active = true, BridgePorts = ["eno3"], Cidr = "10.0.199.11/24" },
        new() { Name = "vmbr0", Type = "bridge", Active = true, BridgePorts = ["bond0"], Cidr = "10.0.100.11/24", VlanAware = true, BridgeVids = "2-4094" },
        new() { Name = "vmbr0.20", Type = "vlan", Active = true, VlanId = 20, VlanRawDevice = "vmbr0", Cidr = "10.0.120.11/24" }
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_WhenBridgeHasNoPort_ShouldStillGiveItARowAfterTheOthers", Build_WhenBridgeHasNoPort_ShouldStillGiveItARowAfterTheOthers),
            ("Build_WhenBondUnderABridge_ShouldGroupItsPortsAndAlignTheBondAndTheBridgeOnThem", Build_WhenBondUnderABridge_ShouldGroupItsPortsAndAlignTheBondAndTheBridgeOnThem),
            ("Detail_ShouldGiveTheAddressTheVlansOrTheBondMode", Detail_ShouldGiveTheAddressTheVlansOrTheBondMode),
            ("Build_ShouldPlaceEachInterfaceInItsColumnAndCountTheRows", Build_ShouldPlaceEachInterfaceInItsColumnAndCountTheRows),
            ("Build_WhenVlanSitsOnABridge_ShouldPutItJustUnderItsBridgeAndPushTheNextOneDown", Build_WhenVlanSitsOnABridge_ShouldPutItJustUnderItsBridgeAndPushTheNextOneDown),
            ("Build_ShouldLinkPortsToBondsAndBridgesButNotABridgeToItsVlan", Build_ShouldLinkPortsToBondsAndBridgesButNotABridgeToItsVlan),
            ("Build_WhenNoInterface_ShouldBeEmpty", Build_WhenNoInterface_ShouldBeEmpty));

        void Build_WhenBridgeHasNoPort_ShouldStillGiveItARowAfterTheOthers()
        {
            var map = NetworkLayout.Build(
            [
                new NodeInterfaceDto { Name = "eno1", Type = "eth" },
                new NodeInterfaceDto { Name = "vmbr0", Type = "bridge", BridgePorts = ["eno1"] },
                new NodeInterfaceDto { Name = "vmbr9", Type = "bridge" }
            ]);
            var row = map.Boxes.ToDictionary(b => b.Name, b => b.Row);

            Assert.Multiple(() =>
            {
                Assert.That(row["vmbr0"], Is.EqualTo(0));
                Assert.That(row["vmbr9"], Is.EqualTo(1));
                Assert.That(map.Links, Has.Count.EqualTo(1));
            });
        }

        void Build_WhenBondUnderABridge_ShouldGroupItsPortsAndAlignTheBondAndTheBridgeOnThem()
        {
            var map = NetworkLayout.Build(_Network);
            var row = map.Boxes.ToDictionary(b => b.Name, b => b.Row);

            Assert.Multiple(() =>
            {
                Assert.That(row["eno1"], Is.EqualTo(0));
                Assert.That(row["eno2"], Is.EqualTo(1));
                Assert.That(row["bond0"], Is.EqualTo(0.5));
                Assert.That(row["vmbr0"], Is.EqualTo(0.5), "aligné sur le bond qui le porte");
                Assert.That(row["eno3"], Is.EqualTo(2));
                Assert.That(row["eno4"], Is.EqualTo(3), "carte libre en dernier");
            });
        }

        void Detail_ShouldGiveTheAddressTheVlansOrTheBondMode()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NetworkLayout.Detail(_Network[6]), Is.EqualTo("10.0.100.11/24"));
                Assert.That(NetworkLayout.Detail(new NodeInterfaceDto { Name = "vmbr1", Type = "bridge", VlanAware = true, BridgeVids = "10-200" }),
                    Is.EqualTo("VLAN 10-200"));
                Assert.That(NetworkLayout.Detail(_Network[4]), Is.EqualTo("802.3ad"));
                Assert.That(NetworkLayout.Detail(_Network[7]), Is.EqualTo("VLAN 20 · 10.0.120.11/24"));
                Assert.That(NetworkLayout.Detail(_Network[0]), Is.Null);
            });
        }

        void Build_ShouldPlaceEachInterfaceInItsColumnAndCountTheRows()
        {
            var map = NetworkLayout.Build(_Network);

            Assert.Multiple(() =>
            {
                Assert.That(map.Boxes.Where(b => b.Column == NetworkColumn.Ports).Select(b => b.Name), Is.EqualTo(new[] { "eno1", "eno2", "eno3", "eno4" }));
                Assert.That(map.Boxes.Where(b => b.Column == NetworkColumn.Bonds).Select(b => b.Name), Is.EqualTo(new[] { "bond0" }));
                Assert.That(map.Boxes.Where(b => b.Column == NetworkColumn.Bridges).Select(b => b.Name), Is.EqualTo(new[] { "vmbr0", "vmbr0.20", "vmbr1" }));
                Assert.That(map.Rows, Is.EqualTo(4));
            });
        }

        void Build_WhenVlanSitsOnABridge_ShouldPutItJustUnderItsBridgeAndPushTheNextOneDown()
        {
            var row = NetworkLayout.Build(_Network).Boxes.ToDictionary(b => b.Name, b => b.Row);

            Assert.Multiple(() =>
            {
                Assert.That(row["vmbr0.20"], Is.EqualTo(1.5));
                Assert.That(row["vmbr1"], Is.EqualTo(2.5), "une ligne au moins sous le VLAN");
            });
        }

        void Build_ShouldLinkPortsToBondsAndBridgesButNotABridgeToItsVlan()
        {
            var links = NetworkLayout.Build(_Network).Links.Select(l => $"{l.From}→{l.To}").Order(StringComparer.Ordinal).ToList();

            Assert.That(links, Is.EqualTo(new[] { "bond0→vmbr0", "eno1→bond0", "eno2→bond0", "eno3→vmbr1" }));
        }

        void Build_WhenNoInterface_ShouldBeEmpty()
        {
            var map = NetworkLayout.Build([]);

            Assert.That((map.Boxes.Count, map.Links.Count, map.Rows), Is.EqualTo((0, 0, 0d)));
        }
    }
}
