using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Guards of the Backups and PBS pages: screen actions that a service test does not replay (the component source must carry the countermeasure).
///     Each guard reads the component source.
/// </summary>
[TestFixture]
public sealed class BackupsPbsPagesGuardTests
{
    private static string Web(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", .. path]));

    private static string Body(string source, string signature)
    {
        var at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.That(at, Is.GreaterThan(-1), signature + " introuvable");
        var next = Regex.Match(source[(at + signature.Length)..], @"\r?\n    (private|protected|public|internal)[^\r\n]*\(");
        return next.Success ? source.Substring(at, signature.Length + next.Index) : source[at..];
    }

    [Test]
    public void BackupJobDialog_KeepHourlyZero_DisablesSaveAndShowsTranslatedMessage()
    {
        var source = Web("Pages", "Datacenters", "BackupJobDialog.razor");
        var save = Regex.Match(source, @"<button[^>]*btn-primary[^>]*disabled=""@\(([^""]*)\)""[^>]*SaveAsync").Groups[1].Value;

        Assert.Multiple(() =>
        {
            Assert.That(save, Is.EqualTo("!CanSave"));
            Assert.That(source, Does.Match(@"bool CanSave => [^;]*\bKeepError is null\b"), "Enregistrer reste grisé tant que la rétention est refusée");
            Assert.That(source, Does.Contain("Messages.Validation_BackupKeep"), "message de la ressource traduite, jamais la clé brute");
            Assert.That(File.ReadAllText(Path.Combine(RepositoryRoot(), "Entities", "Resources", "Messages.en.resx")), Does.Contain("name=\"Validation_BackupKeep\""));
        });
    }

    [Test]
    public void DatacenterBackupsTab_SummaryWhenOnlyKeepHourly_ShouldMentionHours()
    {
        var summary = Body(Web("Pages", "Datacenters", "DatacenterBackupsTab.razor"), "private static string JobSummary(BackupJobDto job)");

        Assert.That(summary, Does.Match(@"job\.KeepHourly is > 0 \? Words\.N\(job\.KeepHourly\.Value, T\(""heure""\), T\(""heures""\)\)"));
    }

    [Test]
    public void HostRestoreDialog_CopyLabel_ShouldBeTheOneOfTheCard()
    {
        var label = Body(Web("Pages", "Datacenters", "HostRestoreDialog.razor"), "private static string CopyLabel(DateTimeOffset time)");

        Assert.Multiple(() =>
        {
            Assert.That(label, Does.Contain("HostBackupRules.CopyDay(time, DateTimeOffset.Now, TimeZoneInfo.Local)"));
            Assert.That(label, Does.Not.Contain("cette nuit"), "le jour n'est plus calculé en dur dans la fenêtre");
        });
    }

    [Test]
    public void PbsDetail_BulkActionOnSecondDatastore_ShouldStayOnIt()
    {
        var pick = Body(Web("Pages", "Pbs", "PbsDetail.razor"), "private void PickGroups(PbsGroupAction action)");

        Assert.That(pick, Does.Contain("CurrentTab == \"content\"").And.Contain("ContentHref(ContentStore(overview), null)"));
    }

    [Test]
    public void PbsDetail_GroupsJobWhenFinished_ShouldReloadContents()
    {
        var source = Web("Pages", "Pbs", "PbsDetail.razor");
        var handler = Body(source, "private void OnJobUpdated(JobDto job)");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("_Hub.JobUpdated += OnJobUpdated;").And.Contain("_Hub.JobUpdated -= OnJobUpdated;"));
            Assert.That(handler, Does.Contain("ToolIds.PbsGroups").And.Contain("job.DatacenterId != Id").And.Contain("!job.IsFinished"));
            Assert.That(handler, Does.Contain("LoadContentsAsync(Id, true)"));
        });
    }

    [Test]
    public void PbsJobDialog_NamespaceWhenChanged_ShouldRecomputePreview()
    {
        var source = Web("Pages", "Pbs", "PbsJobDialog.razor");

        Assert.That(source, Does.Match(@"@bind=""_Ns""\s+@bind:event=""oninput""\s+@bind:after=""PreviewAsync"""));
    }

    [Test]
    public void PbsNamespaceDialog_TreeWhenNamespaceHasDashSibling_ShouldNestUnderParent() =>
        Assert.That(Web("Pages", "Pbs", "PbsNamespaceDialog.razor"), Does.Contain("PbsConfigRules.NamespaceTree(store.Namespaces)"));

    [Test]
    public void PbsRemoteDialog_HostChangedAfterRead_ShouldClearFingerprint()
    {
        var forget = Body(Web("Pages", "Pbs", "PbsRemoteDialog.razor"), "private void ForgetFingerprint()");

        Assert.That(forget, Does.Contain("_Fingerprint = \"\"").And.Contain("_Read = null"));
    }

    [Test]
    public void PbsRestoreDialog_TakeFreeVmIdWhenSamePlace_ShouldSwitchToNewVm()
    {
        var take = Body(Web("Pages", "Pbs", "PbsRestoreDialog.razor"), "private void TakeFreeVmId()");

        Assert.That(take.IndexOf("ChooseNewVm();", StringComparison.Ordinal), Is.InRange(0, take.IndexOf("_NewVmId", StringComparison.Ordinal)));
    }

    [Test]
    public void PbsSyncPairDialog_EndpointWhenNoExplicitPort_ShouldMatchApiEndpoint()
    {
        var source = Web("Pages", "Pbs", "PbsSyncPairDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("PbsContentRules.ApiEndpoint(url)?.Host").And.Contain("PbsContentRules.ApiEndpoint(url)?.Port"));
            Assert.That(source, Does.Not.Contain("IsDefaultPort"));
        });
    }

    [Test]
    public void BackupPlannerPage_JobsCsvWhenTheJobHasAComment_ShouldExportTheDatacenterName()
    {
        var csv = Body(Web("Pages", "Tools", "BackupPlannerPage.razor.cs"), "private string BuildJobsCsv()");

        Assert.Multiple(() =>
        {
            Assert.That(csv, Does.Contain("T(\"Datacenter\"), j => DatacenterName(j.DatacenterId)"));
            Assert.That(csv, Does.Not.Contain("SubOf"), "SubOf donne la cible quand la sauvegarde a un commentaire");
        });
    }

    [Test]
    public void BackupPlannerPage_FailedOnlyFilterIsResetWhenSwitchingDatacenterOrOpeningAHistory()
    {
        var source = Web("Pages", "Tools", "BackupPlannerPage.razor.cs");

        Assert.Multiple(() =>
        {
            Assert.That(Body(source, "private void SelectDatacenter(string? id)"), Does.Contain("_FailedOnly = false;"));
            Assert.That(Body(source, "private void ShowHistory(BackupPlannerJobDto job)"), Does.Contain("_FailedOnly").And.Contain("false"));
        });
    }

    [Test]
    public void GuestBackupFilesDialog_LateAnswerIsIgnoredAndEnterSearchesOnce()
    {
        var source = Web("Pages", "Vms", "GuestBackupFilesDialog.razor");
        var search = Body(source, "private async Task SearchAsync()");
        var load = Body(source, "private async Task<IReadOnlyList<BackupFileEntry>?> LoadAsync(string path, string volId)");

        Assert.Multiple(() =>
        {
            Assert.That(search, Does.Contain("var seq = ++_SearchSeq;").And.Contain("if (seq != _SearchSeq)"), "réponse de recherche périmée ignorée");
            Assert.That(search.IndexOf("if (_Searching && _SearchKey == key)", StringComparison.Ordinal), Is.GreaterThan(-1), "la même recherche n'est pas relancée");
            Assert.That(load, Does.Contain("var load = _Load;").And.Contain("if (load == _Load)"), "erreur d'un autre dossier non montrée");
            Assert.That(Body(source, "private async Task OpenFolderAsync(string path)"), Does.Contain("_SearchSeq++;"));
        });
    }

    [Test]
    public void BackupJobAddDialog_AddGuests_ShouldKeepTheCurrentSelection()
    {
        var source = Web("Shared", "Components", "Proxmox", "BackupJobAddDialog.razor");
        var save = Body(source, "private async Task<ApiResponse<BackupJobsDto>> SaveCurrentAsync(string jobId)");

        Assert.Multiple(() =>
        {
            Assert.That(save.IndexOf("GetBackupJobsAsync", StringComparison.Ordinal), Is.InRange(0, save.IndexOf("WithGuests(current", StringComparison.Ordinal)));
            Assert.That(Body(source, "private async Task AddAsync()"), Does.Contain("SaveCurrentAsync(job.Id)").And.Not.Contain("WithGuests(job,"));
        });
    }

    [Test]
    public void PbsDetail_BulkActionChosen_ShouldBeTakenIntoAccountInTheContent()
    {
        var pick = Body(Web("Pages", "Pbs", "PbsDetail.razor"), "private void PickGroups(PbsGroupAction action)");
        var panel = Web("Pages", "Pbs", "PbsContentPanel.razor");

        Assert.Multiple(() =>
        {
            Assert.That(pick, Does.Contain("groups={action.ToString().ToLowerInvariant()}"), "l'action choisie voyage dans l'adresse");
            Assert.That(Web("Pages", "Pbs", "PbsDetail.razor"), Does.Contain("Name = \"groups\"").And.Contain("InitialAction=\"@GroupsQuery\""));
            Assert.That(panel, Does.Contain("public string? InitialAction").And.Contain("InitialActionLabel is { } pickedAction"));
        });
    }
}
