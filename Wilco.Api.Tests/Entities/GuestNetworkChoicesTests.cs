using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class GuestNetworkChoicesTests
{
    private static readonly NodeInterfaceDto[] _Interfaces =
    [
        new() { Name = "vmbr1", Type = "bridge" },
        new() { Name = "vmbr0", Type = "bridge", VlanAware = true, Comments = "LAN", Cidr = "172.21.3.11/24" },
        new() { Name = "bond0", Type = "bond" },
        new() { Name = "eno1", Type = "eth" },
        new() { Name = "vmbr0.20", Type = "vlan" },
        new() { Name = "ovs0", Type = "OVSBridge" }
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_WhenSdnAndBridgesExist_ShouldListVnetsThenBridgesByName", Build_WhenSdnAndBridgesExist_ShouldListVnetsThenBridgesByName),
            ("""TakesVlan_WhenNetworkChosen_ShouldAskForAVlanOnlyOnABridge ("vmbr0", true)""", () => TakesVlan_WhenNetworkChosen_ShouldAskForAVlanOnlyOnABridge("vmbr0", true)),
            ("""TakesVlan_WhenNetworkChosen_ShouldAskForAVlanOnlyOnABridge ("vnet120", false)""", () => TakesVlan_WhenNetworkChosen_ShouldAskForAVlanOnlyOnABridge("vnet120", false)),
            ("""TakesVlan_WhenNetworkChosen_ShouldAskForAVlanOnlyOnABridge ("inconnu", true)""", () => TakesVlan_WhenNetworkChosen_ShouldAskForAVlanOnlyOnABridge("inconnu", true)),
            ("Build_WhenNoSdn_ShouldListBridgesOnly", Build_WhenNoSdn_ShouldListBridgesOnly));

        void Build_WhenSdnAndBridgesExist_ShouldListVnetsThenBridgesByName()
        {
            var choices = GuestNetworkChoices.Build(
                [new NetworkVnet("vnet121", "client-acme-dmz", 121, "zone1"), new NetworkVnet("vnet120", " client-acme ", 120, "zone1")],
                [new NetworkVnetSubnet("vnet120", "172.21.120.0/24", "172.21.120.1"), new NetworkVnetSubnet("vnet121", "172.21.121.0/24", null)],
                _Interfaces);

            Assert.That(choices.Select(c => (c.Name, c.Kind)), Is.EqualTo(new[]
            {
                ("vnet120", NetworkChoiceKind.Vnet), ("vnet121", NetworkChoiceKind.Vnet), ("ovs0", NetworkChoiceKind.Bridge),
                ("vmbr0", NetworkChoiceKind.Bridge), ("vmbr1", NetworkChoiceKind.Bridge)
            }));
            Assert.That(choices[0].Alias, Is.EqualTo("client-acme"));
            Assert.That(choices[0].Tag, Is.EqualTo(120));
            Assert.That(choices[0].Subnets, Is.EqualTo(new[] { "172.21.120.0/24" }));
            var vmbr0 = choices.Single(c => c.Name == "vmbr0");
            Assert.That((vmbr0.VlanAware, vmbr0.Comment, vmbr0.Subnets.Single()), Is.EqualTo((true, "LAN", "172.21.3.11/24")));
        }

        void TakesVlan_WhenNetworkChosen_ShouldAskForAVlanOnlyOnABridge(string network, bool expected)
        {
            var choices = GuestNetworkChoices.Build([new NetworkVnet("vnet120", null, 120, null)], [], _Interfaces);

            Assert.That(GuestNetworkChoices.TakesVlan(choices, network), Is.EqualTo(expected));
        }

        void Build_WhenNoSdn_ShouldListBridgesOnly() =>
            Assert.That(GuestNetworkChoices.Build([], [], _Interfaces).Select(c => c.Name), Is.EqualTo(new[] { "ovs0", "vmbr0", "vmbr1" }));
    }
}
