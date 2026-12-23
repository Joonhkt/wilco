using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     VM page, "Add a disk" and "Clone", end to end against the fake Proxmox: new disk on the first free drive of the chosen
///     storage, full clone under a free number, refusal of a linked clone from a non-template and of a number already taken.
/// </summary>
[TestFixture]
public sealed class GuestDiskCloneIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;
    private GuestSummary _Vm = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var guests = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Datacenter.Id}", ApiFactory.Json))!.Data!.Guests;
        _Vm = guests.First(g => g is { Type: GuestType.Qemu, IsTemplate: false });
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string Root => $"/api/datacenters/{_Datacenter.Id}/guests/{_Vm.VmId}";

    [Test]
    public async Task AddDisk_ShouldCreateTheVolumeOnTheChosenStorageAtTheFirstFreeDrive()
    {
        var before = await ConfigAsync(_Vm.Node, _Vm.VmId);
        var storage = (await _Client.GetFromJsonAsync<ApiResponse<List<StorageSummary>>>($"{Root}/disk-storages", ApiFactory.Json))!.Data!.First().Storage;

        var response = await _Client.PostAsJsonAsync($"{Root}/disks", new AddDiskRequest { Storage = storage, SizeGb = 10 }, ApiFactory.Json);
        var after = await ConfigAsync(_Vm.Node, _Vm.VmId);

        var added = after.Keys.Except(before.Keys).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(added, Has.Count.EqualTo(1));
            Assert.That(after[added[0]], Does.StartWith($"{storage}:vm-{_Vm.VmId}-disk-").And.Contain("size=10G"));
        });
    }

    [Test]
    public async Task AddDisk_WhenTooBig_ShouldRefuse()
    {
        var response = await _Client.PostAsJsonAsync($"{Root}/disks", new AddDiskRequest { Storage = "ceph-vm", SizeGb = 0 }, ApiFactory.Json);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task Clone_ShouldCreateAFullCopyUnderTheProposedNumber()
    {
        var options = (await _Client.GetFromJsonAsync<ApiResponse<CloneOptionsDto>>($"{Root}/clone-options", ApiFactory.Json))!.Data!;

        var response = await _Client.PostAsJsonAsync($"{Root}/clone", new CloneRequest { Name = "clone-test", VmId = options.NextVmId }, ApiFactory.Json);
        var body = await response.Content.ReadAsStringAsync();
        var config = await ConfigAsync(_Vm.Node, options.NextVmId);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            Assert.That(options.Nodes.Select(n => n.Name), Does.Contain(_Vm.Node));
            Assert.That(config["name"], Is.EqualTo("clone-test"));
        });
    }

    [Test]
    public async Task Clone_WhenTheSourceIsInAPool_ShouldKeepTheClonePoolOfItsSource()
    {
        var guests = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Datacenter.Id}", ApiFactory.Json))!.Data!.Guests;
        var source = guests.FirstOrDefault(g => g is { IsTemplate: false, Pool.Length: > 0 });
        if (source is null)
            Assert.Ignore("Le faux Proxmox ne place aucune VM dans un pool.");
        var root = $"/api/datacenters/{_Datacenter.Id}/guests/{source.VmId}";
        var options = (await _Client.GetFromJsonAsync<ApiResponse<CloneOptionsDto>>($"{root}/clone-options", ApiFactory.Json))!.Data!;

        var response = await _Client.PostAsJsonAsync($"{root}/clone", new CloneRequest { Name = "clone-pool", VmId = options.NextVmId }, ApiFactory.Json);
        var after = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Datacenter.Id}", ApiFactory.Json))!.Data!.Guests;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.First(g => g.VmId == options.NextVmId).Pool, Is.EqualTo(source.Pool));
        });
    }

    [Test]
    public async Task Clone_WhenLinkedFromAVmOrNumberTaken_ShouldRefuse()
    {
        var linked = await _Client.PostAsJsonAsync($"{Root}/clone", new CloneRequest { Name = "lie", VmId = 9001, Linked = true }, ApiFactory.Json);
        var taken = await _Client.PostAsJsonAsync($"{Root}/clone", new CloneRequest { Name = "pris", VmId = _Vm.VmId }, ApiFactory.Json);
        var takenBody = await taken.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(linked.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(taken.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(takenBody, Does.Contain($"n° {_Vm.VmId} est pris : prenez le ").Or.Contain($"ID {_Vm.VmId} is taken: use "), "le refus donne le prochain n° libre");
        });
    }

    [Test]
    public async Task RemoveDisk_WhenOtherStoragesHoldTheSameVolumeName_ShouldDestroyOnlyTheVolumeOfTheRemovedDisk()
    {
        // Disk on a storage C, old volumes of the same name on A and B (sources kept from a move); only the one on C goes.
        // A VM other than the clones' one (its copy keeps it busy), outside a pool (the clone's one is in a pool).
        var guests = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Datacenter.Id}", ApiFactory.Json))!.Data!.Guests;
        var vm = guests.First(g => g is { Type: GuestType.Qemu, IsTemplate: false } && g.VmId != _Vm.VmId && string.IsNullOrEmpty(g.Pool));
        var before = await ConfigAsync(vm.Node, vm.VmId);
        var free = Enumerable.Range(0, 256).Where(i => !before.ContainsKey($"unused{i}")).Take(2).ToList();
        var key = Enumerable.Range(10, 21).Select(i => $"scsi{i}").First(k => !before.ContainsKey(k));
        var name = $"vm-{vm.VmId}-disk-77";
        using (var pve = _Factory.CreateFakePveClient())
        {
            var put = await pve.PutAsync($"api2/json/nodes/{vm.Node}/qemu/{vm.VmId}/config", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                [$"unused{free[0]}"] = $"local-lvm:{name}", [$"unused{free[1]}"] = $"ceph-vm:{name}", [key] = $"ceph-bulk:{name},size=4G"
            }));
            Assert.That(put.IsSuccessStatusCode, Is.True, await put.Content.ReadAsStringAsync());
        }

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/{vm.VmId}/disks/remove", new RemoveDiskRequest { Disk = key, ConfirmName = key },
            ApiFactory.Json);
        var body = await response.Content.ReadAsStringAsync();
        var volumes = (await ConfigAsync(vm.Node, vm.VmId)).Values.Where(v => v.Contains(name, StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            Assert.That(volumes, Is.EqualTo(new[] { $"ceph-vm:{name}", $"local-lvm:{name}" }), "A et B gardés, C détruit");
        });
    }

    [Test]
    public async Task RemoveDisk_WhenKeyIsUnusedVolume_ShouldDestroyOnlyThatVolumeAndRefuseAVolumeHeldTwice()
    {
        // Trash of an unused volume (unusedN); no detach, only this volume goes; a volume carried twice: refused, nothing destroyed.
        var guests = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Datacenter.Id}", ApiFactory.Json))!.Data!.Guests;
        var vm = guests.First(g => g is { Type: GuestType.Qemu, IsTemplate: false } && g.VmId != _Vm.VmId && string.IsNullOrEmpty(g.Pool));
        var before = await ConfigAsync(vm.Node, vm.VmId);
        var free = Enumerable.Range(0, 256).Where(i => !before.ContainsKey($"unused{i}")).Take(4).ToList();
        var name = $"vm-{vm.VmId}-disk-88";
        var twice = $"vm-{vm.VmId}-disk-89";
        using (var pve = _Factory.CreateFakePveClient())
        {
            var put = await pve.PutAsync($"api2/json/nodes/{vm.Node}/qemu/{vm.VmId}/config", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                [$"unused{free[0]}"] = $"local-lvm:{name}", [$"unused{free[1]}"] = $"ceph-vm:{name}",
                [$"unused{free[2]}"] = $"local-lvm:{twice}", [$"unused{free[3]}"] = $"local-lvm:{twice}"
            }));
            Assert.That(put.IsSuccessStatusCode, Is.True, await put.Content.ReadAsStringAsync());
        }

        var removed = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/{vm.VmId}/disks/remove",
            new RemoveDiskRequest { Disk = $"unused{free[1]}", ConfirmName = $"unused{free[1]}" }, ApiFactory.Json);
        var removedBody = await removed.Content.ReadAsStringAsync();
        var refused = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/{vm.VmId}/disks/remove",
            new RemoveDiskRequest { Disk = $"unused{free[2]}", ConfirmName = $"unused{free[2]}" }, ApiFactory.Json);
        var after = await ConfigAsync(vm.Node, vm.VmId);

        Assert.Multiple(() =>
        {
            Assert.That(removed.StatusCode, Is.EqualTo(HttpStatusCode.OK), removedBody);
            Assert.That(after.ContainsKey($"unused{free[1]}"), Is.False, "volume inutilisé détruit");
            Assert.That(after.GetValueOrDefault($"unused{free[0]}"), Is.EqualTo($"local-lvm:{name}"), "même nom sur un autre stockage : gardé");
            Assert.That(refused.IsSuccessStatusCode, Is.False, "volume porté deux fois : refusé");
            Assert.That(after.Values.Count(v => v == $"local-lvm:{twice}"), Is.EqualTo(2), "rien détruit");
        });
    }

    [Test]
    public async Task RemoveDisk_WhenAContainerUnusedVolumeIsHeldByASnapshot_ShouldSayItIsKeptNotDestroyed()
    {
        // Proxmox removes the unusedN key of a volume referenced by a snapshot without destroying it; wilco never says "deleted".
        var guests = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Datacenter.Id}", ApiFactory.Json))!.Data!.Guests;
        var ct = guests.First(g => g is { Type: GuestType.Lxc, IsTemplate: false });
        var before = await ConfigAsync(ct.Node, ct.VmId, "lxc");
        var free = Enumerable.Range(0, 256).First(i => !before.ContainsKey($"unused{i}"));
        var volume = $"local-lvm:vm-{ct.VmId}-disk-77";
        using (var pve = _Factory.CreateFakePveClient())
        {
            var put = await pve.PutAsync($"api2/json/nodes/{ct.Node}/lxc/{ct.VmId}/config",
                new FormUrlEncodedContent(new Dictionary<string, string> { [$"unused{free}"] = volume }));
            Assert.That(put.IsSuccessStatusCode, Is.True, await put.Content.ReadAsStringAsync());
        }

        var fake = _Factory.FakePveState.Guest(ct.Node, "lxc", ct.VmId);
        fake.Snapshots.Add(new FakeSnapshot("avant-essai", null, 0, false, null));
        try
        {
            var removed = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/{ct.VmId}/disks/remove",
                new RemoveDiskRequest { Disk = $"unused{free}", ConfirmName = $"unused{free}" }, ApiFactory.Json);
            var body = await removed.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
            var after = await ConfigAsync(ct.Node, ct.VmId, "lxc");

            Assert.Multiple(() =>
            {
                Assert.That(removed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(after.ContainsKey($"unused{free}"), Is.False, "la clé part, comme dans Proxmox");
                Assert.That(body?.Data?.Warning, Does.Contain(volume).And.Contain("gardé par un snapshot"), "volume encore sur le stockage : dit gardé, pas supprimé");
            });
        }
        finally
        {
            fake.Snapshots.Clear();
            fake.SnapshotHeldVolumes.Clear();
        }
    }

    private async Task<Dictionary<string, string>> ConfigAsync(string node, int vmId, string type = "qemu")
    {
        using var pve = _Factory.CreateFakePveClient();
        using var document = JsonDocument.Parse(await pve.GetStringAsync($"api2/json/nodes/{node}/{type}/{vmId}/config"));
        return document.RootElement.GetProperty("data").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString());
    }
}
