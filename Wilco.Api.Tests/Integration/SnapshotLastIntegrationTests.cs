using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Roll back to the last snapshot", "… and delete it", "Delete the last snapshot" on ticked VMs, against the fake Proxmox:
///     the last one is that of "current", the input is checked again, one job per action (one subtask per VM), each rollback and each
///     deletion going through the single operation (no. 42 and 43).
/// </summary>
[TestFixture]
public sealed class SnapshotLastIntegrationTests
{
    private const int VmId = 102;
    private const int NoSnapshotVmId = 104;

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public async Task SetUp()
    {
        await _Factory.ResetAsync();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string Guests(int vmId) => $"/api/datacenters/{_Datacenter.Id}/guests/{vmId}";

    private async Task<GuestTarget[]> TargetsAsync(params int[] vmIds)
    {
        var targets = new List<GuestTarget>();
        foreach (var id in vmIds)
            targets.Add(new GuestTarget { DatacenterId = _Datacenter.Id, VmId = id, Name = await NameAsync(id) });
        return [.. targets];
    }

    private async Task<string> NameAsync(int vmId) => (await GetAsync<GuestDetailDto>(Guests(vmId))).Summary.Name;

    private async Task TakeAsync(int vmId, string name)
    {
        await PostAsync<OperationResult>($"{Guests(vmId)}/snapshots", new SnapshotCreateRequest { Name = name });
        await WaitUntilAsync(async () => (await GetAsync<List<SnapshotDto>>($"{Guests(vmId)}/snapshots")).Any(s => s.Name == name));
    }

    private async Task<List<SnapshotDto>> SnapshotsAsync(int vmId) => await GetAsync<List<SnapshotDto>>($"{Guests(vmId)}/snapshots");

    [Test]
    public async Task Plan_ShouldMarkTheLatestSnapshotOfCurrentAndSetAsideAVmWithoutSnapshot()
    {
        await TakeAsync(VmId, "premier");
        await TakeAsync(VmId, "second");

        var plan = await PostAsync<BulkSnapshotLastPlanDto>("/api/guests/bulk-snapshot-last-plan",
            new BulkSnapshotLastRequest { Targets = await TargetsAsync(VmId, NoSnapshotVmId), Action = SnapshotLastAction.Rollback });
        var snapshots = await SnapshotsAsync(VmId);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Items.Select(i => (i.VmId, i.Snapshot)), Is.EqualTo(new[] { (VmId, "second") }));
            Assert.That(plan.Skipped.Select(s => s.VmId), Is.EqualTo(new[] { NoSnapshotVmId }), "aucun snapshot : laissée de côté");
            Assert.That(snapshots.Single(s => s.Latest).Name, Is.EqualTo("second"), "le dernier de l'arbre est marqué");
        });
    }

    [Test]
    public async Task RollbackDelete_WhenTheTypedNameIsRight_ShouldRollBackThenDeleteTheLatestInOneJob()
    {
        await TakeAsync(VmId, "premier");
        await TakeAsync(VmId, "second");
        var name = await NameAsync(VmId);
        var request = new BulkSnapshotLastRequest { Targets = await TargetsAsync(VmId), Action = SnapshotLastAction.RollbackDelete, Seen = await SeenAsync(VmId) };

        using var wrong = await _Client.PostAsJsonAsync("/api/guests/bulk-snapshot-rollback-delete-job", request with { Confirm = "pas-le-nom" }, ApiFactory.Json);
        var started = await PostAsync<JobDto>("/api/guests/bulk-snapshot-rollback-delete-job", request with { Confirm = name });
        var job = await WaitJobAsync(started.Id);
        var after = await SnapshotsAsync(VmId);

        Assert.Multiple(() =>
        {
            Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "le nom doit être retapé");
            Assert.That(job.Tool, Is.EqualTo(ToolIds.SnapshotRollbackDelete));
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", job.Steps.Select(s => s.Message)));
            Assert.That(job.Phases, Has.Count.EqualTo(1), "une sous-tâche par VM");
            Assert.That(job.OperationNumber, Does.StartWith("1142"), "revenir à un snapshot (42)");
            Assert.That(after.Select(s => s.Name), Is.EqualTo(new[] { "premier" }), "le dernier est revenu puis supprimé, l'autre reste");
        });
    }

    // V6A-1: wilco's rollback draws a new vmgenid (like qemu-server) and restores the name from before the renaming; the deletion that follows,
    // in the same operation, judges the VM according to this rollback (basis taken again), never "is no longer the one confirmed".
    [Test]
    public async Task RollbackDelete_WhenTheRollbackRegeneratesVmgenidAndRestoresTheOldName_ShouldStillDeleteTheSnapshot()
    {
        var oldName = await NameAsync(VmId);
        var fake = _Factory.FakePveState.Guest((await GetAsync<GuestDetailDto>(Guests(VmId))).Summary.Node, "qemu", VmId);
        fake.Config["vmgenid"] = "11111111-2222-3333-4444-555555555555";
        await TakeAsync(VmId, "avant-renommage");
        fake.Config["name"] = oldName + "-neuf";
        _Factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>().Invalidate(_Datacenter.Id);
        var name = await NameAsync(VmId);
        var request = new BulkSnapshotLastRequest
        {
            Targets = await TargetsAsync(VmId), Action = SnapshotLastAction.RollbackDelete, Seen = await SeenAsync(VmId), Confirm = name
        };

        var job = await WaitJobAsync((await PostAsync<JobDto>("/api/guests/bulk-snapshot-rollback-delete-job", request)).Id);

        Assert.Multiple(() =>
        {
            Assert.That(name, Is.EqualTo(oldName + "-neuf"), "renommée depuis le snapshot");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", job.Steps.Select(s => s.Message)));
            Assert.That(fake.Config["vmgenid"], Is.Not.EqualTo("11111111-2222-3333-4444-555555555555"), "le rollback a tiré un nouveau vmgenid");
            Assert.That(fake.Config["name"], Is.EqualTo(oldName), "le rollback a remis le nom d'alors");
            Assert.That(fake.Snapshots.Select(s => s.Name), Has.None.EqualTo("avant-renommage"), "le snapshot est supprimé");
        });
    }

    [Test]
    public async Task RollbackDelete_WhenTheNicWasReplacedSinceTheSnapshot_ShouldJudgeOnTheSnapshotConfigAndDelete()
    {
        var fake = _Factory.FakePveState.Guest((await GetAsync<GuestDetailDto>(Guests(VmId))).Summary.Node, "qemu", VmId);
        fake.Config["net0"] = "virtio=BC:24:11:AA:AA:01,bridge=vmbr0";
        await TakeAsync(VmId, "avant-carte");
        // Card replaced since the snapshot (new MAC): wilco's rollback restores the old one.
        fake.Config["net0"] = "virtio=BC:24:11:BB:BB:02,bridge=vmbr0";
        _Factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>().Invalidate(_Datacenter.Id);
        var name = await NameAsync(VmId);
        var request = new BulkSnapshotLastRequest
        {
            Targets = await TargetsAsync(VmId), Action = SnapshotLastAction.RollbackDelete, Seen = await SeenAsync(VmId), Confirm = name
        };

        var job = await WaitJobAsync((await PostAsync<JobDto>("/api/guests/bulk-snapshot-rollback-delete-job", request)).Id);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", job.Steps.Select(s => s.Message)));
            Assert.That(fake.Config["net0"], Does.Contain("BC:24:11:AA:AA:01"), "le rollback a remis l'ancienne carte");
            Assert.That(fake.Snapshots.Select(s => s.Name), Has.None.EqualTo("avant-carte"), "le snapshot est supprimé");
        });
    }

    [Test]
    public async Task Rollback_ShouldKeepTheSnapshotAndDelete_ShouldRemoveOnlyTheLatest()
    {
        await TakeAsync(VmId, "premier");
        await TakeAsync(VmId, "second");
        var name = await NameAsync(VmId);

        var rolled = await WaitJobAsync((await PostAsync<JobDto>("/api/guests/bulk-snapshot-rollback-job",
            new BulkSnapshotLastRequest { Targets = await TargetsAsync(VmId), Action = SnapshotLastAction.Rollback, Confirm = name, Seen = await SeenAsync(VmId) })).Id);
        var keptAfterRollback = await SnapshotsAsync(VmId);
        var deleted = await WaitJobAsync((await PostAsync<JobDto>("/api/guests/bulk-snapshot-delete-job",
            new BulkSnapshotLastRequest { Targets = await TargetsAsync(VmId), Action = SnapshotLastAction.Delete, Confirm = name, Seen = await SeenAsync(VmId) })).Id);
        var keptAfterDelete = await SnapshotsAsync(VmId);

        Assert.Multiple(() =>
        {
            Assert.That(rolled.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", rolled.Steps.Select(s => s.Message)));
            Assert.That(keptAfterRollback.Select(s => s.Name), Is.EquivalentTo(new[] { "premier", "second" }), "revenir ne supprime rien");
            Assert.That(deleted.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", deleted.Steps.Select(s => s.Message)));
            Assert.That(deleted.OperationNumber, Does.StartWith("1143"), "supprimer un snapshot (43)");
            Assert.That(keptAfterDelete.Select(s => s.Name), Is.EqualTo(new[] { "premier" }));
        });
    }

    [Test]
    public async Task Delete_WhenASnapshotIsTakenAfterTheWindowOpened_ShouldRefuseAndKeepBoth()
    {
        // The window showed "vu" as the last snapshot; another is taken in the meantime, it would become the last.
        await TakeAsync(VmId, "vu");
        var seen = await SeenAsync(VmId);
        await TakeAsync(VmId, "pris-entre-temps");

        using var response = await _Client.PostAsJsonAsync("/api/guests/bulk-snapshot-delete-job",
            new BulkSnapshotLastRequest { Targets = await TargetsAsync(VmId), Action = SnapshotLastAction.Delete, Confirm = await NameAsync(VmId), Seen = seen }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        await Task.Delay(500);
        var kept = await SnapshotsAsync(VmId);

        Assert.Multiple(() =>
        {
            Assert.That(body!.Success, Is.False, "refusé : le dernier snapshot a changé");
            Assert.That(body.Error?.Message, Does.Contain("rouvrez"));
            Assert.That(kept.Select(s => s.Name), Is.EquivalentTo(new[] { "vu", "pris-entre-temps" }), "rien supprimé");
        });
    }

    [Test]
    public async Task MoveDisks_WhenASnapshotIsTakenAfterTheWindowOpened_ShouldRefuseAndKeepBothAndTheDisk()
    {
        // Window opened with "vu", "pris-entre-temps" taken in another session, then Move.
        await TakeAsync(VmId, "vu");
        var (disk, target) = await MovableDiskAsync(VmId);
        await TakeAsync(VmId, "pris-entre-temps");

        var body = await MoveDisksAsync(VmId, disk, target, ["vu"]);
        await Task.Delay(500);
        var after = await GetAsync<GuestDetailDto>(Guests(VmId));
        var kept = await SnapshotsAsync(VmId);

        Assert.Multiple(() =>
        {
            Assert.That(body.Success, Is.False, "refusé : la VM a un snapshot que la fenêtre n'a pas montré");
            Assert.That(body.Error?.Message, Does.Contain("rouvrez"));
            Assert.That(kept.Select(s => s.Name), Is.EquivalentTo(new[] { "vu", "pris-entre-temps" }), "aucun snapshot supprimé");
            Assert.That(after.Disks.Single(d => d.Key == disk.Key).Storage, Is.EqualTo(disk.Storage), "le disque n'a pas bougé");
        });
    }

    [Test]
    public async Task MoveDisks_WhenTheSnapshotsAreThoseSeen_ShouldDeleteThemThenMove()
    {
        await TakeAsync(VmId, "vu");
        var (disk, target) = await MovableDiskAsync(VmId);

        var body = await MoveDisksAsync(VmId, disk, target, ["vu"]);
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var job = await WaitJobAsync(body.Data!.Id);
        var after = await GetAsync<GuestDetailDto>(Guests(VmId));
        var left = await SnapshotsAsync(VmId);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", job.Steps.Select(s => s.Message)));
            Assert.That(left, Is.Empty, "le snapshot vu est supprimé");
            Assert.That(after.Disks.Single(d => d.Key == disk.Key).Storage, Is.EqualTo(target), "puis le disque déplacé");
        });
    }

    [Test]
    public async Task Job_WhenNoVmHasASnapshot_ShouldRefuseWithoutStartingAnything()
    {
        using var response = await _Client.PostAsJsonAsync("/api/guests/bulk-snapshot-delete-job",
            new BulkSnapshotLastRequest { Targets = await TargetsAsync(NoSnapshotVmId), Action = SnapshotLastAction.Delete, Confirm = await NameAsync(NoSnapshotVmId) }, ApiFactory.Json);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    /// <summary>The plan the window shows (last snapshot of each VM), sent back as is at launch.</summary>
    private async Task<IReadOnlyList<SnapshotLastItemDto>> SeenAsync(params int[] vmIds) =>
        (await PostAsync<BulkSnapshotLastPlanDto>("/api/guests/bulk-snapshot-last-plan",
            new BulkSnapshotLastRequest { Targets = await TargetsAsync(vmIds), Action = SnapshotLastAction.Delete })).Items;

    /// <summary>A movable disk of the VM and another storage of its node that accepts it (like the "Move the disks" window).</summary>
    private async Task<(GuestDisk Disk, string Target)> MovableDiskAsync(int vmId)
    {
        var disk = (await GetAsync<GuestDetailDto>(Guests(vmId))).Disks.First(d => d.Movable);
        var storages = await GetAsync<List<StorageSummary>>($"{Guests(vmId)}/disk-storages");
        return (disk, storages.First(s => s.Storage != disk.Storage).Storage);
    }

    /// <summary>"Delete the snapshots, then move": the retyped name and the snapshots seen in the window.</summary>
    private async Task<ApiResponse<JobDto>> MoveDisksAsync(int vmId, GuestDisk disk, string target, IReadOnlyList<string> seen)
    {
        using var response = await _Client.PostAsJsonAsync($"{Guests(vmId)}/disks/move-many", new MoveDisksRequest
        {
            Moves = [new DiskMoveItem { Disk = disk.Key, TargetStorage = target }], DeleteSnapshots = true, ConfirmName = await NameAsync(vmId),
            Snapshots = seen
        }, ApiFactory.Json);
        return (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
    }

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private async Task<JobDto> WaitJobAsync(string id)
    {
        JobDto? last = null;
        await WaitUntilAsync(async () => (last = await GetAsync<JobDto>($"/api/jobs/{id}")).IsFinished);
        return last!;
    }

    private static Task WaitUntilAsync(Func<Task<bool>> condition) => ApiCalls.WaitUntilAsync(condition, 30);
}
