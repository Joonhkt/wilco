using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Inventory search by MAC address.</summary>
[TestFixture]
public sealed class InventoryMacSearchTests
{
    private static readonly GuestMac[] Macs = [new("net0", "BC:24:11:AA:BB:01"), new("net1", "BC:24:11:CC:DD:02")];

    private static readonly (string text, bool expected)[] IsMacQuery_WhenTextIsGiven_ShouldAcceptOnlySeparatedGroupsOrTwelveDigitsCases =
    [
        ("bc:24:11:aa:bb:01", true),
        ("BC-24-11-AA", true),
        ("bc:24", true),
        ("bc24:11", false),
        ("bc24", false),
        ("docker", false),
        ("bc2411aabb01", true),
        ("", false),
        ("198.51.100.12", false),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("IsMacQuery_WhenTextIsGiven_ShouldAcceptOnlySeparatedGroupsOrTwelveDigits", IsMacQuery_WhenTextIsGiven_ShouldAcceptOnlySeparatedGroupsOrTwelveDigits),
            ("Build_WhenSearchingAMac_ShouldShowTheMacAndItsCardEvenIfStopped", Build_WhenSearchingAMac_ShouldShowTheMacAndItsCardEvenIfStopped),
            ("Match_WhenPrefixWithDashes_ShouldFindTheCardWhoseMacStartsWithIt", Match_WhenPrefixWithDashes_ShouldFindTheCardWhoseMacStartsWithIt),
            ("Match_WhenNoCardStartsWithIt_ShouldReturnNull", Match_WhenNoCardStartsWithIt_ShouldReturnNull),
            ("Match_WhenTheTextIsNotAMac_ShouldReturnNull", Match_WhenTheTextIsNotAMac_ShouldReturnNull),
            ("MarkLength_WhenPrefixSearched_ShouldCoverTheMatchedStartOfTheDisplayedMac", MarkLength_WhenPrefixSearched_ShouldCoverTheMatchedStartOfTheDisplayedMac));

        void IsMacQuery_WhenTextIsGiven_ShouldAcceptOnlySeparatedGroupsOrTwelveDigits()
        {
            var fautes = new List<string>();
            foreach (var (text, expected) in IsMacQuery_WhenTextIsGiven_ShouldAcceptOnlySeparatedGroupsOrTwelveDigitsCases)
            {
                try { Check(text, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({text}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string text, bool expected)
            {
                Assert.That(InventoryMacSearch.IsMacQuery(text), Is.EqualTo(expected));
            }
        }

        void Build_WhenSearchingAMac_ShouldShowTheMacAndItsCardEvenIfStopped()
        {
            var cell = InventoryIpCells.Build("bc:24:11:cc", 101, false, [], Macs);
            Assert.Multiple(() =>
            {
                Assert.That(cell.Kind, Is.EqualTo(InventoryIpKind.Mac));
                Assert.That(cell.Text, Is.EqualTo("BC:24:11:CC:DD:02"));
                Assert.That(cell.Card, Is.EqualTo("net1"));
                Assert.That(cell.Parts, Is.EqualTo(("", "BC:24:11:CC", ":DD:02")));
            });
        }

        void Match_WhenPrefixWithDashes_ShouldFindTheCardWhoseMacStartsWithIt()
        {
            var hit = InventoryMacSearch.Match("bc-24-11-cc", Macs);
            Assert.That(hit, Is.EqualTo(new GuestMac("net1", "BC:24:11:CC:DD:02")));
        }

        void Match_WhenNoCardStartsWithIt_ShouldReturnNull() =>
            Assert.That(InventoryMacSearch.Match("aa:bb", Macs), Is.Null);

        void Match_WhenTheTextIsNotAMac_ShouldReturnNull() =>
            Assert.That(InventoryMacSearch.Match("docker", Macs), Is.Null);

        void MarkLength_WhenPrefixSearched_ShouldCoverTheMatchedStartOfTheDisplayedMac() =>
            Assert.That(InventoryMacSearch.MarkLength("bc-24-11", "BC:24:11:AA:BB:01"), Is.EqualTo(8));
    }
}
