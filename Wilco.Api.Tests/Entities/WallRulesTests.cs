using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Wall screens, pure core: name (address), validation of a wall, free name of a copy.</summary>
[TestFixture]
public sealed class WallRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NameError_WhenSlugReservedOrInvalid_ShouldRefuse", NameError_WhenSlugReservedOrInvalid_ShouldRefuse),
            ("Validate_WhenMainBlocksOrBlockOutsideGrid_ShouldAcceptThenRefuse", Validate_WhenMainBlocksOrBlockOutsideGrid_ShouldAcceptThenRefuse),
            ("CopyName_WhenCopiesExistOrNameIsLong_ShouldTakeFirstFreeWithinLimit", CopyName_WhenCopiesExistOrNameIsLong_ShouldTakeFirstFreeWithinLimit),
            ("SameVersion_WhenReadRoundedByTheDatabaseOrChanged_ShouldCompareToTheMicrosecond", SameVersion_WhenReadRoundedByTheDatabaseOrChanged_ShouldCompareToTheMicrosecond));

        void NameError_WhenSlugReservedOrInvalid_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(WallRules.NameError("salle-noc-2", isMain: false), Is.Null);
                Assert.That(WallRules.NameError("principal", isMain: true), Is.Null);
                Assert.That(WallRules.NameError("principal", isMain: false), Is.Not.Null);
                Assert.That(WallRules.NameError("Salle NOC", isMain: false), Is.Not.Null);
                Assert.That(WallRules.NameError("", isMain: false), Is.Not.Null);
                Assert.That(WallRules.NameError(new string('a', WallRules.MaxNameLength + 1), isMain: false), Is.Not.Null);
            });
        }

        void Validate_WhenMainBlocksOrBlockOutsideGrid_ShouldAcceptThenRefuse()
        {
            var main = new WallSaveRequest("autre-nom", "Principal", 30, false, WallRules.MainBlocks);
            var outside = main with { Name = "noc", Blocks = [new WallBlockDto(WallBlockKind.Ongoing, 12, 0, 6, 2, null, null, null, null)] };
            var thresholds = main with { Name = "noc", Blocks = [new WallBlockDto(WallBlockKind.Datacenters, 0, 0, 12, 4, null, 90, 80, null)] };
            var perMeasure = main with { Name = "noc", Blocks = [new WallBlockDto(WallBlockKind.Problems, 0, 0, 8, 4, null, null, null, null, CpuWarning: 90, CpuCritical: 80)] };
            Assert.Multiple(() =>
            {
                Assert.That(WallRules.Validate(main, isMain: true), Is.Null, "le principal garde son nom");
                Assert.That(WallRules.Validate(outside, isMain: false), Is.Not.Null);
                Assert.That(WallRules.Validate(thresholds, isMain: false), Is.Not.Null);
                Assert.That(WallRules.Validate(perMeasure, isMain: false), Is.Not.Null, "orange sous le rouge, aussi par mesure");
                Assert.That(WallRules.Validate(main with { Name = "noc", RefreshSeconds = 45 }, isMain: false), Is.Not.Null);
            });
        }

        void SameVersion_WhenReadRoundedByTheDatabaseOrChanged_ShouldCompareToTheMicrosecond()
        {
            var saved = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).AddTicks(1234567);
            Assert.Multiple(() =>
            {
                Assert.That(WallRules.SameVersion(saved, saved), Is.True);
                Assert.That(WallRules.SameVersion(saved, saved.AddTicks(-7)), Is.True, "la base garde la microseconde");
                Assert.That(WallRules.SameVersion(saved, saved.AddMilliseconds(1)), Is.False, "un autre enregistrement");
            });
        }

        void CopyName_WhenCopiesExistOrNameIsLong_ShouldTakeFirstFreeWithinLimit()
        {
            var longName = new string('a', 38);
            Assert.Multiple(() =>
            {
                Assert.That(WallRules.CopyName("noc", ["noc"]), Is.EqualTo("noc-copie"));
                Assert.That(WallRules.CopyName("noc", ["noc", "noc-copie", "noc-copie-2"]), Is.EqualTo("noc-copie-3"));
                Assert.That(WallRules.CopyName(longName, [longName]), Has.Length.LessThanOrEqualTo(WallRules.MaxNameLength).And.EndWith("-copie"));
                Assert.That(WallRules.NameError(WallRules.CopyName("principal", ["principal"]), isMain: false), Is.Null);
                Assert.That(WallRules.NameError(WallRules.LimitedCopyName(longName, "0a1b2c"), isMain: false), Is.Null, "copie d'un compte limité");
            });
        }
    }
}
