using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Choice of columns of a large table: columns hidden for lack of room, unticked by the person, brought back by "…".</summary>
[TestFixture]
public sealed class ColumnLayoutTests
{
    // Jobs: 1,326 px of columns, 1,338 with the margin; Requester hides first, then Tool, Datacenter, Duration, Steps, Start, No., Status.
    // Frozen copy of the Jobs columns: these layout rules do not depend on the widths set for the page (No. has been widened there).
    private static readonly IReadOnlyList<FitColumn> _Jobs =
    [
        new("N°", 88, 7), new("Début", 168, 6), new("Job", 220, 0), new("Outil", 150, 2), new("Datacenter", 140, 3),
        new("Demandeur", 150, 1), new("Durée", 84, 4), new("Étapes", 130, 5), new("État", 196, 8)
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("State_WhenAColumnIsTickedOff_ShouldKeepItForThePerson", State_WhenAColumnIsTickedOff_ShouldKeepItForThePerson),
            ("Layout_WhenAColumnIsLocked_ShouldKeepItAtAnyWidthAndNeverOfferIt", Layout_WhenAColumnIsLocked_ShouldKeepItAtAnyWidthAndNeverOfferIt),
            ("Layout_WhenTheListIsWideEnough_ShouldShowEveryColumn", Layout_WhenTheListIsWideEnough_ShouldShowEveryColumn),
            ("State_WhenTheWidthChanges_ShouldTellWhetherTheColumnsChanged", State_WhenTheWidthChanges_ShouldTellWhetherTheColumnsChanged),
            ("State_WhenReset_ShouldShowEveryColumnAgain", State_WhenReset_ShouldShowEveryColumnAgain),
            ("State_IsMoreHost_ShouldBeTheLastShownColumnWhenSomeAreFolded", State_IsMoreHost_ShouldBeTheLastShownColumnWhenSomeAreFolded),
            ("Layout_WhenAFoldedColumnIsPinned_ShouldShowItInPlaceOfTheLastVisibleOne", Layout_WhenAFoldedColumnIsPinned_ShouldShowItInPlaceOfTheLastVisibleOne),
            ("State_WhenAColumnIsPinned_ShouldShowItAndNotStoreIt", State_WhenAColumnIsPinned_ShouldShowItAndNotStoreIt),
            ("Layout_WhenSpaceIsShort_ShouldHideTheLeastUsefulColumnFirst", Layout_WhenSpaceIsShort_ShouldHideTheLeastUsefulColumnFirst),
            ("Layout_WhenAColumnIsUnticked_ShouldHideItWithoutListingItAsFolded", Layout_WhenAColumnIsUnticked_ShouldHideItWithoutListingItAsFolded),
            ("Layout_WhenColumnsAreShown_ShouldFitTheListAndKeepTheName (1174)", () => Layout_WhenColumnsAreShown_ShouldFitTheListAndKeepTheName(1174)),
            ("Layout_WhenColumnsAreShown_ShouldFitTheListAndKeepTheName (1100)", () => Layout_WhenColumnsAreShown_ShouldFitTheListAndKeepTheName(1100)),
            ("Layout_WhenColumnsAreShown_ShouldFitTheListAndKeepTheName (1000)", () => Layout_WhenColumnsAreShown_ShouldFitTheListAndKeepTheName(1000)),
            ("Layout_WhenColumnsAreShown_ShouldFitTheListAndKeepTheName (900)", () => Layout_WhenColumnsAreShown_ShouldFitTheListAndKeepTheName(900)),
            ("Layout_WhenColumnsAreShown_ShouldFitTheListAndKeepTheName (640)", () => Layout_WhenColumnsAreShown_ShouldFitTheListAndKeepTheName(640)),
            ("Layout_WhenThePinnedColumnIsWiderThanTheOneItReplaces_ShouldFoldOthersToFit", Layout_WhenThePinnedColumnIsWiderThanTheOneItReplaces_ShouldFoldOthersToFit),
            ("State_Matches_ShouldCompareColumnsByValue", State_Matches_ShouldCompareColumnsByValue),
            ("Style_ShouldGiveTheWidthOfTheColumnAndNothingForTheName", Style_ShouldGiveTheWidthOfTheColumnAndNothingForTheName),
            ("Layout_WhenAColumnIsUnticked_ShouldGiveItsSpaceBack", Layout_WhenAColumnIsUnticked_ShouldGiveItsSpaceBack),
            ("TableColumns_ShouldBeWellFormed", TableColumns_ShouldBeWellFormed),
            ("ParseOff_WhenStoredValueIsStale_ShouldKeepOnlyKnownColumnsExceptTheName", ParseOff_WhenStoredValueIsStale_ShouldKeepOnlyKnownColumnsExceptTheName),
            ("Layout_WhenTheWidthIsUnknown_ShouldShowEveryColumn", Layout_WhenTheWidthIsUnknown_ShouldShowEveryColumn),
            ("Layout_WhenSeveralColumnsFold_ShouldListTheMostUsefulFirst", Layout_WhenSeveralColumnsFold_ShouldListTheMostUsefulFirst),
            ("Layout_WhenOnlyTheNameFits_ShouldKeepTheNameAlone", Layout_WhenOnlyTheNameFits_ShouldKeepTheNameAlone),
            ("Layout_WhenTheNameColumnIsUnticked_ShouldKeepIt", Layout_WhenTheNameColumnIsUnticked_ShouldKeepIt),
            ("Layout_WhenThePinnedColumnAlreadyFits_ShouldChangeNothing", Layout_WhenThePinnedColumnAlreadyFits_ShouldChangeNothing),
            ("Layout_WhenThePinnedColumnIsUnticked_ShouldNotBringItBack", Layout_WhenThePinnedColumnIsUnticked_ShouldNotBringItBack),
            ("ParseOff_WhenNothingIsStored_ShouldReturnNothing (null)", () => ParseOff_WhenNothingIsStored_ShouldReturnNothing(null)),
            ("""ParseOff_WhenNothingIsStored_ShouldReturnNothing ("")""", () => ParseOff_WhenNothingIsStored_ShouldReturnNothing("")),
            ("""ParseOff_WhenNothingIsStored_ShouldReturnNothing ("  ")""", () => ParseOff_WhenNothingIsStored_ShouldReturnNothing("  ")),
            ("Serialize_ShouldFollowTheTableOrder", Serialize_ShouldFollowTheTableOrder),
            ("TaskColumns_Proxmox_WhenNoTarget_ShouldDropOnlyTheTargetColumn", TaskColumns_Proxmox_WhenNoTarget_ShouldDropOnlyTheTargetColumn),
            ("Nodes_WhenOnlineRow_ShouldKeepRoomForThreeMaintenanceButtonsAndArrow", Nodes_WhenOnlineRow_ShouldKeepRoomForThreeMaintenanceButtonsAndArrow),
            ("TaskColumns_Proxmox_ShouldHaveOneNameColumnAndDistinctRanks (true)", () => TaskColumns_Proxmox_ShouldHaveOneNameColumnAndDistinctRanks(true)),
            ("TaskColumns_Proxmox_ShouldHaveOneNameColumnAndDistinctRanks (false)", () => TaskColumns_Proxmox_ShouldHaveOneNameColumnAndDistinctRanks(false)),
            ("TaskColumns_Jobs_ShouldHaveOneNameColumnAndDistinctRanks", TaskColumns_Jobs_ShouldHaveOneNameColumnAndDistinctRanks));

        void State_WhenAColumnIsTickedOff_ShouldKeepItForThePerson()
        {
            var state = new ColumnFitState(_Jobs);
            state.Toggle("Outil");
            state.Toggle("Durée");
            state.Toggle("Job");

            var restored = new ColumnFitState(_Jobs);
            restored.Restore(state.Stored);

            Assert.Multiple(() =>
            {
                Assert.That(state.Stored, Is.EqualTo("Outil|Durée"));
                Assert.That(restored.IsOff("Outil") && restored.IsOff("Durée") && !restored.IsOff("Job"), Is.True);
                Assert.That(restored.AnyOff, Is.True);
            });
        }

        void Layout_WhenAColumnIsLocked_ShouldKeepItAtAnyWidthAndNeverOfferIt()
        {
            var narrow = ColumnFit.Layout(TableColumns.Nodes, null, null, 300);
            var state = new ColumnFitState(TableColumns.Nodes);
            state.Toggle("");

            Assert.Multiple(() =>
            {
                Assert.That(narrow.Shown, Is.EqualTo(new[] { "Nœud", "" }));
                Assert.That(narrow.Folded, Does.Not.Contain(""));
                Assert.That(state.Choosable.Select(c => c.Title), Does.Not.Contain("").And.Not.Contain("Nœud"));
                Assert.That(state.AnyOff, Is.False, "on ne décoche pas la colonne des boutons");
                Assert.That(ColumnFit.ParseOff("|Script", TableColumns.Nodes), Is.EqualTo(new[] { "Script" }));
            });
        }

        void Layout_WhenTheListIsWideEnough_ShouldShowEveryColumn()
        {
            var layout = ColumnFit.Layout(_Jobs, null, null, 1338);

            Assert.Multiple(() =>
            {
                Assert.That(layout.Shown, Has.Count.EqualTo(9));
                Assert.That(layout.Folded, Is.Empty);
                Assert.That(layout.HiddenPositions, Is.Empty);
                Assert.That(layout.LastShownPosition, Is.EqualTo(9));
                Assert.That(layout.MinWidth, Is.EqualTo(1326));
            });
        }

        void State_WhenTheWidthChanges_ShouldTellWhetherTheColumnsChanged()
        {
            var state = new ColumnFitState(_Jobs);

            Assert.Multiple(() =>
            {
                Assert.That(state.SetWidth(1400), Is.False, "déjà tout montré (largeur inconnue)");
                Assert.That(state.SetWidth(1100), Is.True);
                Assert.That(state.SetWidth(1100), Is.False);
                Assert.That(state.SetWidth(1050), Is.False, "même colonnes");
                Assert.That(state.Layout.Folded, Is.EqualTo(new[] { "Outil", "Demandeur" }));
            });
        }

        void State_WhenReset_ShouldShowEveryColumnAgain()
        {
            var state = new ColumnFitState(_Jobs);
            state.Toggle("Outil");
            state.Reset();

            Assert.Multiple(() =>
            {
                Assert.That(state.AnyOff, Is.False);
                Assert.That(state.Stored, Is.Empty);
                Assert.That(state.Layout.Shown, Has.Count.EqualTo(9));
            });
        }

        void State_IsMoreHost_ShouldBeTheLastShownColumnWhenSomeAreFolded()
        {
            var state = new ColumnFitState(_Jobs);
            var wide = state.IsMoreHost("État");
            state.SetWidth(1000);

            Assert.Multiple(() =>
            {
                Assert.That(wide, Is.False, "rien de caché : pas de « … »");
                Assert.That(state.IsMoreHost("État"), Is.True);
                Assert.That(state.IsMoreHost("Étapes"), Is.False);
            });
        }

        void Layout_WhenAFoldedColumnIsPinned_ShouldShowItInPlaceOfTheLastVisibleOne()
        {
            var layout = ColumnFit.Layout(_Jobs, null, "Demandeur", 1300);

            Assert.Multiple(() =>
            {
                Assert.That(layout.Shown, Does.Contain("Demandeur").And.Not.Contain("État"));
                Assert.That(layout.Folded, Is.EqualTo(new[] { "État" }));
                Assert.That(layout.HiddenPositions, Is.EquivalentTo(new[] { 9 }));
                Assert.That(layout.LastShownPosition, Is.EqualTo(8));
            });
        }

        void State_WhenAColumnIsPinned_ShouldShowItAndNotStoreIt()
        {
            var state = new ColumnFitState(_Jobs);
            state.SetWidth(1100);
            state.Pin("Demandeur");

            Assert.Multiple(() =>
            {
                Assert.That(state.Layout.Shown, Does.Contain("Demandeur").And.Not.Contain("État"));
                Assert.That(state.Stored, Is.Empty, "la colonne ramenée par « … » ne vaut que pour la page");
            });
        }

        void Layout_WhenSpaceIsShort_ShouldHideTheLeastUsefulColumnFirst()
        {
            var layout = ColumnFit.Layout(_Jobs, null, null, 1337);

            Assert.Multiple(() =>
            {
                Assert.That(layout.Folded, Is.EqualTo(new[] { "Demandeur" }));
                Assert.That(layout.HiddenPositions, Is.EquivalentTo(new[] { 6 }));
                Assert.That(layout.LastShownPosition, Is.EqualTo(9));
            });
        }

        void Layout_WhenAColumnIsUnticked_ShouldHideItWithoutListingItAsFolded()
        {
            var layout = ColumnFit.Layout(_Jobs, new HashSet<string> { "Durée" }, null, 1400);

            Assert.Multiple(() =>
            {
                Assert.That(layout.Shown, Does.Not.Contain("Durée"));
                Assert.That(layout.Folded, Is.Empty, "décochée par la personne : pas dans « … »");
                Assert.That(layout.HiddenPositions, Is.EquivalentTo(new[] { 7 }));
            });
        }

        void Layout_WhenColumnsAreShown_ShouldFitTheListAndKeepTheName(int listWidth)
        {
            var layout = ColumnFit.Layout(_Jobs, null, null, listWidth);

            Assert.Multiple(() =>
            {
                Assert.That(layout.MinWidth + ColumnFit.Slack, Is.LessThanOrEqualTo(listWidth));
                Assert.That(layout.Shown, Does.Contain("Job"));
            });
        }

        void Layout_WhenThePinnedColumnIsWiderThanTheOneItReplaces_ShouldFoldOthersToFit()
        {
            var layout = ColumnFit.Layout(_Jobs, null, "Outil", 813);

            Assert.Multiple(() =>
            {
                Assert.That(layout.Shown, Does.Contain("Outil"));
                Assert.That(layout.MinWidth + ColumnFit.Slack, Is.LessThanOrEqualTo(813));
            });
        }

        void State_Matches_ShouldCompareColumnsByValue()
        {
            var state = new ColumnFitState(TaskColumns.Proxmox(true));

            Assert.Multiple(() =>
            {
                Assert.That(state.Matches(TaskColumns.Proxmox(true)), Is.True);
                Assert.That(state.Matches(TaskColumns.Proxmox(false)), Is.False);
            });
        }

        void Style_ShouldGiveTheWidthOfTheColumnAndNothingForTheName()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ColumnFit.Style(_Jobs, "Début"), Is.EqualTo("width:168px"));
                Assert.That(ColumnFit.Style(_Jobs, "Job"), Is.Empty);
            });
        }

        void Layout_WhenAColumnIsUnticked_ShouldGiveItsSpaceBack()
        {
            // Without Requester (150 px): 1,176 px of columns, 1,188 with the margin; Tool no longer has to hide at 1,188 px.
            var layout = ColumnFit.Layout(_Jobs, new HashSet<string> { "Demandeur" }, null, 1188);

            Assert.That(layout.Folded, Is.Empty);
        }

        void TableColumns_ShouldBeWellFormed()
        {
            AssertWellFormed(TableColumns.Nodes);
            AssertWellFormed(TableColumns.Guests);
            AssertWellFormed(TableColumns.Reading);
            // Outdated node script (old integer number → "v1.10.1.1"): 92 px; at 90 px the column cut it off ("… → v1...").
            Assert.That(TableColumns.Nodes.Single(c => c.Title == "Script").Width, Is.GreaterThanOrEqualTo(124));
        }

        void ParseOff_WhenStoredValueIsStale_ShouldKeepOnlyKnownColumnsExceptTheName()
        {
            var off = ColumnFit.ParseOff("Outil|Ancienne colonne|Job| Durée |Outil", _Jobs);

            Assert.That(off, Is.EqualTo(new[] { "Outil", "Durée" }));
        }

        void Layout_WhenTheWidthIsUnknown_ShouldShowEveryColumn() =>
            Assert.That(ColumnFit.Layout(_Jobs, null, null, 0).Shown, Has.Count.EqualTo(9));

        void Layout_WhenSeveralColumnsFold_ShouldListTheMostUsefulFirst() =>
            Assert.That(ColumnFit.Layout(_Jobs, null, null, 1100).Folded, Is.EqualTo(new[] { "Outil", "Demandeur" }));

        void Layout_WhenOnlyTheNameFits_ShouldKeepTheNameAlone() =>
            Assert.That(ColumnFit.Layout(_Jobs, null, null, 100).Shown, Is.EqualTo(new[] { "Job" }));

        void Layout_WhenTheNameColumnIsUnticked_ShouldKeepIt() =>
            Assert.That(ColumnFit.Layout(_Jobs, new HashSet<string> { "Job" }, null, 1400).Shown, Does.Contain("Job"));

        void Layout_WhenThePinnedColumnAlreadyFits_ShouldChangeNothing() =>
            Assert.That(ColumnFit.Layout(_Jobs, null, "Durée", 1400).Shown, Has.Count.EqualTo(9));

        void Layout_WhenThePinnedColumnIsUnticked_ShouldNotBringItBack() =>
            Assert.That(ColumnFit.Layout(_Jobs, new HashSet<string> { "Outil" }, "Outil", 1100).Shown, Does.Not.Contain("Outil"));

        void ParseOff_WhenNothingIsStored_ShouldReturnNothing(string? stored) =>
            Assert.That(ColumnFit.ParseOff(stored, _Jobs), Is.Empty);

        void Serialize_ShouldFollowTheTableOrder() =>
            Assert.That(ColumnFit.Serialize(_Jobs, new HashSet<string> { "Durée", "Outil" }), Is.EqualTo("Outil|Durée"));

        void TaskColumns_Proxmox_WhenNoTarget_ShouldDropOnlyTheTargetColumn() =>
            Assert.That(TaskColumns.Proxmox(true).Select(c => c.Title).Except(TaskColumns.Proxmox(false).Select(c => c.Title)), Is.EqualTo(new[] { "Cible" }));

        void Nodes_WhenOnlineRow_ShouldKeepRoomForThreeMaintenanceButtonsAndArrow() =>
            Assert.That(TableColumns.Nodes[^1].Width, Is.GreaterThanOrEqualTo(170), "icône + compteur + Évacuer + flèche mesurent 151 px, sans marge à 150");

        void TaskColumns_Proxmox_ShouldHaveOneNameColumnAndDistinctRanks(bool showTarget) => AssertWellFormed(TaskColumns.Proxmox(showTarget));

        void TaskColumns_Jobs_ShouldHaveOneNameColumnAndDistinctRanks() => AssertWellFormed(TaskColumns.Jobs);
    }

    private static void AssertWellFormed(IReadOnlyList<FitColumn> columns) =>
        Assert.Multiple(() =>
        {
            Assert.That(columns.Count(c => c.IsFlex), Is.EqualTo(1), "une colonne de nom");
            Assert.That(columns.Select(c => c.Title), Is.Unique);
            Assert.That(columns.Where(c => !c.IsKept).Select(c => c.HideRank), Is.Unique);
            Assert.That(columns.Where(c => c.Locked).All(c => c.HideRank == 0), Is.True);
            Assert.That(columns.Count, Is.LessThanOrEqualTo(16), "les règles « fit-hide-N » de SortableTable.razor.css vont jusqu'à 16");
        });
}
