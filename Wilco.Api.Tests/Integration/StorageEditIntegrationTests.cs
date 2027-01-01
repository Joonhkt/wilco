using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Storages against the fake Proxmox: SMB (shares listed, password withheld), directory whose folder is created on each chosen
///     node ("dir-create" of the SSH key), iSCSI (targets listed), then "Edit" and "Remove from Proxmox", refused while VM
///     disks are on them.
/// </summary>
[TestFixture]
public sealed class StorageEditIntegrationTests
{
    private const string Password = "Mot-De-Passe-Smb-42";
    private static readonly string[] _Nodes = ["pve-node-01", "pve-node-02"];

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        foreach (var (key, value) in new[] { (MaintenanceSettings.PollSeconds.Key, "1"), (StorageSettings.ReachSeconds.Key, "5") })
            Assert.That((await _Client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = value })).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{_Datacenter.Id}/{node}", null);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string Base => $"/api/datacenters/{_Datacenter.Id}/storages";

    [Test]
    public async Task AddSmb_WhenTheSharesAreListed_ShouldDeclareItWithoutEverShowingThePassword()
    {
        var shares = await SendAsync<IReadOnlyList<StorageScanItemDto>>(HttpMethod.Post, $"{Base}/cifs-shares",
            new CifsSharesRequest { Server = "nas.lan", Username = "svc", Password = Password });
        var job = await SendAsync<JobDto>(HttpMethod.Post, Base, new StorageAddRequest
        {
            Type = StorageAddType.Cifs, Id = "smb-iso", Server = "nas.lan", Share = "isos", Username = "svc", Password = Password, Content = ["iso", "backup"],
            Retention = StorageRetention.Last7
        });
        var done = await WaitAsync(job.Id);
        var config = _Factory.FakePveState.StorageConfigText("smb-iso");
        var audit = await _Client.GetStringAsync($"/api/audit?action={AuditActions.StorageAdd}&datacenterId={_Datacenter.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(shares.Select(s => s.Value), Does.Contain("isos"));
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(config, Does.Contain("\"share\":\"isos\"").And.Contain("keep-last=7").And.Not.Contain(Password));
            Assert.That(audit, Does.Contain("smb-iso").And.Not.Contain(Password));
        });
    }

    /// <summary>The password travels in the address of the scan: an error that quotes this address does not show it in its encoded form either.</summary>
    [Test]
    public async Task CifsShares_WhenTheErrorQuotesTheRequest_ShouldHideTheEncodedPassword()
    {
        const string Typed = "écho p@ss/1";

        var response = await _Client.PostAsJsonAsync($"{Base}/cifs-shares", new CifsSharesRequest { Server = "nas.lan", Username = "svc", Password = Typed }, ApiFactory.Json);
        var raw = await response.Content.ReadAsStringAsync();
        var message = System.Text.Json.JsonSerializer.Deserialize<ApiResponse<object>>(raw, ApiFactory.Json)?.Error?.Message;

        Assert.Multiple(() =>
        {
            Assert.That(message, Does.Contain("scan/cifs"), raw);
            Assert.That(message, Does.Not.Contain(Uri.EscapeDataString(Typed)).And.Not.Contain(Typed));
        });
    }

    [Test]
    public async Task AddDirectory_WhenTheFolderIsMissing_ShouldCreateItOnEachChosenNodeThenDeclareIt()
    {
        var job = await SendAsync<JobDto>(HttpMethod.Post, Base, new StorageAddRequest
        {
            Type = StorageAddType.Dir, Id = "archives", Path = "/mnt/archives", Nodes = _Nodes, Content = ["backup"], CreateFolder = true
        });
        var done = await WaitAsync(job.Id);

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Steps.Take(2).Select(s => s.Label), Is.EqualTo(new[] { "Dossier sur pve-node-01", "Dossier sur pve-node-02" }));
            Assert.That(_Factory.FakePveState.HasDir("pve-node-01", "/mnt/archives") && _Factory.FakePveState.HasDir("pve-node-02", "/mnt/archives"), Is.True);
            Assert.That(_Factory.FakePveState.HasDir("pve-node-03", "/mnt/archives"), Is.False, "seulement les nœuds choisis");
            Assert.That(_Factory.FakePveState.StorageNodes()["archives"], Is.EqualTo(_Nodes));
        });
    }

    [Test]
    public async Task AddDirectory_WhenThePathIsASystemFolder_ShouldRefuseBeforeAnything()
    {
        var response = await _Client.PostAsJsonAsync(Base, new StorageAddRequest
        {
            Type = StorageAddType.Dir, Id = "etc", Path = "/etc/pve", Nodes = _Nodes, Content = ["backup"], CreateFolder = true
        }, ApiFactory.Json);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(_Factory.FakePveState.HasDir("pve-node-01", "/etc/pve"), Is.False);
    }

    [Test]
    public async Task AddIscsi_WhenTheTargetIsListed_ShouldDeclareItWithLunsUsedDirectly()
    {
        var targets = await SendAsync<IReadOnlyList<StorageScanItemDto>>(HttpMethod.Get, $"{Base}/scan?kind=iscsi&portal=10.0.100.70", null);
        var job = await SendAsync<JobDto>(HttpMethod.Post, Base, new StorageAddRequest
        {
            Type = StorageAddType.Iscsi, Id = "san", Portal = "10.0.100.70", Target = targets[0].Value
        });
        var done = await WaitAsync(job.Id);

        Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
        Assert.That(_Factory.FakePveState.StorageConfigText("san"), Does.Contain("\"content\":\"images\"").And.Contain("iqn.2026-01.com.example"));
    }

    [Test]
    public async Task Scan_WhenRbdPools_ShouldShowTheStoredSizeOfThePoolsTab()
    {
        // The pool list of "Add a storage" says the same size as the Pools tab (raw ÷ copies).
        var pools = await SendAsync<CephOverviewDto>(HttpMethod.Get, $"/api/datacenters/{_Datacenter.Id}/ceph/overview", null);
        var scan = await SendAsync<IReadOnlyList<StorageScanItemDto>>(HttpMethod.Get, $"{Base}/scan?kind=rbd", null);

        Assert.Multiple(() =>
        {
            Assert.That(scan.Select(i => i.Value), Is.EqualTo(new[] { "ceph-bulk", "ceph-vm" }));
            foreach (var item in scan)
            {
                var pool = pools.Pools.Single(p => p.Name == item.Value);
                Assert.That(item.Detail, Is.EqualTo(DisplayFormat.Bytes(CephPoolRules.NetUsed(pool))), item.Value);
            }
        });
    }

    [Test]
    public async Task EditAndRemove_WhenNoVmUsesTheStorage_ShouldSaveThenRemoveOnlyTheDeclaration()
    {
        await WaitAsync((await SendAsync<JobDto>(HttpMethod.Post, Base, new StorageAddRequest
        {
            Type = StorageAddType.Nfs, Id = "nfs-tmp", Server = "10.0.100.60", Export = "/export/iso", Content = ["iso"]
        })).Id);

        var form = await SendAsync<StorageEditFormDto>(HttpMethod.Get, $"{Base}/nfs-tmp/edit", null);
        var saved = await SendAsync<OperationResult>(HttpMethod.Put, $"{Base}/nfs-tmp",
            new StorageEditRequest { Content = ["iso", "backup"], Nodes = ["pve-node-01"], Enabled = false });
        var config = _Factory.FakePveState.StorageConfigText("nfs-tmp");
        var disabled = await SendAsync<IReadOnlyList<StorageSummary>>(HttpMethod.Get, $"{Base}/disabled", null);
        var removal = await SendAsync<StorageRemovalDto>(HttpMethod.Get, $"{Base}/nfs-tmp/removal", null);
        var removed = await SendAsync<OperationResult>(HttpMethod.Delete, $"{Base}/nfs-tmp", null);

        Assert.Multiple(() =>
        {
            Assert.That(form is { Type: "nfs", Target: "10.0.100.60:/export/iso", Uses.Count: 0 }, Is.True);
            Assert.That(saved.OperationNumber, Is.Not.Null.And.Contains("3378"), "désactiver : 78");
            Assert.That(config, Does.Contain("\"disable\":1").And.Contain("backup").And.Contain("\"nodes\":\"pve-node-01\""));
            Assert.That(disabled.Select(d => d.Storage), Is.EqualTo(new[] { "nfs-tmp" }), "désactivé : listé à part pour être réactivé");
            Assert.That(removal.Uses, Is.Empty);
            Assert.That(removed.OperationNumber, Does.Contain("3373"));
            Assert.That(_Factory.FakePveState.StorageNodes().ContainsKey("nfs-tmp"), Is.False);
        });
    }

    [Test]
    public async Task Removal_WhenAnIsoOnlyStorageIsTheIsoSetting_ShouldAnswerWithItsUsageAndTheSetting()
    {
        // "Remove" on nas-iso opened an empty window; an ISO-only storage, active, designated by "ISO: storage".
        await WaitAsync((await SendAsync<JobDto>(HttpMethod.Post, Base, new StorageAddRequest
        {
            Type = StorageAddType.Nfs, Id = "nas-iso", Server = "10.0.100.60", Export = "/export/iso", Content = ["iso"]
        })).Id);
        (await _Client.PutAsJsonAsync($"/api/settings/{IsoSettings.Storage.Key}", new SettingUpdateRequest { Value = "nas-iso" })).EnsureSuccessStatusCode();
        try
        {
            var removal = await SendAsync<StorageRemovalDto>(HttpMethod.Get, $"{Base}/nas-iso/removal", null);

            Assert.Multiple(() =>
            {
                Assert.That(removal is { Id: "nas-iso", Type: "nfs", Target: "10.0.100.60:/export/iso", Uses.Count: 0 }, Is.True);
                Assert.That(removal.IsoSetting, Is.True, "le réglage repasse en automatique : annoncé");
            });
        }
        finally
        {
            (await _Client.DeleteAsync($"/api/settings/{IsoSettings.Storage.Key}")).EnsureSuccessStatusCode();
            await _Client.DeleteAsync($"{Base}/nas-iso");
        }
    }

    [Test]
    public async Task DisableAndRemove_WhenAScheduledBackupWritesThere_ShouldWarnWithTheJobButStillDoIt()
    {
        await WaitAsync((await SendAsync<JobDto>(HttpMethod.Post, Base, new StorageAddRequest
        {
            Type = StorageAddType.Nfs, Id = "nfs-sched", Server = "10.0.100.60", Export = "/export/sched", Content = ["backup"]
        })).Id);
        _Factory.FakePveState.SetBackupJob(null, new Dictionary<string, string>
        {
            ["id"] = "backup-sched", ["schedule"] = "21:00", ["storage"] = "nfs-sched", ["all"] = "1", ["mode"] = "snapshot"
        });
        try
        {
            var form = await SendAsync<StorageEditFormDto>(HttpMethod.Get, $"{Base}/nfs-sched/edit", null);
            var kept = await SendAsync<OperationResult>(HttpMethod.Put, $"{Base}/nfs-sched", new StorageEditRequest { Content = ["backup", "iso"], Enabled = true });
            var disabled = await SendAsync<OperationResult>(HttpMethod.Put, $"{Base}/nfs-sched", new StorageEditRequest { Content = ["backup"], Enabled = false });
            var removal = await SendAsync<StorageRemovalDto>(HttpMethod.Get, $"{Base}/nfs-sched/removal", null);
            var removed = await SendAsync<OperationResult>(HttpMethod.Delete, $"{Base}/nfs-sched", null);

            Assert.Multiple(() =>
            {
                Assert.That(form.BackupJobs, Is.EqualTo(new[] { "backup-sched" }));
                Assert.That(kept.Warning, Is.Null, "toujours actif avec « backup » : rien ne s'arrête");
                Assert.That(disabled.Warning, Does.Contain("backup-sched"), "désactivé : la sauvegarde programmée échouera");
                Assert.That(removal.BackupJobs, Is.EqualTo(new[] { "backup-sched" }));
                Assert.That(removed.Warning, Does.Contain("backup-sched"));
                Assert.That(_Factory.FakePveState.StorageNodes().ContainsKey("nfs-sched"), Is.False, "avertissement seulement : le retrait est fait");
            });
        }
        finally
        {
            _Factory.FakePveState.RemoveBackupJob("backup-sched");
        }
    }

    [Test]
    public async Task DisableAndRemove_WhenVmDisksAreOnTheStorage_ShouldRefuseWithTheVms()
    {
        var form = await SendAsync<StorageEditFormDto>(HttpMethod.Get, $"{Base}/ceph-vm/edit", null);
        Assume.That(form.Uses, Is.Not.Empty, "le faux cluster a des disques de VM sur ceph-vm");

        var disable = await _Client.PutAsJsonAsync($"{Base}/ceph-vm", new StorageEditRequest { Content = form.Content, Nodes = form.Nodes, Enabled = false },
            ApiFactory.Json);
        var remove = await _Client.DeleteAsync($"{Base}/ceph-vm");
        var removeText = await remove.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(disable.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(remove.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(removeText, Does.Contain(form.Uses[0].Name));
            Assert.That(_Factory.FakePveState.StorageNodes().ContainsKey("ceph-vm"), Is.True, "rien n'est retiré");
        });
    }

    [Test]
    public async Task Purge_WhenTheRuleKeepsTheLastThree_ShouldPreviewThenDeleteOnlyAfterTheNameIsRetyped()
    {
        // nfs-backup: "keep-last=3" in the fake Proxmox.
        _Factory.FakePveState.SeedBackupsForPurge("nfs-backup", 9101, 5);

        var preview = await SendAsync<StoragePurgePreviewDto>(HttpMethod.Get, $"{Base}/nfs-backup/purge", null);
        var wrong = await _Client.PostAsJsonAsync($"{Base}/nfs-backup/purge", new StoragePurgeRequest { Confirm = "nfs-backup2", PreviewId = preview.PreviewId });
        var kept = _Factory.FakePveState.BackupCountForPurge("nfs-backup", 9101);
        var job = await SendAsync<JobDto>(HttpMethod.Post, $"{Base}/nfs-backup/purge", new StoragePurgeRequest { Confirm = "nfs-backup", PreviewId = preview.PreviewId });
        var done = await WaitAsync(job.Id);

        Assert.Multiple(() =>
        {
            Assert.That(preview.Vms.Single(v => v.VmId == 9101).RemoveCount, Is.EqualTo(2));
            Assert.That(preview.Refusal, Is.Null);
            Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(kept, Is.EqualTo(5));
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(_Factory.FakePveState.BackupCountForPurge("nfs-backup", 9101), Is.EqualTo(3));
        });
    }

    [Test]
    public async Task Purge_WhenTheRuleKeepsAShownBackupAgainDuringTheJob_ShouldLeaveIt()
    {
        // 5 backups, "keep-last=3": two go. A recent one disappears as the first goes: the rule now keeps the second.
        const int VmId = 9103;
        _Factory.FakePveState.SeedBackupsForPurge("nfs-backup", VmId, 5);
        var preview = await SendAsync<StoragePurgePreviewDto>(HttpMethod.Get, $"{Base}/nfs-backup/purge", null);
        var shown = preview.RemoveVolumes.Select(v => v.VolId).ToHashSet(StringComparer.Ordinal);
        var recent = _Factory.FakePveState.BackupVolIdsForPurge("nfs-backup", VmId).First(v => !shown.Contains(v));
        var removed = 0;
        _Factory.FakePveState.OnWrite = (method, path) =>
        {
            if (method == "DELETE" && Uri.UnescapeDataString(path).Contains($"-{VmId}-", StringComparison.Ordinal) && Interlocked.Increment(ref removed) == 1)
                _Factory.FakePveState.RemoveBackupForPurge(recent);
            return Wilco.FakePve.WriteFault.None;
        };
        try
        {
            var job = await SendAsync<JobDto>(HttpMethod.Post, $"{Base}/nfs-backup/purge", new StoragePurgeRequest { Confirm = "nfs-backup", PreviewId = preview.PreviewId });
            var done = await WaitAsync(job.Id);

            Assert.That(_Factory.FakePveState.BackupCountForPurge("nfs-backup", VmId), Is.EqualTo(3), Steps(done));
        }
        finally
        {
            _Factory.FakePveState.OnWrite = null;
        }
    }

    [Test]
    public async Task Purge_WhenAShownBackupIsSwappedForANewOneWithTheSameCount_ShouldDeleteOnlyTheShownBackups()
    {
        // 6 backups, "keep-last=3": the window shows the 3 oldest; someone removes one of them and adds an older one.
        _Factory.FakePveState.SeedBackupsForPurge("nfs-backup", 9102, 6);
        var preview = await SendAsync<StoragePurgePreviewDto>(HttpMethod.Get, $"{Base}/nfs-backup/purge", null);
        var shown = preview.RemoveVolumes.Select(v => v.VolId).Where(v => v.Contains("-9102-", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
        _Factory.FakePveState.RemoveBackupForPurge(shown[0]);
        var added = _Factory.FakePveState.AddBackupForPurge("nfs-backup", 9102, 30);

        var job = await SendAsync<JobDto>(HttpMethod.Post, $"{Base}/nfs-backup/purge", new StoragePurgeRequest { Confirm = "nfs-backup", PreviewId = preview.PreviewId });
        var done = await WaitAsync(job.Id);
        var left = _Factory.FakePveState.BackupVolIdsForPurge("nfs-backup", 9102);

        Assert.Multiple(() =>
        {
            Assert.That(shown, Has.Count.EqualTo(3));
            Assert.That(left, Does.Contain(added), "jamais montrée : jamais supprimée");
            Assert.That(left.Intersect(shown), Is.Empty, Steps(done));
            Assert.That(left, Has.Count.EqualTo(4));
            Assert.That(Steps(done), Does.Contain("1 nouvelle sauvegarde non touchée").And.Contain("absente"));
        });
    }

    [Test]
    public async Task Purge_WhenANewBackupAppearedOrAShownOneDisappeared_ShouldLeaveTheNewOneAndSkipTheGoneOne()
    {
        _Factory.FakePveState.SeedBackupsForPurge("nfs-backup", 9103, 5);
        var preview = await SendAsync<StoragePurgePreviewDto>(HttpMethod.Get, $"{Base}/nfs-backup/purge", null);
        var shown = preview.RemoveVolumes.Select(v => v.VolId).Where(v => v.Contains("-9103-", StringComparison.Ordinal)).ToList();
        var added = _Factory.FakePveState.AddBackupForPurge("nfs-backup", 9103, 40);

        var job = await SendAsync<JobDto>(HttpMethod.Post, $"{Base}/nfs-backup/purge", new StoragePurgeRequest { Confirm = "nfs-backup", PreviewId = preview.PreviewId });
        var done = await WaitAsync(job.Id);
        var afterFirst = _Factory.FakePveState.BackupVolIdsForPurge("nfs-backup", 9103);

        // Then: a shown one disappears before the click (the new one of 9103, shown this time, goes with it).
        _Factory.FakePveState.SeedBackupsForPurge("nfs-backup", 9104, 5);
        var second = await SendAsync<StoragePurgePreviewDto>(HttpMethod.Get, $"{Base}/nfs-backup/purge", null);
        var gone = second.RemoveVolumes.Select(v => v.VolId).First(v => v.Contains("-9104-", StringComparison.Ordinal));
        _Factory.FakePveState.RemoveBackupForPurge(gone);
        var job2 = await SendAsync<JobDto>(HttpMethod.Post, $"{Base}/nfs-backup/purge", new StoragePurgeRequest { Confirm = "nfs-backup", PreviewId = second.PreviewId });
        var done2 = await WaitAsync(job2.Id);

        Assert.Multiple(() =>
        {
            Assert.That(afterFirst, Does.Contain(added).And.Not.AnyOf(shown.ToArray()));
            Assert.That(Steps(done), Does.Contain("1 nouvelle sauvegarde non touchée"));
            Assert.That(_Factory.FakePveState.BackupCountForPurge("nfs-backup", 9104), Is.EqualTo(3));
            Assert.That(Steps(done2), Does.Contain("absente"));
        });
    }

    [Test]
    public async Task Purge_WhenSentWithoutPreviewOrThreeTimesAtOnce_ShouldRefuseAndRunOnlyOne()
    {
        _Factory.FakePveState.SeedBackupsForPurge("nfs-backup", 9105, 5);
        var none = await _Client.PostAsJsonAsync($"{Base}/nfs-backup/purge", new StoragePurgeRequest { Confirm = "nfs-backup" });
        var unknown = await _Client.PostAsJsonAsync($"{Base}/nfs-backup/purge", new StoragePurgeRequest { Confirm = "nfs-backup", PreviewId = "000000000000" });
        var kept = _Factory.FakePveState.BackupCountForPurge("nfs-backup", 9105);
        var audit = await _Client.GetStringAsync($"/api/audit?action={AuditActions.StoragePurge}");
        var preview = await SendAsync<StoragePurgePreviewDto>(HttpMethod.Get, $"{Base}/nfs-backup/purge", null);

        var posts = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
            _Client.PostAsJsonAsync($"{Base}/nfs-backup/purge", new StoragePurgeRequest { Confirm = "nfs-backup", PreviewId = preview.PreviewId })));
        var started = posts.Where(p => p.IsSuccessStatusCode).ToList();
        if (started.Count == 1)
            await WaitAsync((await started[0].Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!.Id);

        Assert.Multiple(() =>
        {
            Assert.That(none.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "sans aperçu : refusé");
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "aperçu inconnu ou expiré");
            Assert.That(kept, Is.EqualTo(5));
            Assert.That(audit, Does.Contain("Ouvrez l"), "refus audité");
            Assert.That(started, Has.Count.EqualTo(1), "une purge à la fois");
            Assert.That(posts.Count(p => p.StatusCode == HttpStatusCode.Conflict), Is.EqualTo(2));
            Assert.That(_Factory.FakePveState.BackupCountForPurge("nfs-backup", 9105), Is.EqualTo(3));
        });
    }

    private static string Steps(JobDto job) => string.Join(" ; ", job.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}"));

    private async Task<JobDto> WaitAsync(string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        JobDto? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = await SendAsync<JobDto>(HttpMethod.Get, $"/api/jobs/{id}", null);
            if (last.IsFinished)
                return last;
            await Task.Delay(200);
        }

        Assert.Fail($"Le job {id} n'est pas fini à temps : {last?.State}");
        return last!;
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? body)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
            request.Content = JsonContent.Create(body, body.GetType(), options: ApiFactory.Json);
        var response = await _Client.SendAsync(request);
        var content = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(content?.Success, Is.True, content?.Error?.Message ?? $"{(int)response.StatusCode} {url}");
        return content!.Data!;
    }
}
