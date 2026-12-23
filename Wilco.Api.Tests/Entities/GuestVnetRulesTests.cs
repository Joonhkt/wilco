using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>VNet filter of the inventory: SDN VNets of each VM, from a reading of the Network report.</summary>
[TestFixture]
public sealed class GuestVnetRulesTests
{
    private static NetworkGuestFacts Guest(int vmId, params string?[] bridges) => new()
    {
        DatacenterId = "dc", VmId = vmId, Nics = [.. bridges.Select((b, i) => new GuestNetwork { Key = $"net{i}", Bridge = b })]
    };

    private static NetworkDatacenterFacts Facts(params NetworkGuestFacts[] guests) => new()
    {
        Id = "dc", Name = "DC", Vnets = [new NetworkVnet("vnet20", null, 20, "zone"), new NetworkVnet("vnet30", null, 30, "zone")], Guests = guests
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Of_ShouldKeepOnlyTheSdnVnetsOfEachGuestSortedWithoutDuplicates", Of_ShouldKeepOnlyTheSdnVnetsOfEachGuestSortedWithoutDuplicates),
            ("CountPerVnet_WhenVmsShareVnets_ShouldCountEachVmOncePerVnet", CountPerVnet_WhenVmsShareVnets_ShouldCountEachVmOncePerVnet),
            ("Of_WhenAGuestHasNoCardOnAVnet_ShouldLeaveItOut", Of_WhenAGuestHasNoCardOnAVnet_ShouldLeaveItOut));

        void Of_ShouldKeepOnlyTheSdnVnetsOfEachGuestSortedWithoutDuplicates()
        {
            var vnets = GuestVnetRules.Of(Facts(Guest(101, "vnet30", "vmbr0", "vnet20", "vnet30")));

            Assert.That(vnets, Has.Count.EqualTo(1));
            Assert.Multiple(() =>
            {
                Assert.That(vnets[0].VmId, Is.EqualTo(101));
                Assert.That(vnets[0].Vnets, Is.EqualTo(new[] { "vnet20", "vnet30" }), "vmbr0 n'est pas un VNet ; vnet30 une seule fois");
            });
        }

        void CountPerVnet_WhenVmsShareVnets_ShouldCountEachVmOncePerVnet()
        {
            var counts = GuestVnetRules.CountPerVnet([new(101, ["vnet20", "vnet30"]), new(102, ["vnet30"]), new(103, ["vnet30", "vnet30"])]);
            Assert.Multiple(() =>
            {
                Assert.That(counts["vnet20"], Is.EqualTo(1));
                Assert.That(counts["vnet30"], Is.EqualTo(3));
                Assert.That(counts.ContainsKey("vnet99"), Is.False);
            });
        }

        void Of_WhenAGuestHasNoCardOnAVnet_ShouldLeaveItOut() =>
            Assert.That(GuestVnetRules.Of(Facts(Guest(101, "vmbr0"), Guest(102), Guest(103, [null]))), Is.Empty);
    }
}
