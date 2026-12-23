using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Restore queue: "can't lock file '/var/lock/pve-manager/pve-storage-…'" when several start together.</summary>
[TestFixture]
public sealed class RestoreLineTests
{
    private static IReadOnlyList<RestoreLane> Lanes(string node, params string[] storages) => RestoreLine.Lanes("dc", node, storages);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Rank_WhenThreeRestoresShareAStorage_ShouldServeThemOneAfterTheOther", Rank_WhenThreeRestoresShareAStorage_ShouldServeThemOneAfterTheOther),
            ("Enter_WhenTheSameRestoreComesTwice_ShouldKeepItsPlace", Enter_WhenTheSameRestoreComesTwice_ShouldKeepItsPlace),
            ("Rank_WhenARestoreSpansTwoStorages_ShouldWaitForBothAndHoldBothBackOthers", Rank_WhenARestoreSpansTwoStorages_ShouldWaitForBothAndHoldBothBackOthers),
            ("Rank_WhenTheStorageIsUnknown_ShouldWaitForEveryRestoreOfTheNode", Rank_WhenTheStorageIsUnknown_ShouldWaitForEveryRestoreOfTheNode),
            ("Rank_WhenStoragesOrNodesDiffer_ShouldLetThemRunTogether", Rank_WhenStoragesOrNodesDiffer_ShouldLetThemRunTogether));

        void Rank_WhenThreeRestoresShareAStorage_ShouldServeThemOneAfterTheOther()
        {
            var queue = new RestoreLine();
            foreach (var id in new[] { "a", "b", "c" })
                queue.Enter(id, Lanes("pve-01", "zfs_local"));

            Assert.Multiple(() =>
            {
                Assert.That(queue.Rank("a"), Is.EqualTo(new RestoreRank(1, 3)));
                Assert.That(queue.Rank("b"), Is.EqualTo(new RestoreRank(2, 3)));
                Assert.That(queue.Rank("c"), Is.EqualTo(new RestoreRank(3, 3)));
                Assert.That(new[] { queue.IsTurn("a"), queue.IsTurn("b"), queue.IsTurn("c") }, Is.EqualTo(new[] { true, false, false }));
            });

            queue.Leave("a");

            Assert.Multiple(() =>
            {
                Assert.That(queue.IsTurn("b"), Is.True, "la suivante a la main quand la première part");
                Assert.That(queue.Rank("c"), Is.EqualTo(new RestoreRank(2, 2)));
            });
        }

        void Enter_WhenTheSameRestoreComesTwice_ShouldKeepItsPlace()
        {
            var queue = new RestoreLine();
            queue.Enter("a", Lanes("pve-01", "s"));
            queue.Enter("b", Lanes("pve-01", "s"));
            queue.Enter("a", Lanes("pve-01", "s"));

            Assert.Multiple(() =>
            {
                Assert.That(queue.Count, Is.EqualTo(2));
                Assert.That(queue.Rank("a").Rank, Is.EqualTo(1));
                Assert.That(queue.Leave("zzz"), Is.False);
                Assert.That(queue.Rank("zzz").IsTurn, Is.True, "inconnue (déjà partie) : elle n'attend plus");
            });
        }

        void Rank_WhenARestoreSpansTwoStorages_ShouldWaitForBothAndHoldBothBackOthers()
        {
            var queue = new RestoreLine();
            queue.Enter("a", Lanes("pve-01", "zfs_local"));
            queue.Enter("both", Lanes("pve-01", "ceph-vm", "zfs_local"));
            queue.Enter("ceph", Lanes("pve-01", "ceph-vm"));

            Assert.Multiple(() =>
            {
                Assert.That(queue.IsTurn("both"), Is.False, "attend « a » sur zfs_local");
                Assert.That(queue.IsTurn("ceph"), Is.False, "attend « both », arrivée avant elle sur ceph-vm");
                Assert.That(queue.Rank("ceph"), Is.EqualTo(new RestoreRank(2, 2)), "« a » ne la gêne pas : une seule restauration devant elle");
            });
        }

        void Rank_WhenTheStorageIsUnknown_ShouldWaitForEveryRestoreOfTheNode()
        {
            var queue = new RestoreLine();
            queue.Enter("a", Lanes("pve-01", "zfs_local"));
            queue.Enter("unknown", RestoreLine.Lanes("dc", "pve-01", [null, " "]));
            queue.Enter("other", Lanes("pve-02", "zfs_local"));

            Assert.Multiple(() =>
            {
                Assert.That(queue.IsTurn("unknown"), Is.False);
                Assert.That(queue.IsTurn("other"), Is.True, "un autre nœud n'attend pas");
            });
        }

        void Rank_WhenStoragesOrNodesDiffer_ShouldLetThemRunTogether()
        {
            var queue = new RestoreLine();
            queue.Enter("a", Lanes("pve-01", "zfs_local"));
            queue.Enter("b", Lanes("pve-01", "ceph-vm"));
            queue.Enter("c", Lanes("pve-02", "zfs_local"));

            Assert.That(new[] { queue.IsTurn("a"), queue.IsTurn("b"), queue.IsTurn("c") }, Is.All.True, "un stockage ou un nœud chacune : en parallèle");
        }
    }
}
