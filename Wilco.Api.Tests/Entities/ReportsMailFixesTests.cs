using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Report mail: refusal of null lists, language and numbers of the culture, theme font, keywords (place not found, renaming).</summary>
[TestFixture]
public sealed class ReportsMailFixesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 19, 6, 0, 0, TimeSpan.Zero);
    private const double Gib = 1024d * 1024 * 1024;

    private static ReportView View() => new()
    {
        Now = _Now,
        Data = new ReportDataDto
        {
            Datacenters = [new ReportPlaceDto("dc1", "Paris", false)],
            Findings = [new ReportFindingData(HealthSeverity.Critical, "titre", "Paris", null, null, null)]
        }
    };

    [Test]
    public void Refusal_WhenBlockDatacentersIsNull_ShouldRefuseInsteadOfThrowing()
    {
        var layout = new ReportLayoutDto { Blocks = [new ReportBlockDto { Id = "a", Kind = ReportBlockKind.Hungry, Datacenters = null! }] };

        Assert.That(ReportMailRender.Refusal(layout), Is.Not.Null);
    }

    [Test]
    public void Refusal_WhenColumnDatacentersIsNull_ShouldRefuse()
    {
        var left = new ReportBlockDto { Id = "l", Kind = ReportBlockKind.Hungry, Datacenters = null! };
        var layout = new ReportLayoutDto { Blocks = [new ReportBlockDto { Id = "a", Kind = ReportBlockKind.TwoColumns, Left = left }] };

        Assert.That(ReportMailRender.Refusal(layout), Is.Not.Null);
    }

    [Test]
    public void Refusal_WhenKeywordElementNull_ShouldRefuse()
    {
        var layout = new ReportLayoutDto { Keywords = [null!] };

        Assert.That(ReportMailRender.Refusal(layout), Is.Not.Null);
    }

    [Test]
    public void ValidKeywords_WhenElementOrListNull_ShouldNotThrow()
    {
        var good = new ReportKeywordDto { Name = "ok", Measure = ReportMeasure.Alerts };
        var bad = new ReportKeywordDto { Name = "BAD NAME", Measure = ReportMeasure.Alerts };

        Assert.Multiple(() =>
        {
            Assert.That(ReportKeywordRules.ValidKeywords(null), Is.Empty);
            Assert.That(ReportKeywordRules.ValidKeywords([null, good, bad]), Is.EqualTo(new[] { good }));
        });
    }

    [Test]
    public void Html_WhenEnglish_ShouldDeclareEnglish()
    {
        using var _ = new CultureScope("en-GB");
        var html = ReportMailRender.Render(View(), ReportMailRender.DefaultLayout, false, null, null).Html;

        Assert.That(html, Does.Contain("<html lang=\"en\">"));
    }

    [Test]
    public void Html_WhenFrench_ShouldDeclareFrench()
    {
        using var _ = new CultureScope("fr-FR");
        var html = ReportMailRender.Render(View(), ReportMailRender.DefaultLayout, false, null, null).Html;

        Assert.That(html, Does.Contain("<html lang=\"fr\">"));
    }

    [Test]
    public void Gb_WhenEnglishCulture_ShouldDropUselessDecimal()
    {
        using var en = new CultureScope("en-GB");
        Assert.That(ReportMailRender.Short(4 * Gib), Is.EqualTo("4"));
        Assert.That(ReportMailRender.Short(1.5 * Gib), Is.EqualTo("1.5"));
        Assert.That(ReportMailRender.Short(120 * Gib), Is.EqualTo("120"));
    }

    [Test]
    public void Gb_WhenFrenchCulture_ShouldDropUselessDecimal()
    {
        using var fr = new CultureScope("fr-FR");
        Assert.That(ReportMailRender.Short(4 * Gib), Is.EqualTo("4"));
        Assert.That(ReportMailRender.Short(1.5 * Gib), Is.EqualTo("1,5"));
    }

    [Test]
    public void Style_WhenFontStackHasDoubleQuotes_ShouldKeepAttributeValid()
    {
        var themed = BuiltInThemes.Base with { Light = new Dictionary<string, string>(BuiltInThemes.Base.Light) { ["font-sans"] = "\"Inter\", Arial, sans-serif" } };

        var palette = MailPalette.From(themed, "acme", "v1");

        Assert.That(palette.Font, Does.Not.Contain("\""), "la police est écrite dans style=\"…\" : un guillemet double fermerait l'attribut");
        Assert.That(palette.Font, Does.Contain("Inter"));
    }

    [Test]
    public void Evaluate_WhenAlertsPlaceFilteredOut_ShouldBeDash()
    {
        var keyword = new ReportKeywordDto { Name = "alertes_dc", Measure = ReportMeasure.Alerts, Where = "dc9" };

        Assert.Multiple(() =>
        {
            Assert.That(ReportKeywordRules.Created(View(), keyword).Text, Is.EqualTo("—"), "lieu introuvable : pas toutes les alertes sous son nom");
            Assert.That(ReportKeywordRules.Created(View(), keyword with { Where = null }).Number, Is.EqualTo(1));
            Assert.That(ReportKeywordRules.Created(View(), keyword with { Where = "dc1" }).Number, Is.EqualTo(1));
        });
    }

    [Test]
    public void RenameKeyword_WhenSpacesOrTitle_ShouldFollow()
    {
        var blocks = new[]
        {
            new ReportBlockDto { Id = "a", Kind = ReportBlockKind.Text, Text = "{{ ancien }} puis {{ancien}} et {{  ancien  }}", Title = "Titre {{ ancien }}" }
        };

        var renamed = ReportMailPageRules.RenameKeyword(blocks, "ancien", "nouveau").Single();

        Assert.Multiple(() =>
        {
            Assert.That(renamed.Text, Is.EqualTo("{{nouveau}} puis {{nouveau}} et {{nouveau}}"));
            Assert.That(renamed.Title, Is.EqualTo("Titre {{nouveau}}"));
        });
    }

    [Test]
    public void PaletteHint_WhenEnglish_ShouldTranslateLink()
    {
        using var _ = new CultureScope("en-GB");

        Assert.That(ReportMailPageRules.PaletteHint(ReportBlockKind.Button), Is.EqualTo("link"));
    }

    [Test]
    public void PeriodLabel_WhenEnglish_ShouldUseEnglishWords()
    {
        using var _ = new CultureScope("en-GB");

        Assert.That(new[] { ReportPeriod.Day, ReportPeriod.Week, ReportPeriod.Month }.Select(ReportMailPageRules.PeriodLabel), Is.EqualTo(new[] { "day", "week", "month" }));
    }

    [Test]
    public void EveryDay_WhenEnglish_ShouldTranslateTheDay()
    {
        using var en = new CultureScope("en-GB");
        Assert.That(ReportMailPageRules.EveryDay("Lundi"), Is.EqualTo("Every Monday"));
        using var fr = new CultureScope("fr-FR");
        Assert.That(ReportMailPageRules.EveryDay("Lundi"), Is.EqualTo("Chaque lundi"));
    }

    [TestCase("a\0b")]
    [TestCase("a\u202Eb")]
    [TestCase("a\u200Bb")]
    public void Refusal_WhenTitleUrlOrRingLabelHasHiddenCharacter_ShouldRefuse(string value)
    {
        var title = new ReportLayoutDto { Blocks = [new ReportBlockDto { Id = "a", Kind = ReportBlockKind.Title, Title = value }] };
        var url = new ReportLayoutDto { Blocks = [new ReportBlockDto { Id = "a", Kind = ReportBlockKind.Button, Url = "/x" + value }] };
        var ring = new ReportLayoutDto { Blocks = [new ReportBlockDto { Id = "a", Kind = ReportBlockKind.Rings, Rings = [new ReportRingDto { Keyword = "en_ligne", Label = value }] }] };

        Assert.That(new[] { title, url, ring }.Select(ReportMailRender.Refusal), Has.All.EqualTo(Messages.Rapport_Refus_CaracteresCaches));
    }

    [Test]
    public void Refusal_WhenFreeTextHasNewlinesAndTabs_ShouldAccept()
    {
        var layout = new ReportLayoutDto { Blocks = [new ReportBlockDto { Id = "a", Kind = ReportBlockKind.Text, Text = "ligne 1\r\n\tligne 2" }] };

        Assert.That(ReportMailRender.Refusal(layout), Is.Null);
    }

    [Test]
    public void Refusal_WhenFreeTextHasNul_ShouldRefuse()
    {
        var layout = new ReportLayoutDto { Blocks = [new ReportBlockDto { Id = "a", Kind = ReportBlockKind.Text, Text = "a\0b" }] };

        Assert.That(ReportMailRender.Refusal(layout), Is.EqualTo(Messages.Rapport_Refus_CaracteresCaches));
    }

    [Test]
    public void Refusal_WhenKeywordPlaceHasHiddenCharacter_ShouldRefuse()
    {
        var keyword = new ReportKeywordDto { Name = "mon_mot", Where = "Pa\u202Eris" };

        Assert.That(ReportKeywordRules.Refusal(keyword, []), Is.EqualTo(Messages.Rapport_Refus_CaracteresCaches));
    }
}
