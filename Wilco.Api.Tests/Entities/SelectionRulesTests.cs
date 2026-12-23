using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Core of the drop-down lists with checkboxes (MultiSelect) and single choice (SingleSelect): an empty selection means "no
///     filter", checking everything amounts to filtering nothing, a retained value stays offered (so it can be
///     unchecked) even when nothing carries it anymore.
/// </summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class SelectionRulesTests
{
    private static readonly IReadOnlyList<SelectOption<string>> _Statuses =
        [new("running", "En marche"), new("stopped", "Arrêtées"), new("paused", "En pause")];

    private static HashSet<string> Set(params string[] values) => new(values, StringComparer.Ordinal);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Move_ShouldSkipDisabledRowsAndStopAtTheEnds", Move_ShouldSkipDisabledRowsAndStopAtTheEnds),
            ("WithRetained_ShouldKeepRetainedValuesThatAreNoLongerOffered", WithRetained_ShouldKeepRetainedValuesThatAreNoLongerOffered),
            ("ToggleAll_WhileSearching_ShouldCheckTheValuesFoundThenUncheckThem", ToggleAll_WhileSearching_ShouldCheckTheValuesFoundThenUncheckThem),
            ("AllState_WhileSearching_ShouldDescribeTheValuesFound", AllState_WhileSearching_ShouldDescribeTheValuesFound),
            ("Search_ShouldIgnoreCaseAndAccentsAndLookAtTheRawValue", Search_ShouldIgnoreCaseAndAccentsAndLookAtTheRawValue),
            ("MatchesAny_ShouldKeepAnItemCarryingOneOfTheRetainedValues", MatchesAny_ShouldKeepAnItemCarryingOneOfTheRetainedValues),
            ("LabelOf_WhenTheValueIsEmpty_ShouldNameTheAbsenceOfValue", LabelOf_WhenTheValueIsEmpty_ShouldNameTheAbsenceOfValue),
            ("Search_ShouldRequireEveryWordInTheLabelOrTheHint", Search_ShouldRequireEveryWordInTheLabelOrTheHint),
            ("Toggle_ShouldAddThenRemoveAValue", Toggle_ShouldAddThenRemoveAValue),
            ("Matches_ShouldLetEverythingThroughWithoutFilter", Matches_ShouldLetEverythingThroughWithoutFilter),
            ("Toggle_WhenEveryValueEndsUpChecked_ShouldMeanNoFilter", Toggle_WhenEveryValueEndsUpChecked_ShouldMeanNoFilter),
            ("Toggle_WhenKeepAllAndTheOnlyValueIsChecked_ShouldKeepTheFilter", Toggle_WhenKeepAllAndTheOnlyValueIsChecked_ShouldKeepTheFilter),
            ("Summary_WhenNothingIsSelected_ShouldShowTheAllLabelOrTheCriterion", Summary_WhenNothingIsSelected_ShouldShowTheAllLabelOrTheCriterion),
            ("Summary_WhenARetainedValueIsNoLongerOffered_ShouldStillCountIt", Summary_WhenARetainedValueIsNoLongerOffered_ShouldStillCountIt),
            ("SelectedLabels_ShouldListTheRetainedLabelsInMenuOrder", SelectedLabels_ShouldListTheRetainedLabelsInMenuOrder),
            ("AllState_WithoutSearch_ShouldSayWhetherAFilterIsApplied", AllState_WithoutSearch_ShouldSayWhetherAFilterIsApplied),
            ("Move_WhenNoRowCanBeChosen_ShouldReturnMinusOne", Move_WhenNoRowCanBeChosen_ShouldReturnMinusOne),
            ("WithCounts_ShouldCountEachItemOnceAndKeepValuesAtZero", WithCounts_ShouldCountEachItemOnceAndKeepValuesAtZero),
            ("FromValues_ShouldOfferEachDistinctValueSortedByLabel", FromValues_ShouldOfferEachDistinctValueSortedByLabel),
            ("Summary_WhenOneValueIsSelected_ShouldNameItsLabel", Summary_WhenOneValueIsSelected_ShouldNameItsLabel),
            ("Summary_WhenSeveralValuesAreSelected_ShouldCountThemOverTheOffer", Summary_WhenSeveralValuesAreSelected_ShouldCountThemOverTheOffer),
            ("ShowsSearch_ShouldAppearBeyondTheThreshold (8, 8, false)", () => ShowsSearch_ShouldAppearBeyondTheThreshold(8, 8, false)),
            ("ShowsSearch_ShouldAppearBeyondTheThreshold (9, 8, true)", () => ShowsSearch_ShouldAppearBeyondTheThreshold(9, 8, true)),
            ("ShowsSearch_ShouldAppearBeyondTheThreshold (1, 0, true)", () => ShowsSearch_ShouldAppearBeyondTheThreshold(1, 0, true)),
            ("ShowsSearch_ShouldAppearBeyondTheThreshold (0, 0, false)", () => ShowsSearch_ShouldAppearBeyondTheThreshold(0, 0, false)),
            ("ShowsSearch_ShouldAppearBeyondTheThreshold (3, -5, true)", () => ShowsSearch_ShouldAppearBeyondTheThreshold(3, -5, true)),
            ("ToggleAll_WithoutSearch_ShouldRemoveTheFilter", ToggleAll_WithoutSearch_ShouldRemoveTheFilter),
            ("ParseList_ShouldSplitOnCommasWithoutDuplicatesOrBlanks", ParseList_ShouldSplitOnCommasWithoutDuplicatesOrBlanks));

        // ------------------------------------------------------------------ Clavier
        void Move_ShouldSkipDisabledRowsAndStopAtTheEnds()
        {
            (int active, string key, int expected)[] table =
            [
                (-1, "ArrowDown", 0),
                (0, "ArrowDown", 2),
                (3, "ArrowDown", 3),
                (2, "ArrowUp", 0),
                (0, "ArrowUp", 0),
                (2, "Home", 0),
                (0, "End", 3),
                (1, "a", 0),
                (2, "a", 2),
                (9, "ArrowUp", 0),
            ];
            var fautes = new List<string>();
            foreach (var (active, key, expected) in table)
                try { Move_ShouldSkipDisabledRowsAndStopAtTheEndsCas(active, key, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({active}, {key}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        // ------------------------------------------------------------------ Options
        void WithRetained_ShouldKeepRetainedValuesThatAreNoLongerOffered()
        {
            IReadOnlyList<SelectOption<string>> counted = [new("pve-01", "pve-01") { Count = 3 }];

            var withCounts = SelectionRules.WithRetained(counted, Set("pve-01", "pve-09"));
            var withoutCounts = SelectionRules.WithRetained(_Statuses, Set("unknown"));

            Assert.Multiple(() =>
            {
                Assert.That(withCounts.Select(o => o.Value), Is.EqualTo(new[] { "pve-01", "pve-09" }));
                Assert.That(withCounts[1].Count, Is.Zero, "compteur à zéro quand la liste en a : valeur grisée");
                Assert.That(withCounts[1].IsEmpty, Is.True);
                Assert.That(withoutCounts[^1].Count, Is.Null, "pas de compteur inventé");
                Assert.That(SelectionRules.WithRetained(_Statuses, Set("running")), Is.SameAs(_Statuses), "rien à ajouter");
            });
        }

        void ToggleAll_WhileSearching_ShouldCheckTheValuesFoundThenUncheckThem()
        {
            IReadOnlyList<SelectOption<string>> found = [new("running", "En marche"), new("paused", "En pause")];

            var checkedFound = SelectionRules.ToggleAll(Set(), found, _Statuses, searching: true);
            var uncheckedFound = SelectionRules.ToggleAll(checkedFound, found, _Statuses, searching: true);
            var completed = SelectionRules.ToggleAll(Set("stopped"), found, _Statuses, searching: true);

            Assert.Multiple(() =>
            {
                Assert.That(checkedFound, Is.EquivalentTo(new[] { "running", "paused" }));
                Assert.That(uncheckedFound, Is.Empty);
                Assert.That(completed, Is.Empty, "toutes les valeurs cochées : plus de filtre");
            });
        }

        void AllState_WhileSearching_ShouldDescribeTheValuesFound()
        {
            IReadOnlyList<SelectOption<string>> found = [new("running", "En marche"), new("paused", "En pause"), new("x", "x") { Disabled = true }];

            Assert.Multiple(() =>
            {
                Assert.That(SelectionRules.AllState(Set(), found, searching: true), Is.EqualTo(CheckState.Unchecked));
                Assert.That(SelectionRules.AllState(Set("running"), found, searching: true), Is.EqualTo(CheckState.Indeterminate));
                Assert.That(SelectionRules.AllState(Set("running", "paused"), found, searching: true), Is.EqualTo(CheckState.Checked),
                    "une valeur désactivée ne compte pas");
            });
        }

        // ------------------------------------------------------------------ Search in the menu
        void Search_ShouldIgnoreCaseAndAccentsAndLookAtTheRawValue()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SelectionRules.Search(_Statuses, "arrete").Select(o => o.Value), Is.EqualTo(new[] { "stopped" }));
                Assert.That(SelectionRules.Search(_Statuses, "RUNNING").Select(o => o.Value), Is.EqualTo(new[] { "running" }), "valeur brute");
                Assert.That(SelectionRules.Search(_Statuses, "  ").Count, Is.EqualTo(3), "sans texte : tout");
                Assert.That(SelectionRules.Search(_Statuses, "bidon"), Is.Empty);
            });
        }

        void MatchesAny_ShouldKeepAnItemCarryingOneOfTheRetainedValues()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SelectionRules.MatchesAny(Set("web"), ["prod", "web"]), Is.True);
                Assert.That(SelectionRules.MatchesAny(Set("db"), ["prod", "web"]), Is.False);
                Assert.That(SelectionRules.MatchesAny(Set(""), [""]), Is.True, "valeur vide : élément sans tag");
                Assert.That(SelectionRules.MatchesAny(Set(), Array.Empty<string>()), Is.True);
            });
        }

        void LabelOf_WhenTheValueIsEmpty_ShouldNameTheAbsenceOfValue()
        {
            IReadOnlyList<SelectOption<string>> tags = [new("prod", "prod"), new("", "")];

            Assert.Multiple(() =>
            {
                Assert.That(SelectionRules.LabelOf(tags, ""), Is.EqualTo("(non renseigné)"), "libellé vide");
                Assert.That(SelectionRules.LabelOf(_Statuses, " "), Is.EqualTo("(non renseigné)"), "valeur vide sans option");
                Assert.That(SelectionRules.LabelOf(_Statuses, "stopped"), Is.EqualTo("Arrêtées"));
            });
        }

        void Search_ShouldRequireEveryWordInTheLabelOrTheHint()
        {
            IReadOnlyList<SelectOption<string>> storages =
                [new("local-lvm", "local-lvm") { Hint = "lvmthin, 120 Go libres" }, new("ceph-vm", "ceph-vm") { Hint = "rbd, 2 To libres" }];

            Assert.Multiple(() =>
            {
                Assert.That(SelectionRules.Search(storages, "lvmthin local").Select(o => o.Value), Is.EqualTo(new[] { "local-lvm" }));
                Assert.That(SelectionRules.Search(storages, "rbd local"), Is.Empty, "tous les mots");
            });
        }

        void Toggle_ShouldAddThenRemoveAValue()
        {
            var added = SelectionRules.Toggle(Set("running"), "stopped", _Statuses);
            var removed = SelectionRules.Toggle(added, "running", _Statuses);

            Assert.Multiple(() =>
            {
                Assert.That(added, Is.EquivalentTo(new[] { "running", "stopped" }));
                Assert.That(removed, Is.EquivalentTo(new[] { "stopped" }));
            });
        }

        // ------------------------------------------------------------------ Filtering of a page's items
        void Matches_ShouldLetEverythingThroughWithoutFilter()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SelectionRules.Matches(Set(), "stopped"), Is.True);
                Assert.That(SelectionRules.Matches(Set("running"), "stopped"), Is.False);
                Assert.That(SelectionRules.Matches(Set("running", "stopped"), "stopped"), Is.True);
            });
        }

        // Reports › Client filter (Lab, a single client): checking the only client must filter, not go back to "all".
        void Toggle_WhenKeepAllAndTheOnlyValueIsChecked_ShouldKeepTheFilter()
        {
            IReadOnlyList<SelectOption<string>> one = [new("acme", "Acme")];

            Assert.Multiple(() =>
            {
                Assert.That(SelectionRules.Toggle(Set(), "acme", one), Is.Empty);
                Assert.That(SelectionRules.Toggle(Set(), "acme", one, keepAll: true), Is.EquivalentTo(new[] { "acme" }));
                Assert.That(SelectionRules.ToggleAll(Set(), one, one, searching: true, keepAll: true), Is.EquivalentTo(new[] { "acme" }));
            });
        }

        void Toggle_WhenEveryValueEndsUpChecked_ShouldMeanNoFilter()
        {
            IReadOnlyList<SelectOption<string>> withDisabled = [.. _Statuses, new("locked", "Verrouillée") { Disabled = true }];

            Assert.Multiple(() =>
            {
                Assert.That(SelectionRules.Toggle(Set("running", "stopped"), "paused", _Statuses), Is.Empty);
                Assert.That(SelectionRules.Toggle(Set("running", "stopped"), "paused", withDisabled), Is.Empty, "une valeur désactivée ne compte pas");
            });
        }

        // ------------------------------------------------------------------ Button label
        void Summary_WhenNothingIsSelected_ShouldShowTheAllLabelOrTheCriterion()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SelectionRules.Summary("Statut", "Tous les statuts", _Statuses, Set()), Is.EqualTo("Tous les statuts"));
                Assert.That(SelectionRules.Summary("Statut", null, _Statuses, Set()), Is.EqualTo("Statut"));
            });
        }

        void Summary_WhenARetainedValueIsNoLongerOffered_ShouldStillCountIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SelectionRules.Summary("Statut", null, _Statuses, Set("running", "unknown")), Is.EqualTo("Statut : 2 sur 4"));
                Assert.That(SelectionRules.Summary("Nœud", null, _Statuses, Set("pve-09")), Is.EqualTo("Nœud : pve-09"), "la valeur elle-même");
            });
        }

        void SelectedLabels_ShouldListTheRetainedLabelsInMenuOrder()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SelectionRules.SelectedLabels(_Statuses, Set("paused", "running")), Is.EqualTo("En marche, En pause"));
                Assert.That(SelectionRules.SelectedLabels(_Statuses, Set()), Is.Null);
            });
        }

        // ------------------------------------------------------------------ Check, uncheck, "All"
        void AllState_WithoutSearch_ShouldSayWhetherAFilterIsApplied()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SelectionRules.AllState(Set(), _Statuses, searching: false), Is.EqualTo(CheckState.Checked));
                Assert.That(SelectionRules.AllState(Set("running"), _Statuses, searching: false), Is.EqualTo(CheckState.Indeterminate));
            });
        }

        void Move_WhenNoRowCanBeChosen_ShouldReturnMinusOne()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SelectionRules.Move(0, [false, false], "ArrowDown"), Is.EqualTo(-1));
                Assert.That(SelectionRules.Move(-1, [], "Home"), Is.EqualTo(-1));
            });
        }

        void WithCounts_ShouldCountEachItemOnceAndKeepValuesAtZero()
        {
            var guests = new[] { new[] { "prod", "web" }, new[] { "prod", "prod" }, Array.Empty<string>() };
            IReadOnlyList<SelectOption<string>> tags = [new("prod", "prod"), new("web", "web"), new("db", "db")];

            var options = SelectionRules.WithCounts(tags, guests, tagsOf => tagsOf);

            Assert.That(options.Select(o => (o.Value, o.Count)), Is.EqualTo(new[] { ("prod", (int?)2), ("web", 1), ("db", 0) }));
        }

        void FromValues_ShouldOfferEachDistinctValueSortedByLabel()
        {
            var options = SelectionRules.FromValues(["pve-02", "pve-01", "pve-02", "élan", "zèbre"]);

            Assert.That(options.Select(o => o.Label), Is.EqualTo(new[] { "élan", "pve-01", "pve-02", "zèbre" }), "ordre alphabétique, accents compris");
        }

        void Summary_WhenOneValueIsSelected_ShouldNameItsLabel() =>
            Assert.That(SelectionRules.Summary("Statut", "Tous les statuts", _Statuses, Set("running")), Is.EqualTo("Statut : En marche"));

        void Summary_WhenSeveralValuesAreSelected_ShouldCountThemOverTheOffer() =>
            Assert.That(SelectionRules.Summary("Statut", "Tous les statuts", _Statuses, Set("running", "paused")), Is.EqualTo("Statut : 2 sur 3"));

        void ShowsSearch_ShouldAppearBeyondTheThreshold(int count, int threshold, bool expected) =>
            Assert.That(SelectionRules.ShowsSearch(count, threshold), Is.EqualTo(expected));

        void ToggleAll_WithoutSearch_ShouldRemoveTheFilter() =>
            Assert.That(SelectionRules.ToggleAll(Set("running"), _Statuses, _Statuses, searching: false), Is.Empty);

        void ParseList_ShouldSplitOnCommasWithoutDuplicatesOrBlanks() =>
            Assert.That(SelectionRules.ParseList(" running, stopped,,running "), Is.EquivalentTo(new[] { "running", "stopped" }));
    }

    private static void Move_ShouldSkipDisabledRowsAndStopAtTheEndsCas(int active, string key, int expected)
    {
        bool[] rows = [true, false, true, true];

        Assert.That(SelectionRules.Move(active, rows, key), Is.EqualTo(expected));
    }
}
