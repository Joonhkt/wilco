using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class StorageTotalsTests
{
    private const long Tib = 1L << 40;

    // Two RBD pools on the same Ceph (8 TiB free, shared), seen from two nodes, plus a shared NFS and a local disk.
    private static readonly StorageSummary[] _Storages =
    [
        Storage("ceph-vm", "rbd", "n1", shared: true, used: 4 * Tib, total: 12 * Tib),
        Storage("ceph-vm", "rbd", "n2", shared: true, used: 4 * Tib, total: 12 * Tib),
        Storage("ceph-bulk", "rbd", "n1", shared: true, used: 9 * Tib, total: 17 * Tib),
        Storage("nfs", "nfs", "n1", shared: true, used: 1 * Tib, total: 10 * Tib),
        Storage("nfs", "nfs", "n2", shared: true, used: 1 * Tib, total: 10 * Tib),
        Storage("local-lvm", "lvmthin", "n1", shared: false, used: 1 * Tib, total: 2 * Tib),
        Storage("local-lvm", "lvmthin", "n2", shared: false, used: 1 * Tib, total: 2 * Tib)
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("StorageTotals_WhenABigNasIsThere_ShouldLeaveItOutOfTheCommonStorage", StorageTotals_WhenABigNasIsThere_ShouldLeaveItOutOfTheCommonStorage),
            ("HardwareTotals_WhenANodeIsOffline_ShouldStillCountItsRamAndDisks", HardwareTotals_WhenANodeIsOffline_ShouldStillCountItsRamAndDisks),
            ("StorageTotals_WhenTwoRbdStoragesShareOnePool_ShouldCountItOnce", StorageTotals_WhenTwoRbdStoragesShareOnePool_ShouldCountItOnce),
            ("StorageTotals_WhenCephPools_ShouldCountNetCapacityWithSharedFreeSpaceOnce", StorageTotals_WhenCephPools_ShouldCountNetCapacityWithSharedFreeSpaceOnce),
            ("StorageTotals_WhenNoCephStorage_ShouldSumDistinctStorages", StorageTotals_WhenNoCephStorage_ShouldSumDistinctStorages));

        void StorageTotals_WhenABigNasIsThere_ShouldLeaveItOutOfTheCommonStorage()
        {
            // Before: a nearly empty 27.9 TB NAS crushed the average ("1%"); only Ceph and the nodes' local disks count.
            StorageSummary[] storages =
            [
                Storage("ceph-vm", "rbd", "n1", shared: true, used: 6 * Tib, total: 10 * Tib),
                Storage("local-lvm", "lvmthin", "n1", shared: false, used: 1 * Tib, total: 2 * Tib),
                Storage("nas", "nfs", "n1", shared: true, used: Tib / 4, total: 28 * Tib),
                Storage("backup", "pbs", "n1", shared: true, used: 3 * Tib, total: 20 * Tib),
                Storage("smb", "cifs", "n1", shared: true, used: 1 * Tib, total: 8 * Tib),
                Storage("san", "lvm", "n1", shared: true, used: 1 * Tib, total: 4 * Tib)
            ];

            Assert.Multiple(() =>
            {
                Assert.That(InventoryMapper.StorageTotals(storages), Is.EqualTo((7 * Tib, 12 * Tib)));
                Assert.That(storages.Where(InventoryMapper.IsNas).Select(s => s.Storage), Is.EqualTo(new[] { "nas", "backup", "smb", "san" }));
            });
        }

        void HardwareTotals_WhenANodeIsOffline_ShouldStillCountItsRamAndDisks()
        {
            NodeSummary[] nodes =
            [
                new() { DatacenterId = "dc", DatacenterName = "DC", Name = "n1", Status = "online", MemTotal = 128L << 30 },
                new() { DatacenterId = "dc", DatacenterName = "DC", Name = "n2", Status = "offline", MemTotal = 128L << 30 }
            ];
            StorageSummary[] storages = [_Storages[5], _Storages[6] with { Active = false }];

            var (ram, storage) = InventoryMapper.HardwareTotals(nodes, storages);

            Assert.Multiple(() =>
            {
                Assert.That(ram, Is.EqualTo(256L << 30), "coût de l'infrastructure : le nœud éteint coûte toujours");
                Assert.That(storage, Is.EqualTo(4 * Tib), "son disque local aussi");
            });
        }

        void StorageTotals_WhenTwoRbdStoragesShareOnePool_ShouldCountItOnce()
        {
            // ceph-vm and ceph-vm-krbd: two storages on the same pool (same figures), plus ceph-bulk.
            StorageSummary[] storages =
            [
                Storage("ceph-vm", "rbd", "n1", shared: true, used: 4 * Tib, total: 12 * Tib),
                Storage("ceph-vm-krbd", "rbd", "n1", shared: true, used: 4 * Tib, total: 12 * Tib),
                Storage("ceph-bulk", "rbd", "n1", shared: true, used: 9 * Tib, total: 17 * Tib)
            ];

            Assert.That(InventoryMapper.StorageTotals(storages), Is.EqualTo((13 * Tib, 21 * Tib)), "4 + 9 utilisés, 8 libres, le pool partagé une fois");
        }

        void StorageTotals_WhenCephPools_ShouldCountNetCapacityWithSharedFreeSpaceOnce()
        {
            var (used, total) = InventoryMapper.StorageTotals(_Storages);

            Assert.Multiple(() =>
            {
                Assert.That(used, Is.EqualTo((4 + 9 + 1 + 1) * Tib), "le NFS n'entre pas dans le stockage commun");
                // Pools: 13 TiB used + 8 TiB free (and not 12 + 17 = 29 TiB), net of copies (never the raw capacity of the disks).
                Assert.That(total, Is.EqualTo((13 + 8 + 2 + 2) * Tib));
            });
        }

        void StorageTotals_WhenNoCephStorage_ShouldSumDistinctStorages()
        {
            var withoutCeph = _Storages.Where(s => s.Type != "rbd").ToList();

            Assert.That(InventoryMapper.StorageTotals(withoutCeph), Is.EqualTo((2 * Tib, 4 * Tib)));
        }
    }

    private static StorageSummary Storage(string id, string type, string node, bool shared, long used, long total) => new()
    {
        DatacenterId = "dc", Storage = id, Node = node, Type = type, Shared = shared, Active = true, Used = used, Total = total
    };
}
