using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     Rollbacks of the fake Proxmox, like the real one: a snapshot rollback restores the configuration of the snapshot time, a restore
///     overwriting that of the backup (vCPU, RAM, disks).
/// </summary>
[TestFixture]
public sealed class FakePveSnapshotTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Restore_WhenAnotherRestoreWritesTheSameStorageOfTheNode_ShouldFailTheLaterTaskLikeProxmox", Restore_WhenAnotherRestoreWritesTheSameStorageOfTheNode_ShouldFailTheLaterTaskLikeProxmox),
            ("RollbackSnapshot_WhenConfigChangedSince_ShouldRestoreTheSnapshotConfig", RollbackSnapshot_WhenConfigChangedSince_ShouldRestoreTheSnapshotConfig),
            ("Restore_WhenANewVmGoesToANodeWithoutTheOriginStorage_ShouldFailTheTaskLikeProxmox", Restore_WhenANewVmGoesToANodeWithoutTheOriginStorage_ShouldFailTheTaskLikeProxmox),
            ("Restore_WhenOverwritingAfterAConfigChange_ShouldPutBackTheBackupConfig", Restore_WhenOverwritingAfterAConfigChange_ShouldPutBackTheBackupConfig));

        // <summary>"can't lock file '/var/lock/pve-manager/pve-storage-…' - got timeout" when two restores write to the same storage of a node.</summary>
        void Restore_WhenAnotherRestoreWritesTheSameStorageOfTheNode_ShouldFailTheLaterTaskLikeProxmox()
        {
            var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.FromMilliseconds(200) });
            state.Backup("pve-node-01", 100, "local", "avant", false);
            Thread.Sleep(400);
            _ = state.Resources();
            var volId = (string)((List<Dictionary<string, object?>>)state.StorageContentData("pve-node-01", "local", "backup", 100))[^1]["volid"]!;

            var first = state.Restore("pve-node-01", "qemu", 990, volId, "local-lvm", false, false);
            var second = state.Restore("pve-node-01", "qemu", 991, volId, "local-lvm", false, false);
            var otherNode = state.Restore("pve-node-02", "qemu", 992, volId, "local-lvm", false, false);
            Thread.Sleep(500);
            _ = state.Resources();
            var third = state.Restore("pve-node-01", "qemu", 993, volId, "local-lvm", false, false);
            Thread.Sleep(500);
            _ = state.Resources();

            Assert.Multiple(() =>
            {
                Assert.That(state.TaskStatus("pve-node-01", first)["exitstatus"], Is.EqualTo("OK"));
                Assert.That(state.TaskStatus("pve-node-01", second)["exitstatus"], Is.EqualTo("can't lock file '/var/lock/pve-manager/pve-storage-local-lvm' - got timeout"));
                Assert.That(state.TaskStatus("pve-node-02", otherNode)["exitstatus"], Is.EqualTo("OK"), "un autre nœud : un autre verrou");
                Assert.That(state.TaskStatus("pve-node-01", third)["exitstatus"], Is.EqualTo("OK"), "le verrou est libre une fois la première finie");
                Assert.That(state.Resources().Any(r => r.GetValueOrDefault("vmid") is 991), Is.False, "machine de la restauration en échec retirée");
            });
        }

        void RollbackSnapshot_WhenConfigChangedSince_ShouldRestoreTheSnapshotConfig()
        {
            var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });
            var guest = state.Guest("pve-node-01", "qemu", 100);
            var cores = guest.Config["cores"];
            state.CreateSnapshot(guest, "avant", null, false);
            _ = state.Resources();

            guest.Config["cores"] = "12";
            guest.Config["scsi9"] = "local-lvm:vm-100-disk-9,size=8G";
            state.RollbackSnapshot(guest, "avant", false);
            _ = state.Resources();

            Assert.Multiple(() =>
            {
                Assert.That(guest.Config["cores"], Is.EqualTo(cores));
                Assert.That(guest.Config, Does.Not.ContainKey("scsi9"));
            });
        }

        void Restore_WhenANewVmGoesToANodeWithoutTheOriginStorage_ShouldFailTheTaskLikeProxmox()
        {
            var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });
            var guest = state.Guest("pve-node-01", "qemu", 100);
            guest.Config["scsi1"] = "zfs-fast:vm-100-disk-1,size=8G";
            state.Backup("pve-node-01", 100, "local", "avant", false);
            _ = state.Resources();
            var volId = (string)((List<Dictionary<string, object?>>)state.StorageContentData("pve-node-01", "local", "backup", 100))[^1]["volid"]!;

            var upid = state.Restore("pve-node-02", "qemu", 990, volId, null, false, false);
            _ = state.Resources();

            Assert.Multiple(() =>
            {
                Assert.That(state.TaskStatus("pve-node-02", upid)["exitstatus"], Is.EqualTo("storage 'zfs-fast' is not available on node 'pve-node-02'"));
                Assert.That(state.Resources().Any(r => r.GetValueOrDefault("vmid") is 990), Is.False, "machine retirée");
            });
        }

        void Restore_WhenOverwritingAfterAConfigChange_ShouldPutBackTheBackupConfig()
        {
            var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });
            var guest = state.Guest("pve-node-01", "qemu", 100);
            var cores = guest.Config["cores"];
            state.Backup("pve-node-01", 100, "local", "avant", false);
            _ = state.Resources();
            var volId = (string)((List<Dictionary<string, object?>>)state.StorageContentData("pve-node-01", "local", "backup", 100))[^1]["volid"]!;

            guest.Config["cores"] = "12";
            guest.Status = "stopped";
            state.Restore("pve-node-01", "qemu", 100, volId, null, true, false);
            _ = state.Resources();

            Assert.That(guest.Config["cores"], Is.EqualTo(cores));
        }
    }
}
