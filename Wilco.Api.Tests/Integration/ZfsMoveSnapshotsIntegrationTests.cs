using System.Net.Http.Json;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Delete the snapshots, then migrate" on ZFS: a snapshot is only deleted once everything else is checked (rights, storage, room, HA, replication,
///     lock), and the check is made again right before each deletion. A refusal says what to do and leaves every snapshot.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class ZfsMoveSnapshotsIntegrationTests : ZfsMoveTest
{
    [SetUp]
    public void TwoSnapshots()
    {
        _Guest.Snapshots.Add(new FakeSnapshot("avant-1", null, 0, false, null));
        _Guest.Snapshots.Add(new FakeSnapshot("avant-2", null, 0, false, null));
    }

    private async Task<ApiResponse<OperationResult>> MigrateAsync(string target, string? storage = null)
    {
        using var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/{_Vm}/migrate",
            new MigrateRequest { TargetNode = target, TargetStorage = storage, DeleteSnapshots = ["avant-1", "avant-2"] }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
        var jobs = _Factory.Services.GetRequiredService<IJobRunner>();
        await ApiCalls.WaitUntilAsync(() => Task.FromResult(!jobs.GetRecent().Any(j => j.DatacenterId == _Datacenter.Id && !j.IsFinished)),
            30 * ApiFactory.SlowMachineFactor, "un job du datacenter tourne encore");
        return body;
    }

    private IEnumerable<string> Snapshots => _Guest.Snapshots.Select(s => s.Name);

    private void ExpectRefusal(ApiResponse<OperationResult> answer, string says) =>
        Assert.Multiple(() =>
        {
            Assert.That(answer.Success, Is.False, "refusé avant tout job");
            Assert.That(answer.Error?.Message, Does.Contain(says).And.Contain("Rien n'est changé"));
            Assert.That(Snapshots, Is.EqualTo(new[] { "avant-1", "avant-2" }), "aucun snapshot supprimé");
            Assert.That(_Guest.Node, Is.EqualTo(_First));
        });

    [Test]
    public async Task Migrate_WhenNothingIsInTheWay_ShouldDeleteTheSnapshotsThenMove()
    {
        var answer = await MigrateAsync(_Third, "other");
        Assert.Multiple(() =>
        {
            Assert.That(answer.Success, Is.True, answer.Error?.Message);
            Assert.That(Snapshots, Is.Empty);
            Assert.That(_Guest.Node, Is.EqualTo(_Third));
            Assert.That(_State.VolumesOf(_Vm), Is.Not.Empty.And.All.StartsWith(_Third + "/other:"));
        });
    }

    [TestCase("VM.Config.Disk", "VM.Config.Disk sur /vms/101")]
    [TestCase("Datastore.AllocateSpace", "Datastore.AllocateSpace sur /storage/other")]
    [TestCase("VM.Migrate", "VM.Migrate sur /vms/101")]
    public async Task Migrate_WhenARightIsMissing_ShouldNameItAndKeepTheSnapshots(string denied, string says)
    {
        _State.DeniedNow.Add(denied);
        ExpectRefusal(await MigrateAsync(_Third, "other"), says);
    }

    [Test]
    public async Task Migrate_WhenTheArrivalStorageIsTooSmall_ShouldSayTheRoomAndKeepTheSnapshots() =>
        ExpectRefusal(await MigrateAsync(_Second, "small"), "small");

    [Test]
    public async Task Migrate_WhenAReplicationIsRunning_ShouldSayToWaitAndKeepTheSnapshots()
    {
        _State.SetReplication(_Vm, _Second, new FakeReplicationRun(DateTimeOffset.UtcNow.AddMinutes(-20), DateTimeOffset.UtcNow, Running: true));
        ExpectRefusal(await MigrateAsync(_Second), "réplication");
    }

    [Test]
    public async Task Migrate_WhenReplicatedToAnotherNode_ShouldNameItAndKeepTheSnapshots()
    {
        _State.SetReplication(_Vm, _Second, new FakeReplicationRun(DateTimeOffset.UtcNow.AddMinutes(-20), DateTimeOffset.UtcNow));
        var answer = await MigrateAsync(_Third, "other");
        Assert.Multiple(() =>
        {
            Assert.That(answer.Error?.Message, Does.Contain($"Elle est répliquée vers {_Second}"));
            Assert.That(Snapshots, Is.EqualTo(new[] { "avant-1", "avant-2" }), "aucun snapshot supprimé");
            Assert.That(_Guest.Node, Is.EqualTo(_First));
        });
    }

    /// <summary>To its replication target the snapshots are already there: Proxmox takes the VM running, wilco has nothing to delete.</summary>
    [Test]
    public async Task Migrate_WhenRunningToItsReplicationTarget_ShouldKeepTheSnapshots()
    {
        _State.SetReplication(_Vm, _Second, new FakeReplicationRun(DateTimeOffset.UtcNow.AddMinutes(-20), DateTimeOffset.UtcNow));
        var answer = await MigrateAsync(_Second);
        await ApiCalls.WaitUntilAsync(() => Task.FromResult(_Guest.Node == _Second), 30 * ApiFactory.SlowMachineFactor, "la VM n'est pas arrivée");
        Assert.Multiple(() =>
        {
            Assert.That(answer.Success, Is.True, answer.Error?.Message);
            Assert.That(Snapshots, Is.EqualTo(new[] { "avant-1", "avant-2" }), "les snapshots suivent");
        });
    }

    [Test]
    public async Task Migrate_WhenTheMachineIsLocked_ShouldKeepTheSnapshots()
    {
        _Guest.Lock = "backup";
        var answer = await MigrateAsync(_Third, "other");
        Assert.Multiple(() =>
        {
            Assert.That(answer.Success, Is.False);
            Assert.That(Snapshots, Is.EqualTo(new[] { "avant-1", "avant-2" }));
        });
    }

    [Test]
    public async Task Migrate_WhenARightGoesAwayAfterTheFirstDeletion_ShouldNotDeleteTheSecondSnapshot()
    {
        _State.SnapshotDeleted = (_, _) => _State.DeniedNow.Add("VM.Config.Disk");
        await MigrateAsync(_Third, "other");
        Assert.Multiple(() =>
        {
            Assert.That(_Guest.Snapshots, Has.Count.EqualTo(1), "la vérification est refaite avant chaque suppression");
            Assert.That(_Guest.Node, Is.EqualTo(_First));
        });
    }
}
