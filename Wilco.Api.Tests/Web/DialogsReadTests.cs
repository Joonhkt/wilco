using System.Text.RegularExpressions;

using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Windows of Ceph, datacenters, clients and Docker: like those of Health, a window closed then
///     reopened right away on another object never receives the reading of the first one (its data under the title of the second, sometimes
///     with an armed action); each reading made on opening is followed by this check.
/// </summary>
[TestFixture]
public sealed partial class DialogsReadTests
{
    [TestCase("Ceph", "CephAlertsDialog.razor")]
    [TestCase("Ceph", "CephDestroyDialog.razor")]
    [TestCase("Ceph", "CephFsCreateDialog.razor")]
    [TestCase("Ceph", "CephPauseDialog.razor")]
    [TestCase("Ceph", "CephPoolCreateDialog.razor")]
    [TestCase("Ceph", "CephOsdBatchDialog.razor")]
    [TestCase("Datacenters", "StorageEditDialog.razor")]
    [TestCase("Datacenters", "StoragePurgeDialog.razor")]
    [TestCase("Datacenters", "StorageRemoveDialog.razor")]
    [TestCase("Datacenters", "StorageAddDialog.razor")]
    [TestCase("Datacenters", "NodeSmartDialog.razor")]
    [TestCase("Datacenters", "ClusterPowerDialog.razor")]
    [TestCase("Datacenters", "CorosyncLinkDialog.razor")]
    [TestCase("Datacenters", "HardwareMappingDialog.razor")]
    [TestCase("Datacenters", "BackupJobDialog.razor")]
    [TestCase("Clients", "ClientBilanDialog.razor")]
    [TestCase("Clients", "ClientCatalogDialog.razor")]
    [TestCase("Docker", "DockerCopyDialog.razor")]
    public void ShowAsync_WhenTheDialogIsReopened_ShouldDropThePreviousRead(string folder, string dialog)
    {
        var source = Source(folder, dialog);
        var show = ShowBody().Match(source).Value;

        Assert.Multiple(() =>
        {
            Assert.That(show, Is.Not.Empty, "ShowAsync introuvable");
            Assert.That(show, Does.Contain("var ct = _Reads.Renew();"), "la lecture de l'ouverture d'avant est abandonnée");
            Assert.That(show.IndexOf("_Reads.Renew();", StringComparison.Ordinal), Is.LessThan(show.IndexOf("await ", StringComparison.Ordinal)),
                "avant toute lecture");
            Assert.That(source, Does.StartWith("@implements IDisposable"));
            Assert.That(source, Does.Contain("_Reads.Dispose();"));
        });
    }

    [TestCase("Ceph", "CephAlertsDialog.razor", "GetCephAlertsAsync", 1)]
    [TestCase("Ceph", "CephDestroyDialog.razor", "GetCephDestroyPlanAsync", 1)]
    [TestCase("Ceph", "CephFsCreateDialog.razor", "GetCephCreatePlanAsync", 1)]
    [TestCase("Ceph", "CephPauseDialog.razor", "GetCephPauseAsync", 1)]
    [TestCase("Ceph", "CephPoolCreateDialog.razor", "GetCephCreatePlanAsync", 1)]
    [TestCase("Ceph", "CephOsdBatchDialog.razor", "GetCephSetupPlanAsync", 1)]
    [TestCase("Datacenters", "StorageEditDialog.razor", "GetStorageEditAsync", 1)]
    [TestCase("Datacenters", "StoragePurgeDialog.razor", "GetStoragePurgeAsync", 1)]
    [TestCase("Datacenters", "StorageRemoveDialog.razor", "GetStorageRemovalAsync", 1)]
    [TestCase("Datacenters", "StorageAddDialog.razor", "GetPbsServersAsync", 1)]
    [TestCase("Datacenters", "StorageAddDialog.razor", "GetStorageScanAsync", 2)]
    [TestCase("Datacenters", "StorageAddDialog.razor", "GetNfsExportsAsync", 1)]
    [TestCase("Datacenters", "StorageAddDialog.razor", "GetCifsSharesAsync", 1)]
    [TestCase("Datacenters", "StorageAddDialog.razor", "GetPbsFingerprintAsync", 1)]
    [TestCase("Datacenters", "NodeSmartDialog.razor", "GetNodeSmartAsync", 1)]
    [TestCase("Datacenters", "ClusterPowerDialog.razor", "GetClusterPowerAsync", 1)]
    [TestCase("Datacenters", "CorosyncLinkDialog.razor", "GetCorosyncLinksAsync", 1)]
    [TestCase("Datacenters", "HardwareMappingDialog.razor", "GetHardwareMappingsAsync", 1)]
    [TestCase("Datacenters", "BackupJobDialog.razor", "GetDatacenterBackupsAsync", 1)]
    [TestCase("Clients", "ClientBilanDialog.razor", "GetClientHistoryAsync", 1)]
    [TestCase("Clients", "ClientCatalogDialog.razor", "GetClientCatalogTemplatesAsync", 1)]
    [TestCase("Clients", "ClientCatalogDialog.razor", "GetClientCatalogProposalsAsync", 1)]
    [TestCase("Docker", "DockerCopyDialog.razor", "GetDockerFilesAsync", 1)]
    public void Read_WhenItWasReplaced_ShouldPaintNothing(string folder, string dialog, string read, int reads)
    {
        var guarded = Regex.Count(Source(folder, dialog), $@"await _Api\.{read}\([^\n]*\);\r?\n(\s+_Busy = false;\r?\n)?\s+if \(ct\.IsCancellationRequested\)\s+return;");

        Assert.That(guarded, Is.EqualTo(reads), $"chaque lecture {read} est suivie du contrôle « lecture remplacée »");
    }

    [Test]
    public void ShowAsync_WhenTheHardwareMappingDialogOpens_ShouldReadTheNodesTogether()
    {
        var show = ShowBody().Match(Source("Datacenters", "HardwareMappingDialog.razor")).Value;

        Assert.Multiple(() =>
        {
            Assert.That(show, Does.Contain("await Task.WhenAll(Nodes.Select(async n =>"), "un nœud après l'autre : N lectures en file");
            Assert.That(show, Does.Not.Contain("_Devices[n] ="), "le dictionnaire de la fenêtre rouverte n'est jamais rempli par l'ancienne lecture");
        });
    }

    [Test]
    public void LoadSedAsync_WhenTwoReadsShareANodeName_ShouldNotThrow()
    {
        var source = Source("Ceph", "CephOsdBatchDialog.razor");

        Assert.That(source, Does.Not.Contain("reads.ToDictionary(r => r.Node"), "un nom de nœud en double levait une exception dans la fenêtre");
    }

    [Test]
    public void OnClose_WhenTheDockerCopyDialogCloses_ShouldForgetTheEnvFile()
    {
        var close = CloseBody().Match(Source("Docker", "DockerCopyDialog.razor")).Value;

        Assert.That(close, Does.Contain("_Files) = (null, null, null, null)").And.Contain("_Values = new").And.Contain("_Reads.Cancel();"),
            "le .env lu (ses secrets) ne reste pas dans la fenêtre fermée");
    }

    private static string Source(string folder, string dialog) => File.ReadAllText(Path.Combine(DemoCompose.Root, "Wilco.Web", "Pages", folder, dialog));

    [GeneratedRegex(@"public async Task ShowAsync\(.*?\r?\n    }\r?\n", RegexOptions.Singleline)]
    private static partial Regex ShowBody();

    [GeneratedRegex(@"private void OnClose\(\).*?\r?\n    }\r?\n", RegexOptions.Singleline)]
    private static partial Regex CloseBody();
}
