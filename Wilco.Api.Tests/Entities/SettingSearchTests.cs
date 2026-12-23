using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class SettingSearchTests
{
    private static SettingDto Setting(string key, string label, string description = "", SettingType type = SettingType.Integer, string value = "10",
        string defaultValue = "10", double? min = 0, double? max = 50, SettingSource source = SettingSource.Default) => new()
    {
        Key = key, Group = "Santé", Label = label, Description = description, Type = type, Default = defaultValue, Min = min, Max = max,
        Value = value, Source = source
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SettingGroups_WhenLinkedOrRead_ShouldUseAShortSlugAndStillReadTheTitle", SettingGroups_WhenLinkedOrRead_ShouldUseAShortSlugAndStillReadTheTitle),
            ("Matches_WhenEveryWordIsSomewhere_ShouldMatch", Matches_WhenEveryWordIsSomewhere_ShouldMatch),
            ("Position_WhenABoundIsMissingOrValueUnreadable_ShouldGiveNothing", Position_WhenABoundIsMissingOrValueUnreadable_ShouldGiveNothing),
            ("Highlight_WhenWordsAppear_ShouldMarkThemWithTheOriginalCaseAndAccents", Highlight_WhenWordsAppear_ShouldMarkThemWithTheOriginalCaseAndAccents),
            ("Filter_WhenSearching_ShouldPutLabelMatchesFirstAndKeepTheCatalogOrder", Filter_WhenSearching_ShouldPutLabelMatchesFirstAndKeepTheCatalogOrder),
            ("Filter_WhenOnlyChanged_ShouldKeepSettingsSavedWithAnotherValueOnly", Filter_WhenOnlyChanged_ShouldKeepSettingsSavedWithAnotherValueOnly),
            ("Highlight_WhenWordSpansALigature_ShouldMarkTheLigatureInTheOriginalText", Highlight_WhenWordSpansALigature_ShouldMarkTheLigatureInTheOriginalText),
            ("Highlight_WhenWordsOverlap_ShouldMergeTheMarks", Highlight_WhenWordsOverlap_ShouldMergeTheMarks),
            ("""Step_WhenDecimal_ShouldMoveByItsLastDigit ("2.5", 1, "2.6")""", () => Step_WhenDecimal_ShouldMoveByItsLastDigit("2.5", 1, "2.6")),
            ("""Step_WhenDecimal_ShouldMoveByItsLastDigit ("2,5", -1, "2.4")""", () => Step_WhenDecimal_ShouldMoveByItsLastDigit("2,5", -1, "2.4")),
            ("""Step_WhenDecimal_ShouldMoveByItsLastDigit ("2", 1, "2.1")""", () => Step_WhenDecimal_ShouldMoveByItsLastDigit("2", 1, "2.1")),
            ("""Step_WhenDecimal_ShouldMoveByItsLastDigit ("0.05", 1, "0.06")""", () => Step_WhenDecimal_ShouldMoveByItsLastDigit("0.05", 1, "0.06")),
            ("""Step_WhenDecimal_ShouldMoveByItsLastDigit ("0.125", 1, "0.13")""", () => Step_WhenDecimal_ShouldMoveByItsLastDigit("0.125", 1, "0.13")),
            ("""Step_WhenDecimal_ShouldMoveByItsLastDigit ("0.125", -1, "0.12")""", () => Step_WhenDecimal_ShouldMoveByItsLastDigit("0.125", -1, "0.12")),
            ("""Step_WhenDecimal_ShouldMoveByItsLastDigit ("0.3", 1, "0.4")""", () => Step_WhenDecimal_ShouldMoveByItsLastDigit("0.3", 1, "0.4")),
            ("Words_WhenQueryHasAccentsCaseAndSpaces_ShouldFoldAndSplit", Words_WhenQueryHasAccentsCaseAndSpaces_ShouldFoldAndSplit),
            ("Matches_WhenWordsAreWrittenWithoutAccents_ShouldFindTheAccentedLabel", Matches_WhenWordsAreWrittenWithoutAccents_ShouldFindTheAccentedLabel),
            ("""Matches_WhenLigatureIsWrittenOutOrNot_ShouldMatchBoth ("noeud")""", () => Matches_WhenLigatureIsWrittenOutOrNot_ShouldMatchBoth("noeud")),
            ("""Matches_WhenLigatureIsWrittenOutOrNot_ShouldMatchBoth ("NŒUD")""", () => Matches_WhenLigatureIsWrittenOutOrNot_ShouldMatchBoth("NŒUD")),
            ("Matches_WhenQueryUsesATypographicApostrophe_ShouldMatchTheStraightOne", Matches_WhenQueryUsesATypographicApostrophe_ShouldMatchTheStraightOne),
            ("Highlight_WhenNoWord_ShouldGiveTheWholeTextUnmarked", Highlight_WhenNoWord_ShouldGiveTheWholeTextUnmarked),
            ("Highlight_WhenTextIsEmpty_ShouldGiveNothing", Highlight_WhenTextIsEmpty_ShouldGiveNothing),
            ("""Step_WhenInteger_ShouldMoveByOneWithinBounds ("15", 1, "16")""", () => Step_WhenInteger_ShouldMoveByOneWithinBounds("15", 1, "16")),
            ("""Step_WhenInteger_ShouldMoveByOneWithinBounds ("15", -1, "14")""", () => Step_WhenInteger_ShouldMoveByOneWithinBounds("15", -1, "14")),
            ("""Step_WhenInteger_ShouldMoveByOneWithinBounds ("50", 1, "50")""", () => Step_WhenInteger_ShouldMoveByOneWithinBounds("50", 1, "50")),
            ("""Step_WhenInteger_ShouldMoveByOneWithinBounds ("0", -1, "0")""", () => Step_WhenInteger_ShouldMoveByOneWithinBounds("0", -1, "0")),
            ("""Step_WhenInteger_ShouldMoveByOneWithinBounds ("abc", 1, "11")""", () => Step_WhenInteger_ShouldMoveByOneWithinBounds("abc", 1, "11")),
            ("""Step_WhenInteger_ShouldMoveByOneWithinBounds ("-5", 1, "0")""", () => Step_WhenInteger_ShouldMoveByOneWithinBounds("-5", 1, "0")),
            ("Step_WhenNotANumber_ShouldGiveNothing", Step_WhenNotANumber_ShouldGiveNothing),
            ("""Position_WhenBothBoundsAreKnown_ShouldGiveThePercentage ("0", 0)""", () => Position_WhenBothBoundsAreKnown_ShouldGiveThePercentage("0", 0)),
            ("""Position_WhenBothBoundsAreKnown_ShouldGiveThePercentage ("15", 30)""", () => Position_WhenBothBoundsAreKnown_ShouldGiveThePercentage("15", 30)),
            ("""Position_WhenBothBoundsAreKnown_ShouldGiveThePercentage ("50", 100)""", () => Position_WhenBothBoundsAreKnown_ShouldGiveThePercentage("50", 100)),
            ("""Position_WhenBothBoundsAreKnown_ShouldGiveThePercentage ("80", 100)""", () => Position_WhenBothBoundsAreKnown_ShouldGiveThePercentage("80", 100)),
            ("""Section_ShouldSplitTheLabelPrefix ("Services : nouvel essai", "Services", "Nouvel essai")""", () => Section_ShouldSplitTheLabelPrefix("Services : nouvel essai", "Services", "Nouvel essai")),
            ("""Section_ShouldSplitTheLabelPrefix ("Nouvelle VM : vCPU proposés", "Nouvelle VM", "vCPU proposés")""", () => Section_ShouldSplitTheLabelPrefix("Nouvelle VM : vCPU proposés", "Nouvelle VM", "vCPU proposés")),
            ("""Section_ShouldSplitTheLabelPrefix ("Délai des sessions", "Général", "Délai des sessions")""", () => Section_ShouldSplitTheLabelPrefix("Délai des sessions", "Général", "Délai des sessions")),
            ("""Section_WhenTheLabelHasNoPrefix_ShouldNameThePageFromTheKey ("interface.dashboard.seuil-ram", "Seuil RAM du dashboard", "Tableau de bord")""", () => Section_WhenTheLabelHasNoPrefix_ShouldNameThePageFromTheKey("interface.dashboard.seuil-ram", "Seuil RAM du dashboard", "Tableau de bord")),
            ("""Section_WhenTheLabelHasNoPrefix_ShouldNameThePageFromTheKey ("interface.noeud.taches", "Tâches récentes sur la fiche d'un nœud", "Fiche d'un nœud")""", () => Section_WhenTheLabelHasNoPrefix_ShouldNameThePageFromTheKey("interface.noeud.taches", "Tâches récentes sur la fiche d'un nœud", "Fiche d'un nœud")),
            ("""Section_WhenTheLabelHasNoPrefix_ShouldNameThePageFromTheKey ("interface.ceph.osd-lent", "Latence d'un OSD lent", "Page Ceph")""", () => Section_WhenTheLabelHasNoPrefix_ShouldNameThePageFromTheKey("interface.ceph.osd-lent", "Latence d'un OSD lent", "Page Ceph")),
            ("""Section_ShouldSplitTheLabelPrefix ("Fiche d'un nœud : relecture de Ceph", "Fiche d'un nœud", "Relecture de Ceph")""", () => Section_ShouldSplitTheLabelPrefix("Fiche d'un nœud : relecture de Ceph", "Fiche d'un nœud", "Relecture de Ceph")),
            ("""Section_WhenTheLabelHasNoPrefix_ShouldNameThePageFromTheKey ("interface.langue", "Langue par défaut", "Général")""", () => Section_WhenTheLabelHasNoPrefix_ShouldNameThePageFromTheKey("interface.langue", "Langue par défaut", "Général")));

        // <summary>Address of a Settings theme: short name (no more "Pilotage%20(direction)" or "Metz"); the old title is still read.</summary>
        void SettingGroups_WhenLinkedOrRead_ShouldUseAShortSlugAndStillReadTheTitle()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SettingGroups.Slug(SettingGroups.Pilotage), Is.EqualTo("pilotage"));
                Assert.That(SettingGroups.Slug(SettingGroups.Clients), Is.EqualTo("clients"));
                Assert.That(SettingGroups.Slug(SettingGroups.Security), Is.EqualTo("securite"));
                Assert.That(SettingGroups.All.Select(SettingGroups.FromQuery), Is.EqualTo(SettingGroups.All), "titre relu");
                Assert.That(SettingGroups.All.Select(g => SettingGroups.FromQuery(SettingGroups.Slug(g))), Is.EqualTo(SettingGroups.All), "nom court relu");
                Assert.That(SettingGroups.FromQuery("inconnu"), Is.Null);
            });
        }

        void Matches_WhenEveryWordIsSomewhere_ShouldMatch()
        {
            var setting = Setting("operations.migrations.reserve-ram", "RAM gardée libre", "Part de la RAM qu'une migration ne consomme pas");

            Assert.Multiple(() =>
            {
                Assert.That(SettingSearch.Matches(setting, SettingSearch.Words("ram migration")), Is.True);
                Assert.That(SettingSearch.Matches(setting, SettingSearch.Words("gardee")), Is.True);
                Assert.That(SettingSearch.Matches(setting, SettingSearch.Words("reserve-ram")), Is.True);
                Assert.That(SettingSearch.Matches(setting, SettingSearch.Words("ram ceph")), Is.False);
                Assert.That(SettingSearch.Matches(setting, []), Is.True);
            });
        }

        void Position_WhenABoundIsMissingOrValueUnreadable_ShouldGiveNothing()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SettingSearch.Position(Setting("a.b", "RAM", max: null), "10"), Is.Null);
                Assert.That(SettingSearch.Position(Setting("a.b", "RAM"), "dix"), Is.Null);
                Assert.That(SettingSearch.Position(Setting("a.b", "RAM", min: 5, max: 5), "5"), Is.Null);
            });
        }

        void Highlight_WhenWordsAppear_ShouldMarkThemWithTheOriginalCaseAndAccents()
        {
            var segments = SettingSearch.Highlight("Écart de RAM entre nœuds", SettingSearch.Words("ecart ram"));

            Assert.That(segments, Is.EqualTo(new[]
            {
                new HighlightSegment("Écart", true), new HighlightSegment(" de ", false), new HighlightSegment("RAM", true),
                new HighlightSegment(" entre nœuds", false)
            }));
        }

        void Filter_WhenSearching_ShouldPutLabelMatchesFirstAndKeepTheCatalogOrder()
        {
            var byDescription = Setting("a.1", "Seuil", "Part de la RAM");
            var byLabelFirst = Setting("a.2", "RAM d'un nœud");
            var byLabelSecond = Setting("a.3", "Écart de RAM");

            var result = SettingSearch.Filter([byDescription, byLabelFirst, byLabelSecond], "ram", onlyChanged: false);

            Assert.That(result.Select(s => s.Key), Is.EqualTo(new[] { "a.2", "a.3", "a.1" }));
        }

        void Filter_WhenOnlyChanged_ShouldKeepSettingsSavedWithAnotherValueOnly()
        {
            var result = SettingSearch.Filter([
                Setting("a.1", "Un"), Setting("a.2", "Deux", value: "20", source: SettingSource.Saved), Setting("a.3", "Trois", source: SettingSource.Saved)
            ], "", onlyChanged: true);

            Assert.That(result.Select(s => s.Key), Is.EqualTo(new[] { "a.2" }), "une valeur revenue à celle par défaut ne compte pas");
        }

        void Highlight_WhenWordSpansALigature_ShouldMarkTheLigatureInTheOriginalText() =>
            Assert.That(SettingSearch.Highlight("Un nœud cible", SettingSearch.Words("noeud")),
                Is.EqualTo(new[] { new HighlightSegment("Un ", false), new HighlightSegment("nœud", true), new HighlightSegment(" cible", false) }));

        void Highlight_WhenWordsOverlap_ShouldMergeTheMarks() =>
            Assert.That(SettingSearch.Highlight("parallèle", SettingSearch.Words("paral allele")),
                Is.EqualTo(new[] { new HighlightSegment("parallèle", true) }));

        void Step_WhenDecimal_ShouldMoveByItsLastDigit(string draft, int direction, string expected) =>
            Assert.That(SettingSearch.Step(Setting("a.b", "Coût", type: SettingType.Decimal, value: "2.5", defaultValue: "2.5", min: 0, max: null), draft, direction),
                Is.EqualTo(expected));

        void Words_WhenQueryHasAccentsCaseAndSpaces_ShouldFoldAndSplit() =>
            Assert.That(SettingSearch.Words("  Délai  RAM délai "), Is.EqualTo(new[] { "delai", "ram" }));

        void Matches_WhenWordsAreWrittenWithoutAccents_ShouldFindTheAccentedLabel() =>
            Assert.That(SettingSearch.Matches(Setting("a.b", "Délai d'arrêt d'un nœud"), SettingSearch.Words("delai ARRET")), Is.True);

        void Matches_WhenLigatureIsWrittenOutOrNot_ShouldMatchBoth(string query) =>
            Assert.That(SettingSearch.Matches(Setting("a.b", "RAM d'un nœud"), SettingSearch.Words(query)), Is.True);

        void Matches_WhenQueryUsesATypographicApostrophe_ShouldMatchTheStraightOne() =>
            Assert.That(SettingSearch.Matches(Setting("a.b", "RAM d'un nœud"), SettingSearch.Words("d’un")), Is.True);

        void Highlight_WhenNoWord_ShouldGiveTheWholeTextUnmarked() =>
            Assert.That(SettingSearch.Highlight("RAM", []), Is.EqualTo(new[] { new HighlightSegment("RAM", false) }));

        void Highlight_WhenTextIsEmpty_ShouldGiveNothing() =>
            Assert.That(SettingSearch.Highlight(null, SettingSearch.Words("ram")), Is.Empty);

        void Step_WhenInteger_ShouldMoveByOneWithinBounds(string draft, int direction, string expected) =>
            Assert.That(SettingSearch.Step(Setting("a.b", "RAM"), draft, direction), Is.EqualTo(expected));

        void Step_WhenNotANumber_ShouldGiveNothing() =>
            Assert.That(SettingSearch.Step(Setting("a.b", "Actif", type: SettingType.Boolean, value: "true", defaultValue: "true"), "true", 1), Is.Null);

        void Position_WhenBothBoundsAreKnown_ShouldGiveThePercentage(string value, double expected) =>
            Assert.That(SettingSearch.Position(Setting("a.b", "RAM"), value), Is.EqualTo(expected).Within(1e-9));

        void Section_ShouldSplitTheLabelPrefix(string label, string section, string rest) =>
            Assert.That(SettingSearch.Section(label), Is.EqualTo((section, rest)));

        // <summary>Interface › General mixed dashboard, pages and inventory: without a label prefix, the page being set, read from the key.</summary>
        void Section_WhenTheLabelHasNoPrefix_ShouldNameThePageFromTheKey(string key, string label, string section) =>
            Assert.That(SettingSearch.Section(Setting(key, label)).Section, Is.EqualTo(section));
    }
    [Test]
    public void Section_WhenTwoSettingsOfAGroupShareAPrefix_ShouldSpellItTheSameWay()
    {
        // "Prêt à l'emploi" and "Prête à l'emploi" made two neighboring sections for the same subject.
        static string Loose(string section) => string.Join(' ', new string([.. section.Normalize(System.Text.NormalizationForm.FormD)
                .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)])
            .ToLowerInvariant().Split(' ').Select(w => w.TrimEnd('e', 's')));
        var clashes = SettingsCatalog.All
            .Select(d => (d.Group, Section: SettingSearch.Section(d.Label).Section))
            .Distinct()
            .GroupBy(s => (s.Group, Loose(s.Section)))
            .Where(g => g.Count() > 1)
            .Select(g => string.Join(" / ", g.Select(s => s.Section)));
        Assert.That(clashes, Is.Empty);
    }
}
