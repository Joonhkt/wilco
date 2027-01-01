using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Controllers;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Files of a PBS backup, against the fake Proxmox: browse (disks, partitions, folders), encrypted
///     partition refused in clear, search in subfolders, download of a file, a folder and a selection as .zip
///     (traced under a number), restore into the VM by the guest agent ("alongside" by default, "in place" with the current one kept, reread),
///     backup of another VM refused, arming required in production.
/// </summary>
[TestFixture]
public sealed class BackupFilesIntegrationTests
{
    private const int VmId = 101;

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private string _Volume = "";
    private string _Base = "";

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory();

    // One API per class: database reset and fake Proxmox rebuilt before each test, without restart.
    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [TearDown]
    public void TearDown()
    {
        _Client?.Dispose();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    private async Task StartAsync(bool windows, DatacenterProtection protection = DatacenterProtection.Test)
    {
        await _Factory.InitializeFakePveAsync();
        if (windows)
            _Factory.FakePveState.SetOsType(VmId, "win11");
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, protection);
        _Base = $"/api/datacenters/{dc.Id}/guests/{VmId}/backup-files";
        var backups = await GetAsync<GuestBackupsDto>($"/api/datacenters/{dc.Id}/guests/{VmId}/backups");
        _Volume = backups.Backups.First(BackupFileRules.IsBrowsable).VolId;
    }

    private string List(string path) => $"{_Base}?volume={Uri.EscapeDataString(_Volume)}&path={Uri.EscapeDataString(path)}";

    [Test]
    public async Task List_WhenAWindowsBackupIsBrowsed_ShouldShowDisksPartitionsAndFoldersAndRefuseTheEncryptedOne()
    {
        await StartAsync(windows: true);

        var root = await GetAsync<BackupFileListDto>(List("/"));
        var partitions = await GetAsync<BackupFileListDto>(List("/drive-scsi0.img.fidx/part"));
        var wwwroot = await GetAsync<BackupFileListDto>(List("/drive-scsi0.img.fidx/part/2/inetpub/wwwroot"));
        var encrypted = await _Client.GetAsync(List("/drive-scsi1.img.fidx/part/1"));
        var encryptedBody = await encrypted.Content.ReadFromJsonAsync<ApiResponse<BackupFileListDto>>(ApiFactory.Json);
        var traversal = await _Client.GetAsync(List("/drive-scsi0.img.fidx/../x"));

        Assert.Multiple(() =>
        {
            Assert.That(root.Entries.Select(e => (e.Name, e.Kind)),
                Is.EqualTo(new[] { ("drive-scsi0.img.fidx", BackupFileKind.Disk), ("drive-scsi1.img.fidx", BackupFileKind.Disk) }));
            Assert.That(partitions.Entries.Select(e => e.Kind), Is.All.EqualTo(BackupFileKind.Partition));
            Assert.That(wwwroot.Entries.Single(e => e.Name == "web.config"),
                Has.Property(nameof(BackupFileEntry.Kind)).EqualTo(BackupFileKind.File).And.Property(nameof(BackupFileEntry.Size)).GreaterThan(4000));
            Assert.That(wwwroot.Entries.Single(e => e.Name == "images").Kind, Is.EqualTo(BackupFileKind.Directory));
            Assert.That(wwwroot.Entries.All(e => e.Modified is not null), Is.True);
            Assert.That(encrypted.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(encryptedBody!.Error?.Code, Is.EqualTo(ApiErrorCodes.BackupFilesUnreadable));
            Assert.That(encryptedBody.Error?.Message, Does.Contain("nouvelle VM"));
            Assert.That(traversal.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    [Test]
    public async Task Search_WhenANameIsTyped_ShouldFindItInTheOpenFolderAndItsSubfolders()
    {
        await StartAsync(windows: true);

        var found = await GetAsync<BackupFileSearchDto>(
            $"{_Base}/search?volume={Uri.EscapeDataString(_Volume)}&path={Uri.EscapeDataString("/drive-scsi0.img.fidx/part/2/inetpub")}&q=WEB.CONFIG");

        Assert.Multiple(() =>
        {
            Assert.That(found.Results.Select(r => r.Path), Is.EquivalentTo(new[]
            {
                "/drive-scsi0.img.fidx/part/2/inetpub/wwwroot/web.config", "/drive-scsi0.img.fidx/part/2/inetpub/wwwroot/admin/web.config",
                "/drive-scsi0.img.fidx/part/2/inetpub/wwwroot/api/web.config"
            }));
            Assert.That(found.Truncated, Is.False);
        });
    }

    [Test]
    public async Task Download_WhenAFileAFolderOrASelectionIsChosen_ShouldStreamItAndAuditItUnderANumber()
    {
        await StartAsync(windows: true);
        var www = "/drive-scsi0.img.fidx/part/2/inetpub/wwwroot";
        var download = $"{_Base}/download?volume={Uri.EscapeDataString(_Volume)}";

        using var file = await _Client.GetAsync($"{download}&path={Uri.EscapeDataString(www + "/web.config")}");
        var text = await file.Content.ReadAsStringAsync();
        using var folder = await _Client.GetAsync($"{download}&path={Uri.EscapeDataString(www + "/css")}&folder={Uri.EscapeDataString(www + "/css")}");
        using var folderZip = new ZipArchive(await folder.Content.ReadAsStreamAsync());
        using var many = await _Client.GetAsync($"{download}&path={Uri.EscapeDataString(www + "/robots.txt")}&path={Uri.EscapeDataString(www + "/js")}" +
                                                $"&folder={Uri.EscapeDataString(www + "/js")}");
        using var manyZip = new ZipArchive(await many.Content.ReadAsStreamAsync());
        var otherVm = await _Client.GetAsync($"{_Base}/download?volume={Uri.EscapeDataString(_Volume.Replace("/101/", "/102/", StringComparison.Ordinal))}" +
                                             $"&path={Uri.EscapeDataString(www + "/web.config")}");
        var audit = (await GetAsync<AuditPage>($"/api/audit?action={AuditActions.BackupFileDownload}")).Items;

        Assert.Multiple(() =>
        {
            Assert.That(file.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(file.Content.Headers.ContentDisposition?.FileName?.Trim('"'), Is.EqualTo("web.config"));
            Assert.That(text, Does.StartWith("<?xml"));
            Assert.That(file.Headers.GetValues(BackupFilesController.OperationHeader).Single(), Does.StartWith("1130"));
            Assert.That(folder.Content.Headers.ContentDisposition?.FileName?.Trim('"'), Is.EqualTo("css.zip"));
            Assert.That(folderZip.Entries.Select(e => e.Name), Does.Contain("site.css"));
            Assert.That(many.Content.Headers.ContentDisposition?.FileName?.Trim('"'), Is.EqualTo("wwwroot.zip"));
            Assert.That(manyZip.Entries.Select(e => e.FullName), Is.EquivalentTo(new[] { "robots.txt", "js.zip" }));
            Assert.That(otherVm.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "la sauvegarde d'une autre VM : refusée");
            Assert.That(audit.Count(e => e.Success), Is.EqualTo(3));
            Assert.That(audit.Where(e => e.Success).Select(e => e.OperationNumber), Is.All.StartWith("1130"));
        });
    }

    [Test]
    public async Task Download_WhenTheFirstItemOfASelectionIsRefused_ShouldAnswerAnErrorAndAuditAFailureOnly()
    {
        await StartAsync(windows: true);
        var download = $"{_Base}/download?volume={Uri.EscapeDataString(_Volume)}";
        var www = "/drive-scsi0.img.fidx/part/2/inetpub/wwwroot";

        using var response = await _Client.GetAsync($"{download}&path={Uri.EscapeDataString("/drive-scsi1.img.fidx/part/1/secret.txt")}" +
                                                    $"&path={Uri.EscapeDataString(www + "/robots.txt")}");
        var audit = (await GetAsync<AuditPage>($"/api/audit?action={AuditActions.BackupFileDownload}")).Items;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "refusé avant d'envoyer le moindre octet");
            Assert.That(audit.Count(e => e.Success), Is.Zero, "aucun « succès » pour un zip qui n'est pas parti");
            Assert.That(audit.Count(e => !e.Success), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Restore_WhenTheFileExistsInTheVm_ShouldWriteItBesideByDefaultOrInPlaceKeepingTheCurrentOne()
    {
        await StartAsync(windows: true);
        var path = "/drive-scsi0.img.fidx/part/2/inetpub/wwwroot/web.config";
        var request = new BackupFileRestoreRequest { Volume = _Volume, Path = path, TargetDirectory = @"C:\inetpub\wwwroot\" };

        var beside = await PostAsync<BackupFileRestoreResult>($"{_Base}/restore", request);
        var replace = await PostAsync<BackupFileRestoreResult>($"{_Base}/restore", request with { Mode = BackupFileRestoreMode.Replace });
        var elsewhere = await PostAsync<BackupFileRestoreResult>($"{_Base}/restore", request with { TargetDirectory = @"D:\copie" });
        var tooBig = await _Client.PostAsJsonAsync($"{_Base}/restore", request with { Path = "/drive-scsi0.img.fidx/part/2/inetpub/wwwroot/index.html" },
            ApiFactory.Json);
        var badTarget = await _Client.PostAsJsonAsync($"{_Base}/restore", request with { TargetDirectory = @"C:\inetpub\..\Windows" }, ApiFactory.Json);
        var audit = (await GetAsync<AuditPage>($"/api/audit?action={AuditActions.BackupFileRestore}")).Items;

        Assert.Multiple(() =>
        {
            Assert.That(beside.WrittenPath, Is.EqualTo(@"C:\inetpub\wwwroot\web.config.restauré"), "à côté d'office");
            Assert.That(beside.KeptPath, Is.Null);
            Assert.That(beside.Verified, Is.True, "relu et comparé");
            Assert.That(beside.OperationNumber, Does.StartWith("1132"));
            Assert.That(replace.WrittenPath, Is.EqualTo(@"C:\inetpub\wwwroot\web.config"));
            Assert.That(replace.KeptPath, Is.EqualTo(@"C:\inetpub\wwwroot\web.config.avant"));
            Assert.That(_Factory.FakePveState.AgentFile(VmId, @"C:\inetpub\wwwroot\web.config.avant"), Is.Not.Null, "l'actuel gardé avant d'être remplacé");
            Assert.That(Encoding.UTF8.GetString(_Factory.FakePveState.AgentFile(VmId, @"C:\inetpub\wwwroot\web.config")!), Does.StartWith("<?xml"));
            Assert.That(elsewhere.WrittenPath, Is.EqualTo(@"D:\copie\web.config"), "absent de la VM : écrit sous son nom");
            Assert.That(tooBig.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "plus de 60 Ko");
            Assert.That(badTarget.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(audit.Select(e => e.Success), Is.EquivalentTo(new[] { true, true, true, false }), "le refus de taille audité aussi");
        });
    }

    /// <summary>"Instead" twice: the copy of the first original is never overwritten by the second one.</summary>
    [Test]
    public async Task Restore_WhenReplacedTwice_ShouldKeepEveryFormerFile()
    {
        await StartAsync(windows: true);
        const string Target = @"C:\inetpub\wwwroot\web.config";
        _Factory.FakePveState.PutAgentFile(VmId, Target, "original");
        var request = new BackupFileRestoreRequest
        {
            Volume = _Volume, Path = "/drive-scsi0.img.fidx/part/2/inetpub/wwwroot/web.config", TargetDirectory = @"C:\inetpub\wwwroot\", Mode = BackupFileRestoreMode.Replace
        };

        var first = await PostAsync<BackupFileRestoreResult>($"{_Base}/restore", request);
        _Factory.FakePveState.PutAgentFile(VmId, Target, "second");
        var second = await PostAsync<BackupFileRestoreResult>($"{_Base}/restore", request);

        Assert.Multiple(() =>
        {
            Assert.That((first.KeptPath, second.KeptPath), Is.EqualTo((Target + ".avant", Target + ".avant-2")));
            Assert.That(Encoding.UTF8.GetString(_Factory.FakePveState.AgentFile(VmId, Target + ".avant")!), Is.EqualTo("original"));
            Assert.That(Encoding.UTF8.GetString(_Factory.FakePveState.AgentFile(VmId, Target + ".avant-2") ?? []), Is.EqualTo("second"));
        });
    }

    [Test]
    public async Task Restore_WhenTheDatacenterIsInProductionAndNotArmed_ShouldRefuseBeforeWritingAnything()
    {
        await StartAsync(windows: false, DatacenterProtection.Production);
        var request = new BackupFileRestoreRequest { Volume = _Volume, Path = "/drive-scsi0.img.fidx/part/2/etc/hosts", TargetDirectory = "/etc" };

        var refused = await _Client.PostAsJsonAsync($"{_Base}/restore", request, ApiFactory.Json);
        var download = await _Client.GetAsync($"{_Base}/download?volume={Uri.EscapeDataString(_Volume)}&path={Uri.EscapeDataString(request.Path)}");

        Assert.Multiple(() =>
        {
            Assert.That((int)refused.StatusCode, Is.InRange(400, 499), "armement exigé pour écrire dans la VM");
            Assert.That(_Factory.FakePveState.AgentFile(VmId, "/etc/hosts.restauré"), Is.Null);
            Assert.That(_Factory.FakePveState.AgentFile(VmId, "/etc/hosts"), Is.Null);
            Assert.That(download.StatusCode, Is.EqualTo(HttpStatusCode.OK), "télécharger : sans armement");
        });
    }

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    [Test]
    public async Task Restore_WhenDownloadRefused_IsAudited()
    {
        await StartAsync(windows: true);
        var request = new BackupFileRestoreRequest { Volume = _Volume, Path = "/drive-scsi1.img.fidx/part/1/secret.txt", TargetDirectory = @"C:\inetpub\wwwroot\" };

        using var refused = await _Client.PostAsJsonAsync($"{_Base}/restore", request, ApiFactory.Json);
        var audit = (await GetAsync<AuditPage>($"/api/audit?action={AuditActions.BackupFileRestore}")).Items;

        Assert.Multiple(() =>
        {
            Assert.That((int)refused.StatusCode, Is.InRange(400, 499), "téléchargement refusé");
            Assert.That(audit.Count(e => !e.Success), Is.EqualTo(1), "le refus du téléchargement est audité comme les autres échecs");
        });
    }

    /// <summary>Page closed while the file is being written in the VM: the restore goes to its end and leaves its trace.</summary>
    [Test]
    public async Task Restore_WhenTheCallerLeavesDuringTheWrite_ShouldStillBeAudited()
    {
        await StartAsync(windows: true);
        var request = new BackupFileRestoreRequest
        {
            Volume = _Volume, Path = "/drive-scsi0.img.fidx/part/2/inetpub/wwwroot/web.config", TargetDirectory = @"D:\copie"
        };
        using var left = new CancellationTokenSource();
        _Factory.FakePveState.OnWrite = (_, path) =>
        {
            if (path.EndsWith("/agent/file-write", StringComparison.Ordinal))
            {
                left.Cancel();
                Thread.Sleep(500);
            }

            return Wilco.FakePve.WriteFault.None;
        };
        IReadOnlyList<AuditEntryDto> audit = [];
        try
        {
            Assert.That(async () => await _Client.PostAsJsonAsync($"{_Base}/restore", request, ApiFactory.Json, left.Token), Throws.InstanceOf<OperationCanceledException>());
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (audit.Count == 0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(200);
                audit = (await GetAsync<AuditPage>($"/api/audit?action={AuditActions.BackupFileRestore}")).Items;
            }
        }
        finally
        {
            _Factory.FakePveState.OnWrite = null;
        }

        Assert.That(_Factory.FakePveState.AgentFile(VmId, @"D:\copie\web.config"), Is.Not.Null, "écrit");
        Assert.That(audit.Count(e => e.Success), Is.EqualTo(1), "jamais écrit sans trace");
    }

    [Test]
    public async Task Restore_WhenAccentedCurrentFileOverLimitInBytes_ShouldRefuseAndKeepIt()
    {
        await StartAsync(windows: true);
        var target = @"C:\inetpub\wwwroot\web.config";
        // Less than 60 K characters but more than 60 KiB: the ".avant" copy would be truncated then the original overwritten.
        var current = new string('é', BackupFileRules.AgentWriteLimit / 2 + 1000);
        _Factory.FakePveState.PutAgentFile(VmId, target, current);
        var request = new BackupFileRestoreRequest
        {
            Volume = _Volume, Path = "/drive-scsi0.img.fidx/part/2/inetpub/wwwroot/web.config", TargetDirectory = @"C:\inetpub\wwwroot\", Mode = BackupFileRestoreMode.Replace
        };

        using var refused = await _Client.PostAsJsonAsync($"{_Base}/restore", request, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "refusé : l'actuel ne tient pas dans une copie .avant");
            Assert.That(Encoding.UTF8.GetString(_Factory.FakePveState.AgentFile(VmId, target)!), Is.EqualTo(current), "l'original n'est pas touché");
            Assert.That(_Factory.FakePveState.AgentFile(VmId, target + ".avant"), Is.Null, "aucune copie tronquée");
        });
    }
}
