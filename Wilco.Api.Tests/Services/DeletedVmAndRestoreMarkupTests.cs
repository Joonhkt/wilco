namespace Wilco.Api.Tests.Services;

/// <summary>Page of a deleted VM without redirect, restore dialog in squares; what is checked in the sources.</summary>
[TestFixture]
public sealed class DeletedVmAndRestoreMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("PbsRestoreDialog_WhenSettingTheOptions_ShouldUseThreeTickableSquaresAndKeepTheMacWarningBelow", PbsRestoreDialog_WhenSettingTheOptions_ShouldUseThreeTickableSquaresAndKeepTheMacWarningBelow),
            ("VmDetail_WhenTheDeletionIsLaunchedFromTheSheet_ShouldStayOnItAndShowTheDeletedScreen", VmDetail_WhenTheDeletionIsLaunchedFromTheSheet_ShouldStayOnItAndShowTheDeletedScreen),
            ("PbsRestoreDialog_WhenChoosingWhereToRestore_ShouldOfferTwoSquaresOnOneLine", PbsRestoreDialog_WhenChoosingWhereToRestore_ShouldOfferTwoSquaresOnOneLine),
            ("PickSquare_WhenTickable_ShouldBeACheckboxRatherThanARadio", PickSquare_WhenTickable_ShouldBeACheckboxRatherThanARadio),
            ("GuestLifeTimeline_WhenShownOnBothSheets_ShouldFilterByKindWithIconsAndExportCsv", GuestLifeTimeline_WhenShownOnBothSheets_ShouldFilterByKindWithIconsAndExportCsv));

        void GuestLifeTimeline_WhenShownOnBothSheets_ShouldFilterByKindWithIconsAndExportCsv()
        {
            var timeline = Read("Wilco.Web", "Pages", "Vms", "GuestLifeTimeline.razor");

            Assert.Multiple(() =>
            {
                Assert.That(Read("Wilco.Web", "Pages", "Vms", "GuestGone.razor"), Does.Contain("<GuestLifeTimeline Story=\"_Story\""), "VM supprimée");
                Assert.That(Read("Wilco.Web", "Pages", "Vms", "GuestTasksTab.razor"), Does.Contain("<GuestLifeTimeline Story=\"_Story\" Foldable=\"true\""), "VM en marche, onglet Tâches : liste repliée d'office");
                Assert.That(timeline, Does.Contain("<MultiSelect TValue=\"GuestLifeEntryKind\"").And.Contain("Icon = KindIcon(kind)"), "filtre par famille, chaque famille son icône");
                Assert.That(timeline, Does.Contain("<CsvExportButton").And.Contain("CsvExport.Build(Filtered"), "export CSV de ce qui est filtré");
                Assert.That(timeline, Does.Contain("GuestLifeStoryRules.ListShown").And.Contain("Tout voir ({0})"), "« Tout voir » au-delà de 20");
                Assert.That(timeline, Does.Not.Contain("LoadingSpinner"), "pas de « Chargement »");
            });
        }

        void PbsRestoreDialog_WhenSettingTheOptions_ShouldUseThreeTickableSquaresAndKeepTheMacWarningBelow()
        {
            var markup = Read("Wilco.Web", "Pages", "Pbs", "PbsRestoreDialog.razor");
            var options = markup[markup.IndexOf("id=\"pr-options\"", StringComparison.Ordinal)..];
            options = options[..options.IndexOf("_InPlace && options.Existing is { } target", StringComparison.Ordinal)];

            Assert.Multiple(() =>
            {
                Assert.That(options, Does.Contain("<PickSquares LabelledBy=\"pr-options\" CssClass=\"pr-opt-squares\" Multi>"));
                Assert.That(options.Split("<PickSquare Multi ").Length - 1, Is.EqualTo(4), "trois carrés cochables, plus « Démarrer pendant la copie » pour une VM PBS");
                Assert.That(options, Does.Contain("Icon=\"@(CommandIcons.NicUnplug + \" nic-state-off\")\"").And.Contain("Icon=\"bi-shuffle\"").And.Contain("Icon=\"bi-play-circle\"").And.Contain("Icon=\"bi-lightning-charge\""), "chacun sa petite image");
                Assert.That(options, Does.Not.Contain("type=\"checkbox\""), "plus de cases à la suite");
                Assert.That(options, Does.Contain("Disabled=\"@(StartRefusal is not null)\" DisabledReason=\"@StartRefusal\""), "règle de « Démarrer après » gardée");
                Assert.That(options.IndexOf("</PickSquares>", StringComparison.Ordinal), Is.LessThan(options.IndexOf("Nouvelles cartes réseau pour le système", StringComparison.Ordinal)), "l'avertissement reste dessous");
            });
        }

        void VmDetail_WhenTheDeletionIsLaunchedFromTheSheet_ShouldStayOnItAndShowTheDeletedScreen()
        {
            var markup = Read("Wilco.Web", "Pages", "Vms", "VmDetail.razor");
            var launched = markup[markup.IndexOf("private void OnDeleteLaunched", StringComparison.Ordinal)..];
            launched = launched[..launched.IndexOf("private string LockIcon", StringComparison.Ordinal)];

            Assert.Multiple(() =>
            {
                Assert.That(launched, Does.Not.Contain("NavigateTo"), "plus de redirection vers l'Inventaire");
                Assert.That(launched, Does.Contain("LoadAsync"), "la fiche se relit jusqu'à la disparition de la VM");
                Assert.That(markup, Does.Contain("DatacenterId=\"@DatacenterId\" VmId=\"VmId\" Deletion=\"_Deletion\" OnRestored=\"LoadAsync\"/>").And.Contain("<GuestGone @key="), "l'écran « VM supprimée » existant, recréé pour une autre VM supprimée");
                Assert.That(markup, Does.Not.Contain("NotFound && _Guest is null)\n                _Deletion"), "une VM qui disparaît sous les yeux passe aussi à l'écran supprimée");
                Assert.That(markup, Does.Contain("(_Guest, _LockTask, _LockProgress, _PowerTask) = (null, null, null, null)"), "la fiche est vidée quand la VM disparaît");
            });
        }

        void PbsRestoreDialog_WhenChoosingWhereToRestore_ShouldOfferTwoSquaresOnOneLine()
        {
            var markup = Read("Wilco.Web", "Pages", "Pbs", "PbsRestoreDialog.razor");

            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Contain("<PickSquares LabelledBy=\"pr-place\" Inline>"), "deux carrés à la suite");
                Assert.That(markup, Does.Contain("Name=\"@T(\"Reprendre sa place\")\"").And.Contain("Name=\"@T(\"Nouvelle VM\")\""));
                Assert.That(markup, Does.Contain("Disabled=\"@(SamePlaceRefusal is not null)\" DisabledReason=\"@SamePlaceRefusal\""), "grisé avec sa raison");
                Assert.That(markup, Does.Contain("id=\"pr-vmid\""), "le n° de la nouvelle VM à côté");
                Assert.That(markup, Does.Not.Contain("Vers une nouvelle VM"), "plus de libellé qui prête à confusion");
                Assert.That(markup, Does.Not.Contain("name=\"pr-mode\""), "plus de boutons radio");
            });
        }

        void PickSquare_WhenTickable_ShouldBeACheckboxRatherThanARadio()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Read("Wilco.Web", "Shared", "Components", "Proxmox", "PickSquare.razor"), Does.Contain("role=\"@(Multi ? \"checkbox\" : \"radio\")\""));
                Assert.That(Read("Wilco.Web", "Shared", "Components", "Proxmox", "PickSquares.razor"), Does.Contain("role=\"@(Multi ? \"group\" : \"radiogroup\")\""));
            });
        }
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path])).Replace("\r\n", "\n", StringComparison.Ordinal);
}
