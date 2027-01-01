using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.FakePve;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     NFS storage declared by two datacenters (same server, same export): seen as shared, so that restoring an archive as a
///     new VM requires "Backups" everywhere; another NFS server is not.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class StorageSharingIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task IsFileStorageSharedAsync_WhenAnotherDatacenterMountsTheSameExport_ShouldBeTrue()
    {
        var factory = await _Hosts.GetAsync();
        // Same seed: the second fake cluster mounts the same NFS server and the same export as the first.
        await factory.InitializeTwoFakePvesAsync(second: o => o with { Seed = 1 });

        Assert.That(await SharedAsync(factory), Is.True);
    }

    [Test]
    public async Task IsFileStorageSharedAsync_WhenTheOtherDatacenterUsesAnotherServer_ShouldBeFalse()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync();

        Assert.That(await SharedAsync(factory), Is.False);
    }

    [Test]
    public async Task RestoreInPlace_WhenTheBackupStorageIsMountedByAnotherDatacenter_ShouldRefuseBeforeStoppingAnything()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync(second: o => o with { Seed = 1 });
        using var client = factory.CreateClient();
        var paris = await CreateAsync(client, ApiFactory.FakeDatacenter("Paris", DatacenterProtection.Test));
        var guests = $"/api/datacenters/{paris.Id}/guests/103";
        var started = await client.PostDataAsync<OperationResult>($"{guests}/backups", new BackupRequest { Storage = "nfs-backup" });
        for (var i = 0; i < 100 && !(await client.GetDataAsync<IReadOnlyList<TaskDto>>("/api/tasks/tracked")).Any(t => t.Upid == started.Upid && t.IsFinished); i++)
            await Task.Delay(200);
        var backup = (await client.GetDataAsync<GuestBackupsDto>($"{guests}/backups")).Backups.First(b => b.Storage == "nfs-backup");
        var guest = (await client.GetDataAsync<GuestDetailDto>(guests)).Summary;
        await CreateAsync(client, ApiFactory.FakeDatacenter2());

        var response = await client.PostAsJsonAsync($"{guests}/backups/restore",
            new RestoreRequest { VolId = backup.VolId, ConfirmName = guest.Name, StopFirst = true });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var after = (await client.GetDataAsync<GuestDetailDto>(guests)).Summary;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.Conflict), body?.Error?.Message);
            Assert.That(body?.Error?.Message, Does.Contain("nfs-backup").And.Contain("autre datacenter"));
            Assert.That(after.Status, Is.EqualTo(guest.Status), "rien n'est arrêté");
        });
    }

    /// <summary>A datacenter that was never read may write on the same storage: nothing is overwritten on a doubt.</summary>
    [Test]
    public async Task RestoreInPlace_WhenAnotherDatacenterCannotBeRead_ShouldRefuseBeforeStoppingAnything()
    {
        var (factory, client, guests, backup, guest) = await SharedBackupAsync();
        using var _ = client;
        factory.Network.Kill("fake-pve2.test");

        var response = await client.PostAsJsonAsync($"{guests}/backups/restore",
            new RestoreRequest { VolId = backup.VolId, ConfirmName = guest.Name, StopFirst = true });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var after = (await client.GetDataAsync<GuestDetailDto>(guests)).Summary;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.Conflict), body?.Error?.Message);
            Assert.That(body?.Error?.Message, Does.Contain("nfs-backup"));
            Assert.That(after.Status, Is.EqualTo(guest.Status), "rien n'est arrêté");
        });
    }

    /// <summary>Shared storage: a backup that is not proven to be that of this VM is neither read, nor edited, nor deleted.</summary>
    [Test]
    public async Task BackupVolume_WhenTheBackupIsThatOfTheOtherDatacenter_ShouldRefuseToReadEditAndDeleteIt()
    {
        var (factory, client, guests, backup, guest) = await SharedBackupAsync();
        using var _ = client;
        var volume = $"{guests}/backups/volume";
        var id = Uri.EscapeDataString(backup.VolId);

        var own = await client.PutAsJsonAsync(volume, new BackupVolumeRequest { VolId = backup.VolId, Notes = "à moi", Protected = false });
        var fake = factory.FakePveState.Guest(guest.Node, "qemu", guest.VmId);
        factory.FakePveState.SetBackupConfig(backup.VolId, string.Format(System.Globalization.CultureInfo.InvariantCulture, OtherMachine, guest.Name, fake.Config["net0"]));
        var content = await client.GetAsync($"{volume}/content?volId={id}");
        var edit = await client.PutAsJsonAsync(volume, new BackupVolumeRequest { VolId = backup.VolId, Notes = "autre", Protected = true });
        var delete = await client.DeleteAsync($"{volume}?volId={id}&confirmName={Uri.EscapeDataString(guest.Name)}");
        var after = (await client.GetDataAsync<GuestBackupsDto>($"{guests}/backups")).Backups.FirstOrDefault(b => b.VolId == backup.VolId);

        Assert.Multiple(() =>
        {
            Assert.That(own.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.OK), "la sauvegarde de cette VM reste modifiable");
            Assert.That(content.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.Conflict));
            Assert.That(edit.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.Conflict));
            Assert.That(delete.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.Conflict));
            Assert.That(after, Is.Not.Null.And.Property(nameof(BackupDto.Notes)).EqualTo("à moi"), "ni modifiée ni supprimée");
        });
    }

    /// <summary>Deleting a VM with its backups: those of a storage shared with another datacenter stay, and it is said.</summary>
    [Test]
    public async Task DeletePlan_WhenTheBackupStorageIsMountedByAnotherDatacenter_ShouldKeepTheFileBackupsAndSayIt()
    {
        var (_, client, guests, backup, guest) = await SharedBackupAsync();
        using var _ = client;

        var plan = await client.PostDataAsync<GuestDeletePlanDto>("/api/guests/delete-plan",
            new GuestDeleteRequest { Targets = [new GuestTarget { DatacenterId = guest.DatacenterId, VmId = guest.VmId }] });

        Assert.Multiple(() =>
        {
            Assert.That(guests, Does.Contain(guest.DatacenterId));
            Assert.That(plan.Guests.Single().FileBackups.Select(b => b.VolId), Has.No.Member(backup.VolId));
            Assert.That(plan.Warnings, Has.Some.Contains("nfs-backup"));
        });
    }

    /// <summary>Pruning by the rule of a storage, then "Free up" of Health: nothing goes while another datacenter may write there.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task PurgeAndFreeUp_WhenAnotherDatacenterMayWriteOnTheStorage_ShouldDeleteNothing(bool unread)
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync(second: o => o with { Seed = 1 });
        using var client = factory.CreateClient();
        var paris = await CreateAsync(client, ApiFactory.FakeDatacenter("Paris", DatacenterProtection.Test));
        factory.FakePveState.SeedBackupsForPurge("nfs-backup", 103, 5);
        var count = factory.FakePveState.BackupCountForPurge("nfs-backup", 103);
        var purge = $"/api/datacenters/{paris.Id}/storages/nfs-backup/purge";
        // Shown while the storage was that of a single datacenter; the other one arrives between the preview and the purge.
        var shown = await client.GetDataAsync<StoragePurgePreviewDto>(purge);
        await CreateAsync(client, ApiFactory.FakeDatacenter2());
        if (unread)
            factory.Network.Kill("fake-pve2.test");

        var preview = await client.GetDataAsync<StoragePurgePreviewDto>(purge);
        var refused = await client.PostAsJsonAsync(purge, new StoragePurgeRequest { Confirm = "nfs-backup", PreviewId = shown.PreviewId });
        var fix = factory.Services.GetRequiredService<IEnumerable<IHealthFix>>().Single(f => f.Checks.Contains(HealthCheckIds.StorageFull));
        var context = new HealthFixContext(AppUser.System, paris.Id,
            new HealthFindingDto { Category = "c", Title = "t", Detail = "d", Check = HealthCheckIds.StorageFull, Subject = "nfs-backup" });
        var diagnosis = await fix.DiagnoseAsync(context, CancellationToken.None);
        var volume = shown.RemoveVolumes[0].VolId;
        var freeUp = await Assert.ThrowsAsync<ApiException>(() => fix.ApplyAsync(context with { Shown = volume }, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(shown.Refusal, Is.Null);
            Assert.That(preview.Refusal, Does.Contain("nfs-backup").And.Contain("autre datacenter"));
            Assert.That((int)refused.StatusCode, Is.InRange(400, 409));
            Assert.That(diagnosis.Gesture, Is.Null);
            Assert.That(diagnosis.Blocker, Does.Contain("autre datacenter"));
            Assert.That(freeUp?.Message, Does.Contain("autre datacenter"));
            Assert.That(factory.FakePveState.BackupCountForPurge("nfs-backup", 103), Is.EqualTo(count), "rien n'est supprimé");
        });
    }

    /// <summary>Same export written by name on one side and by address on the other, or a folder said to be shared: a doubt counts as shared.</summary>
    [TestCase("nfs", "localhost", "127.0.0.1")]
    [TestCase("nfs", "nas.invalid", "127.0.0.1")]
    [TestCase("dir", "", "")]
    public async Task IsFileStorageSharedAsync_WhenTheTwoDeclarationsCannotBeToldApart_ShouldBeTrue(string type, string first, string second)
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync();
        factory.FakePveState.AddStorage(Form(type, first));
        factory.FakePve2State.AddStorage(Form(type, second));

        Assert.That(await SharedAsync(factory, "nas-mixte"), Is.True);

        static Dictionary<string, string> Form(string type, string server) => type == "dir"
            ? new Dictionary<string, string> { ["storage"] = "nas-mixte", ["type"] = "dir", ["path"] = "/mnt/nas", ["shared"] = "1", ["content"] = "backup" }
            : new Dictionary<string, string> { ["storage"] = "nas-mixte", ["type"] = "nfs", ["server"] = server, ["export"] = "/export/mixte", ["content"] = "backup" };
    }

    /// <summary>The storage became that of another datacenter after the plan: the backup stays, read again just before its deletion.</summary>
    [Test]
    public async Task Delete_WhenTheBackupStorageBecomesSharedBeforeTheStep_ShouldKeepTheBackup()
    {
        var (factory, client, guests, backup, guest) = await SharedBackupAsync(2);
        using var _ = client;
        var target = new GuestTarget { DatacenterId = guest.DatacenterId, VmId = guest.VmId, Name = guest.Name };
        var plan = await client.PostDataAsync<GuestDeletePlanDto>("/api/guests/delete-plan", new GuestDeleteRequest { Targets = [target] });
        var storages = JsonDocument.Parse(await factory.CreateFakePveClient().GetStringAsync("/api2/json/storage")).RootElement.GetProperty("data").EnumerateArray();
        var nas = storages.Single(s => s.GetProperty("storage").GetString() == "nfs-backup");
        factory.FakePveState.OnWrite = (method, path) =>
        {
            if (method == "DELETE" && path.EndsWith($"/qemu/{guest.VmId}", StringComparison.Ordinal))
                factory.FakePve2State.AddStorage(new Dictionary<string, string>
                {
                    ["storage"] = "nas-commun", ["type"] = "nfs", ["server"] = nas.GetProperty("server").GetString()!, ["export"] = nas.GetProperty("export").GetString()!,
                    ["content"] = "backup"
                });
            return WriteFault.None;
        };

        var job = await client.PostDataAsync<JobDto>("/api/guests/delete", new GuestDeleteRequest
        {
            Targets = [target], Confirm = guest.Name, Backups = true, StopFirst = true, ForceStop = true, SeenBackups = GuestDeleteRules.BackupKeys(plan.Guests)
        });
        await client.WaitJobAsync(job.Id, 60);
        factory.FakePveState.OnWrite = null;
        var kept = await factory.CreateFakePveClient().GetStringAsync($"/api2/json/nodes/{guest.Node}/storage/nfs-backup/content?content=backup");

        Assert.Multiple(() =>
        {
            Assert.That(guests, Does.Contain(guest.DatacenterId));
            Assert.That(plan.Guests.Single().FileBackups.Select(b => b.VolId), Has.Member(backup.VolId), "seul à écrire là au moment du plan");
            Assert.That(kept, Does.Contain(backup.VolId.Split('/')[^1]));
        });
    }

    /// <summary>
    ///     Namespace of two datacenters: the group may keep the backups of a VM that the other one has deleted since, nothing leaves with the VM
    ///     even if no VM there has this number any more.
    /// </summary>
    [Test]
    public async Task DeletePlan_WhenAnotherDatacenterWritesTheSameNamespaceWithoutThisNumber_ShouldKeepThePbsGroup()
    {
        // An API of its own: the storages that write to a PBS are kept for a while.
        await using var factory = new ApiFactory();
        await factory.InitializeTwoFakePvesAsync(o => o with { PbsServer = "fake-pbs.test", PbsNamespace = "pve-paris" },
            o => o with { PbsServer = "fake-pbs.test", PbsNamespace = "pve-paris" });
        using var client = factory.CreateClient();
        var paris = await CreateAsync(client, ApiFactory.FakeDatacenter("Paris", DatacenterProtection.Test));
        await CreateAsync(client, ApiFactory.FakeDatacenter2());
        var pbs = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer());
        Assert.That(pbs.IsSuccessStatusCode, Is.True);
        await RemoveAsync(factory.CreateFakePve2Client(), 100);

        var group = (await client.GetDataAsync<GuestPbsBackupsDto>($"/api/datacenters/{paris.Id}/guests/100/pbs-backups")).Groups.Single();
        var plan = await client.PostDataAsync<GuestDeletePlanDto>("/api/guests/delete-plan",
            new GuestDeleteRequest { Targets = [new GuestTarget { DatacenterId = paris.Id, VmId = 100 }] });

        Assert.Multiple(() =>
        {
            Assert.That(group.Exists, Is.True);
            Assert.That(group.Collisions, Is.Empty, "aucune VM de ce n° dans l'autre aujourd'hui");
            Assert.That(group.Deletable, Is.Empty);
            Assert.That(plan.Guests.Single().BackupsProblem, Does.Contain("Lab Lyon"));
        });
    }

    /// <summary>PBS declared by name on one side and by address on the other, no fingerprint: the same server when the name gives this address.</summary>
    [TestCase("localhost", true)]
    [TestCase("pbs.invalid", false)]
    public async Task PbsSharing_WhenTheServerIsWrittenByNameAndByAddress_ShouldNotSayAlone(string name, bool shared)
    {
        await using var factory = new ApiFactory();
        await factory.InitializeTwoFakePvesAsync();
        using var client = factory.CreateClient();
        var paris = await CreateAsync(client, ApiFactory.FakeDatacenter("Paris", DatacenterProtection.Test));
        await CreateAsync(client, ApiFactory.FakeDatacenter2());
        factory.FakePveState.AddStorage(Form(name));
        factory.FakePve2State.AddStorage(Form("127.0.0.1"));

        var sharing = (await factory.Services.GetRequiredService<IPbsWriterService>().GetWritersAsync(true, CancellationToken.None)).PbsSharing(paris.Id, "pbs-mixte");

        Assert.Multiple(() =>
        {
            Assert.That(sharing, Is.Not.Null);
            Assert.That(sharing!.Alone, Is.False);
            Assert.That(sharing.Shared, Is.EqualTo(shared));
            Assert.That(sharing.Unread, shared ? Is.Empty : Is.EqualTo(new[] { "Lab Lyon" }));
        });

        static Dictionary<string, string> Form(string server) => new()
        {
            ["storage"] = "pbs-mixte", ["type"] = "pbs", ["server"] = server, ["datastore"] = "mixte", ["username"] = "bkp@pbs", ["password"] = "x", ["content"] = "backup"
        };
    }

    /// <summary>
    ///     Proxmox prunes by number: two datacenters have a VM 103 whose backups are on the same export. The retention of one never takes those of the
    ///     other; a backup set before goes on, is not pruned by "Run now", and may only keep more.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task ScheduledBackup_WhenAnotherDatacenterHasTheSameNumberOrDoesNotAnswer_ShouldNotPruneIt(bool silent)
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync(second: o => o with { Seed = 1 });
        using var client = factory.CreateClient();
        var paris = await CreateAsync(client, ApiFactory.FakeDatacenter("Paris", DatacenterProtection.Test));
        var jobs = $"/api/datacenters/{paris.Id}/cluster-config/backup-jobs";
        var night = Job("night", 3);
        // The only datacenter: nothing to tell apart.
        Assert.That((await client.PostAsJsonAsync(jobs, night, ApiFactory.Json)).IsSuccessStatusCode, Is.True);
        await CreateAsync(client, ApiFactory.FakeDatacenter2());
        if (silent)
            factory.Network.Kill("fake-pve2.test");

        var created = await client.PostAsJsonAsync(jobs, Job("other", 3), ApiFactory.Json);
        var off = await client.PostAsJsonAsync(jobs, Job("off", 3) with { Enabled = false }, ApiFactory.Json);
        var shorter = await client.PutAsJsonAsync($"{jobs}/night", night with { KeepLast = 2 }, ApiFactory.Json);
        var wider = await client.PutAsJsonAsync($"{jobs}/night", night with { VmIds = [101, 103] }, ApiFactory.Json);
        var longer = await client.PutAsJsonAsync($"{jobs}/night", night with { KeepLast = 9, Schedule = "03:00" }, ApiFactory.Json);
        var run = await client.PostAsync($"{jobs}/night/run", null);
        var refusal = (await created.Content.ReadFromJsonAsync<ApiResponse<BackupJobsDto>>(ApiFactory.Json))!.Error!.Message;
        var kept = (await client.GetDataAsync<BackupJobsDto>(jobs)).Jobs;

        Assert.Multiple(() =>
        {
            Assert.That(new[] { created, off, shorter, wider }.Select(r => r.StatusCode), Is.All.EqualTo(System.Net.HttpStatusCode.Conflict));
            Assert.That(refusal, Does.Contain("nfs-backup"));
            Assert.That(longer.IsSuccessStatusCode, Is.True, "it prunes less than before");
            Assert.That(kept.Select(j => j.Id), Has.Member("night").And.No.Member("other").And.No.Member("off"));
            Assert.That(kept.Single(j => j.Id == "night").KeepLast, Is.EqualTo(9));
            Assert.That(run.IsSuccessStatusCode, Is.True, "the backup is made");
            var form = factory.FakePveState.VzdumpForms.Single();
            Assert.That(form["remove"], Is.EqualTo("0"));
            Assert.That(form, Does.Not.ContainKey("prune-backups"));
        });
    }

    /// <summary>No VM of the other datacenter has this number now: what its backups say decides, one of another machine is kept.</summary>
    [Test]
    public async Task ScheduledBackup_WhenTheNumberIsFreeElsewhere_ShouldPruneOnlyBackupsProvenToBeOfItsVm()
    {
        var (factory, client, guests, backup, guest) = await SharedBackupAsync();
        using var _ = client;
        await RemoveAsync(factory.CreateFakePve2Client(), 103);
        factory.Services.GetRequiredService<IInventoryService>().Invalidate((await client.GetDataAsync<IReadOnlyList<DatacenterDto>>("/api/datacenters")).Single(d => d.Id != guest.DatacenterId).Id);
        var jobs = $"/api/datacenters/{guest.DatacenterId}/cluster-config/backup-jobs";

        var own = await client.PostAsJsonAsync(jobs, Job("own", 3), ApiFactory.Json);
        var run = await client.PostAsync($"{jobs}/own/run", null);
        var fake = factory.FakePveState.Guest(guest.Node, "qemu", guest.VmId);
        factory.FakePveState.SetBackupConfig(backup.VolId, string.Format(System.Globalization.CultureInfo.InvariantCulture, OtherMachine, guest.Name, fake.Config["net0"]));
        var refused = await client.PostAsJsonAsync(jobs, Job("refused", 3), ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(guests, Does.Contain(guest.DatacenterId));
            Assert.That(own.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.OK));
            Assert.That(run.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.OK));
            Assert.That(factory.FakePveState.VzdumpForms.Last()["prune-backups"], Is.EqualTo("keep-last=3"));
            Assert.That(refused.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.Conflict));
        });
    }

    /// <summary>The same export under two datacenters: an ISO in the drive of a VM of the other one is not deleted, nor when that one is silent.</summary>
    [Test]
    public async Task DeleteIso_WhenAVmOfAnotherDatacenterHasItInItsDrive_ShouldRefuse()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync();
        foreach (var (pve, storage) in new[] { (factory.FakePveState, "isos"), (factory.FakePve2State, "images-iso") })
            pve.AddStorage(new Dictionary<string, string> { ["storage"] = storage, ["type"] = "nfs", ["server"] = "nas.test", ["export"] = "/isos", ["content"] = "iso" });
        using var client = factory.CreateClient();
        await client.PutAsJsonAsync($"/api/settings/{IsoSettings.ContentCacheSeconds.Key}", new SettingUpdateRequest { Value = "0" });
        var paris = await CreateAsync(client, ApiFactory.FakeDatacenter("Paris", DatacenterProtection.Test));
        var lyon = await CreateAsync(client, ApiFactory.FakeDatacenter2());
        var library = await client.GetDataAsync<IsoLibraryDto>($"/api/datacenters/{paris.Id}/isos");
        using (var pve = factory.CreateFakePveClient())
        using (var form = new FormUrlEncodedContent([new("content", "iso"), new("filename", "shared.iso"), new("url", "https://exemple.test/shared.iso")]))
            Assert.That((await pve.PostAsync($"api2/json/nodes/{library.Nodes[0]}/storage/isos/download-url", form)).IsSuccessStatusCode, Is.True);
        var delete = $"/api/datacenters/{paris.Id}/isos?volId={Uri.EscapeDataString("isos:iso/shared.iso")}";
        for (var i = 0; i < 100 && (await client.GetDataAsync<IsoLibraryDto>($"/api/datacenters/{paris.Id}/isos")).Files.All(f => f.Name != "shared.iso"); i++)
            await Task.Delay(100);
        var vm = (await client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={lyon.Id}")).Guests.First(g => g.Type == GuestType.Qemu);
        var config = factory.FakePve2State.Guest(vm.Node, "qemu", vm.VmId).Config;

        config["ide3"] = "images-iso:iso/shared.iso,media=cdrom";
        var held = await client.DeleteAsync(delete);
        var heldText = await held.Content.ReadAsStringAsync();
        config.Remove("ide3");
        factory.FakePve2State.UnreadablePath = $"/qemu/{vm.VmId}/config";
        var unread = await client.DeleteAsync(delete);
        factory.FakePve2State.UnreadablePath = null;
        var free = await client.DeleteAsync(delete);

        Assert.Multiple(() =>
        {
            Assert.That(held.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.Conflict));
            Assert.That(heldText, Does.Contain(lyon.Name).And.Not.Contain(vm.Name), "the other datacenter, not its VM");
            Assert.That(unread.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.Conflict));
            Assert.That(free.IsSuccessStatusCode, Is.True);
        });
    }

    private static BackupJobRequest Job(string id, int keep) => new()
    {
        Id = id, Schedule = "02:00", Storage = "nfs-backup", Selection = BackupSelection.VmIds, VmIds = [103], KeepLast = keep
    };

    /// <summary>Removes a VM of a fake cluster, stopped first.</summary>
    private static async Task RemoveAsync(HttpClient fake, int vmId)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var row = JsonDocument.Parse(await fake.GetStringAsync("/api2/json/cluster/resources?type=vm")).RootElement.GetProperty("data").EnumerateArray()
                .FirstOrDefault(r => r.GetProperty("vmid").GetInt32() == vmId);
            if (row.ValueKind == JsonValueKind.Undefined)
                return;
            var path = $"/api2/json/nodes/{row.GetProperty("node").GetString()}/{row.GetProperty("id").GetString()}";
            if (row.GetProperty("status").GetString() == "running")
                await fake.PostAsync($"{path}/status/stop", null);
            else
                await fake.DeleteAsync(path);
            await Task.Delay(200);
        }

        Assert.Fail($"VM {vmId} toujours là");
    }

    /// <summary>Another machine that took the name and the network card of VM 103: only its uuid tells them apart.</summary>
    private const string OtherMachine = "name: {0}\nmemory: 2048\nnet0: {1}\nsmbios1: uuid=0f7c2f5e-1111-4a4a-8b8b-000000000002\nscsi0: local-zfs:vm-103-disk-0,size=32G\n";

    /// <summary>Two datacenters that mount the same NFS export, and a backup of VM 103 of the first one on it.</summary>
    [Test]
    public async Task Backup_WhenTheStorageHoldsItsMaximum_ShouldSayItAndPruneOnlyWhenAskedAndProven()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var paris = await CreateAsync(client, ApiFactory.FakeDatacenter("Paris", DatacenterProtection.Test));
        var guests = $"/api/datacenters/{paris.Id}/guests/103";
        var state = factory.FakePveState;
        state.Guest((await client.GetDataAsync<GuestDetailDto>(guests)).Summary.Node, "qemu", 103).Config["meta"] =
            $"creation-qemu=9.0.2,ctime={DateTimeOffset.UtcNow.AddDays(-20).ToUnixTimeSeconds()}";
        foreach (var day in new[] { 1, 2, 3 })
            state.AddBackupForPurge("nfs-backup", 103, day);
        async Task<System.Net.HttpStatusCode> BackUpAsync(bool prune) =>
            (await client.PostAsJsonAsync($"{guests}/backups", new BackupRequest { Storage = "nfs-backup", Prune = prune }, ApiFactory.Json)).StatusCode;

        // "keep-last=3" on this storage, no limit on the PBS.
        var storages = (await client.GetDataAsync<GuestBackupsDto>($"{guests}/backups")).Storages.ToDictionary(s => s.Storage, s => s.Full);
        Assert.That((storages["nfs-backup"], storages["pbs"]), Is.EqualTo(((int?)3, (int?)null)));
        Assert.That(await BackUpAsync(prune: false), Is.EqualTo(System.Net.HttpStatusCode.Conflict));
        // One made before the VM was created is of another one: Proxmox would prune it too.
        var other = state.AddBackupForPurge("nfs-backup", 103, 40);
        Assert.That(await BackUpAsync(prune: true), Is.EqualTo(System.Net.HttpStatusCode.Conflict));
        Assert.That(state.VzdumpForms, Is.Empty);

        state.ForgetBackup(other);
        Assert.That(await BackUpAsync(prune: true), Is.EqualTo(System.Net.HttpStatusCode.OK));
        Assert.That(state.VzdumpForms.Single()["remove"], Is.EqualTo("1"));
    }

    private async Task<(ApiFactory Factory, HttpClient Client, string Guests, BackupDto Backup, GuestSummary Guest)> SharedBackupAsync(int secondSeed = 1)
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync(second: o => o with { Seed = secondSeed });
        var client = factory.CreateClient();
        var paris = await CreateAsync(client, ApiFactory.FakeDatacenter("Paris", DatacenterProtection.Test));
        var guests = $"/api/datacenters/{paris.Id}/guests/103";
        var fake = factory.FakePveState.Guest((await client.GetDataAsync<GuestDetailDto>(guests)).Summary.Node, "qemu", 103);
        fake.Config["smbios1"] = "uuid=0f7c2f5e-1111-4a4a-8b8b-000000000001";
        fake.Config["meta"] = $"creation-qemu=9.0.2,ctime={DateTimeOffset.UtcNow.AddDays(-2).ToUnixTimeSeconds()}";
        var started = await client.PostDataAsync<OperationResult>($"{guests}/backups", new BackupRequest { Storage = "nfs-backup" });
        for (var i = 0; i < 100 && !(await client.GetDataAsync<IReadOnlyList<TaskDto>>("/api/tasks/tracked")).Any(t => t.Upid == started.Upid && t.IsFinished); i++)
            await Task.Delay(200);
        var backup = (await client.GetDataAsync<GuestBackupsDto>($"{guests}/backups")).Backups.First(b => b.Storage == "nfs-backup");
        var guest = (await client.GetDataAsync<GuestDetailDto>(guests)).Summary;
        await CreateAsync(client, ApiFactory.FakeDatacenter2());
        return (factory, client, guests, backup, guest);
    }

    private static async Task<bool> SharedAsync(ApiFactory factory, string storage = "nfs-backup")
    {
        using var client = factory.CreateClient();
        var paris = await CreateAsync(client, ApiFactory.FakeDatacenter("Paris", DatacenterProtection.Test));
        await CreateAsync(client, ApiFactory.FakeDatacenter2());
        using var scope = factory.Services.CreateScope();
        var record = (await scope.ServiceProvider.GetRequiredService<IDatacenterRepository>().GetAllAsync(CancellationToken.None)).Single(d => d.Id == paris.Id);
        var writers = scope.ServiceProvider.GetRequiredService<IPbsWriterService>();
        Assert.That(await writers.IsFileStorageSharedAsync(record, "local", CancellationToken.None), Is.False, "un stockage local n'est jamais partagé");
        return await writers.IsFileStorageSharedAsync(record, storage, CancellationToken.None);
    }

    private static async Task<DatacenterDto> CreateAsync(HttpClient client, DatacenterUpsertRequest request)
    {
        var response = await client.PostAsJsonAsync("/api/datacenters", request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{(int)response.StatusCode} {body?.Error?.Message}");
        return body!.Data!;
    }
}
