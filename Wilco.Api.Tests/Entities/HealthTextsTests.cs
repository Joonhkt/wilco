using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Health items written in the background in each language, rendered in the viewer's.</summary>
[TestFixture]
public sealed class HealthTextsTests
{
    private static readonly DatacenterRef _Dc = new("dc", "Paris", DatacenterProtection.Production);

    private static HealthFindingDto Locked() => new()
    {
        Severity = HealthSeverity.Warning,
        Category = Messages.Sante_Category_Vm,
        Title = string.Format(CultureInfo.CurrentCulture, Messages.Health_Locked, "test-migration", 107, "backup"),
        Detail = Messages.Health_DuplicateNameDetail,
        Items = [new HealthItemDto { Label = "pve-node-02", Link = "/n", Note = Messages.Sante_NodeStatsNote }],
        Check = HealthCheckIds.VmLocked,
        Subject = "107"
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("InEachLanguage_WhenCephCodeIsKnown_ShouldFollowTheLanguage", InEachLanguage_WhenCephCodeIsKnown_ShouldFollowTheLanguage),
            ("InLanguage_WhenEnglish_ShouldTakeEveryTextAndDropTheOthers", InLanguage_WhenEnglish_ShouldTakeEveryTextAndDropTheOthers),
            ("InLanguage_WhenSectionHasSkippedLines_ShouldGiveThemInTheLanguage", InLanguage_WhenSectionHasSkippedLines_ShouldGiveThemInTheLanguage),
            ("InEachLanguage_WhenServerRunsInAnyLanguage_ShouldWriteFrenchWithEnglishBeside (Languages.French)", () => InEachLanguage_WhenServerRunsInAnyLanguage_ShouldWriteFrenchWithEnglishBeside(Languages.French)),
            ("InEachLanguage_WhenServerRunsInAnyLanguage_ShouldWriteFrenchWithEnglishBeside (Languages.English)", () => InEachLanguage_WhenServerRunsInAnyLanguage_ShouldWriteFrenchWithEnglishBeside(Languages.English)),
            ("InLanguage_WhenSavedBeforeTranslations_ShouldKeepItsText", InLanguage_WhenSavedBeforeTranslations_ShouldKeepItsText),
            ("InEachLanguage_WhenAPointIsMissingInALanguage_ShouldKeepItsFrench", InEachLanguage_WhenAPointIsMissingInALanguage_ShouldKeepItsFrench));

        void InEachLanguage_WhenCephCodeIsKnown_ShouldFollowTheLanguage()
        {
            var ceph = new CephOverviewDto
            {
                Datacenter = _Dc,
                Installed = true,
                Health = "HEALTH_WARN",
                Osds = new CephOsdCountsDto { Total = 3, Up = 3, In = 3 },
                Checks =
                [
                    new CephCheckDto { Code = "PG_DEGRADED", Message = "Degraded data redundancy: 12 pgs degraded", Severity = "HEALTH_WARN" },
                    new CephCheckDto { Code = "SLOW_OPS", Message = "3 slow ops", Severity = "HEALTH_WARN" },
                    new CephCheckDto { Code = "NEW_CODE", Message = "Something new happened", Severity = "HEALTH_WARN" }
                ]
            };

            var findings = HealthTexts.InEachLanguage(() => HealthService.CephFindings(ceph, "/ceph"));
            var english = findings.Select(f => HealthTexts.InLanguage(f, Languages.English).Title).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(findings.Select(f => f.Title), Is.EqualTo(new[] { "Redondance réduite, reconstruction en cours", "Opérations lentes (3)", "Something new happened" }));
                Assert.That(english, Is.EqualTo(new[] { "Reduced redundancy, recovery running", "Slow operations (3)", "Something new happened" }));
            });
        }

        void InLanguage_WhenEnglish_ShouldTakeEveryTextAndDropTheOthers()
        {
            var finding = HealthTexts.InEachLanguage(Locked);
            var english = HealthTexts.InLanguage(finding, Languages.English);
            var french = HealthTexts.InLanguage(finding, Languages.French);

            Assert.Multiple(() =>
            {
                Assert.That(english.Title, Is.EqualTo("test-migration (107) locked: backup"));
                Assert.That(english.Category, Is.EqualTo(LanguageScope.Render(Languages.English, () => Messages.Sante_Category_Vm)));
                Assert.That(english.Detail, Is.EqualTo(LanguageScope.Render(Languages.English, () => Messages.Health_DuplicateNameDetail)));
                Assert.That(english.Items[0].Note, Is.EqualTo(LanguageScope.Render(Languages.English, () => Messages.Sante_NodeStatsNote)));
                Assert.That(english.Items[0].Link, Is.EqualTo("/n"));
                Assert.That(english.Texts, Is.Null);
                Assert.That(french.Title, Is.EqualTo("test-migration (107) verrouillée : backup"));
                Assert.That(french.Texts, Is.Null);
            });
        }

        void InLanguage_WhenSectionHasSkippedLines_ShouldGiveThemInTheLanguage()
        {
            var (french, others) = HealthTexts.Lines([LocalText.Format(() => Messages.Sante_Skipped_Tasks, "Paris", "403")]);
            var section = new HealthSectionDto { Id = "dc", Name = "Paris", Skipped = french, SkippedTexts = others, Findings = [HealthTexts.InEachLanguage(Locked)] };

            var english = HealthTexts.InLanguage(section, Languages.English);

            Assert.Multiple(() =>
            {
                Assert.That(english.Skipped, Is.EqualTo(new[] { LanguageScope.Render(Languages.English, () => string.Format(CultureInfo.CurrentCulture, Messages.Sante_Skipped_Tasks, "Paris", "403")) }));
                Assert.That(english.Skipped, Is.Not.EqualTo(french));
                Assert.That(english.SkippedTexts, Is.Null);
                Assert.That(english.Findings[0].Title, Is.EqualTo("test-migration (107) locked: backup"));
                Assert.That(HealthTexts.InLanguage(section, Languages.French).Skipped, Is.EqualTo(french));
            });
        }

        void InEachLanguage_WhenServerRunsInAnyLanguage_ShouldWriteFrenchWithEnglishBeside(string server)
        {
            var finding = LanguageScope.Render(server, () => HealthTexts.InEachLanguage(Locked));

            Assert.Multiple(() =>
            {
                Assert.That(finding.Title, Is.EqualTo("test-migration (107) verrouillée : backup"));
                Assert.That(finding.Texts![Languages.English].Title, Is.EqualTo("test-migration (107) locked: backup"));
                Assert.That(finding.Texts.ContainsKey(Languages.French), Is.False);
            });
        }

        void InLanguage_WhenSavedBeforeTranslations_ShouldKeepItsText()
        {
            var old = LanguageScope.Render(Languages.French, Locked);

            Assert.That(HealthTexts.InLanguage(old, Languages.English).Title, Is.EqualTo(old.Title));
        }

        void InEachLanguage_WhenAPointIsMissingInALanguage_ShouldKeepItsFrench()
        {
            var findings = HealthTexts.InEachLanguage(() => Text.IsEnglish ? [] : [Locked()]);

            Assert.That(HealthTexts.InLanguage(findings[0], Languages.English).Title, Is.EqualTo("test-migration (107) verrouillée : backup"));
        }
    }
}
