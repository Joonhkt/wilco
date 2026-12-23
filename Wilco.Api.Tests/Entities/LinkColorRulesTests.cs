using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Color of the diagram links: two links that cross do not share their color.</summary>
[TestFixture]
public sealed class LinkColorRulesTests
{
    private static LinkSegment Seg(string from, string to, double fromY, double toY, int fromColumn = 1, int toColumn = 2) =>
        new(from, to, fromColumn, toColumn, fromY, toY);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Assign_WhenNineLinksAllCrossWithEightColors_ShouldNeverThrowAndUseEveryColor", Assign_WhenNineLinksAllCrossWithEightColors_ShouldNeverThrowAndUseEveryColor),
            ("Assign_WhenPaletteHasOneColorOrNoLink_ShouldNotThrow", Assign_WhenPaletteHasOneColorOrNoLink_ShouldNotThrow),
            ("Assign_WhenGivenTheSameInputInAnotherOrder_ShouldGiveTheSameColors", Assign_WhenGivenTheSameInputInAnotherOrder_ShouldGiveTheSameColors),
            ("Assign_WhenSiblingColorIsTakenByACrossingLink_ShouldPickAnotherOne", Assign_WhenSiblingColorIsTakenByACrossingLink_ShouldPickAnotherOne),
            ("Assign_WhenTwoLinksCross_ShouldGiveDifferentColors", Assign_WhenTwoLinksCross_ShouldGiveDifferentColors),
            ("Assign_WhenLinksAreParallel_ShouldBeAllowedToShareAColor", Assign_WhenLinksAreParallel_ShouldBeAllowedToShareAColor),
            ("Assign_WhenLinksShareTheirStartBox_ShouldKeepOneColor", Assign_WhenLinksShareTheirStartBox_ShouldKeepOneColor),
            ("Cross_WhenOrderOfHeightsIsReversed_ShouldBeTrue", Cross_WhenOrderOfHeightsIsReversed_ShouldBeTrue),
            ("Cross_WhenLinksAreParallel_ShouldBeFalse", Cross_WhenLinksAreParallel_ShouldBeFalse),
            ("Cross_WhenLinksShareTheirStartBox_ShouldBeFalse", Cross_WhenLinksShareTheirStartBox_ShouldBeFalse),
            ("Cross_WhenColumnsOnlyTouch_ShouldBeFalse", Cross_WhenColumnsOnlyTouch_ShouldBeFalse),
            ("Cross_WhenLongLinkPassesBetweenTwoShortOnes_ShouldInterpolateHeights", Cross_WhenLongLinkPassesBetweenTwoShortOnes_ShouldInterpolateHeights));

        void Assign_WhenNineLinksAllCrossWithEightColors_ShouldNeverThrowAndUseEveryColor()
        {
            var links = Enumerable.Range(0, 9).Select(i => Seg($"s{i}", $"t{i}", i * 80, (8 - i) * 80)).ToList();
            var colors = LinkColorRules.Assign(links, 8);
            Assert.Multiple(() =>
            {
                Assert.That(colors, Has.Count.EqualTo(9));
                Assert.That(colors.Values, Is.All.InRange(0, 7));
                Assert.That(colors.Values.Distinct().Count(), Is.EqualTo(8));
            });
            // Only one pair shares a color: all the other crossings have two different colors.
            var same = 0;
            for (var i = 0; i < 9; i++)
            for (var j = i + 1; j < 9; j++)
            {
                if (LinkColorRules.Cross(links[i], links[j]) && colors[(links[i].From, links[i].To)] == colors[(links[j].From, links[j].To)])
                    same++;
            }

            Assert.That(same, Is.LessThanOrEqualTo(1));
        }

        void Assign_WhenPaletteHasOneColorOrNoLink_ShouldNotThrow()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LinkColorRules.Assign([], 8), Is.Empty);
                Assert.That(LinkColorRules.Assign([Seg("a", "x", 0, 100), Seg("b", "y", 100, 0)], 1).Values, Is.All.EqualTo(0));
            });
        }

        void Assign_WhenGivenTheSameInputInAnotherOrder_ShouldGiveTheSameColors()
        {
            var links = new[] { Seg("a", "x", 0, 100), Seg("b", "y", 100, 0), Seg("c", "z", 50, 50), Seg("d", "w", 20, 90) };
            var first = LinkColorRules.Assign(links);
            var second = LinkColorRules.Assign([.. links.Reverse()]);
            Assert.That(second, Is.EquivalentTo(first));
        }

        void Assign_WhenSiblingColorIsTakenByACrossingLink_ShouldPickAnotherOne()
        {
            // a→x and b→y (b higher at the start) cross; a→z, sibling of a→x, crosses b→y too: its color cannot be that of b→y.
            var colors = LinkColorRules.Assign([Seg("b", "y", 0, 100), Seg("a", "x", 50, 0), Seg("a", "z", 50, 20)]);
            Assert.That(colors[("a", "z")], Is.Not.EqualTo(colors[("b", "y")]));
        }

        void Assign_WhenTwoLinksCross_ShouldGiveDifferentColors()
        {
            var colors = LinkColorRules.Assign([Seg("a", "x", 0, 100), Seg("b", "y", 100, 0)]);
            Assert.That(colors[("a", "x")], Is.Not.EqualTo(colors[("b", "y")]));
        }

        void Assign_WhenLinksAreParallel_ShouldBeAllowedToShareAColor()
        {
            var colors = LinkColorRules.Assign([Seg("a", "x", 0, 0), Seg("b", "y", 100, 100)]);
            Assert.That(colors[("a", "x")], Is.EqualTo(colors[("b", "y")]));
        }

        void Assign_WhenLinksShareTheirStartBox_ShouldKeepOneColor()
        {
            var colors = LinkColorRules.Assign([Seg("a", "x", 50, 0), Seg("a", "y", 50, 100), Seg("a", "z", 50, 200)]);
            Assert.That(colors.Values.Distinct().Count(), Is.EqualTo(1));
        }

        void Cross_WhenOrderOfHeightsIsReversed_ShouldBeTrue() =>
            Assert.That(LinkColorRules.Cross(Seg("a", "x", 0, 100), Seg("b", "y", 50, 0)), Is.True);

        void Cross_WhenLinksAreParallel_ShouldBeFalse() =>
            Assert.That(LinkColorRules.Cross(Seg("a", "x", 0, 100), Seg("b", "y", 50, 150)), Is.False);

        void Cross_WhenLinksShareTheirStartBox_ShouldBeFalse() =>
            Assert.That(LinkColorRules.Cross(Seg("a", "x", 0, 100), Seg("a", "y", 0, 50)), Is.False);

        void Cross_WhenColumnsOnlyTouch_ShouldBeFalse() =>
            Assert.That(LinkColorRules.Cross(Seg("a", "x", 0, 100, 0, 1), Seg("b", "y", 50, 0, 1, 2)), Is.False);

        void Cross_WhenLongLinkPassesBetweenTwoShortOnes_ShouldInterpolateHeights() =>
            Assert.That(LinkColorRules.Cross(Seg("a", "x", 0, 200, 0, 2), Seg("b", "y", 150, 0, 1, 2)), Is.True);
    }
}
