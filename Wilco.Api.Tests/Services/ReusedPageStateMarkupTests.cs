namespace Wilco.Api.Tests.Services;

/// <summary>
///     Pages reused for another object (same component, other parameters): nothing of the previous object remains; failed reads:
///     the error is stated, never an empty screen or default values shown as if read.
/// </summary>
[TestFixture]
public sealed class ReusedPageStateMarkupTests
{
    private static string Source(params string[] parts) => File.ReadAllText(Path.Combine([RepositoryFiles.RepositoryRoot(), .. parts]));

    private static string Web(params string[] parts) => Source(["Wilco.Web", .. parts]);

    [Test]
    public void RightsPage_WhenTheAddressChanges_ShouldReadItAgain()
    {
        var page = Web("Pages", "Rights", "RightsPage.razor.cs");
        var parameters = page[page.IndexOf("protected override async Task OnParametersSetAsync()", StringComparison.Ordinal)..];

        Assert.That(parameters, Does.Contain("OpenRequestAsync()").And.Contain("RevocationToken").And.Contain("Account"),
            "lien de la cloche, du mail ou d'une personne suivi sur la même page");
    }

    [Test]
    public void RightsPage_WhenAReadFails_ShouldShowItsError()
    {
        var page = Web("Pages", "Rights", "RightsPage.razor.cs");

        Assert.That(page, Does.Contain("datacenters.Error").And.Contain("clients.Error").And.Contain("people.Error").And.Contain("revocations.Error")
            .And.Contain("objectGroups.Error"), "chaque lecture de la page compte dans le bandeau d'erreur");
    }

    [Test]
    public void MaintenanceWizard_WhenTheNodeChanges_ShouldForgetTheDestructiveChoices() =>
        Assert.That(Web("Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor.cs"),
            Does.Contain("(_UpdateMode, _NonMigratable, _DeleteSnapshots, _Parallelism, _LocalParallelism) = (null, MaintenanceNonMigratable.Cancel, false, 0, 0);"),
            "« supprimer les snapshots » ne suit jamais d'un nœud à l'autre");

    [Test]
    public void VmDetail_WhenAnotherVmOpens_ShouldForgetThePackagesOfThePrevious() =>
        Assert.That(Web("Pages", "Vms", "VmDetail.razor.cs"), Does.Contain("(_Packages, _PackagesError, _DistOffer, _Software) = (null, null, null, null);"));

    [Test]
    public void Inventory_WhenTheSelectionChangesDatacenter_ShouldReloadTheBackupDefaults() =>
        Assert.That(Web("Pages", "Vms", "VmInventory.Actions.razor.cs") + Web("Pages", "Vms", "VmInventory.Loading.razor.cs"),
            Does.Contain("_BackupDefaultsFor"), "défauts de sauvegarde liés au datacenter de la sélection");

    [Test]
    public void VulnerabilitiesReport_WhenTheAddressChanges_ShouldFollowVmAndDatacenter()
    {
        var report = Web("Pages", "Reports", "VulnerabilitiesReport.razor.cs");

        Assert.That(report, Does.Contain("[SupplyParameterFromQuery(Name = \"vm\")]").And.Contain("[SupplyParameterFromQuery(Name = \"dc\")]"));
    }

    [Test]
    public void DockerHost_WhenAnotherHostOpens_ShouldForgetThePreviousDatacenter() =>
        Assert.That(Web("Pages", "Docker", "DockerHostPage.razor"), Does.Contain("(_Host, _Read, _Error, _Disk, _Datacenter) = (null, null, null, null, null);"));

    [Test]
    public void ReportMail_WhenTheSettingsReadFails_ShouldShowError() =>
        Assert.That(Web("Pages", "Settings", "ReportMailPage.razor.cs"), Does.Contain("if (!settings.Success)"), "jour, heure et destinataires jamais montrés par défaut");

    [Test]
    public void Trash_WhenTheReadFails_ShouldNotSayItIsEmpty()
    {
        var page = Web("Pages", "Corbeille", "TrashPage.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Not.Contain("_Items = response.Data ?? [];"), "la liste n'est vidée que par une lecture réussie");
            Assert.That(page, Does.Contain("<ApiErrorAlert Error=\"_Error\" OnRetry=\"LoadAsync\"/>"));
        });
    }

    [Test]
    public void SdnAlsoOn_WhenTheSdnReadFails_ShouldSaySoInsteadOfReading() =>
        Assert.That(Web("Pages", "Sdn", "SdnNewVnetDialog.razor"), Does.Contain("also.ReadError"), "« Lecture du SDN » ne reste pas sans fin");

    [Test]
    public void NodeDevices_WhenMappingCreationIsGreyed_ShouldGiveTheRealCause()
    {
        var tab = Web("Pages", "Datacenters", "NodeDevicesTab.razor");

        Assert.Multiple(() =>
        {
            Assert.That(tab, Does.Contain("NodeDeviceRules.MappingRefusal("));
            Assert.That(tab, Does.Not.Contain("(await _Api.GetHardwareMappingsAsync(Detail.Datacenter.Id)).Data;"), "erreur de lecture gardée");
        });
    }

    [Test]
    public void RevertDecision_WhenTheBellFails_ShouldKeepTheOriginalError()
    {
        var revocations = Source("Wilco.Api", "Services", "RightsService.Revocations.cs").ReplaceLineEndings("\n");
        var start = revocations.IndexOf("private async Task RevertDecisionAsync", StringComparison.Ordinal);
        var body = revocations[start..revocations.IndexOf("\n    }\n", start, StringComparison.Ordinal)];

        Assert.That(body, Does.Contain("try\n        {\n            await BellChangedAsync();").And.Contain("catch (Exception"),
            "la cloche ne remplace jamais le refus du rejeu");
    }

    [Test]
    public void Confirm_WhenReplayThrows_ShouldRevertToPending()
    {
        var revocations = Source("Wilco.Api", "Services", "RightsService.Revocations.cs");

        Assert.Multiple(() =>
        {
            Assert.That(revocations, Does.Contain("await ReplayAsync(db, request, assignment, user, CancellationToken.None)"), "page fermée : le rejeu va au bout");
            Assert.That(revocations, Does.Contain("catch (Exception)\n            {\n                await RevertDecisionAsync(").Or.Contain("catch (Exception)\r\n            {\r\n                await RevertDecisionAsync("),
                "toute panne remet la demande en attente");
        });
    }
}
