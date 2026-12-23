using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ReportMailPageRulesTests
{
    private static ReportBlockDto Block(string id, ReportBlockKind kind = ReportBlockKind.Text, string? text = null) =>
        new() { Id = id, Kind = kind, Text = text };

    private static List<string> Ids(IEnumerable<ReportBlockDto> blocks) => [.. blocks.Select(b => b.Id)];

    [Test]
    public void NewBlock_WhenRingsOrText_ShouldCarryTheirStartingContent()
    {
        var rings = ReportMailPageRules.NewBlock(ReportBlockKind.Rings, "r1");
        var text = ReportMailPageRules.NewBlock(ReportBlockKind.Text, "t1");
        var html = ReportMailPageRules.NewBlock(ReportBlockKind.Html, "h1");
        var button = ReportMailPageRules.NewBlock(ReportBlockKind.Button, "b1");

        Assert.Multiple(() =>
        {
            Assert.That(rings.Rings, Is.Not.Empty);
            Assert.That(text.Text, Does.Contain("{{points_a_voir}}"));
            Assert.That(html.Text, Does.Contain("{{recommandation}}"));
            Assert.That(button.Text, Is.Null);
            Assert.That(button.Rings, Is.Empty);
            Assert.That(ReportMailPageRules.NewId(), Has.Length.EqualTo(8));
        });
    }

    [Test]
    public void LabelAndDescribe_WhenTitleThresholdOrButton_ShouldFollowTheBlock()
    {
        var threshold = Block("a", ReportBlockKind.AboveThreshold) with { Threshold = 90 };
        var button = Block("b", ReportBlockKind.Button);

        Assert.Multiple(() =>
        {
            Assert.That(ReportMailPageRules.Label(threshold), Is.EqualTo("Au-dessus de 90 %"));
            Assert.That(ReportMailPageRules.Label(threshold with { Title = "Chauds" }), Is.EqualTo("Chauds"));
            Assert.That(ReportMailPageRules.DefaultTitle(threshold), Is.EqualTo("Au-dessus de 90 %"));
            Assert.That(ReportMailPageRules.Describe(button, false), Does.StartWith("pas de bouton ni de lien"));
            Assert.That(ReportMailPageRules.Describe(button, true), Does.StartWith("vers l'accueil"));
            Assert.That(ReportMailPageRules.Describe(button with { Url = "https://x.example.com" }, null), Is.EqualTo("vers https://x.example.com"));
            Assert.That(ReportMailPageRules.Describe(threshold, null), Does.Contain("90 %"));
        });
    }

    [Test]
    public void Cut_WhenEmptyShortOrLong_ShouldGiveVideTheTextOrTheStartAndSuite()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReportMailPageRules.Cut(" "), Is.EqualTo("vide"));
            Assert.That(ReportMailPageRules.Cut("court"), Is.EqualTo("court"));
            Assert.That(ReportMailPageRules.Cut(new string('x', 91)), Is.EqualTo(new string('x', 90) + " (suite)"));
            Assert.That(ReportMailPageRules.Cut(new string('x', 90)), Has.Length.EqualTo(90));
        });
    }

    [Test]
    public void RingCss_WhenNoValueOrHigherIsBetter_ShouldGiveNeutralGoodOrBad()
    {
        var values = new[]
        {
            new ReportKeywordValueDto { Name = "a", Description = "", Text = "", Fraction = 0.5, HigherIsBetter = true },
            new ReportKeywordValueDto { Name = "b", Description = "", Text = "", Fraction = 0.5 },
            new ReportKeywordValueDto { Name = "c", Description = "", Text = "", Fraction = null }
        };

        Assert.Multiple(() =>
        {
            Assert.That(ReportMailPageRules.RingCss(values, "a"), Is.EqualTo("g"));
            Assert.That(ReportMailPageRules.RingCss(values, "b"), Is.EqualTo("b"));
            Assert.That(ReportMailPageRules.RingCss(values, "c"), Is.EqualTo("n"));
            Assert.That(ReportMailPageRules.RingCss(values, "absent"), Is.EqualTo("n"));
        });
    }

    [Test]
    public void KeywordNamesAndValues_WhenAKeywordWasJustCreated_ShouldListItOnceWithAPlaceholderValue()
    {
        var keywords = new[] { new ReportKeywordDto { Name = "mon_mot", Measure = ReportMeasure.Ram, Calc = ReportCalc.Peak } };
        var names = ReportMailPageRules.KeywordNames([.. keywords, .. keywords]).ToList();
        var shown = ReportMailPageRules.ShownValues([new ReportKeywordValueDto { Name = "x", Description = "d", Text = "t" }], keywords).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(names.Count(n => n == "mon_mot"), Is.EqualTo(1));
            Assert.That(names, Has.Count.GreaterThan(1), "les mots-clés fournis d'abord");
            Assert.That(shown.Select(v => v.Name), Is.EqualTo(new[] { "x", "mon_mot" }));
            Assert.That(shown[1].Text, Is.EqualTo("—"));
        });
    }

    [Test]
    public void NextKeywordName_WhenSomeNumbersAreTaken_ShouldTakeTheFirstFreeOne()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReportMailPageRules.NextKeywordName([]), Is.EqualTo("mot_cle_1"));
            Assert.That(ReportMailPageRules.NextKeywordName(["mot_cle_1", "mot_cle_3"]), Is.EqualTo("mot_cle_2"));
        });
    }

    [Test]
    public void SplitIdsAndToggled_WhenIdsAreChosen_ShouldAddOrRemoveOne()
    {
        var chosen = ReportMailPageRules.SplitIds("a, b,,c");

        Assert.Multiple(() =>
        {
            Assert.That(chosen, Is.EqualTo(new[] { "a", "b", "c" }));
            Assert.That(ReportMailPageRules.SplitIds(""), Is.Empty);
            Assert.That(ReportMailPageRules.Toggled(chosen, "b"), Is.EqualTo(new[] { "a", "c" }));
            Assert.That(ReportMailPageRules.Toggled(chosen, "d"), Is.EqualTo(new[] { "a", "b", "c", "d" }));
        });
    }

    [Test]
    public void DatacentersText_WhenNoneOrSomeChosen_ShouldSayTousOrTheNames()
    {
        ReportPlaceDto[] places = [new("a", "Paris", false), new("b", "Lyon", false), new("c", "PBS", true)];

        Assert.Multiple(() =>
        {
            Assert.That(ReportMailPageRules.DatacentersText([], places), Is.EqualTo("Tous"));
            Assert.That(ReportMailPageRules.DatacentersText(["b", "a"], places), Is.EqualTo("Paris, Lyon"));
        });
    }

    [Test]
    public void DropAt_WhenAPaletteKindIsDropped_ShouldInsertItAndSelectIt()
    {
        var blocks = new List<ReportBlockDto> { Block("a"), Block("b") };

        var selected = ReportMailPageRules.DropAt(blocks, ReportBlockKind.Button, null, 1);

        Assert.Multiple(() =>
        {
            Assert.That(selected, Is.EqualTo(1));
            Assert.That(blocks, Has.Count.EqualTo(3));
            Assert.That(blocks[1].Kind, Is.EqualTo(ReportBlockKind.Button));
        });
    }

    [Test]
    [TestCase(0, 2, 1, "b,a,c")]
    [TestCase(2, 0, 0, "c,a,b")]
    [TestCase(0, 3, 2, "b,c,a")]
    public void DropAt_WhenABlockIsMoved_ShouldLandWhereItWasDropped(int from, int position, int expected, string order)
    {
        var blocks = new List<ReportBlockDto> { Block("a"), Block("b"), Block("c") };

        var selected = ReportMailPageRules.DropAt(blocks, null, from, position);

        Assert.Multiple(() =>
        {
            Assert.That(selected, Is.EqualTo(expected));
            Assert.That(Ids(blocks), Is.EqualTo(order.Split(',')));
        });
    }

    [Test]
    public void DropAt_WhenDroppedOnItsOwnPlaceOrNothingIsDragged_ShouldChangeNothing()
    {
        var blocks = new List<ReportBlockDto> { Block("a"), Block("b") };

        Assert.Multiple(() =>
        {
            Assert.That(ReportMailPageRules.DropAt(blocks, null, 0, 0), Is.Null);
            Assert.That(ReportMailPageRules.DropAt(blocks, null, 0, 1), Is.Null);
            Assert.That(ReportMailPageRules.DropAt(blocks, null, null, 1), Is.Null);
            Assert.That(Ids(blocks), Is.EqualTo(new[] { "a", "b" }));
        });
    }

    [Test]
    public void DropInto_WhenTheColumnIsFree_ShouldPutTheBlockThereAndTakeItOutOfTheList()
    {
        var blocks = new List<ReportBlockDto> { Block("x"), Block("cols", ReportBlockKind.TwoColumns) };

        var container = ReportMailPageRules.DropInto(blocks, null, 0, 1, true);

        Assert.Multiple(() =>
        {
            Assert.That(container, Is.EqualTo(0), "le conteneur monte d'un rang");
            Assert.That(blocks, Has.Count.EqualTo(1));
            Assert.That(blocks[0].Left!.Id, Is.EqualTo("x"));
        });
    }

    [Test]
    public void DropInto_WhenAPaletteKindIsDropped_ShouldCreateItInTheColumn()
    {
        var blocks = new List<ReportBlockDto> { Block("cols", ReportBlockKind.TwoColumns) };

        var container = ReportMailPageRules.DropInto(blocks, ReportBlockKind.Backups, null, 0, false);

        Assert.Multiple(() =>
        {
            Assert.That(container, Is.EqualTo(0));
            Assert.That(blocks[0].Right!.Kind, Is.EqualTo(ReportBlockKind.Backups));
            Assert.That(blocks[0].Left, Is.Null);
        });
    }

    [Test]
    public void DropInto_WhenTheColumnIsTakenOrTwoColumnsAreNested_ShouldDoNothing()
    {
        var blocks = new List<ReportBlockDto> { Block("cols", ReportBlockKind.TwoColumns) with { Left = Block("in") }, Block("more", ReportBlockKind.TwoColumns) };

        Assert.Multiple(() =>
        {
            Assert.That(ReportMailPageRules.DropInto(blocks, ReportBlockKind.Text, null, 0, true), Is.Null, "colonne occupée");
            Assert.That(ReportMailPageRules.DropInto(blocks, ReportBlockKind.TwoColumns, null, 0, false), Is.Null, "pas de colonnes dans une colonne");
            Assert.That(ReportMailPageRules.DropInto(blocks, null, 1, 0, false), Is.Null, "pas de colonnes dans une colonne (déplacement)");
            Assert.That(ReportMailPageRules.DropInto(blocks, null, 0, 0, false), Is.Null, "pas sur soi-même");
            Assert.That(blocks, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public void RemoveAndDuplicate_WhenSideOrIndexGiven_ShouldActOnTheRightBlock()
    {
        var blocks = new List<ReportBlockDto> { Block("a"), Block("cols", ReportBlockKind.TwoColumns) with { Left = Block("l"), Right = Block("r") } };

        ReportMailPageRules.Remove(blocks, 1, true);
        Assert.That(blocks[1].Left, Is.Null);
        Assert.That(blocks[1].Right, Is.Not.Null);

        var copy = ReportMailPageRules.Duplicate(blocks, 0);
        Assert.Multiple(() =>
        {
            Assert.That(copy, Is.EqualTo(1));
            Assert.That(blocks, Has.Count.EqualTo(3));
            Assert.That(blocks[1].Id, Is.Not.EqualTo("a"));
            Assert.That(ReportMailPageRules.Duplicate(blocks, 9), Is.Null);
        });

        ReportMailPageRules.Remove(blocks, 0, null);
        ReportMailPageRules.Remove(blocks, 9, null);
        Assert.That(blocks, Has.Count.EqualTo(2));
    }

    [Test]
    public void Update_WhenTheSelectionIsABlockOrAColumn_ShouldChangeOnlyThatOne()
    {
        var blocks = new List<ReportBlockDto> { Block("a"), Block("cols", ReportBlockKind.TwoColumns) with { Left = Block("l") } };

        ReportMailPageRules.Update(blocks, 0, null, b => b with { Title = "T" });
        ReportMailPageRules.Update(blocks, 1, true, b => b with { Title = "G" });
        ReportMailPageRules.Update(blocks, 1, false, b => b with { Title = "vide : colonne absente" });
        ReportMailPageRules.Update(blocks, 5, null, b => b with { Title = "hors liste" });

        Assert.Multiple(() =>
        {
            Assert.That(blocks[0].Title, Is.EqualTo("T"));
            Assert.That(blocks[1].Left!.Title, Is.EqualTo("G"));
            Assert.That(blocks[1].Right, Is.Null);
            Assert.That(blocks[1].Title, Is.Null.Or.Empty);
        });
    }

    [Test]
    public void RenameKeyword_WhenUsedInRingsAndTextsOfColumns_ShouldFollowEverywhere()
    {
        var ring = new ReportRingDto { Keyword = "vieux", Label = "L" };
        var blocks = new List<ReportBlockDto>
        {
            Block("a", text: "Voir {{vieux}} et {{autre}}") with { Rings = [ring] },
            Block("cols", ReportBlockKind.TwoColumns) with { Left = Block("l", text: "{{vieux}}"), Right = Block("r") with { Rings = [ring] } }
        };

        var renamed = ReportMailPageRules.RenameKeyword(blocks, "vieux", "neuf");

        Assert.Multiple(() =>
        {
            Assert.That(renamed[0].Text, Is.EqualTo("Voir {{neuf}} et {{autre}}"));
            Assert.That(renamed[0].Rings[0].Keyword, Is.EqualTo("neuf"));
            Assert.That(renamed[1].Left!.Text, Is.EqualTo("{{neuf}}"));
            Assert.That(renamed[1].Right!.Rings[0].Keyword, Is.EqualTo("neuf"));
            Assert.That(blocks[0].Rings[0].Keyword, Is.EqualTo("vieux"), "l'original n'est pas touché");
        });
    }
}
