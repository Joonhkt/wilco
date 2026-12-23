using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Report mail (U20 qualification): empty layout refused, unknown datacenter, circle labels and Health texts in the reader's language, keyboard moving.</summary>
[TestFixture]
public sealed class ReportMailQualificationTests
{
    private static ReportBlockDto Block(string id, ReportBlockKind kind = ReportBlockKind.Title) => new() { Id = id, Kind = kind };

    [Test]
    public void Refusal_WhenLayoutHasNoBlock_ShouldAskForAtLeastOne()
    {
        var refusal = ReportMailRender.Refusal(new ReportLayoutDto { Blocks = [] });

        Assert.That(refusal, Is.EqualTo(Messages.Rapport_Refus_Vide));
    }

    [Test]
    public void Refusal_WhenLayoutHasABlock_ShouldAccept() =>
        Assert.That(ReportMailRender.Refusal(new ReportLayoutDto { Blocks = [Block("a")] }), Is.Null);

    [Test]
    public void UnknownDatacenter_WhenBlockOrColumnNamesAnUnknownId_ShouldReturnIt()
    {
        var inColumn = new ReportBlockDto { Id = "l", Kind = ReportBlockKind.Capacity, Datacenters = ["dc1", "ghost"] };
        var layout = new ReportLayoutDto { Blocks = [new ReportBlockDto { Id = "a", Kind = ReportBlockKind.Hungry, Datacenters = ["dc1"] }, new ReportBlockDto { Id = "c", Kind = ReportBlockKind.TwoColumns, Left = inColumn }] };

        Assert.Multiple(() =>
        {
            Assert.That(ReportMailRender.UnknownDatacenter(layout, ["dc1"]), Is.EqualTo("ghost"));
            Assert.That(ReportMailRender.UnknownDatacenter(layout, ["dc1", "ghost"]), Is.Null);
            Assert.That(ReportMailRender.UnknownDatacenter(["dc1", "x"], ["dc1"]), Is.EqualTo("x"));
        });
    }

    [Test]
    public void RingLabel_WhenSavedFromTheFrenchDefaults_ShouldReadInEnglish()
    {
        var ring = new ReportRingDto { Keyword = ReportKeywordRules.EnLigne, Label = "Nœuds en ligne" };
        var custom = new ReportRingDto { Keyword = ReportKeywordRules.EnLigne, Label = "Mes nœuds" };

        Assert.Multiple(() =>
        {
            Assert.That(LanguageScope.Render(Languages.English, () => ReportMailRender.RingLabel(ring)), Is.EqualTo("Nodes online"));
            Assert.That(LanguageScope.Render(Languages.French, () => ReportMailRender.RingLabel(ring)), Is.EqualTo("Nœuds en ligne"));
            Assert.That(LanguageScope.Render(Languages.English, () => ReportMailRender.RingLabel(custom)), Is.EqualTo("Mes nœuds"), "libellé écrit à la main");
        });
    }

    [Test]
    public void RuleRecommendation_WhenReadInEnglish_ShouldUseTheEnglishHealthText()
    {
        var finding = HealthTexts.InEachLanguage(() => new HealthFindingDto
        {
            Severity = HealthSeverity.Warning, Category = "c", Check = "certificate", Title = string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Health_CertExpiring, "pve1", "01/01/2030")
        });
        var view = new ReportView
        {
            Now = DateTimeOffset.UtcNow,
            Data = new ReportDataDto { Findings = [new ReportFindingData(HealthSeverity.Warning, finding.Title, null, null, "certificate", null, finding)] }
        };

        var english = LanguageScope.Render(Languages.English, () => ReportMailRules.RuleRecommendation(view).Text);

        Assert.That(english, Does.Contain("Certificate of pve1"));
    }

    [Test]
    public void LocalError_WhenTextsInBothLanguages_ShouldFollowTheReader()
    {
        var guest = new GuestServicesDto { Error = "Échec", ErrorTexts = new Dictionary<string, string> { ["fr"] = "Échec", ["en"] = "Failure" } };

        Assert.Multiple(() =>
        {
            Assert.That(LanguageScope.Render(Languages.English, () => guest.LocalError()), Is.EqualTo("Failure"));
            Assert.That(LanguageScope.Render(Languages.French, () => guest.LocalError()), Is.EqualTo("Échec"));
            Assert.That(new GuestServicesDto().LocalError(), Is.Null);
        });
    }

    [Test]
    public void Move_ShouldSwapWithTheNeighbourAndStopAtTheEnds()
    {
        var blocks = new List<ReportBlockDto> { Block("a"), Block("b"), Block("c") };

        Assert.Multiple(() =>
        {
            Assert.That(ReportMailPageRules.Move(blocks, 0, 1), Is.EqualTo(1));
            Assert.That(blocks.Select(b => b.Id), Is.EqualTo(new[] { "b", "a", "c" }));
            Assert.That(ReportMailPageRules.Move(blocks, 0, -1), Is.Null);
            Assert.That(ReportMailPageRules.Move(blocks, 2, 1), Is.Null);
            Assert.That(ReportMailPageRules.Move(blocks, 2, -1), Is.EqualTo(1));
            Assert.That(blocks.Select(b => b.Id), Is.EqualTo(new[] { "b", "c", "a" }));
        });
    }
}
