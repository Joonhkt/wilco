using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Migration and clone through the API against the fake Proxmox: validation of the destination storage before any snapshot deletion, title
///     of the job of a bulk migration of a single VM, stored state of a number that the refused clone must not erase.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class MigrationAndCloneGesturesIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(seed: 1);
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await _Client.ArmAsync(_Datacenter.Id);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string Guests(int vmId) => $"/api/datacenters/{_Datacenter.Id}/guests/{vmId}";

    [Test]
    public async Task Migrate_WhenSnapshotsBlockAndNoArrivalStorageIsChosen_ShouldRefuseBeforeDeletingAnySnapshot()
    {
        // A running VM with a disk on a storage absent from the destination node: without a chosen storage the migration is refused;
        // the blocking snapshots must not be deleted (irreversible) before this refusal.
        var state = _Factory.FakePveState;
        var nodes = state.NodeStates().Select(n => n.Name).ToList();
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var all = await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Datacenter.Id, CancellationToken.None), CancellationToken.None);
        var summary = all.First(g => g is { Type: GuestType.Qemu, IsTemplate: false, IsRunning: true, HaState: null } && g.Node == nodes[0]);
        var guest = state.Guest(summary.Node, "qemu", summary.VmId);
        guest.Config["scsi1"] = $"zfs-fast:vm-{guest.VmId}-disk-1,size=4G";
        using var created = await _Client.PostAsJsonAsync($"{Guests(guest.VmId)}/snapshots", new SnapshotCreateRequest { Name = "avant-migration" });
        Assert.That(created.IsSuccessStatusCode, Is.True);
        // The snapshot exists when the Proxmox task is finished: read again until then, without a fixed pause.
        await ApiCalls.WaitUntilAsync(async () => (await _Client.GetDataAsync<IReadOnlyList<SnapshotDto>>($"{Guests(guest.VmId)}/snapshots")).Any(s => s.Name == "avant-migration"),
            15 * ApiFactory.SlowMachineFactor, "snapshot jamais créé");

        var response = await _Client.PostAsJsonAsync($"{Guests(guest.VmId)}/migrate", new MigrateRequest { TargetNode = nodes[1], DeleteSnapshots = ["avant-migration"] },
            ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        // A snapshot deletion that started despite the refusal would run in a job: we wait until none is running before reading again.
        var jobs = _Factory.Services.GetRequiredService<IJobRunner>();
        await ApiCalls.WaitUntilAsync(() => Task.FromResult(!jobs.GetRecent().Any(j => j.DatacenterId == _Datacenter.Id && !j.IsFinished)),
            15 * ApiFactory.SlowMachineFactor, "un job du datacenter tourne encore");

        var snapshots = await _Client.GetDataAsync<IReadOnlyList<SnapshotDto>>($"{Guests(guest.VmId)}/snapshots");
        Assert.Multiple(() =>
        {
            Assert.That(body?.Success, Is.False, "refusé : aucun stockage d'arrivée choisi");
            Assert.That(snapshots.Select(s => s.Name), Does.Contain("avant-migration"), "snapshot conservé");
        });
    }

    [Test]
    public async Task Migrate_WhenTheVmIsUnderHaAndAnArrivalStorageIsChosen_ShouldRefuseBeforeDeletingAnySnapshot()
    {
        // Proxmox hands the move to the HA manager, which ignores the chosen storage: the snapshots would be lost for a move that may not happen.
        var state = _Factory.FakePveState;
        var nodes = state.NodeStates().Select(n => n.Name).ToList();
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var datacenter = await inventory.GetDatacenterAsync(_Datacenter.Id, CancellationToken.None);
        var summary = (await inventory.GetGuestsAsync(datacenter, CancellationToken.None))
            .First(g => g is { Type: GuestType.Qemu, IsTemplate: false, IsRunning: true, HaState: null } && g.Node == nodes[0]);
        var guest = state.Guest(summary.Node, "qemu", summary.VmId);
        guest.Config["scsi1"] = $"zfs-fast:vm-{guest.VmId}-disk-1,size=4G";
        using var created = await _Client.PostAsJsonAsync($"{Guests(guest.VmId)}/snapshots", new SnapshotCreateRequest { Name = "avant-ha" });
        await ApiCalls.WaitUntilAsync(async () => (await _Client.GetDataAsync<IReadOnlyList<SnapshotDto>>($"{Guests(guest.VmId)}/snapshots")).Any(s => s.Name == "avant-ha"),
            15 * ApiFactory.SlowMachineFactor, "snapshot jamais créé");
        state.SetHa($"vm:{guest.VmId}", "started", null, create: true);
        inventory.Invalidate(_Datacenter.Id);
        var accepted = (await _Client.GetDataAsync<IReadOnlyList<SnapshotDto>>($"{Guests(guest.VmId)}/snapshots")).Select(s => s.Name).ToList();

        using var response = await _Client.PostAsJsonAsync($"{Guests(guest.VmId)}/migrate",
            new MigrateRequest { TargetNode = nodes[1], TargetStorage = "ceph-vm", DeleteSnapshots = accepted }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        var snapshots = await _Client.GetDataAsync<IReadOnlyList<SnapshotDto>>($"{Guests(guest.VmId)}/snapshots");
        state.RemoveHa($"vm:{guest.VmId}");
        Assert.Multiple(() =>
        {
            Assert.That(body?.Error?.Message, Does.Contain("Elle est sous HA").And.Contain("Retirez-la de la HA"));
            Assert.That(snapshots.Select(s => s.Name), Does.Contain("avant-ha"));
        });
    }

    [Test]
    public async Task BulkMigrate_WhenOnlyOneVmAndAnArrivalStorage_ShouldSayItInTheJobTitle()
    {
        var guest = await _Client.GetDataAsync<GuestDetailDto>(Guests(102));
        var target = new[] { "pve-node-01", "pve-node-02", "pve-node-03" }.First(n => n != guest.Summary.Node);

        var job = await _Client.PostDataAsync<JobDto>("/api/guests/bulk-migrate", new BulkMigrateRequest
        {
            TargetNode = target, TargetStorage = "ceph-vm", Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = 102, Name = guest.Summary.Name }]
        });

        Assert.That(job.Title, Does.Contain("ceph-vm"), job.Title);
    }

    [Test]
    public async Task Clone_WhenThePoolDoesNotExist_ShouldSayItInFrenchBeforeSending()
    {
        using var response = await _Client.PostAsJsonAsync($"{Guests(101)}/clone", new CloneRequest { Name = "clone-pool", VmId = 4323, Pool = "zz" }, ApiFactory.Json);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), body);
            Assert.That(body, Does.Contain("Pool zz introuvable."), body);
            Assert.That(body, Does.Not.Contain("does not exist"), "jamais la phrase brute de Proxmox");
        });
    }

    [Test]
    public async Task Clone_WhenTheNumberIsTakenBetweenTheCheckAndTheClone_ShouldSayTheNumberIsTakenInFrench()
    {
        _Factory.FakePveState.CloneRaceIds.Add(4322);

        using var response = await _Client.PostAsJsonAsync($"{Guests(101)}/clone", new CloneRequest { Name = "clone-course", VmId = 4322 }, ApiFactory.Json);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), body);
            Assert.That(body, Does.Contain("N° 4322 déjà pris"), body);
            Assert.That(body, Does.Not.Contain("unable to create"), "jamais la phrase brute de Proxmox");
        });
    }

    [Test]
    public async Task Clone_WhenProxmoxRefusesTheClone_ShouldKeepTheStateKeptForTheNumber()
    {
        const int number = 4321;
        var creations = _Factory.Services.GetRequiredService<GuestCreationCache>();
        creations.Fill(_Datacenter.Id, number, DateTimeOffset.UtcNow.AddDays(-3), DateTimeOffset.UtcNow);
        Assert.That(creations.Known(_Datacenter.Id, number), Is.Not.Null);

        using var response = await _Client.PostAsJsonAsync($"{Guests(101)}/clone", new CloneRequest { Name = "clone-refuse", VmId = number, Pool = "pool-inconnu" },
            ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK), "Proxmox refuse le pool inconnu");
            Assert.That(creations.Known(_Datacenter.Id, number), Is.Not.Null, "le clone refusé n'efface pas l'état gardé du n°");
        });
    }
}
