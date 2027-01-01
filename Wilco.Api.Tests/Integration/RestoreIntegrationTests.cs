using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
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

    [Test]
    public async Task Restore_WhenItFailsOnceTheOldVmIsErased_ShouldSayItAndWhichBackupToRestoreAgain()
    {
        await StartAsync();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var guests = $"/api/datacenters/{dc.Id}/guests/{VmId}";
        await WaitAsync(await PostAsync<OperationResult>($"{guests}/backups", new BackupRequest { Storage = "nfs-backup" }));
        var backup = (await GetAsync<GuestBackupsDto>($"{guests}/backups")).Backups.First(b => b.Storage == "nfs-backup");
        var guest = (await GetAsync<GuestDetailDto>(guests)).Summary;
        _Factory.FakePveState.FailNextRestoreHalfway();

        var restored = await PostAsync<OperationResult>($"{guests}/backups/restore",
            new RestoreRequest { VolId = backup.VolId, ConfirmName = guest.Name, StartAfter = true, StopFirst = true });
        var job = await WaitJobAsync(restored.Job!.Id);

        var step = job.Steps.Single(s => s.State == JobState.Error);
        Assert.That(step.Message, Does.StartWith(string.Format(CultureInfo.CurrentCulture, Messages.Error_Restore_Erased, guest.Name, DisplayFormat.DateTime(backup.Created), "")));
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

        Assert.That(results.All(r => r.Job is not null), Is.True, "chaque restauration est un job");
        var jobs = new List<JobDto>();
        foreach (var result in results)
            jobs.Add(await WaitJobAsync(result.Job!.Id));
        var queued = results.Where(r => r.Waiting is not null).ToList();
        var audit = (await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.Restore}&pageSize=200")).Items;

        Assert.Multiple(() =>
        {
            Assert.That(queued, Has.Count.EqualTo(2), "une seule part tout de suite");
            Assert.That(queued.All(r => r.Waiting!.Contains("rang", StringComparison.Ordinal)), Is.True, "les autres : en file, avec leur rang");
            Assert.That(jobs.Select(j => j.State), Is.All.EqualTo(JobState.Ok), "restaurations réussies");
            Assert.That(jobs.Count(j => j.Steps.Count == 2), Is.EqualTo(2), "en file : première étape, l'attente du tour");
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
        var job = await WaitJobAsync(restored.Job!.Id);

        Assert.That(job.State, Is.EqualTo(JobState.Ok), "restauré sur le stockage de son rootfs, pas sur « local »");
    }

    [Test]
    public async Task Restore_WhenAContainerVolumeIsNotInTheBackup_ShouldRefuseBeforeStoppingItAndNameTheVolume()
    {
        await StartAsync();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        const int ctId = 200;
        var guests = $"/api/datacenters/{dc.Id}/guests/{ctId}";
        var before = (await GetAsync<GuestDetailDto>(guests)).Summary;
        _Factory.FakePveState.Guest(before.Node, "lxc", ctId).Config["mp0"] = "ceph-vm:vm-200-disk-7,mp=/srv/data,size=8G";
        await WaitAsync(await PostAsync<OperationResult>($"{guests}/backups", new BackupRequest { Storage = "nfs-backup" }));
        var backup = (await GetAsync<GuestBackupsDto>($"{guests}/backups")).Backups.First(b => b.Storage == "nfs-backup");

        var response = await _Client.PostAsJsonAsync($"{guests}/backups/restore", new RestoreRequest { VolId = backup.VolId, ConfirmName = before.Name, StopFirst = true });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error?.Message, Does.Contain("mp0 (/srv/data)"));
            Assert.That(_Factory.FakePveState.Guest(before.Node, "lxc", ctId).Status, Is.EqualTo(before.Status), "rien n'est arrêté");
        });
    }

    [Test]
    public async Task Backup_WhenTheVmHasJustChangedNode_ShouldFailInsteadOfAnnouncingABackup()
    {
        // Proxmox answers "OK" without a task for a VM that is no longer on the node asked.
        await StartAsync();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var guests = $"/api/datacenters/{dc.Id}/guests/{VmId}";
        var node = (await GetAsync<GuestDetailDto>(guests)).Summary.Node;
        var state = _Factory.FakePveState;
        var guest = state.Guest(node, "qemu", VmId);
        state.OnWrite = (_, path) =>
        {
            if (path.Contains("vzdump", StringComparison.Ordinal))
                guest.Node = state.NodeStates().Select(n => n.Name).First(n => n != node);
            return default;
        };

        var response = await _Client.PostAsJsonAsync($"{guests}/backups", new BackupRequest { Storage = "nfs-backup" });

        var audit = (await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.Backup}")).Items;
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(audit.Select(e => e.Success), Is.EqualTo(new[] { false }));
        });
    }

    [Test]
    public async Task Rollback_WhenTheSnapshotOfTheCurrentStateIsStopped_ShouldNotGoBack()
    {
        await StartAsync();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var guests = $"/api/datacenters/{dc.Id}/guests/{VmId}";
        var guest = (await GetAsync<GuestDetailDto>(guests)).Summary;
        await WaitAsync(await PostAsync<OperationResult>($"{guests}/snapshots", new SnapshotCreateRequest { Name = "repere" }));
        var state = _Factory.FakePveState;
        List<string> Tasks(string type) => [.. state.Tasks(guest.Node, VmId, 50, type, null, 0, null, "all").Select(t => (string)t["upid"]!)];
        var first = Tasks("qmsnapshot");

        var rollback = _Client.PostAsJsonAsync($"{guests}/snapshots/repere/rollback", new SnapshotRollbackRequest { ConfirmName = guest.Name, KeepCurrent = true });
        await ApiCalls.WaitUntilAsync(() => Task.FromResult(Tasks("qmsnapshot").Count > first.Count), 15 * ApiFactory.SlowMachineFactor, "snapshot de l'état actuel jamais lancé");
        state.StopTask(guest.Node, Tasks("qmsnapshot").Except(first).Single());
        var response = await rollback;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(Tasks("qmrollback"), Is.Empty, "l'état actuel n'est pas gardé : aucun retour");
        });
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
        var job = await WaitJobAsync(restored.Job!.Id);

        Assert.Multiple(() =>
        {
            Assert.That(detail.QmpStatus, Is.EqualTo("paused"), "VM en pause avant la restauration");
            Assert.That(withoutConsent.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "en pause : à arrêter d'abord, comme en marche");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), "arrêt forcé puis restauration");
        });
    }

    /// <summary>
    ///     Proxmox refuses the restore once the VM is stopped: the VM is started again, the job says so. The stop itself is a step of a job,
    ///     never done before it exists (wilco restarting in between would leave the VM off without a trace).
    /// </summary>
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task Restore_WhenProxmoxRefusesItAfterTheStop_ShouldStartTheVmAgainAndSayIt(bool startAfter, bool locked)
    {
        await StartAsync();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var guests = $"/api/datacenters/{dc.Id}/guests/{VmId}";
        await WaitAsync(await PostAsync<OperationResult>($"{guests}/backups", new BackupRequest { Storage = "nfs-backup" }));
        var backup = (await GetAsync<GuestBackupsDto>($"{guests}/backups")).Backups.First(b => b.Storage == "nfs-backup");
        var name = (await GetAsync<GuestDetailDto>(guests)).Summary.Name;
        var state = _Factory.FakePveState;
        state.OnWrite = (method, path) => method == "POST" && path.EndsWith("/qemu", StringComparison.Ordinal) ? locked ? WriteFault.Locked : WriteFault.Refused : WriteFault.None;

        using var response = await _Client.PostAsJsonAsync($"{guests}/backups/restore",
            new RestoreRequest { VolId = backup.VolId, ConfirmName = name, StopFirst = true, StartAfter = startAfter });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var job = body?.Data?.Job is { } started ? await WaitJobAsync(started.Id) : null;
        state.OnWrite = null;
        _Factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>().Invalidate(dc.Id);
        var after = (await GetAsync<GuestDetailDto>(guests)).Summary;

        Assert.Multiple(() =>
        {
            Assert.That(after.Status, Is.EqualTo("running"), "VM laissée éteinte après une restauration refusée");
            Assert.That(job, Is.Not.Null, "l'arrêt est une étape d'un job");
            Assert.That(job?.State, Is.EqualTo(JobState.Error));
            Assert.That(job?.Steps[0].Message, Does.Contain(name).And.Contain(locked ? "sauvegarde" : "got timeout"), "la raison, et la VM redémarrée");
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

    [Test]
    public async Task Restore_WhenItStopsARunningVm_ShouldNoteItBeforeTheStopAndForgetItOnceStarted()
    {
        await StartAsync();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var guests = $"/api/datacenters/{dc.Id}/guests/{VmId}";
        await WaitAsync(await PostAsync<OperationResult>($"{guests}/backups", new BackupRequest { Storage = "nfs-backup" }));
        var backup = (await GetAsync<GuestBackupsDto>($"{guests}/backups")).Backups.First(b => b.Storage == "nfs-backup");
        var name = (await GetAsync<GuestDetailDto>(guests)).Summary.Name;
        var stops = _Factory.Services.GetRequiredService<Wilco.Api.Data.IGuestStopStore>();
        IReadOnlyList<Wilco.Api.Data.GuestStopRecord>? atTheStop = null;
        var state = _Factory.FakePveState;
        // What the database holds when Proxmox receives the stop: all that is left if wilco restarts right after.
        state.OnWrite = (_, path) =>
        {
            if (path.EndsWith("/status/shutdown", StringComparison.Ordinal))
                atTheStop ??= Task.Run(() => stops.PendingAsync(CancellationToken.None)).GetAwaiter().GetResult();
            return WriteFault.None;
        };

        var restored = await PostAsync<OperationResult>($"{guests}/backups/restore",
            new RestoreRequest { VolId = backup.VolId, ConfirmName = name, StopFirst = true, StartAfter = true });
        var job = await WaitJobAsync(restored.Job!.Id);
        state.OnWrite = null;
        var afterwards = await stops.PendingAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok));
            Assert.That(atTheStop?.Select(s => (s.DatacenterId, s.VmId, s.Name, s.JobId)), Is.EqualTo(new[] { (dc.Id, VmId, name, restored.Job.Id) }),
                "notée avant l'arrêt, avec son job");
            Assert.That(afterwards, Is.Empty, "redémarrée : plus rien à en dire");
        });
    }

    /// <summary>At its turn in the queue, what may have changed is read again before the stop: protection set, backup gone.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task Restore_WhenTheVmIsProtectedOrTheBackupGoneDuringTheWait_ShouldRefuseWithoutStoppingIt(bool protect)
    {
        await StartAsync();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var guests = $"/api/datacenters/{dc.Id}/guests/{VmId}";
        await WaitAsync(await PostAsync<OperationResult>($"{guests}/backups", new BackupRequest { Storage = "nfs-backup" }));
        var backup = (await GetAsync<GuestBackupsDto>($"{guests}/backups")).Backups.First(b => b.Storage == "nfs-backup");
        var guest = (await GetAsync<GuestDetailDto>(guests)).Summary;
        var line = _Factory.Services.GetRequiredService<Wilco.Api.Services.IRestoreLine>();
        var ahead = line.Enter(dc.Id, guest.Node, [null]);

        var queued = await PostAsync<OperationResult>($"{guests}/backups/restore",
            new RestoreRequest { VolId = backup.VolId, ConfirmName = guest.Name, StopFirst = true });
        if (protect)
            (await _Client.PutAsJsonAsync($"{guests}/protection", new GuestProtectionRequest { Protected = true })).EnsureSuccessStatusCode();
        else
            _Factory.FakePveState.ForgetBackup(backup.VolId);
        line.Release(ahead);
        var job = await WaitJobAsync(queued.Job!.Id);
        var after = (await GetAsync<GuestDetailDto>(guests)).Summary;
        var shutdowns = (await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.FromPower(PowerAction.Shutdown)}")).Items;

        Assert.Multiple(() =>
        {
            Assert.That(queued.Waiting, Is.Not.Null, "en file");
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(after.Status, Is.EqualTo("running"));
            Assert.That(shutdowns, Is.Empty, "aucun arrêt");
        });
    }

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
