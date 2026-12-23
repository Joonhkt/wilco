using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Also on" of New VNet: same VLAN in another datacenter, greyed out with its reason, one proposed subnet each.</summary>
[TestFixture]
public sealed class SdnAlsoOnRulesTests
{
    private static readonly SdnNewVnetRequest _Vnet40 = new() { Zone = "vlans", Vnet = "vnet40", Tag = 40, Cidr = "10.0.140.0/24", Gateway = "10.0.140.1", DhcpStart = "10.0.140.10" };

    private static SdnNodeDto Node(string name) => new() { Name = name, Online = true, Bridges = ["vmbr0"] };

    private static SdnPageDto Page(string name, IReadOnlyList<SdnVnetDto>? vnets = null, IReadOnlyList<SdnSubnetDto>? subnets = null, bool allocateMissing = false,
        IReadOnlyList<SdnZoneDto>? zones = null) => new()
    {
        Datacenter = new DatacenterRef(name.ToLowerInvariant(), name, DatacenterProtection.Test),
        Zones = zones ?? [new SdnZoneDto { Name = "vlans", Type = "vlan", Bridge = "vmbr0" }],
        Vnets = vnets ?? [new SdnVnetDto { Name = "vnet20", Zone = "vlans", Tag = 20 }],
        Subnets = subnets ?? [new SdnSubnetDto { Vnet = "vnet20", Cidr = "172.22.20.0/24" }],
        Nodes = [Node("pve-1"), Node("pve-2")],
        AllocateMissing = allocateMissing
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Refusal_WhenTheVlanIsTakenOrTheRightOrZoneIsMissing_ShouldSayWhy", Refusal_WhenTheVlanIsTakenOrTheRightOrZoneIsMissing_ShouldSayWhy),
            ("For_ShouldKeepTheVnetAndUseItsOwnSubnetWithoutDhcp", For_ShouldKeepTheVnetAndUseItsOwnSubnetWithoutDhcp),
            ("SubnetRefusal_WhenItOverlapsInThatDatacenter_ShouldNameTheDatacenter", SubnetRefusal_WhenItOverlapsInThatDatacenter_ShouldNameTheDatacenter),
            ("Refusal_WhenTheOtherDatacenterCanTakeTheSameVlan_ShouldBeNull", Refusal_WhenTheOtherDatacenterCanTakeTheSameVlan_ShouldBeNull),
            ("Proposed_ShouldFollowTheNeighboursOfThatDatacenter", Proposed_ShouldFollowTheNeighboursOfThatDatacenter));

        void Refusal_WhenTheVlanIsTakenOrTheRightOrZoneIsMissing_ShouldSayWhy()
        {
            var taken = Page("Metz", vnets: [new SdnVnetDto { Name = "clients", Zone = "vlans", Tag = 40 }]);
            var noZone = Page("Berlin", zones: [new SdnZoneDto { Name = "autre", Type = "vlan", Bridge = "vmbr0" }]);

            Assert.Multiple(() =>
            {
                Assert.That(SdnAlsoOnRules.Refusal(taken, _Vnet40), Does.Contain("40"));
                Assert.That(SdnAlsoOnRules.Refusal(Page("Lyon", allocateMissing: true), _Vnet40), Is.EqualTo(Messages.Sdn_AlsoOn_NoAllocate));
                Assert.That(SdnAlsoOnRules.Refusal(noZone, _Vnet40), Is.Not.Null, "pas de zone vlans");
                Assert.That(SdnAlsoOnRules.Refusal(Page("Lyon") with { Error = "injoignable" }, _Vnet40), Is.EqualTo("injoignable"));
            });
        }

        void For_ShouldKeepTheVnetAndUseItsOwnSubnetWithoutDhcp()
        {
            var lyon = SdnAlsoOnRules.For(_Vnet40, " 172.22.40.0/24 ", "172.22.40.1");

            Assert.Multiple(() =>
            {
                Assert.That((lyon.Zone, lyon.Vnet, lyon.Tag), Is.EqualTo(("vlans", "vnet40", (int?)40)));
                Assert.That((lyon.Cidr, lyon.Gateway, lyon.DhcpStart), Is.EqualTo(("172.22.40.0/24", "172.22.40.1", (string?)null)));
            });
        }

        void SubnetRefusal_WhenItOverlapsInThatDatacenter_ShouldNameTheDatacenter()
        {
            var refusal = SdnAlsoOnRules.SubnetRefusal(Page("Lyon"), SdnAlsoOnRules.For(_Vnet40, "172.22.20.0/24", "172.22.20.1"));

            Assert.That(refusal, Does.StartWith("Lyon"));
        }

        void Refusal_WhenTheOtherDatacenterCanTakeTheSameVlan_ShouldBeNull() =>
            Assert.That(SdnAlsoOnRules.Refusal(Page("Lyon"), _Vnet40), Is.Null);

        void Proposed_ShouldFollowTheNeighboursOfThatDatacenter() =>
            Assert.That(SdnAlsoOnRules.Proposed(Page("Lyon"), 40), Is.EqualTo(("172.22.40.0/24", "172.22.40.1")));
    }
}
