using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Restoring a backup from a VM page, against the fake Proxmox: refused on a running VM without agreeing to stop it,
///     without the name retyped or for a backup of another VM (without stopping anything); otherwise VM shutdown then restore that overwrites
///     it (qmrestore with force), on a chosen storage, audited.
/// </summary>
[TestFixture]
public sealed class RestoreIntegrationTests
{
    private const int VmId = 103;

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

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

    private async Task StartAsync(Func<FakePveOptions, FakePveOptions>? pve = null)
    {
        await _Factory.InitializeFakePveAsync(pve);
        _Client = _Factory.CreateClient();
    }

    [Test]
    public async Task Restore_WhenTheVmRunsAndTheStopIsAccepted_ShouldStopItThenOverwriteItFromTheBackupAndAuditIt()
    {
        await StartAsync();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var guests = $"/api/datacenters/{dc.Id}/guests/{VmId}";
        await WaitAsync(await PostAsync<OperationResult>($"{guests}/backups", new BackupRequest { Storage = "nfs-backup" }));
        var backup = (await GetAsync<GuestBackupsDto>($"{guests}/backups")).Backups.First(b => b.Storage == "nfs-backup");
        var storage = (await GetAsync<IReadOnlyList<StorageSummary>>($"{guests}/disk-storages"))[0].Storage;

        var guest = (await GetAsync<GuestDetailDto>(guests)).Summary;
        var withoutConsent = await _Client.PostAsJsonAsync($"{guests}/backups/restore", new RestoreRequest { VolId = backup.VolId, ConfirmName = guest.Name });
        var withoutName = await _Client.PostAsJsonAsync($"{guests}/backups/restore",
            new RestoreRequest { VolId = backup.VolId, ConfirmName = "autre", StopFirst = true });
        var otherBackup = await _Client.PostAsJsonAsync($"{guests}/backups/restore",
            new RestoreRequest { VolId = "nfs-backup:backup/inconnue.vma.zst", ConfirmName = guest.Name, StopFirst = true });
        var stillRunning = (await GetAsync<GuestDetailDto>(guests)).Summary.Status;
        var restored = await PostAsync<OperationResult>($"{guests}/backups/restore",
            new RestoreRequest { VolId = backup.VolId, Storage = storage, ConfirmName = guest.Name, StartAfter = true, StopFirst = true });
        var job = await WaitJobAsync(restored.Job!.Id);

        var audit = (await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.Restore}")).Items;
        var starts = (await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.FromPower(PowerAction.Start)}")).Items;
        var shutdowns = (await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.FromPower(PowerAction.Shutdown)}")).Items;
        var after = (await GetAsync<GuestDetailDto>(guests)).Summary;
        Assert.Multiple(() =>
        {
            Assert.That(withoutConsent.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "VM en marche sans accord pour l'arrêter : refus avant Proxmox");
            Assert.That((int)withoutName.StatusCode, Is.InRange(400, 499), "nom à ressaisir");
            Assert.That(otherBackup.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "seulement une sauvegarde de cette VM");
            Assert.That(stillRunning, Is.EqualTo("running"), "aucun arrêt tant que la demande est refusée");
            Assert.That(shutdowns.Select(e => e.Success), Is.EqualTo(new[] { true }), "arrêt propre, audité, avant la restauration");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), "restauration puis démarrage, un job");
            Assert.That(starts.Single().OperationNumber, Is.EqualTo(job.OperationNumber).And.Not.Null, "démarrage sous le n° de la restauration");
            Assert.That(audit.Single(e => e.Success).OperationNumber, Is.EqualTo(job.OperationNumber));
            Assert.That(audit.Where(e => !e.Success), Is.Not.Empty, "le refus « VM en marche sans accord » est audité en échec");
            Assert.That(after.Status, Is.EqualTo("running"), "démarrée après la restauration");
            Assert.That(audit.Where(e => e.Success).Select(e => (e.Success, e.Details)),
                Is.EqualTo(new[] { (true, $"archive={backup.VolId}; storage={storage}; start=True; arrêt=propre") }));
        });
    }

    /// <summary>
    ///     Three VMs of the same node restored together on the same storage (Proxmox: "can't lock file '/var/lock/pve-manager/pve-storage-…'
    ///     - got timeout"): only one at a time, the others queued with their rank (the VM is only stopped on its turn), all succeed.
    /// </summary>
    [Test]
    public async Task Restore_WhenThreeVmsOfANodeAreRestoredTogetherOnTheSameStorage_ShouldQueueThemAndAllSucceed()
    {
        await StartAsync();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var state = _Factory.FakePveState;
        var node = (string)state.Resources().First(r => r["type"] is "qemu" && r["vmid"] is VmId)["node"]!;
        var ids = state.Resources().Where(r => r["type"] is "qemu" && r["template"] is 0 && (string?)r["node"] == node && r["vmid"] is not (101 or 105))
            .Select(r => (int)r["vmid"]!).Order().Take(3).ToList();
        Assert.That(ids, Has.Count.EqualTo(3), "trois VM sur le nœud de la démo");
        var storage = (await GetAsync<IReadOnlyList<StorageSummary>>($"/api/datacenters/{dc.Id}/guests/{ids[0]}/disk-storages"))[0].Storage;
        var requests = new List<(int VmId, RestoreRequest Request)>();
        foreach (var id in ids)
        {
            var guests = $"/api/datacenters/{dc.Id}/guests/{id}";
            await WaitAsync(await PostAsync<OperationResult>($"{guests}/backups", new BackupRequest { Storage = "nfs-backup" }));
            var backup = (await GetAsync<GuestBackupsDto>($"{guests}/backups")).Backups.First(b => b.Storage == "nfs-backup");
            var name = (await GetAsync<GuestDetailDto>(guests)).Summary.Name;
            requests.Add((id, new RestoreRequest { VolId = backup.VolId, Storage = storage, ConfirmName = name, StopFirst = true }));
        }

        var responses = await Task.WhenAll(requests.Select(r => _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/{r.VmId}/backups/restore", r.Request, ApiFactory.Json)));
        var results = new List<OperationResult>();
        foreach (var response in responses)
        {
            var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
            Assert.That(body?.Success, Is.True, $"{(int)response.StatusCode} {body?.Error?.Message}");
            results.Add(body!.Data!);
        }

        var queued = results.Where(r => r.Job is not null).ToList();
        var jobs = new List<JobDto>();
        foreach (var job in queued)
            jobs.Add(await WaitJobAsync(job.Job!.Id));
        var direct = results.Where(r => r.Job is null).ToList();
        var tasks = new List<TaskDto>();
        foreach (var result in direct)
            tasks.Add(await WaitAsync(result));
        var audit = (await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.Restore}&pageSize=200")).Items;

        Assert.Multiple(() =>
        {
            Assert.That(direct, Has.Count.EqualTo(1), "une seule part tout de suite");
            Assert.That(queued.All(r => r.Waiting?.Contains("rang", StringComparison.Ordinal) == true), Is.True, "les autres : en file, avec leur rang");
            Assert.That(jobs.Select(j => j.State), Is.All.EqualTo(JobState.Ok), "restaurations en file réussies");
            Assert.That(jobs.All(j => j.Steps[0].State == JobState.Ok), Is.True, "première étape : l'attente du tour");
            Assert.That(tasks.Select(t => t.State), Is.All.EqualTo(TaskState.Ok));
            Assert.That(audit.Count(e => e.Success), Is.EqualTo(3), "trois restaurations auditées, aucune en échec de verrou");
        });
    }

    [Test]
    public async Task Restore_WhenAContainerGoesBackOnItsOriginalStorages_ShouldSendItsRootStorage()
    {
        // Without a storage, Proxmox restores a container to "local" and refuses ("does not support container directories").
        await StartAsync();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        const int ctId = 200;
        var guests = $"/api/datacenters/{dc.Id}/guests/{ctId}";
        await WaitAsync(await PostAsync<OperationResult>($"{guests}/backups", new BackupRequest { Storage = "nfs-backup" }));
        var backup = (await GetAsync<GuestBackupsDto>($"{guests}/backups")).Backups.First(b => b.Storage == "nfs-backup");
        var guest = (await GetAsync<GuestDetailDto>(guests)).Summary;

        var restored = await PostAsync<OperationResult>($"{guests}/backups/restore",
            new RestoreRequest { VolId = backup.VolId, ConfirmName = guest.Name, StopFirst = true });
        var task = await WaitAsync(restored);

        Assert.That(task.ExitStatus, Is.EqualTo("OK"), "restauré sur le stockage de son rootfs, pas sur « local »");
    }

    [Test]
    public async Task Restore_WhenNoStorageAcceptsTheContainerAndNoneIsChosen_ShouldRefuseBeforeStoppingAnythingAndAuditTheRefusal()
    {
        // Prod: "storage 'local' does not support container directories" after the shutdown; neither the current rootfs nor that of the
        // backup accepts a container any more: clear refusal upfront, nothing stopped.
        await StartAsync();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        const int ctId = 200;
        var guests = $"/api/datacenters/{dc.Id}/guests/{ctId}";
        await WaitAsync(await PostAsync<OperationResult>($"{guests}/backups", new BackupRequest { Storage = "nfs-backup" }));
        var backup = (await GetAsync<GuestBackupsDto>($"{guests}/backups")).Backups.First(b => b.Storage == "nfs-backup");
        var before = (await GetAsync<GuestDetailDto>(guests)).Summary;
        _Factory.FakePveState.RemoveStorageContent("ceph-vm", "rootdir");
        _Factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>().Invalidate(dc.Id);

        var response = await _Client.PostAsJsonAsync($"{guests}/backups/restore",
            new RestoreRequest { VolId = backup.VolId, ConfirmName = before.Name, StopFirst = true });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        var after = (await GetAsync<GuestDetailDto>(guests)).Summary;
        var audit = (await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.Restore}")).Items;
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error?.Message, Does.Contain("aucun stockage de conteneurs connu").And.Contain("choisissez-en un"));
            Assert.That(after.Status, Is.EqualTo(before.Status), "rien n'est arrêté");
            Assert.That(audit.Select(e => e.Success), Is.EqualTo(new[] { false }), "refus audité");
        });
    }

    [Test]
    public async Task Restore_WhenTheTokenLacksSdnUse_ShouldRefuseBeforeStoppingAnythingAndAuditTheRefusal()
    {
        // Token without SDN.Use: Proxmox would only say so during the restore, with the VM already stopped and overwritten (403 Permission check
        // failed).
        await StartAsync(o => o with { DeniedPrivileges = ["SDN.Use"] });
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var guests = $"/api/datacenters/{dc.Id}/guests/{VmId}";
        await WaitAsync(await PostAsync<OperationResult>($"{guests}/backups", new BackupRequest { Storage = "nfs-backup" }));
        var backup = (await GetAsync<GuestBackupsDto>($"{guests}/backups")).Backups.First(b => b.Storage == "nfs-backup");
        var guest = (await GetAsync<GuestDetailDto>(guests)).Summary;

        var response = await _Client.PostAsJsonAsync($"{guests}/backups/restore",
            new RestoreRequest { VolId = backup.VolId, ConfirmName = guest.Name, StopFirst = true });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        var after = (await GetAsync<GuestDetailDto>(guests)).Summary;
        var audit = (await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.Restore}")).Items;
        var shutdowns = (await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.FromPower(PowerAction.Shutdown)}")).Items;
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error?.Message, Does.Contain("SDN.Use sur /sdn/zones/localnetwork/vmbr0").And.Contain("rien modifié"));
            Assert.That(after.Status, Is.EqualTo("running"), "rien n'est arrêté");
            Assert.That(shutdowns, Is.Empty);
            Assert.That(audit.Select(e => e.Success), Is.EqualTo(new[] { false }), "refus audité");
        });
    }

    [Test]
    public async Task Restore_WhenTheVmIsPaused_ShouldAskToStopItFirstThenForceTheStopAndRestore()
    {
        await StartAsync();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var guests = $"/api/datacenters/{dc.Id}/guests/{VmId}";
        await WaitAsync(await PostAsync<OperationResult>($"{guests}/backups", new BackupRequest { Storage = "nfs-backup" }));
        var backup = (await GetAsync<GuestBackupsDto>($"{guests}/backups")).Backups.First(b => b.Storage == "nfs-backup");
        await WaitAsync(await PostAsync<OperationResult>($"{guests}/power", new PowerRequest { Action = PowerAction.Suspend }));
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while ((await GetAsync<GuestDetailDto>(guests)).QmpStatus != "paused" && DateTime.UtcNow < deadline)
            await Task.Delay(200);
        _Factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>().Invalidate(dc.Id);
        var detail = await GetAsync<GuestDetailDto>(guests);
        var guest = detail.Summary;

        var withoutConsent = await _Client.PostAsJsonAsync($"{guests}/backups/restore", new RestoreRequest { VolId = backup.VolId, ConfirmName = guest.Name });
        var restored = await PostAsync<OperationResult>($"{guests}/backups/restore",
            new RestoreRequest { VolId = backup.VolId, ConfirmName = guest.Name, StopFirst = true });
        var task = await WaitAsync(restored);

        Assert.Multiple(() =>
        {
            Assert.That(detail.QmpStatus, Is.EqualTo("paused"), "VM en pause avant la restauration");
            Assert.That(withoutConsent.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "en pause : à arrêter d'abord, comme en marche");
            Assert.That(task.State, Is.EqualTo(TaskState.Ok), "arrêt forcé puis restauration");
        });
    }

    /// <summary>
    ///     A NAS backup can be read (content), annotated and protected; protected, its deletion is refused; name
    ///     mistyped: refused; otherwise deleted, and the actions audited.
    /// </summary>
    [Test]
    public async Task BackupVolume_WhenNotedProtectedThenDeleted_ShouldFollowProtectionAndRetypedName()
    {
        await StartAsync();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var guests = $"/api/datacenters/{dc.Id}/guests/{VmId}";
        await WaitAsync(await PostAsync<OperationResult>($"{guests}/backups", new BackupRequest { Storage = "nfs-backup" }));
        var backup = (await GetAsync<GuestBackupsDto>($"{guests}/backups")).Backups.First(b => b.Storage == "nfs-backup");
        var name = (await GetAsync<GuestDetailDto>(guests)).Summary.Name;
        var volume = $"{guests}/backups/volume";

        var content = await GetAsync<BackupContentDto>($"{volume}/content?volId={Uri.EscapeDataString(backup.VolId)}");
        var put = await _Client.PutAsJsonAsync(volume, new BackupVolumeRequest { VolId = backup.VolId, Notes = "Avant la mise à jour", Protected = true });
        var noted = (await GetAsync<GuestBackupsDto>($"{guests}/backups")).Backups.First(b => b.VolId == backup.VolId);
        var protectedDelete = await _Client.DeleteAsync($"{volume}?volId={Uri.EscapeDataString(backup.VolId)}&confirmName={Uri.EscapeDataString(name)}");
        await _Client.PutAsJsonAsync(volume, new BackupVolumeRequest { VolId = backup.VolId, Notes = "", Protected = false });
        var wrongName = await _Client.DeleteAsync($"{volume}?volId={Uri.EscapeDataString(backup.VolId)}&confirmName=autre");
        var deleted = await _Client.DeleteAsync($"{volume}?volId={Uri.EscapeDataString(backup.VolId)}&confirmName={Uri.EscapeDataString(name)}");
        var body = await deleted.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        if (body?.Data is { } result)
            await WaitAsync(result);
        var after = (await GetAsync<GuestBackupsDto>($"{guests}/backups")).Backups;
        var edits = (await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.BackupVolumeEdit}")).Items;
        var deletes = (await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.BackupDelete}")).Items;

        Assert.Multiple(() =>
        {
            Assert.That(content.Error, Is.Null);
            Assert.That(content.Disks, Is.Not.Empty, "disques lus dans la configuration de la sauvegarde");
            Assert.That(put.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(noted.Protected, Is.True);
            Assert.That(noted.Notes, Is.EqualTo("Avant la mise à jour"));
            Assert.That((int)protectedDelete.StatusCode, Is.InRange(400, 499), "protégée : refusée avant Proxmox");
            Assert.That((int)wrongName.StatusCode, Is.InRange(400, 499), "nom de la VM à retaper");
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.Any(b => b.VolId == backup.VolId), Is.False, "supprimée");
            Assert.That(edits.Count(e => e.Success), Is.EqualTo(2));
            Assert.That(deletes.Count(e => e.Success), Is.EqualTo(1));
            Assert.That(deletes.Count(e => !e.Success), Is.EqualTo(2), "les deux refus audités en échec");
        });
    }

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<JobDto> WaitJobAsync(string id) => _Client.WaitJobAsync(id, 60);

    private async Task<TaskDto> WaitAsync(OperationResult result)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            var task = (await GetAsync<IReadOnlyList<TaskDto>>("/api/tasks/tracked")).FirstOrDefault(t => t.Upid == result.Upid);
            if (task is { IsFinished: true })
                return task;
            await Task.Delay(200);
        }

        Assert.Fail($"Tâche {result.Upid} non terminée à temps");
        throw new InvalidOperationException("inaccessible");
    }
}
