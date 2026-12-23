using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Theme folder: fingerprint of a .zip and choice to import, replace, leave or refuse each file.</summary>
[TestFixture]
public sealed class ThemeFolderRulesTests
{
    private static ThemeFolderEntry Entry(string file, string fingerprint, string? name = "Acme", string? error = null) =>
        new(file, fingerprint, name is null ? null : ThemeTokens.Slug(name), name, error);

    private static readonly IReadOnlyDictionary<string, string> NoTheme = new Dictionary<string, string>();

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Fingerprint_WhenSameBytes_ShouldBeStableAndSixteenCharactersLong", Fingerprint_WhenSameBytes_ShouldBeStableAndSixteenCharactersLong),
            ("Plan_WhenTwoFilesGiveTheSameThemeWithDifferentContent_ShouldKeepTheFirstByNameAndRefuseTheOther", Plan_WhenTwoFilesGiveTheSameThemeWithDifferentContent_ShouldKeepTheFirstByNameAndRefuseTheOther),
            ("Plan_WhenZipRefusedByTheChecks_ShouldRefuseWithItsReason", Plan_WhenZipRefusedByTheChecks_ShouldRefuseWithItsReason),
            ("Plan_WhenSameFingerprintAsTheImportedTheme_ShouldKeepWithoutReimporting", Plan_WhenSameFingerprintAsTheImportedTheme_ShouldKeepWithoutReimporting),
            ("Plan_WhenNewVersionOfTheImportedTheme_ShouldReplace", Plan_WhenNewVersionOfTheImportedTheme_ShouldReplace),
            ("Plan_WhenTwoFilesAreTheSameCopy_ShouldImportOnceAndIgnoreTheDuplicate", Plan_WhenTwoFilesAreTheSameCopy_ShouldImportOnceAndIgnoreTheDuplicate),
            ("""IsCandidate_WhenFileName_ShouldKeepOnlyVisibleZipsOfTheFolder ("acme.zip", true)""", () => IsCandidate_WhenFileName_ShouldKeepOnlyVisibleZipsOfTheFolder("acme.zip", true)),
            ("""IsCandidate_WhenFileName_ShouldKeepOnlyVisibleZipsOfTheFolder ("ACME.ZIP", true)""", () => IsCandidate_WhenFileName_ShouldKeepOnlyVisibleZipsOfTheFolder("ACME.ZIP", true)),
            ("""IsCandidate_WhenFileName_ShouldKeepOnlyVisibleZipsOfTheFolder ("acme.zip.part", false)""", () => IsCandidate_WhenFileName_ShouldKeepOnlyVisibleZipsOfTheFolder("acme.zip.part", false)),
            ("""IsCandidate_WhenFileName_ShouldKeepOnlyVisibleZipsOfTheFolder (".acme.zip", false)""", () => IsCandidate_WhenFileName_ShouldKeepOnlyVisibleZipsOfTheFolder(".acme.zip", false)),
            ("""IsCandidate_WhenFileName_ShouldKeepOnlyVisibleZipsOfTheFolder ("notes.txt", false)""", () => IsCandidate_WhenFileName_ShouldKeepOnlyVisibleZipsOfTheFolder("notes.txt", false)),
            ("""IsCandidate_WhenFileName_ShouldKeepOnlyVisibleZipsOfTheFolder ("sub/acme.zip", false)""", () => IsCandidate_WhenFileName_ShouldKeepOnlyVisibleZipsOfTheFolder("sub/acme.zip", false)),
            ("""IsCandidate_WhenFileName_ShouldKeepOnlyVisibleZipsOfTheFolder ("", false)""", () => IsCandidate_WhenFileName_ShouldKeepOnlyVisibleZipsOfTheFolder("", false)),
            ("Plan_WhenThemeUnknown_ShouldAdd", Plan_WhenThemeUnknown_ShouldAdd),
            ("Plan_WhenNamedLikeTheBaseTheme_ShouldRefuse", Plan_WhenNamedLikeTheBaseTheme_ShouldRefuse));

        void Fingerprint_WhenSameBytes_ShouldBeStableAndSixteenCharactersLong()
        {
            var a = ThemeFolderRules.Fingerprint([1, 2, 3]);

            Assert.Multiple(() =>
            {
                Assert.That(a, Has.Length.EqualTo(16));
                Assert.That(ThemeFolderRules.Fingerprint([1, 2, 3]), Is.EqualTo(a));
                Assert.That(ThemeFolderRules.Fingerprint([1, 2, 4]), Is.Not.EqualTo(a));
            });
        }

        void Plan_WhenTwoFilesGiveTheSameThemeWithDifferentContent_ShouldKeepTheFirstByNameAndRefuseTheOther()
        {
            var steps = ThemeFolderRules.Plan([Entry("b.zip", "222"), Entry("a.zip", "111")], NoTheme);

            Assert.Multiple(() =>
            {
                Assert.That(steps.Select(s => (s.Entry.FileName, s.Action)),
                    Is.EqualTo(new[] { ("a.zip", ThemeFolderAction.Add), ("b.zip", ThemeFolderAction.Refuse) }));
                Assert.That(steps[1].Reason, Does.Contain("a.zip"));
            });
        }

        void Plan_WhenZipRefusedByTheChecks_ShouldRefuseWithItsReason()
        {
            var step = ThemeFolderRules.Plan([Entry("bad.zip", "ccc", name: null, error: "Le .zip contient un fichier refusé : evil.js.")], NoTheme).Single();

            Assert.Multiple(() =>
            {
                Assert.That(step.Action, Is.EqualTo(ThemeFolderAction.Refuse));
                Assert.That(step.Reason, Does.Contain("evil.js"));
            });
        }

        void Plan_WhenSameFingerprintAsTheImportedTheme_ShouldKeepWithoutReimporting() =>
            Assert.That(ThemeFolderRules.Plan([Entry("acme.zip", "aaa")], new Dictionary<string, string> { ["acme"] = "aaa" }).Single().Action,
                Is.EqualTo(ThemeFolderAction.Keep));

        void Plan_WhenNewVersionOfTheImportedTheme_ShouldReplace() =>
            Assert.That(ThemeFolderRules.Plan([Entry("acme.zip", "bbb")], new Dictionary<string, string> { ["acme"] = "aaa" }).Single().Action,
                Is.EqualTo(ThemeFolderAction.Replace));

        void Plan_WhenTwoFilesAreTheSameCopy_ShouldImportOnceAndIgnoreTheDuplicate() =>
            Assert.That(ThemeFolderRules.Plan([Entry("a.zip", "111"), Entry("a (copie).zip", "111")], NoTheme).Select(s => s.Action),
                Is.EquivalentTo(new[] { ThemeFolderAction.Add, ThemeFolderAction.Keep }));

        void IsCandidate_WhenFileName_ShouldKeepOnlyVisibleZipsOfTheFolder(string name, bool expected) =>
            Assert.That(ThemeFolderRules.IsCandidate(name), Is.EqualTo(expected));

        void Plan_WhenThemeUnknown_ShouldAdd() =>
            Assert.That(ThemeFolderRules.Plan([Entry("acme.zip", "aaa")], NoTheme).Single().Action, Is.EqualTo(ThemeFolderAction.Add));

        void Plan_WhenNamedLikeTheBaseTheme_ShouldRefuse() =>
            Assert.That(ThemeFolderRules.Plan([Entry("wilco.zip", "ddd", "wilco")], NoTheme).Single().Action, Is.EqualTo(ThemeFolderAction.Refuse));
    }
}
