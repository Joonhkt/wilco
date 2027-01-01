using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     The fake Proxmox migrates a machine on ZFS like the real one, as read in the Proxmox sources (qemu-server 9.2.26, pve-container 6.1.30, pve-storage
///     9.1.26, pve-guest-common 6.0.16): what the request refuses, what only the task finds, and where disks, snapshots and replication end up.
///     The wilco tests of the same moves rely on it.
/// </summary>
[TestFixture]
public sealed class FakePveZfsMigrationTests
{
    private const int _Vm = 101;
    private const string _First = "pve-node-01";
    private const string _Second = "pve-node-02";
    private const string _Third = "pve-node-03";

    private static readonly DateTimeOffset _Synced = DateTimeOffset.UtcNow.AddMinutes(-20);

    /// <summary>VM 101 on "tank", a pool of the first two nodes; "other" exists only on the third one, "small" (1 GiB free) on the second.</summary>
    private static (FakePveState State, FakeGuest Vm) Setup(bool running, params string[] denied)
    {
        var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero, CopyDuration = TimeSpan.Zero, DeniedPrivileges = denied });
        state.AddZfsStorage("tank", [_First, _Second]);
        state.AddZfsStorage("other", [_Third]);
        state.AddZfsStorage("small", [_Second], 100, 99);
        state.PutDisksOn(_Vm, "tank");
        var vm = Guest(state, _Vm, "qemu");
        vm.Node = _First;
        vm.Status = running ? "running" : "stopped";
        state.TakeOutOfHa(vm.Sid);
        return (state, vm);
    }

    private static FakeGuest Guest(FakePveState state, int vmId, string type) =>
        state.Guest((string)state.Resources().First(r => r.GetValueOrDefault("vmid") is int id && id == vmId)["node"]!, type, vmId);

    /// <summary>Migration to its end: its exit status and its log.</summary>
    private static (string Status, string Log) Move(FakePveState state, FakeGuest g, string target, string? storage = null)
    {
        var from = g.Node;
        var upid = state.Migrate(g, target, online: true, restart: true, withLocalDisks: true, storage);
        var status = (string)state.TaskStatus(from, upid)["exitstatus"]!;
        return (status, string.Join('\n', state.TaskLog(from, upid, 0, 500).Select(l => l["t"])));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Migrate_WhenThePoolIsOnBothNodes_ShouldMoveTheDisksAndLeaveNothingBehind(bool running)
    {
        var (state, vm) = Setup(running);
        var result = Move(state, vm, _Second);
        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo("OK"));
            Assert.That(vm.Node, Is.EqualTo(_Second));
            Assert.That(state.VolumesOf(_Vm), Is.Not.Empty.And.All.StartsWith(_Second + "/tank:"));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Migrate_WhenThePoolIsMissing_ShouldAskForAnotherAndTakeAZfsOne(bool running)
    {
        var (state, vm) = Setup(running);
        Assert.That(() => Move(state, vm, _Third), Throws.InstanceOf<FakePveException>().With.Message.EqualTo($"storage 'tank' is not available on node '{_Third}'"));
        Assert.That(Move(state, vm, _Third, "other").Status, Is.EqualTo("OK"));
        Assert.That(state.VolumesOf(_Vm), Is.Not.Empty.And.All.StartsWith(_Third + "/other:"));
    }

    [Test]
    public void Migrate_WhenTheArrivalStorageIsNotZfs_ShouldRefuseAStoppedMachineAndMirrorARunningOne()
    {
        var (state, vm) = Setup(running: false);
        var stopped = Move(state, vm, _Third, "local-lvm");
        Assert.Multiple(() =>
        {
            Assert.That(stopped.Status, Is.EqualTo("migration aborted"));
            Assert.That(stopped.Log, Does.Contain("cannot migrate from storage type 'zfspool' to 'lvmthin'"));
            Assert.That(state.VolumesOf(_Vm), Is.Not.Empty.And.All.StartsWith(_First + "/tank:"), "rien n'a bougé");
        });
        vm.Status = "running";
        Assert.That(Move(state, vm, _Third, "local-lvm").Status, Is.EqualTo("OK"));
    }

    [Test]
    public void Migrate_WhenThereIsNoRoom_ShouldLeaveTheMachineWhole()
    {
        var (state, vm) = Setup(running: false);
        var result = Move(state, vm, _Second, "small");
        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo("migration aborted"));
            Assert.That(result.Log, Does.Contain("out of space"));
            Assert.That(vm.Node, Is.EqualTo(_First));
            Assert.That(vm.Lock, Is.Null);
            Assert.That(state.VolumesOf(_Vm), Has.All.StartsWith(_First + "/tank:"));
        });
    }

    [Test]
    public void Migrate_WhenTheMachineHasASnapshot_ShouldOnlyTakeItStoppedOrReplicated()
    {
        var (state, vm) = Setup(running: true);
        vm.Snapshots.Add(new FakeSnapshot("avant", null, 0, false, null));
        var running = Move(state, vm, _Second);
        Assert.Multiple(() =>
        {
            Assert.That(running.Status, Is.EqualTo("migration aborted"));
            Assert.That(running.Log, Does.Contain("online storage migration not possible if non-replicated snapshot exists"));
            Assert.That(vm.Snapshots, Has.Count.EqualTo(1));
        });

        state.SetReplication(_Vm, _Second, new FakeReplicationRun(_Synced, _Synced));
        Assert.That(Move(state, vm, _Second).Status, Is.EqualTo("OK"), "allumée et répliquée : le snapshot suit");

        vm.Status = "stopped";
        Assert.That(Move(state, vm, _First).Status, Is.EqualTo("OK"), "éteinte : le snapshot suit");
        Assert.That(vm.Snapshots, Has.Count.EqualTo(1));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Migrate_WhenReplicatedToTheTarget_ShouldSwapTheReplication(bool running)
    {
        var (state, vm) = Setup(running);
        var id = state.SetReplication(_Vm, _Second, new FakeReplicationRun(_Synced, _Synced));
        Assert.That(state.VolumesOf(_Vm), Has.Some.StartsWith(_Second + "/tank:"), "la copie répliquée");

        Assert.That(Move(state, vm, _Second).Status, Is.EqualTo("OK"));
        var job = state.ReplicationJobs().Single(j => (string?)j["id"] == id);
        Assert.Multiple(() =>
        {
            Assert.That(job["source"], Is.EqualTo(_Second));
            Assert.That(job["target"], Is.EqualTo(_First));
            Assert.That(state.VolumesOf(_Vm), Has.Some.StartsWith(_First + "/tank:").And.Some.StartsWith(_Second + "/tank:"), "l'ancien disque devient la copie");
        });
    }

    [Test]
    public void Migrate_WhenReplicatedElsewhere_ShouldRefuseARunningMachineAndBreakTheReplicationOfAStoppedOne()
    {
        var (state, vm) = Setup(running: true);
        var id = state.SetReplication(_Vm, _Second, new FakeReplicationRun(_Synced, _Synced));
        Assert.That(() => Move(state, vm, _Third, "other"), Throws.InstanceOf<FakePveException>().With.Message
            .EqualTo($"Cannot live-migrate replicated VM to node '{_Third}' - not a replication target. Use 'force' to override."));

        vm.Status = "stopped";
        Assert.That(Move(state, vm, _Third, "other").Status, Is.EqualTo("OK"));
        var status = state.ReplicationStatus(_Third).Single(j => (string?)j["id"] == id);
        Assert.Multiple(() =>
        {
            Assert.That(status["target"], Is.EqualTo(_Second), "la cible ne change pas");
            Assert.That(status["fail_count"], Is.EqualTo(1));
            Assert.That(status["error"], Does.StartWith("No common base snapshot on volume(s)"));
        });
    }

    [Test]
    public void Migrate_WhenAReplicationIsRunning_ShouldFailOnItsLock()
    {
        var (state, vm) = Setup(running: true);
        state.SetReplication(_Vm, _Second, new FakeReplicationRun(_Synced, DateTimeOffset.UtcNow, Running: true));
        Assert.That(Move(state, vm, _Second).Status, Does.Contain("pve-migrate-101' - got timeout"));
        Assert.That(vm.Node, Is.EqualTo(_First));
    }

    [Test]
    public void Migrate_WhenCutHalfWay_ShouldKeepTheMachineAndLeaveAHalfCopiedDisk()
    {
        var (state, vm) = Setup(running: false);
        state.MigrationCuts.Add(_Vm);
        Assert.That(Move(state, vm, _Second).Status, Is.EqualTo("migration aborted"));
        Assert.Multiple(() =>
        {
            Assert.That(vm.Node, Is.EqualTo(_First));
            Assert.That(state.VolumesOf(_Vm).Count(v => v.StartsWith(_Second + "/", StringComparison.Ordinal)), Is.EqualTo(1), "le volume reçu à moitié");
        });
    }

    [Test]
    public void Migrate_WhenARightIsMissing_ShouldNameItLikeProxmox()
    {
        var (state, vm) = Setup(running: true, "VM.Config.Disk");
        Assert.That(() => Move(state, vm, _Third, "other"), Throws.InstanceOf<FakePveException>().With.Message.EqualTo("Permission check failed (/vms/101, VM.Config.Disk)"));
        Assert.That(Move(state, vm, _Second).Status, Is.EqualTo("OK"), "même stockage à l'arrivée : ce droit ne sert pas");
    }

    [Test]
    public void Migrate_WhenUnderHa_ShouldKeepTheStorageNameAndSwapTheReplication()
    {
        var (state, vm) = Setup(running: true);
        state.PutUnderHa(vm.Sid);
        state.SetReplication(_Vm, _Second, new FakeReplicationRun(_Synced, _Synced));
        Assert.That(Move(state, vm, _Second).Status, Is.EqualTo("OK"), "la demande passe à la haute disponibilité");
        state.Resources();
        Assert.Multiple(() =>
        {
            Assert.That(vm.Node, Is.EqualTo(_Second));
            Assert.That(state.ReplicationJobs().Single(j => j["guest"] is _Vm)["target"], Is.EqualTo(_First));
        });
    }
}
