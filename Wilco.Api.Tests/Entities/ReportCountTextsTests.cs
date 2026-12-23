using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Report counts with the right agreement: "1 VM lue", "2 VM lues".</summary>
[TestFixture]
public sealed class ReportCountTextsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Texts_WhenOneVm_ShouldBeSingularInFrench", Texts_WhenOneVm_ShouldBeSingularInFrench),
            ("Texts_WhenOneVm_ShouldBeSingularInEnglishToo", Texts_WhenOneVm_ShouldBeSingularInEnglishToo),
            ("InstalledSearchRulesFollowed_WhenTheAddressChangesWithoutTyping_ShouldFollowItButNotItsOwnSearch",
                InstalledSearchRulesFollowed_WhenTheAddressChangesWithoutTyping_ShouldFollowItButNotItsOwnSearch));

        // Installed "does not work": a "?q=sudo" link or Back on the open page kept the old search.
        void InstalledSearchRulesFollowed_WhenTheAddressChangesWithoutTyping_ShouldFollowItButNotItsOwnSearch()
        {
            const string Own = "https://wilco.test/reports/installed?q=open";
            Assert.Multiple(() =>
            {
                Assert.That(InstalledSearchRules.Followed("https://wilco.test/reports/installed?q=sudo&dc=labo", Own), Is.EqualTo(("sudo", "labo")));
                Assert.That(InstalledSearchRules.Followed("https://wilco.test/reports/installed", Own), Is.EqualTo(("", "")), "Retour à la page vide");
                Assert.That(InstalledSearchRules.Followed(Own, Own), Is.Null, "sa propre adresse : la frappe continue");
                Assert.That(InstalledSearchRules.Followed("https://wilco.test/reports/vulnerabilities?q=sudo", Own), Is.Null, "autre rapport");
            });
        }

        void Texts_WhenOneVm_ShouldBeSingularInFrench()
        {
            using var scope = Culture("fr-FR");
            Assert.Multiple(() =>
            {
                Assert.That(ReportCountTexts.ReadOf(1, 3), Is.EqualTo("1 VM lue sur 3"));
                Assert.That(ReportCountTexts.ReadOf(2, 3), Is.EqualTo("2 VM lues sur 3"));
                Assert.That(ReportCountTexts.ServicesOn(1, 1, 1), Is.EqualTo("service sur 1 VM · lue"));
                Assert.That(ReportCountTexts.ServicesOn(5, 2, 4), Is.EqualTo("services sur 2 VM lues sur 4"));
                Assert.That(ReportCountTexts.AtRiskOn(1, 1), Is.EqualTo("logiciel à risque sur 1 VM lue"));
                Assert.That(ReportCountTexts.ProtectedOf(1, 1), Is.EqualTo("1 sur 1 VM protégée"));
                Assert.That(ReportCountTexts.AllSaved(1, 24), Is.EqualTo("sauvegardée depuis moins de 24 h"));
                Assert.That(ReportCountTexts.ReadCover(1, 1), Is.EqualTo("VM lue · 1 non lue"));
                Assert.That(ReportCountTexts.NothingFound(1), Does.StartWith("1 VM lue :"));
                Assert.That(ReportCountTexts.NotFound("nginx", 1), Is.EqualTo("nginx : pas sur la VM lue."));
            });
        }

        void Texts_WhenOneVm_ShouldBeSingularInEnglishToo()
        {
            using var scope = Culture("en-US");
            Assert.Multiple(() =>
            {
                Assert.That(ReportCountTexts.ReadOf(1, 3), Is.EqualTo("1 VM read out of 3"));
                Assert.That(ReportCountTexts.ServicesOn(4, 1, 2), Is.EqualTo("services on 1 VM read out of 2"));
                Assert.That(ReportCountTexts.AtRiskOn(3, 1), Is.EqualTo("software at risk on 1 VM read"));
                Assert.That(ReportCountTexts.ProtectedOf(0, 1), Is.EqualTo("0 of 1 VM protected"));
                Assert.That(ReportCountTexts.ReadOf(2, 3), Is.EqualTo("2 VMs read out of 3"));
            });
        }
    }

    private static CultureScope Culture(string name) => new(name);
}
