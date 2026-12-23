using System.Text.RegularExpressions;
using Entities.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     Fake Proxmox before a restore (configuration of a backup, effective rights of the token) and live log of a migration and
///     a disk move, in the Proxmox VE 8 format, read by the same core as the application.
/// </summary>
[TestFixture]
[Category("Slow")]
public sealed partial class FakePveRestoreAndProgressTests
{
    private static FakePveState State(params string[] denied) =>
        new(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.FromMinutes(5), DeniedPrivileges = denied });

    private static (string Node, int VmId) RunningVm(FakePveState state, int skip = 0) =>
        state.Resources().Where(r => r["type"] is "qemu" && r["status"] is "running" && r["template"] is 0 && r["vmid"] is not (101 or 105))
            .Select(r => ((string)r["node"]!, (int)r["vmid"]!)).Skip(skip).First();

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""Restore_WhenAVmIsRestored_ShouldWriteALiveLogTheRestoreParserReads ("local", false)""", () => Restore_WhenAVmIsRestored_ShouldWriteALiveLogTheRestoreParserReads("local", false)),
            ("""Restore_WhenAVmIsRestored_ShouldWriteALiveLogTheRestoreParserReads ("pbs", true)""", () => Restore_WhenAVmIsRestored_ShouldWriteALiveLogTheRestoreParserReads("pbs", true)),
            ("NodeTasks_WhenADiskMoveRuns_ShouldListItRunningLikeProxmoxAndTheSheetShouldSeeItRunning", NodeTasks_WhenADiskMoveRuns_ShouldListItRunningLikeProxmoxAndTheSheetShouldSeeItRunning),
            ("MoveDisk_WhenTheVmRuns_ShouldWriteDriveMirrorLines", MoveDisk_WhenTheVmRuns_ShouldWriteDriveMirrorLines),
            ("BackupConfig_WhenAPbsBackupIsRead_ShouldGiveTheVmConfigurationAsText", BackupConfig_WhenAPbsBackupIsRead_ShouldGiveTheVmConfigurationAsText),
            ("Migrate_WhenTheVmRuns_ShouldStartLikeProxmoxAndNameTheTarget", Migrate_WhenTheVmRuns_ShouldStartLikeProxmoxAndNameTheTarget),
            ("Permissions_WhenAPrivilegeIsDenied_ShouldAnswerThePathWithoutIt", Permissions_WhenAPrivilegeIsDenied_ShouldAnswerThePathWithoutIt));

        // <summary>The log of a restore progresses and reads like the Proxmox one (VMA: overall; PBS: disk after disk).</summary>
        void Restore_WhenAVmIsRestored_ShouldWriteALiveLogTheRestoreParserReads(string storage, bool pbs)
        {
            var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.FromSeconds(2) });
            if (!pbs)
                state.Backup("pve-node-01", 100, "local", "avant", false);
            Thread.Sleep(2500);
            _ = state.Resources();
            var volId = (string)((List<Dictionary<string, object?>>)state.StorageContentData("pve-node-01", storage, "backup", pbs ? null : 100))
                .First(v => pbs ? (string)v["volid"]! is { } id && id.Contains("/vm/", StringComparison.Ordinal) : true)["volid"]!;

            var upid = state.Restore("pve-node-01", "qemu", 990, volId, "local-lvm", false, false);
            Thread.Sleep(1000);
            var lines = state.TaskLog("pve-node-01", upid, 0, 5000).Select(l => (string)l["t"]!).ToList();
            var restore = RestoreProgressParser.Parse(lines, TimeSpan.FromSeconds(1));

            Assert.Multiple(() =>
            {
                Assert.That(restore, Is.Not.Null, string.Join("\n", lines.Take(12)));
                Assert.That(restore!.Disks, Is.Not.Empty);
                Assert.That(restore.Fraction, Is.InRange(0.2, 0.9), "environ la moitié de la durée de la tâche");
                Assert.That(restore.BytesPerSecond, Is.GreaterThan(0));
                Assert.That(restore.Remaining, Is.Not.Null);
                Assert.That(restore.Disks.Select(d => d.State), Does.Contain(RestoreDiskState.Running));
                Assert.That(lines.Any(l => l.StartsWith(pbs ? "restore proxmox backup image: " : "DEV: dev_id=1 ", StringComparison.Ordinal)), Is.True);
            });
        }

        void NodeTasks_WhenADiskMoveRuns_ShouldListItRunningLikeProxmoxAndTheSheetShouldSeeItRunning()
        {
            var state = State();
            var (node, vmId) = RunningVm(state);
            var upid = state.MoveDisk(state.Guest(node, "qemu", vmId), "scsi0", "local-lvm", delete: false);

            var onNode = state.Tasks(node, vmId, 50).Single(t => (string?)t["upid"] == upid);
            var onCluster = state.Tasks(null, null, 200).Single(t => (string?)t["upid"] == upid);
            var item = new Wilco.Api.Proxmox.PveTaskListItem
            {
                Upid = upid, Node = node, Type = (string?)onNode["type"], Id = (string?)onNode["id"], Status = (string?)onNode["status"],
                StartTime = (long?)onNode["starttime"], EndTime = (long?)onNode["endtime"]
            };
            var dto = Wilco.Api.Services.TaskQueryService.ToDto(
                new Wilco.Api.Data.DatacenterRecord { Id = "dc", Name = "dc", ApiUrl = "https://pve:8006", TokenId = "t@pve!t", TokenSecret = "s" }, item);

            Assert.Multiple(() =>
            {
                Assert.That(onNode["status"], Is.EqualTo("RUNNING"), "/nodes/{n}/tasks?source=all comme pve-manager");
                Assert.That(onNode["endtime"], Is.Not.Null);
                Assert.That(onCluster.ContainsKey("status"), Is.False, "/cluster/tasks : pas de statut tant qu'elle tourne");
                Assert.That(dto.State, Is.EqualTo(global::Entities.Models.TaskState.Running));
                Assert.That(dto.EndedAt, Is.Null);
                Assert.That(GuestSheetRules.LockingTask([dto])?.Upid, Is.EqualTo(upid), "la fiche VM se verrouille");
            });
        }

        void MoveDisk_WhenTheVmRuns_ShouldWriteDriveMirrorLines()
        {
            var state = State();
            var (node, vmId) = RunningVm(state);
            var guest = state.Guest(node, "qemu", vmId);

            var upid = state.MoveDisk(guest, "scsi0", "local-lvm", delete: false);
            var lines = state.TaskLog(node, upid, 0, 5000).Select(l => (string)l["t"]!).ToList();
            var progress = TaskProgressParser.Parse(lines, TimeSpan.FromSeconds(1));

            Assert.Multiple(() =>
            {
                Assert.That(lines[0], Does.StartWith("create full clone of drive scsi0 ("));
                Assert.That(lines, Does.Contain("drive mirror is starting for drive-scsi0"));
                Assert.That(lines.Last(), Does.Match(@"^drive-scsi0: transferred \d+\.\d (B|KiB|MiB|GiB) of \d+\.\d GiB \(\d+\.\d\d%\) in \d+s$"));
                Assert.That(progress.Phase, Is.EqualTo(TaskProgressPhase.Disks));
            });
        }

        void BackupConfig_WhenAPbsBackupIsRead_ShouldGiveTheVmConfigurationAsText()
        {
            var state = State();
            var backup = state.Resources().Where(r => r["type"] is "qemu").Select(r => ((string)r["node"]!, (int)r["vmid"]!))
                .Select(vm => (vm.Item1, Volumes: (List<Dictionary<string, object?>>)state.StorageContentData(vm.Item1, "pbs", "backup", vm.Item2)))
                .First(vm => vm.Volumes.Count > 0);

            var config = state.BackupConfig(backup.Item1, (string)backup.Volumes[0]["volid"]!);
            var parsed = RestoreAccessRules.ParseConfig(config);

            Assert.Multiple(() =>
            {
                Assert.That(config, Does.Contain("\nnet0: virtio=").And.Contain("bridge=vmbr0"));
                Assert.That(parsed.Nics.Select(n => n.Bridge), Is.EqualTo(new[] { "vmbr0" }));
                Assert.That(parsed.Storages, Is.Not.Empty);
                Assert.Throws<FakePveException>(() => state.BackupConfig(backup.Item1, "pbs:backup/vm/1/inconnue"), "archive inconnue : 500");
            });
        }

        void Migrate_WhenTheVmRuns_ShouldStartLikeProxmoxAndNameTheTarget()
        {
            var state = State();
            var (node, vmId) = RunningVm(state, skip: 1);
            var target = state.Resources().Where(r => r["type"] is "node" && (string)r["node"]! != node).Select(r => (string)r["node"]!).First();

            var upid = state.Migrate(state.Guest(node, "qemu", vmId), target, online: true, restart: false);
            var lines = state.TaskLog(node, upid, 0, 5000).Select(l => (string)l["t"]!).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(FirstLine().IsMatch(lines[0]), Is.True, lines[0]);
                Assert.That(TaskProgressParser.Parse(lines, TimeSpan.Zero).Target, Is.EqualTo(target));
            });
        }

        void Permissions_WhenAPrivilegeIsDenied_ShouldAnswerThePathWithoutIt()
        {
            var all = State().Permissions("/sdn/zones/localnetwork/vmbr0");
            var denied = State("SDN.Use").Permissions("/sdn/zones/localnetwork/vmbr0");

            Assert.Multiple(() =>
            {
                Assert.That(((Dictionary<string, object?>)all["/sdn/zones/localnetwork/vmbr0"]!)["SDN.Use"], Is.EqualTo(1), "0/1 comme Proxmox VE");
                Assert.That(((Dictionary<string, object?>)denied["/sdn/zones/localnetwork/vmbr0"]!).ContainsKey("SDN.Use"), Is.False);
            });
        }
    }

    [GeneratedRegex(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d starting migration of VM \d+ to node '[a-z0-9-]+' \(10\.0\.100\.\d+\)$")]
    private static partial Regex FirstLine();
}
