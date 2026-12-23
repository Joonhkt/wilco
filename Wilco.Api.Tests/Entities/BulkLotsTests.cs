using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Batches of a bulk migration larger than the bulk actions cap: order kept, last batch with the rest.</summary>
[TestFixture]
public sealed class BulkLotsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Split_WhenMoreThanTheLimit_ShouldCutInOrderedLotsOfTheLimit", Split_WhenMoreThanTheLimit_ShouldCutInOrderedLotsOfTheLimit),
            ("Split_WhenEmptyOrTheSizeIsZero_ShouldGiveNoLotOrLotsOfOne", Split_WhenEmptyOrTheSizeIsZero_ShouldGiveNoLotOrLotsOfOne),
            ("Split_WhenTheCountIsAroundTheLimit_ShouldGiveTheRightNumberOfLots (50, 1)", () => Split_WhenTheCountIsAroundTheLimit_ShouldGiveTheRightNumberOfLots(50, 1)),
            ("Split_WhenTheCountIsAroundTheLimit_ShouldGiveTheRightNumberOfLots (51, 2)", () => Split_WhenTheCountIsAroundTheLimit_ShouldGiveTheRightNumberOfLots(51, 2)),
            ("Split_WhenTheCountIsAroundTheLimit_ShouldGiveTheRightNumberOfLots (1, 1)", () => Split_WhenTheCountIsAroundTheLimit_ShouldGiveTheRightNumberOfLots(1, 1)));

        void Split_WhenMoreThanTheLimit_ShouldCutInOrderedLotsOfTheLimit()
        {
            var lots = BulkLots.Split(Enumerable.Range(1, 120).ToList(), 50);

            Assert.Multiple(() =>
            {
                Assert.That(lots.Select(l => l.Count), Is.EqualTo(new[] { 50, 50, 20 }));
                Assert.That(lots.SelectMany(l => l), Is.EqualTo(Enumerable.Range(1, 120)), "aucune VM perdue ni déplacée");
            });
        }

        void Split_WhenEmptyOrTheSizeIsZero_ShouldGiveNoLotOrLotsOfOne()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BulkLots.Split(Array.Empty<int>(), 50), Is.Empty);
                Assert.That(BulkLots.Split([1, 2], 0), Has.Count.EqualTo(2), "taille 0 ramenée à 1");
            });
        }

        void Split_WhenTheCountIsAroundTheLimit_ShouldGiveTheRightNumberOfLots(int count, int expected) =>
            Assert.That(BulkLots.Split(Enumerable.Range(1, count).ToList(), 50), Has.Count.EqualTo(expected));
    }
}
