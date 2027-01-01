using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Migration of a VM on ZFS, on and off: what the window says before leaving (copy already on the target, late, failing, elsewhere, room) and what really
///     happens then, against a fake Proxmox that follows the rules of the real one: where the VM, its disks and its replication end up.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class ZfsMovePlanIntegrationTests : ZfsMoveTest
{
    private static readonly DateTimeOffset _Synced = DateTimeOffset.UtcNow.AddMinutes(-20);

    private async Task<MigrationCandidate> CandidateAsync(string node) =>
        (await _Client.GetDataAsync<MigrationPlanDto>($"/api/datacenters/{_Datacenter.Id}/guests/{_Vm}/migration-plan")).Candidates.Single(c => c.Node == node);

    private static string Said(MigrationCandidate candidate) => string.Join('\n', candidate.Reasons.Concat(candidate.Move.Reasons.Select(MoveTexts.Sentence)));

    /// <summary>Sent to Proxmox, then the task waited for; the error of the API if it refused, null otherwise.</summary>
    private async Task<string?> MigrateAsync(string target, string? storage = null)
    {
        using var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/{_Vm}/migrate",
            new MigrateRequest { TargetNode = target, TargetStorage = storage, Online = true, WithLocalDisks = true }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
        if (body.Success)
            await ApiCalls.WaitUntilAsync(() => Task.FromResult(_State.Tasks(null, _Vm, 50).All(t => t.ContainsKey("endtime"))), 30 * ApiFactory.SlowMachineFactor, "tâche en cours");
        return body.Error?.Message;
    }

    private void Run(bool running)
    {
        _Guest.Status = running ? "running" : "stopped";
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Plan_WhenTheSamePoolIsOnTheTarget_ShouldSayNothingAndMoveTheDisksThere(bool running)
    {
        Run(running);
        var candidate = await CandidateAsync(_Second);
        var error = await MigrateAsync(_Second);
        Assert.Multiple(() =>
        {
            Assert.That(candidate.Allowed, Is.True, Said(candidate));
            Assert.That(candidate.Move.Verdict, Is.EqualTo(MoveVerdict.Yes), Said(candidate));
            Assert.That(error, Is.Null);
            Assert.That(_Guest.Node, Is.EqualTo(_Second));
            Assert.That(_State.VolumesOf(_Vm), Is.Not.Empty.And.All.StartsWith(_Second + "/tank:"));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Migrate_WhenThePoolHasAnotherNameThere_ShouldAskForItThenUseIt(bool running)
    {
        Run(running);
        var candidate = await CandidateAsync(_Third);
        var without = await MigrateAsync(_Third);
        var stayed = _Guest.Node;
        var with = await MigrateAsync(_Third, "other");
        Assert.Multiple(() =>
        {
            Assert.That(candidate.DefaultTargetStorage, Is.Not.Null, "la fenêtre demande le stockage");
            Assert.That(without, Does.Contain("tank"), "sans choix : refusé, le pool absent est nommé");
            Assert.That(stayed, Is.EqualTo(_First));
            Assert.That(with, Is.Null);
            Assert.That(_State.VolumesOf(_Vm), Is.Not.Empty.And.All.StartsWith(_Third + "/other:"));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Plan_WhenTheTargetHasTheCopy_ShouldSayItsDateAndTurnTheReplicationAround(bool running)
    {
        Run(running);
        _State.SetReplication(_Vm, _Second, new FakeReplicationRun(_Synced, _Synced));
        var candidate = await CandidateAsync(_Second);
        var error = await MigrateAsync(_Second);
        var job = (await _Client.GetDataAsync<MigrationPlanDto>($"/api/datacenters/{_Datacenter.Id}/guests/{_Vm}/migration-plan")).Candidates.Single(c => c.Node == _First);
        Assert.Multiple(() =>
        {
            Assert.That(candidate.Move.Reasons.Select(r => r.Code), Is.EqualTo(new[] { MoveCodes.CopyThere }));
            Assert.That(Said(candidate), Does.Contain(DisplayFormat.DateTimeMinutes(_Synced)).And.Contain($"de {_Second} vers {_First}"));
            Assert.That(error, Is.Null);
            Assert.That(_Guest.Node, Is.EqualTo(_Second));
            Assert.That(job.Move.Reasons.Select(r => r.Code), Is.EqualTo(new[] { MoveCodes.CopyThere }), "la copie est maintenant sur l'ancien nœud, le retour est aussi court");
        });
    }

    [Test]
    public async Task Plan_WhenRunningAndTheCopyIsElsewhere_ShouldRefuseTheOtherNodesAndAdviseTheOneThatHasIt()
    {
        _State.SetReplication(_Vm, _Second, new FakeReplicationRun(_Synced, _Synced));
        var other = await CandidateAsync(_Third);
        var target = await CandidateAsync(_Second);
        var error = await MigrateAsync(_Third, "other");
        Assert.Multiple(() =>
        {
            Assert.That(other.Allowed, Is.False);
            Assert.That(Said(other), Does.Contain($"répliquée vers {_Second}").And.Contain("éteignez-la"));
            Assert.That(target.Recommended, Is.True);
            Assert.That(error, Does.Contain($"répliquée vers {_Second}").And.Not.Contain("force"), "jamais l'erreur brute de Proxmox");
            Assert.That(_Guest.Node, Is.EqualTo(_First));
        });
    }

    [Test]
    public async Task Plan_WhenOffAndTheCopyIsElsewhere_ShouldSayThatEverythingIsCopiedAndTheReplicationMayStop()
    {
        Run(false);
        _State.SetReplication(_Vm, _Second, new FakeReplicationRun(_Synced, _Synced));
        var candidate = await CandidateAsync(_Third);
        var error = await MigrateAsync(_Third, "other");
        Assert.Multiple(() =>
        {
            Assert.That(candidate.Allowed, Is.True, Said(candidate));
            Assert.That(candidate.Move.Reasons.Select(r => r.Code), Is.EqualTo(new[] { MoveCodes.CopyLeft }));
            Assert.That(error, Is.Null);
            Assert.That(_State.VolumesOf(_Vm), Has.Some.StartsWith(_Third + "/other:"));
        });
    }

    [Test]
    public async Task Plan_WhenTheReplicationFails_ShouldSayTheErrorAndTheLastCopy()
    {
        _State.SetReplication(_Vm, _Second, new FakeReplicationRun(_Synced, DateTimeOffset.UtcNow, 3, "No common base snapshot on volume(s) tank:vm-101-disk-0\nPlease remove"));
        var candidate = await CandidateAsync(_Second);
        Assert.Multiple(() =>
        {
            Assert.That(candidate.Move.Reasons.Select(r => r.Code), Is.EqualTo(new[] { MoveCodes.CopyFailed }));
            Assert.That(Said(candidate), Does.Contain("No common base snapshot").And.Not.Contain("Please").And.Contain(DisplayFormat.DateTimeMinutes(_Synced)));
        });
    }

    [Test]
    public async Task Plan_WhenTheReplicationNeverRan_ShouldSayThatEverythingIsCopied()
    {
        _State.SetReplication(_Vm, _Second, new FakeReplicationRun(null, null));
        Assert.That((await CandidateAsync(_Second)).Move.Reasons.Select(r => r.Code), Is.EqualTo(new[] { MoveCodes.CopyFirst }));
    }

    [Test]
    public async Task Plan_WhenTheReplicationIsRunning_ShouldSayToWaitAndRefuseTheLaunch()
    {
        _State.SetReplication(_Vm, _Second, new FakeReplicationRun(_Synced, DateTimeOffset.UtcNow, Running: true));
        var candidate = await CandidateAsync(_Second);
        var error = await MigrateAsync(_Second);
        Assert.Multiple(() =>
        {
            Assert.That(candidate.Move.Reasons.Select(r => r.Code), Does.Contain(MoveCodes.CopyRunning));
            Assert.That(error, Does.Contain("en cours").And.Contain("Rien n'est changé"));
            Assert.That(_Guest.Node, Is.EqualTo(_First));
        });
    }

    [Test]
    public async Task Plan_WhenTheTargetPoolIsNearlyFull_ShouldSayTheRoomBeforeLeaving()
    {
        _State.AddZfsStorage("tight", null, 100, 99);
        _State.PutDisksOn(_Vm, "tight");
        var candidate = await CandidateAsync(_Second);
        Assert.Multiple(() =>
        {
            Assert.That(candidate.Move.Verdict, Is.EqualTo(MoveVerdict.YesBut));
            Assert.That(Said(candidate), Does.Contain("La place peut manquer sur tight"));
        });
    }

    [Test]
    public async Task Migrate_WhenTheCopyIsCutHalfWay_ShouldLeaveTheVmWholeOnItsNodeAndDeleteNothing()
    {
        var before = _State.VolumesOf(_Vm);
        _State.MigrationCuts.Add(_Vm);
        await MigrateAsync(_Second);
        Assert.Multiple(() =>
        {
            Assert.That(_Guest.Node, Is.EqualTo(_First));
            Assert.That(before, Is.SubsetOf(_State.VolumesOf(_Vm)), "tous ses disques sont encore là");
            Assert.That(_State.VolumesOf(_Vm), Has.Some.StartsWith(_Second + "/tank:"), "le disque à moitié copié reste, wilco n'efface rien sans demander");
        });
    }

    [Test]
    public async Task Migrate_WhenGoingBackToTheStartingNode_ShouldEndUpAsBefore()
    {
        _State.SetReplication(_Vm, _Second, new FakeReplicationRun(_Synced, _Synced));
        var before = _State.VolumesOf(_Vm);
        var there = await MigrateAsync(_Second);
        var back = await MigrateAsync(_First);
        Assert.Multiple(() =>
        {
            Assert.That((there, back), Is.EqualTo(((string?)null, (string?)null)));
            Assert.That(_Guest.Node, Is.EqualTo(_First));
            Assert.That(_State.VolumesOf(_Vm), Is.EqualTo(before), "disques sur le premier nœud, copie sur le second");
        });
    }
}
