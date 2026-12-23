namespace Wilco.Api.Tests.Services;

/// <summary>
///     Markup guards for fixed minor defects, so that they do not come back.
/// </summary>
public sealed partial class HouseRulesMarkupTests
{
    [Test]
    public void GuestAgentPage_WhenRead_ShouldFollowTheListCharter()
    {
        var page = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Tools", "GuestAgentPage.razor"));
        var css = Source("Wilco.Web", "Pages", "Tools", "GuestAgentPage.razor.css");
        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("class=\"ag-dot\""), "titre de page avec son point final coloré comme les autres pages");
            Assert.That(css, Does.Contain("table-layout: fixed"), "colonnes de largeur fixe : les tableaux des groupes s'alignent");
            Assert.That(css, Does.Contain("font-size: .85rem"), "texte à la taille de l'Inventaire");
            Assert.That(Occurrences(page, "class=\"ag-check\""), Is.EqualTo(2), "la colonne de case existe dans chaque groupe (vide hors du premier)");
        });
    }

    [Test]
    public void DetachDiskDialog_WhenDeleteChosen_ShouldNotSayNothingIsDeleted()
    {
        var dialog = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms", "GuestDetachDiskDialog.razor"));
        var intro = dialog[..dialog.IndexOf("dtd-choices", StringComparison.Ordinal)];
        Assert.That(intro, Does.Contain("@if (_Delete)").And.Contain("détruit le volume"), "défaut 14 : l'intro suit le choix « Détacher et supprimer »");
    }

    [Test]
    public void EditDiskDialog_WhenRead_ShouldPointToRealButtonsAndAgreeTheVerb()
    {
        var dialog = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms", "GuestEditDiskDialog.razor"));
        Assert.Multiple(() =>
        {
            Assert.That(dialog, Does.Not.Contain("« Agrandir »"), "défaut 11 : aucun bouton Agrandir n'existe, la taille se change dans « Modifier les ressources »");
            Assert.That(dialog, Does.Contain("ne s'applique qu'au prochain démarrage").And.Contain("ne s'appliquent qu'au prochain démarrage"), "défaut 6 : verbe accordé");
        });
    }

    [Test]
    public void CpuRamDialog_WhenRead_ShouldEditOnlyCpuAndRamInItsOwnWindow()
    {
        var dialog = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms", "GuestCpuRamDialog.razor"));
        var card = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms", "GuestConfigCard.razor"));
        var css = Source("Wilco.Web", "Pages", "Vms", "GuestConfigCard.razor.css");
        var cpuTile = card[card.IndexOf("config-box-title\"><i class=\"bi bi-cpu\"", StringComparison.Ordinal)..card.IndexOf("bi bi-device-hdd", StringComparison.Ordinal)];
        Assert.Multiple(() =>
        {
            Assert.That(dialog, Does.Contain("<OperationTargetCard").And.Contain("RunInFormAsync").And.Contain("OnClick=\"ApplyAsync\""), "cible, armement et bouton Appliquer dans la fenêtre");
            Assert.That(dialog, Does.Not.Contain("ConfirmDialogRequest").And.Not.Contain("_Runner.RunAsync("), "aucune confirmation par-dessus");
            Assert.That(dialog, Does.Not.Contain("Disques").And.Not.Contain("Réseau").And.Not.Contain("Services"), "ni disques, ni réseau, ni services");
            Assert.That(card, Does.Contain("<GuestCpuRamDialog"), "le crayon de la tuile CPU et RAM ouvre la fenêtre");
            Assert.That(cpuTile, Does.Not.Contain("<input"), "la tuile CPU et RAM ne se modifie plus en place");
            Assert.That(css, Does.Not.Contain("editing .config-box {").And.Contain("editing .config-box:not(.config-cpuram)"), "pas d'encadré bleu autour de la tuile CPU et RAM");
        });
    }

    [Test]
    public void VmHeader_WhenTheNameColumnIsNarrow_ShouldFlowTheRestOnTheFullWidth()
    {
        var page = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms", "VmDetail.razor"));
        var css = Source("Wilco.Web", "Pages", "Vms", "VmDetail.razor.css");
        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("class=\"vm-title-line\"").And.Contain("class=\"vm-head-sub\""), "nom seul sur la première ligne, le reste dans un bloc à part");
            Assert.That(css, Does.Contain(".vm-head-top > .sheet-identity { display: contents; }"), "l'identité n'est plus une colonne étroite");
            Assert.That(css, Does.Contain(".vm-head-sub { display: flex; flex: 1 1 100%; flex-wrap: wrap;"), "pastilles côte à côte sur toute la largeur de l'en-tête");
        });
    }

    [Test]
    public void RebootDialog_WhenTheLastChangeIsKept_ShouldClose()
    {
        var dialog = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms", "GuestRebootDialog.razor"));
        Assert.That(dialog, Does.Contain("left == 0").And.Contain("_Dialog.CloseAsync"), "défaut 8 : plus rien en attente, la fenêtre se ferme au lieu de rester vide");
    }

    [Test]
    public void DockerPages_WhenTheHostVmIsStopped_ShouldOfferStartNotAFailure()
    {
        var page = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Docker", "DockerPage.razor"));
        var host = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Docker", "DockerHostPage.razor"));
        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("StartHostAsync"), "défaut 13 : « Démarrer » sur la page Docker");
            Assert.That(host, Does.Contain("StartHostAsync"), "défaut 13 : « Démarrer » sur la page de l'hôte");
            Assert.That(Source("Wilco.Web", "Pages", "Docker", "DockerPage.razor.cs"), Does.Contain("DockerDatacenterRules.IsFailure"), "une VM arrêtée n'est pas comptée en échec");
        });
    }
}
