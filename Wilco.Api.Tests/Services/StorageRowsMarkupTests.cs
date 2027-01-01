namespace Wilco.Api.Tests.Services;

/// <summary>
///     Storage tab of a datacenter: buttons at the end of each line, "Remove" dialog never empty, and block loading
///     spinner in the steps of the Tools wizard ("Source storage": at least 40 px).
/// </summary>
[TestFixture]
public sealed class StorageRowsMarkupTests
{
    private static string Source(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", .. parts]));

    [Test]
    public void StorageRows_WhenTheUserCanManage_ShouldOfferEditTogglePurgeAndRemoveOnTheRight()
    {
        var tab = Source("Pages", "Datacenters", "DatacenterStoragesTab.razor");
        var actions = Source("Pages", "Datacenters", "StorageRowActions.razor");
        var menu = actions[actions.IndexOf("vm-more-menu", StringComparison.Ordinal)..];

        Assert.Multiple(() =>
        {
            Assert.That(tab, Does.Contain("<StorageRowActions").And.Contain("OnRowContextMenu"), "boutons à droite, clic droit gardé");
            Assert.That(tab, Does.Contain("enable: disabled"), "Activer ou Désactiver : la fenêtre Modifier, case basculée");
            Assert.That(actions, Does.Contain("bi-pencil").And.Contain("bi-power").And.Contain("bi-three-dots").And.Contain("placeFixedMenu"));
            Assert.That(menu.IndexOf("Purger", StringComparison.Ordinal), Is.LessThan(menu.IndexOf("Retirer de Proxmox", StringComparison.Ordinal)),
                "Retirer en dernier");
            Assert.That(menu, Does.Contain("ActionTones.Css(ActionTone.Red)"), "Retirer en rouge");
        });
    }

    [Test]
    public void StorageRemoveDialog_WhileTheUsageIsRead_ShouldShowTheLoaderAndNeverAnEmptyWindow()
    {
        var dialog = Source("Pages", "Datacenters", "StorageRemoveDialog.razor");

        Assert.That(dialog, Does.Contain("<LoadingSpinner ShowMessage=\"true\" Message=\"@T(\"Vérification de l'usage\")\"/>")
            .And.Contain("Aucune VM ni conteneur ne l'utilise : seule la déclaration est retirée, les données restent"));
    }

    [Test]
    public void GuestCdrom_WhenTheGuestIsATemplate_ShouldStillOfferEjectAndInsert()
    {
        // A template must also be able to eject a CD.
        var cdrom = Source("Pages", "Vms", "GuestCdromDialog.razor");

        Assert.That(cdrom, Does.Not.Contain("IsTemplate").And.Contain("SetCdromAsync"));
        Assert.That(Source("Pages", "Vms", "GuestVolumeRemoveDialog.razor"), Does.Not.Contain("IsTemplate").And.Contain("SetCdromAsync"));
        var rows = Source("Pages", "Vms", "GuestDisksDialog.razor");
        Assert.That(rows, Does.Match(@"IReadOnlyList<GuestDisk> Cds => !IsContainer && Guest\.Allows\(Capabilities\.VmConfig\) \?"), "the CDs of a template are listed too");
    }

    [Test]
    public void ToolsWizard_WhileAStepLoads_ShouldUseTheBlockLoader()
    {
        var tools = Source("Pages", "Tools", "ToolsPage.razor");
        var steps = tools[tools.IndexOf("Step 1: the datacenters", StringComparison.Ordinal)..tools.IndexOf("tw-parallel", StringComparison.Ordinal)];

        Assert.That(steps, Does.Not.Contain("<LoadingSpinner Inline"), "règle PO : au moins 40 px pendant le chargement d'une étape");
    }
}
