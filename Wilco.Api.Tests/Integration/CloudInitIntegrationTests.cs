using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Cloud-init and ISO end to end against the fake Proxmox: settings saved as pending, image regenerated, generated
///     configuration, audit; team SSH keys; ISO in a VM drive (deletion refused).
/// </summary>
[TestFixture]
public sealed class CloudInitIntegrationTests
{
    private const string Key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIAABAgMEBQYHCAkKCwwNDg8QERITFBUWFxgZGhscHR4f equipe-infra";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task CloudInit_ShouldStayPendingUntilTheImageIsRegenerated()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var path = $"/api/datacenters/{dc.Id}/guests/108/cloudinit";

        var before = await GetAsync<CloudInitDto>(path);
        var request = new CloudInitUpdateRequest
        {
            User = "debian", Password = "Wilco-S3cret!", Keys = [Key], Dns = "172.21.3.10, 172.21.3.11", SearchDomain = "example.com", Regenerate = false,
            Nics = [new CloudInitNicRequest { Key = "net0", Mode = CloudInitAddressMode.Static, Address = "172.21.120.40/24", Gateway = "172.21.120.1" }]
        };
        var saved = await _Client.PutAsJsonAsync(path, request, ApiFactory.Json);
        var pending = await GetAsync<CloudInitDto>(path);
        var regenerated = await _Client.PostAsync(path + "/regenerate", null);
        var after = await GetAsync<CloudInitDto>(path);
        var dump = await GetAsync<CloudInitDumpDto>(path + "/dump");

        Assert.Multiple(() =>
        {
            Assert.That(before.State, Is.Not.EqualTo(CloudInitState.NoDrive), "108 a un lecteur cloud-init");
            Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(pending.State, Is.EqualTo(CloudInitState.Pending));
            Assert.That(pending.Pending, Does.Contain("+ clé SSH equipe-infra"));
            Assert.That(pending.Keys.Select(k => k.Name), Is.EqualTo(new[] { "equipe-infra" }));
            Assert.That(pending.Nics.Single(n => n.Key == "net0").Address, Is.EqualTo("172.21.120.40/24"));
            Assert.That(pending.Dns, Is.EqualTo("172.21.3.10, 172.21.3.11"));
            Assert.That(regenerated.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.State, Is.EqualTo(CloudInitState.UpToDate));
            Assert.That(dump.UserData, Does.Contain("user: debian").And.Contain("equipe-infra"));
            Assert.That(dump.UserData, Does.Contain("password: **********").And.Not.Contain("Wilco-S3cret!"), "mot de passe jamais rendu (S2)");
            Assert.That(dump.NetworkConfig, Does.Contain("172.21.120.40/24"));
        });
    }

    [Test]
    public async Task CloudInit_WhenAnAddressIsWrong_ShouldRefuseWithoutTouchingTheVm()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var path = $"/api/datacenters/{dc.Id}/guests/108/cloudinit";

        var response = await _Client.PutAsJsonAsync(path, new CloudInitUpdateRequest
        {
            User = "debian", Nics = [new CloudInitNicRequest { Key = "net0", Mode = CloudInitAddressMode.Static, Address = "172.21.120.40" }]
        }, ApiFactory.Json);
        var after = await GetAsync<CloudInitDto>(path);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(after.State, Is.Not.EqualTo(CloudInitState.Pending));
        });
    }

    [Test]
    public async Task TeamKeys_ShouldBeAddedOnceThenRemoved()
    {
        var added = await _Client.PostAsJsonAsync("/api/cloudinit/keys", new CloudInitTeamKeyRequest { Line = Key }, ApiFactory.Json);
        var again = await _Client.PostAsJsonAsync("/api/cloudinit/keys", new CloudInitTeamKeyRequest { Line = Key }, ApiFactory.Json);
        var keys = await GetAsync<IReadOnlyList<CloudInitTeamKeyDto>>("/api/cloudinit/keys");
        var removed = await _Client.DeleteAsync($"/api/cloudinit/keys/{keys.Single().Id}");
        var left = await GetAsync<IReadOnlyList<CloudInitTeamKeyDto>>("/api/cloudinit/keys");

        Assert.Multiple(() =>
        {
            Assert.That(added.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((keys.Single().Name, keys.Single().Default), Is.EqualTo(("equipe-infra", true)));
            Assert.That(removed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(left, Is.Empty);
        });
    }

    [Test]
    public async Task Iso_WhenInAVmDrive_ShouldSayWhichVmAndRefuseItsDeletion()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        // 105 has debian-13.0.0-amd64-netinst.iso in its ide2 drive; local storage: only its node's copy is in use.
        var library = await GetAsync<IsoLibraryDto>($"/api/datacenters/{dc.Id}/isos");
        var copies = library.Files.Where(f => f.Name == "debian-13.0.0-amd64-netinst.iso").ToList();
        var debian = copies.First(f => f.UsedBy.Any(v => v.VmId == 105));
        var deleted = await _Client.DeleteAsync($"/api/datacenters/{dc.Id}/isos?volId={Uri.EscapeDataString(debian.VolId)}&node={debian.Node}");

        Assert.Multiple(() =>
        {
            Assert.That(debian.UsedBy.Select(v => v.VmId), Does.Contain(105));
            Assert.That(copies.Where(f => f.Node != debian.Node).SelectMany(f => f.UsedBy), Is.Empty, "copies des autres nœuds libres");
            Assert.That(library.StorageTotal, Is.GreaterThan(0), "place du stockage d'envoi");
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        });
    }

    [Test]
    public async Task IsoEject_WhenOneIsoOfAVmWithTwoDrives_ShouldEmptyOnlyItsDrive()
    {
        // User feedback: "Eject from [VM]" on an ISO also emptied the VM's other drive.
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var files = (await GetAsync<IsoLibraryDto>($"/api/datacenters/{dc.Id}/isos")).Files;
        var debian = files.First(f => f.Name == "debian-13.0.0-amd64-netinst.iso" && f.UsedBy.Any(v => v.VmId == 105));
        var other = files.First(f => f.Node == debian.Node && f.Storage == debian.Storage && f.VolId != debian.VolId);
        using (var fake = _Factory.CreateFakePveClient())
            (await fake.PutAsync($"api2/json/nodes/{debian.Node}/qemu/105/config",
                new FormUrlEncodedContent([new("ide3", $"{other.VolId},media=cdrom")]))).EnsureSuccessStatusCode();

        var eject = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/guests/105/cdrom", new GuestCdromRequest { Only = debian.VolId }, ApiFactory.Json);
        // Rename (VM page, pencil): same audited path as ejection.
        var rename = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/guests/105/config", new GuestConfigUpdateRequest { Name = "vm-renommee-105" }, ApiFactory.Json);

        var after = (await GetAsync<IsoLibraryDto>($"/api/datacenters/{dc.Id}/isos")).Files;
        List<Wilco.Api.Data.AuditEntryRow> audit;
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<Wilco.Api.Data.AuditDbContext>>().CreateDbContextAsync())
            audit = await db.AuditLog.AsNoTracking().Where(a => a.DatacenterId == dc.Id && a.EntityId == "105").ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(eject.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(rename.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(audit.Select(a => a.Action), Does.Contain(AuditActions.Cdrom).And.Contain(AuditActions.UpdateConfig), "éjection et renommage audités");
            Assert.That(after.Where(f => f.VolId == debian.VolId).SelectMany(f => f.UsedBy).Select(v => v.VmId), Does.Not.Contain(105), "ISO éjectée");
            Assert.That(after.Where(f => f.VolId == other.VolId).SelectMany(f => f.UsedBy).Select(v => v.VmId), Does.Contain(105), "l'autre lecteur la garde");
        });
    }

    [Test]
    public async Task Cdrom_WhenTheGuestIsATemplate_ShouldInsertThenEjectAndAuditBoth()
    {
        // A template must be able to eject its CD like a VM: Proxmox accepts the CD drive of a template (config).
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        string node;
        using (var fake = _Factory.CreateFakePveClient())
        {
            var vms = (await fake.GetFromJsonAsync<System.Text.Json.JsonElement>("api2/json/cluster/resources?type=vm")).GetProperty("data").EnumerateArray();
            node = vms.First(v => v.GetProperty("vmid").GetInt32() == 9001 && v.GetProperty("template").GetInt32() == 1).GetProperty("node").GetString()!;
        }

        var iso = (await GetAsync<IsoLibraryDto>($"/api/datacenters/{dc.Id}/isos")).Files.First(f => f.Node == node && f.Name.EndsWith(".iso", StringComparison.Ordinal));
        var insert = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/guests/9001/cdrom", new GuestCdromRequest { Iso = iso.VolId }, ApiFactory.Json);
        var eject = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/guests/9001/cdrom", new GuestCdromRequest { Only = iso.VolId }, ApiFactory.Json);
        List<Wilco.Api.Data.AuditEntryRow> audit;
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<Wilco.Api.Data.AuditDbContext>>().CreateDbContextAsync())
            audit = await db.AuditLog.AsNoTracking().Where(a => a.DatacenterId == dc.Id && a.EntityId == "9001" && a.Action == AuditActions.Cdrom).ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(insert.StatusCode, Is.EqualTo(HttpStatusCode.OK), "insérer dans un modèle");
            Assert.That(eject.StatusCode, Is.EqualTo(HttpStatusCode.OK), "éjecter d'un modèle");
            Assert.That(audit.Count(a => a.Success), Is.EqualTo(2), "les deux gestes audités");
        });
    }

    [Test]
    public async Task IsoEject_WhenEverywhere_ShouldEmptyTheDriveOfEveryVmThatHasItInOneJob()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var debian = (await GetAsync<IsoLibraryDto>($"/api/datacenters/{dc.Id}/isos")).Files
            .First(f => f.Name == "debian-13.0.0-amd64-netinst.iso" && f.UsedBy.Count > 0);
        using (var fake = _Factory.CreateFakePveClient())
        {
            // Another VM of the same node (neither template nor container) also gets the ISO: it is then in two drives.
            var vms = (await fake.GetFromJsonAsync<System.Text.Json.JsonElement>("api2/json/cluster/resources?type=vm")).GetProperty("data").EnumerateArray();
            var other = vms.First(v => v.GetProperty("type").GetString() == "qemu" && v.GetProperty("template").GetInt32() == 0
                                       && v.GetProperty("node").GetString() == debian.Node
                                       && debian.UsedBy.All(u => u.VmId != v.GetProperty("vmid").GetInt32())).GetProperty("vmid").GetInt32();
            (await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/guests/{other}/cdrom", new GuestCdromRequest { Iso = debian.VolId }, ApiFactory.Json))
                .EnsureSuccessStatusCode();
        }
        // "Everywhere": all copies of this volume, whatever the node.
        var before = (await GetAsync<IsoLibraryDto>($"/api/datacenters/{dc.Id}/isos")).Files.Where(f => f.VolId == debian.VolId)
            .SelectMany(f => f.UsedBy).DistinctBy(v => v.VmId).Count();

        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/isos/eject", new IsoEjectRequest { VolId = debian.VolId }, ApiFactory.Json);
        var job = (await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!job.IsFinished && DateTime.UtcNow < deadline)
        {
            await Task.Delay(200);
            job = await GetAsync<JobDto>($"/api/jobs/{job.Id}");
        }

        var after = (await GetAsync<IsoLibraryDto>($"/api/datacenters/{dc.Id}/isos")).Files.Where(f => f.VolId == debian.VolId).SelectMany(f => f.UsedBy).ToList();
        var nothing = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/isos/eject", new IsoEjectRequest { VolId = debian.VolId }, ApiFactory.Json);
        Assert.Multiple(() =>
        {
            Assert.That(before, Is.GreaterThanOrEqualTo(2), "deux VM l'ont dans leur lecteur");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(job.Steps, Has.Count.EqualTo(before), "une étape par VM");
            Assert.That(after, Is.Empty, "éjectée partout");
            Assert.That(nothing.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "plus rien à éjecter");
        });
    }

    /// <summary>The new SCSI drive is refused once the IDE one is removed: the IDE one is put back, the VM is not left without cloud-init.</summary>
    [Test]
    public async Task MoveToScsi_WhenTheNewDriveIsRefused_ShouldPutTheIdeDriveBack()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var node = (string)_Factory.FakePveState.Resources().First(r => r["type"] is "qemu" && r["vmid"] is 108)["node"]!;
        var fake = _Factory.FakePveState.Guest(node, "qemu", 108);
        var ide = fake.Config.Single(c => c.Key.StartsWith("ide", StringComparison.Ordinal) && c.Value.Contains("cloudinit", StringComparison.Ordinal)).Key;
        var puts = 0;
        _Factory.FakePveState.OnWrite = (method, path) =>
            method == "PUT" && path.EndsWith("/qemu/108/config", StringComparison.Ordinal) && Interlocked.Increment(ref puts) == 2
                ? Wilco.FakePve.WriteFault.Refused
                : Wilco.FakePve.WriteFault.None;

        var started = await _Client.PostDataAsync<JobDto>($"/api/datacenters/{dc.Id}/tools/{ToolIds.CloudInit}/apply",
            new ToolApplyRequest { Items = [new ToolTarget { VmId = 108 }] });
        var job = await _Client.PollJobAsync(started.Id, 90);
        _Factory.FakePveState.OnWrite = null;

        Assert.Multiple(() =>
        {
            var said = string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}"));
            Assert.That(fake.Config.GetValueOrDefault(ide) ?? "", Does.Contain("cloudinit"), said);
            Assert.That(fake.Config.Where(c => c.Key.StartsWith("scsi", StringComparison.Ordinal)).Select(c => c.Value), Has.None.Contains("cloudinit"));
            Assert.That(job.State, Is.EqualTo(JobState.Error), said);
        });
    }

    /// <summary>Drive moved, start failed: the step says that the VM is off, and Health keeps it.</summary>
    [Test]
    public async Task MoveToScsi_WhenTheVmDoesNotStartAgain_ShouldSayItIsOffAndNoteIt()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        _Factory.FakePveState.StartTaskFailures.Add(108);
        JobDto job;
        try
        {
            job = await MoveToScsiAsync(dc.Id);
        }
        finally
        {
            _Factory.FakePveState.StartTaskFailures.Remove(108);
        }

        var notes = await _Factory.Services.GetRequiredService<Wilco.Api.Data.IGuestStopStore>().PendingAsync(CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Error));
            Assert.That(job.Steps.Single().Message, Does.Contain("passé en SCSI").And.Contain("n'a pas pu être redémarrée"));
            Assert.That(notes.Select(n => n.VmId), Is.EqualTo(new[] { 108 }));
        });
    }

    /// <summary>Under HA, the shutdown task only forwards the request: the drive waits for the VM to be seen off.</summary>
    [Test]
    public async Task MoveToScsi_WhenTheVmIsUnderHa_ShouldOnlyChangeTheDriveOnceItIsOff()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { HaStopAfter = TimeSpan.FromSeconds(2) });
        using var client = factory.CreateClient();
        (await client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" })).EnsureSuccessStatusCode();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var state = factory.FakePveState;
        var node = (string)state.Resources().First(r => r["type"] is "qemu" && r["vmid"] is 108)["node"]!;
        var fake = state.Guest(node, "qemu", 108);
        state.SetHa(fake.Sid, "started", null, create: true);
        var seen = new System.Collections.Concurrent.ConcurrentQueue<string>();
        state.OnWrite = (method, path) =>
        {
            if (method == "PUT" && path.EndsWith("/qemu/108/config", StringComparison.Ordinal))
                seen.Enqueue(fake.Status);
            return Wilco.FakePve.WriteFault.None;
        };

        var job = await MoveToScsiAsync(dc.Id, client);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => s.Message)));
            Assert.That(seen, Is.Not.Empty.And.All.EqualTo("stopped"));
            Assert.That(fake.Status, Is.EqualTo("running"));
        });
    }

    private async Task<JobDto> MoveToScsiAsync(string datacenterId, HttpClient? client = null)
    {
        var api = client ?? _Client;
        var started = await api.PostDataAsync<JobDto>($"/api/datacenters/{datacenterId}/tools/{ToolIds.CloudInit}/apply",
            new ToolApplyRequest { Items = [new ToolTarget { VmId = 108 }] });
        return await api.PollJobAsync(started.Id, 90);
    }

    [Test]
    public async Task IsoUpload_WhenTheTokenCannotWriteIsos_ShouldSayWhichRightIsMissingBeforeTheFileIsSent()
    {
        // Proxmox refuses the upload without Datastore.AllocateTemplate before reading its content, and cuts the connection.
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { DeniedPrivileges = ["Datastore.AllocateTemplate"] });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);

        var check = await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/isos/upload/check?fileName=test.iso&length=1048576&node=pve-node-01", new { }, ApiFactory.Json);
        var allowed = await _Client.PostAsJsonAsync(
            $"/api/datacenters/{(await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test)).Id}/isos/upload/check?fileName=test.iso&length=1048576&node=pve-node-01",
            new { }, ApiFactory.Json);
        var body = await check.Content.ReadFromJsonAsync<ApiResponse<string>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(check.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.Contain("Datastore.AllocateTemplate"));
            Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK), "jeton complet : l'envoi peut partir");
        });
    }

    [Test]
    public async Task IsoDelete_WhenTheTokenLacksDatastoreAllocate_ShouldNotOfferItAndSayWhichRightIsMissing()
    {
        // Proxmox requires Datastore.Allocate on the storage to delete an ISO; the recommended role does not have it.
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { DeniedPrivileges = ["Datastore.Allocate"] });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var denied = (await client.GetFromJsonAsync<ApiResponse<IsoLibraryDto>>($"/api/datacenters/{dc.Id}/isos", ApiFactory.Json))!.Data!;
        var free = denied.Files.First(f => f.UsedBy.Count == 0);

        var deleted = await client.DeleteAsync($"/api/datacenters/{dc.Id}/isos?volId={Uri.EscapeDataString(free.VolId)}&node={free.Node}");
        var body = await deleted.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var allowed = await GetAsync<IsoLibraryDto>($"/api/datacenters/{(await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test)).Id}/isos");

        Assert.Multiple(() =>
        {
            Assert.That(denied.DeletableStorages, Is.Empty, "Supprimer grisé");
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.Contain("Datastore.Allocate"));
            Assert.That(allowed.DeletableStorages, Does.Contain(free.Storage), "jeton complet : Supprimer proposé");
        });
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);
}
