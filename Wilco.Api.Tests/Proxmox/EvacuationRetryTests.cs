using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class EvacuationRetryTests
{
    private const long Gib = 1L << 30;

    private static MigrationCandidate Node(string name, long usedGib, long totalGib = 100, bool allowed = true, bool online = true) => new()
    {
        Node = name, Online = online, Allowed = allowed, MemUsed = usedGib * Gib, MemTotal = totalGib * Gib
    };

    private static GuestSummary Guest(int vmId, string node, string? haState = null, string status = "running") => new()
    {
        DatacenterId = "dc1", DatacenterName = "Paris", VmId = vmId, Name = $"vm-{vmId}", Node = node, Status = status, HaState = haState
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Retry_WhenATaskFails_ShouldRetryUntilTheLastAttemptExceptCertainRefusals", Retry_WhenATaskFails_ShouldRetryUntilTheLastAttemptExceptCertainRefusals),
            ("OneAtATime_WhenAnEvacuationCopiesLocalDisks_ShouldSerialize", OneAtATime_WhenAnEvacuationCopiesLocalDisks_ShouldSerialize),
            ("HaStillOnNode_WhenRunningHaGuestsRemain_ShouldNameOnlyThem", HaStillOnNode_WhenRunningHaGuestsRemain_ShouldNameOnlyThem),
            ("Short_WhenTheReasonIsLong_ShouldKeepItsFirstLineCut", Short_WhenTheReasonIsLong_ShouldKeepItsFirstLineCut),
            ("NextTarget_WhenNodesAreUnavailableOrRefusedByProxmox_ShouldSkipThem", NextTarget_WhenNodesAreUnavailableOrRefusedByProxmox_ShouldSkipThem),
            ("NextTarget_WhenTheRefusedNodeIsFull_ShouldTakeTheNextNodeWithRoom", NextTarget_WhenTheRefusedNodeIsFull_ShouldTakeTheNextNodeWithRoom),
            ("Deviations_WhenTheHaMovedAnEvacuatedGuest_ShouldNameExpectedAndActualNodes", Deviations_WhenTheHaMovedAnEvacuatedGuest_ShouldNameExpectedAndActualNodes),
            ("NextTarget_WhenNoOtherNodeHasRoomUnderTheReserve_ShouldReturnNull", NextTarget_WhenNoOtherNodeHasRoomUnderTheReserve_ShouldReturnNull),
            ("""LowersParallelism_WhenAMigrationFails_ShouldLowerOnlyForLoadFailures ("online migrate failure - blockdev-mirror failed - got timeout", true)""", () => LowersParallelism_WhenAMigrationFails_ShouldLowerOnlyForLoadFailures("online migrate failure - blockdev-mirror failed - got timeout", true)),
            ("""LowersParallelism_WhenAMigrationFails_ShouldLowerOnlyForLoadFailures ("cannot migrate from storage type", false)""", () => LowersParallelism_WhenAMigrationFails_ShouldLowerOnlyForLoadFailures("cannot migrate from storage type", false)));

        void Retry_WhenATaskFails_ShouldRetryUntilTheLastAttemptExceptCertainRefusals()
        {
            const string Timeout = "online migrate failure - error starting blockdev mirrror - VM 5021 qmp command 'blockdev-mirror' failed - got timeout";
            const string Storage = "storage migration for 'zfs_local:vm-5012-disk-0' to storage 'nas-iso' failed - cannot migrate from storage type 'zfspool' to 'nfs'";

            Assert.Multiple(() =>
            {
                Assert.That(EvacuationRetry.Retry(TaskState.Error, Timeout, 1, 3), Is.True, "essai 2 sur 3");
                Assert.That(EvacuationRetry.Retry(TaskState.Error, "migration problems", 2, 3), Is.True, "toute erreur de tâche");
                Assert.That(EvacuationRetry.Retry(TaskState.Error, Timeout, 3, 3), Is.False, "dernier essai : la question");
                Assert.That(EvacuationRetry.Retry(TaskState.Error, Storage, 1, 3), Is.False, "stockage incompatible : certain");
                Assert.That(EvacuationRetry.Retry(TaskState.Error, "can't live migrate VM with local snapshots", 1, 3), Is.False, "snapshot : certain");
                Assert.That(EvacuationRetry.Retry(TaskState.Ok, "OK", 1, 3), Is.False);
            });
        }

        void OneAtATime_WhenAnEvacuationCopiesLocalDisks_ShouldSerialize()
        {
            Assert.Multiple(() =>
            {
                Assert.That(EvacuationRetry.OneAtATime(evacuate: true, localDisks: 4), Is.True);
                Assert.That(EvacuationRetry.OneAtATime(evacuate: true, localDisks: 0), Is.False, "stockage partagé : en parallèle");
                Assert.That(EvacuationRetry.OneAtATime(evacuate: false, localDisks: 2), Is.False, "retour : inchangé");
            });
        }

        void HaStillOnNode_WhenRunningHaGuestsRemain_ShouldNameOnlyThem()
        {
            GuestSummary[] guests =
            [
                Guest(105, "pve1", "started"), Guest(106, "pve1"), Guest(107, "pve1", "started", "stopped"), Guest(108, "pve1", "ignored"),
                Guest(109, "pve2", "started")
            ];

            Assert.That(EvacuationRetry.HaStillOnNode(guests, "pve1").Select(g => g.VmId), Is.EqualTo(new[] { 105 }));
        }

        void Short_WhenTheReasonIsLong_ShouldKeepItsFirstLineCut()
        {
            Assert.Multiple(() =>
            {
                Assert.That(EvacuationRetry.Short("got timeout\nsecond line"), Is.EqualTo("got timeout"));
                Assert.That(EvacuationRetry.Short(new string('x', 300)), Has.Length.EqualTo(120));
            });
        }

        void NextTarget_WhenNodesAreUnavailableOrRefusedByProxmox_ShouldSkipThem()
        {
            MigrationCandidate[] nodes =
                [Node("pve1", 10), Node("pve2", 10, allowed: false), Node("pve3", 10, online: false), Node("pve4", 30), Node("pve5", 50)];

            var next = EvacuationRetry.NextTarget(nodes, "pve0", [], ["pve1"], 10 * Gib, 5);

            Assert.That(next, Is.EqualTo("pve4"), "pve1 en maintenance, pve2 refusé, pve3 hors ligne : le plus libre ensuite");
        }

        void NextTarget_WhenTheRefusedNodeIsFull_ShouldTakeTheNextNodeWithRoom()
        {
            MigrationCandidate[] nodes = [Node("pve-node-01", 90), Node("pve-node-02", 40), Node("pve-node-03", 10)];

            var next = EvacuationRetry.NextTarget(nodes, "pve-node-03", ["pve-node-01"], [], 20 * Gib, 5);

            Assert.That(next, Is.EqualTo("pve-node-02"));
        }

        void Deviations_WhenTheHaMovedAnEvacuatedGuest_ShouldNameExpectedAndActualNodes()
        {
            GuestSummary[] guests = [Guest(105, "pve3"), Guest(106, "pve2")];

            var moved = EvacuationRetry.Deviations([(105, "pve2"), (106, "pve2"), (107, "pve2")], guests);

            Assert.That(moved, Is.EqualTo(new[] { new EvacuationDeviation(105, "vm-105", "pve2", "pve3") }), "107 disparue : pas un écart");
        }

        void NextTarget_WhenNoOtherNodeHasRoomUnderTheReserve_ShouldReturnNull()
        {
            MigrationCandidate[] nodes = [Node("pve-node-01", 90), Node("pve-node-02", 80)];

            Assert.That(EvacuationRetry.NextTarget(nodes, "pve-node-03", ["pve-node-01"], [], 20 * Gib, 5), Is.Null, "80 + 20 > 95 utilisables");
        }

        void LowersParallelism_WhenAMigrationFails_ShouldLowerOnlyForLoadFailures(string reason, bool lowers) =>
            Assert.That(EvacuationRetry.LowersParallelism(reason), Is.EqualTo(lowers));
    }
}
