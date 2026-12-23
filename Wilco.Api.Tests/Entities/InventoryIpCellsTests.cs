using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>IP cell of the inventory (InventoryIpCells): public or agent IP, nothing for a stopped VM, address or number found by the search and its highlighted part.</summary>
[TestFixture]
public sealed class InventoryIpCellsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_WhenTheVmHasAPublicAddress_ShouldShowItWithThePubBadgeAndTheOthersBehindPlusOne", Build_WhenTheVmHasAPublicAddress_ShouldShowItWithThePubBadgeAndTheOthersBehindPlusOne),
            ("Build_WhenSearchingTheStartOfAnAddress_ShouldShowTheFoundOneWithItsStartHighlighted", Build_WhenSearchingTheStartOfAnAddress_ShouldShowTheFoundOneWithItsStartHighlighted),
            ("Build_WhenSearchingANumberTheVmIdContains_ShouldShowTheIdWithTheFoundPartHighlighted", Build_WhenSearchingANumberTheVmIdContains_ShouldShowTheIdWithTheFoundPartHighlighted),
            ("Build_WhenSearchingANameOrANumberTheIdLacks_ShouldShowTheUsualAddress", Build_WhenSearchingANameOrANumberTheIdLacks_ShouldShowTheUsualAddress),
            ("Build_WhenOnlyPrivateAddresses_ShouldShowTheAgentOne", Build_WhenOnlyPrivateAddresses_ShouldShowTheAgentOne),
            ("Build_WhenTheVmIsStopped_ShouldShowNothing", Build_WhenTheVmIsStopped_ShouldShowNothing),
            ("Build_WhenSearchingANetwork_ShouldHighlightTheWholeAddress", Build_WhenSearchingANetwork_ShouldHighlightTheWholeAddress));

        void Build_WhenTheVmHasAPublicAddress_ShouldShowItWithThePubBadgeAndTheOthersBehindPlusOne()
        {
            var cell = InventoryIpCells.Build("", 213010, true, ["172.21.3.10/24", "203.0.113.10", "fe80::1"]);
            Assert.Multiple(() =>
            {
                Assert.That(cell.Kind, Is.EqualTo(InventoryIpKind.Ip));
                Assert.That(cell.Text, Is.EqualTo("203.0.113.10"));
                Assert.That(cell.IsPublic, Is.True);
                Assert.That(cell.Others, Is.EqualTo(new[] { "172.21.3.10", "fe80::1" }));
            });
        }

        void Build_WhenSearchingTheStartOfAnAddress_ShouldShowTheFoundOneWithItsStartHighlighted()
        {
            var cell = InventoryIpCells.Build("172.21.3.", 213010, true, ["203.0.113.10", "172.21.3.10"]);
            Assert.Multiple(() =>
            {
                Assert.That(cell.Text, Is.EqualTo("172.21.3.10"), "même si ce n'est pas l'adresse montrée d'habitude");
                Assert.That(cell.Parts, Is.EqualTo(("", "172.21.3.", "10")));
                Assert.That(cell.Others, Is.EqualTo(new[] { "203.0.113.10" }));
            });
        }

        void Build_WhenSearchingANumberTheVmIdContains_ShouldShowTheIdWithTheFoundPartHighlighted()
        {
            var cell = InventoryIpCells.Build("2130", 213002, true, ["172.21.3.2"]);
            Assert.Multiple(() =>
            {
                Assert.That(cell.Kind, Is.EqualTo(InventoryIpKind.VmId));
                Assert.That(cell.Parts, Is.EqualTo(("", "2130", "02")));
            });
        }

        void Build_WhenSearchingANameOrANumberTheIdLacks_ShouldShowTheUsualAddress()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryIpCells.Build("wazuh", 213002, true, ["172.21.3.2"]).Text, Is.EqualTo("172.21.3.2"));
                Assert.That(InventoryIpCells.Build("999", 213002, true, ["172.21.3.2"]).Kind, Is.EqualTo(InventoryIpKind.Ip));
            });
        }

        void Build_WhenOnlyPrivateAddresses_ShouldShowTheAgentOne() =>
            Assert.That(InventoryIpCells.Build(null, 213002, true, ["172.21.3.2", "172.21.90.2"]),
                Has.Property(nameof(InventoryIpCell.Text)).EqualTo("172.21.3.2").And.Property(nameof(InventoryIpCell.IsPublic)).False);

        void Build_WhenTheVmIsStopped_ShouldShowNothing() =>
            Assert.That(InventoryIpCells.Build("", 213002, false, ["172.21.3.2"]).Kind, Is.EqualTo(InventoryIpKind.None));

        void Build_WhenSearchingANetwork_ShouldHighlightTheWholeAddress() =>
            Assert.That(InventoryIpCells.Build("172.21.3.0/24", 1, false, ["172.21.3.42"]).Parts, Is.EqualTo(("", "172.21.3.42", "")));
    }
}
