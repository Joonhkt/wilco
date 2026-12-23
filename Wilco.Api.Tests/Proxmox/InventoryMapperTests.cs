using Entities.Models;
using Wilco.Api.Proxmox;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class InventoryMapperTests
{
    private const long Gib = 1L << 30;

    private static readonly PveResource[] _Resources =
    [
        new() { Type = "node", Node = "n1", Status = "online", Cpu = 0.2, MaxCpu = 32, Mem = 20 * Gib, MaxMem = 64 * Gib, Uptime = 100 },
        new() { Type = "node", Node = "n2", Status = "online", Cpu = 0.4, MaxCpu = 32, Mem = 30 * Gib, MaxMem = 64 * Gib, Uptime = 100 },
        new() { Type = "node", Node = "n3", Status = "offline", MaxCpu = 32, MaxMem = 64 * Gib },
        new() { Type = "qemu", VmId = 100, Name = "web", Node = "n1", Status = "running", Tags = "prod;web", HaState = "started", Pool = "acme" },
        new() { Type = "qemu", VmId = 101, Name = "db", Node = "n2", Status = "stopped" },
        new() { Type = "lxc", VmId = 200, Name = "dns", Node = "n1", Status = "running" },
        new() { Type = "qemu", VmId = 9000, Name = "tpl", Node = "n1", Status = "stopped", Template = 1 },
        new() { Type = "storage", Storage = "ceph", PluginType = "rbd", Node = "n1", Status = "available", Shared = 1, Disk = 4 * Gib, MaxDisk = 10 * Gib, Content = "images" },
        new() { Type = "storage", Storage = "ceph", PluginType = "rbd", Node = "n2", Status = "available", Shared = 1, Disk = 4 * Gib, MaxDisk = 10 * Gib, Content = "images" },
        new() { Type = "storage", Storage = "local-lvm", Node = "n1", Status = "available", Disk = 1 * Gib, MaxDisk = 2 * Gib },
        new() { Type = "storage", Storage = "local-lvm", Node = "n2", Status = "available", Disk = 1 * Gib, MaxDisk = 2 * Gib }
    ];

    [Test]
    public void AllRules()
    {
        // The order of content types changed on each load (Node › Storages, Datacenter › Storage).
        void SortedContent_WhenProxmoxChangesTheOrder_ShouldAlwaysGiveTheSameOrder()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryMapper.SortedContent("rootdir,images"), Is.EqualTo(InventoryMapper.SortedContent("images,rootdir")));
                Assert.That(InventoryMapper.SortedContent("vztmpl, iso,backup,iso"), Is.EqualTo("backup,iso,vztmpl"));
                Assert.That(InventoryMapper.SortedContent(null), Is.Empty);
            });
        }

        Scenarios.Run(
            ("SortedContent_WhenProxmoxChangesTheOrder_ShouldAlwaysGiveTheSameOrder", SortedContent_WhenProxmoxChangesTheOrder_ShouldAlwaysGiveTheSameOrder),
            ("Totals_ShouldCountSharedStorageOnceAndIgnoreTemplatesAndOfflineNodes", Totals_ShouldCountSharedStorageOnceAndIgnoreTemplatesAndOfflineNodes),
            ("Nodes_WhenAnOnlineNodeComesWithoutMaxCpuNorMaxMem_ShouldMarkItsStatsUnavailable", Nodes_WhenAnOnlineNodeComesWithoutMaxCpuNorMaxMem_ShouldMarkItsStatsUnavailable),
            ("DiskSizes_WhenAVmHasSeveralDisksOnSeveralStorages_ShouldSumThemOncePerVolume", DiskSizes_WhenAVmHasSeveralDisksOnSeveralStorages_ShouldSumThemOncePerVolume),
            ("Guests_ShouldMapTypeTagsHaAndTemplate", Guests_ShouldMapTypeTagsHaAndTemplate),
            ("Guests_WhenProxmoxListsAVmTwiceOnItsNode_ShouldKeepItOnce", Guests_WhenProxmoxListsAVmTwiceOnItsNode_ShouldKeepItOnce),
            ("WithDiskSizes_WhenTheSumIsKnown_ShouldReplaceTheBootDiskButNeverLowerIt", WithDiskSizes_WhenTheSumIsKnown_ShouldReplaceTheBootDiskButNeverLowerIt),
            ("Nodes_ShouldCountGuestsWithoutTemplatesAndAttachIp", Nodes_ShouldCountGuestsWithoutTemplatesAndAttachIp),
            ("Cluster_WhenStandaloneNode_ShouldHaveNoClusterName", Cluster_WhenStandaloneNode_ShouldHaveNoClusterName),
            ("StatsUnavailable_WhenMaxMemAndMaxCpuAreMissingOrZero_ShouldBeTrue (null, null, true)", () => StatsUnavailable_WhenMaxMemAndMaxCpuAreMissingOrZero_ShouldBeTrue(null, null, true)),
            ("StatsUnavailable_WhenMaxMemAndMaxCpuAreMissingOrZero_ShouldBeTrue (0L, 0.0, true)", () => StatsUnavailable_WhenMaxMemAndMaxCpuAreMissingOrZero_ShouldBeTrue(0L, 0.0, true)),
            ("StatsUnavailable_WhenMaxMemAndMaxCpuAreMissingOrZero_ShouldBeTrue (64L, null, false)", () => StatsUnavailable_WhenMaxMemAndMaxCpuAreMissingOrZero_ShouldBeTrue(64L, null, false)),
            ("StatsUnavailable_WhenMaxMemAndMaxCpuAreMissingOrZero_ShouldBeTrue (null, 16.0, false)", () => StatsUnavailable_WhenMaxMemAndMaxCpuAreMissingOrZero_ShouldBeTrue(null, 16.0, false)));

        void Totals_ShouldCountSharedStorageOnceAndIgnoreTemplatesAndOfflineNodes()
        {
            var dc = TestData.Datacenter();
            var guests = InventoryMapper.Guests(dc, _Resources);
            var nodes = InventoryMapper.Nodes(dc, _Resources, [], guests);
            var totals = InventoryMapper.Totals(nodes, guests, InventoryMapper.Storages(dc, _Resources));

            Assert.Multiple(() =>
            {
                Assert.That(totals.NodesOnline, Is.EqualTo(2));
                Assert.That(totals.NodesTotal, Is.EqualTo(3));
                Assert.That(totals.GuestsTotal, Is.EqualTo(3), "le template n'est pas une VM active");
                Assert.That(totals.GuestsRunning, Is.EqualTo(2));
                Assert.That(totals.CpuCores, Is.EqualTo(64));
                Assert.That(totals.CpuUsage, Is.EqualTo(0.3).Within(1e-9));
                Assert.That(totals.MemTotal, Is.EqualTo(128 * Gib));
                // ceph (shared) once: 10; local-lvm per node: 2 + 2.
                Assert.That(totals.StorageTotal, Is.EqualTo(14 * Gib));
                Assert.That(totals.StorageUsed, Is.EqualTo(6 * Gib));
            });
        }

        void Nodes_WhenAnOnlineNodeComesWithoutMaxCpuNorMaxMem_ShouldMarkItsStatsUnavailable()
        {
            // Token without Sys.Audit on /nodes/<node>: Proxmox returns the node online, without cpu, maxcpu, mem or maxmem.
            PveResource[] resources =
            [
                new() { Type = "node", Node = "blind", Status = "online" },
                new() { Type = "node", Node = "seen", Status = "online", Cpu = 0.1, MaxCpu = 16, Mem = 8 * Gib, MaxMem = 64 * Gib },
                new() { Type = "node", Node = "down", Status = "offline" }
            ];

            var nodes = InventoryMapper.Nodes(TestData.Datacenter(), resources, [], []).ToDictionary(n => n.Name);

            Assert.Multiple(() =>
            {
                Assert.That(nodes["blind"].StatsUnavailable, Is.True);
                Assert.That(nodes["blind"] is { CpuCores: 0, MemTotal: 0 }, Is.True, "les zéros restent, c'est le drapeau qui dit qu'ils sont inconnus");
                Assert.That(nodes["seen"].StatsUnavailable, Is.False);
                Assert.That(nodes["down"].StatsUnavailable, Is.False, "un nœud hors ligne n'a pas de mesure de toute façon");
            });
        }

        void DiskSizes_WhenAVmHasSeveralDisksOnSeveralStorages_ShouldSumThemOncePerVolume()
        {
            PveStorageContent[] volumes =
            [
                new() { VolId = "ceph:vm-100-disk-0", VmId = 100, Size = 8 * Gib },
                new() { VolId = "local-lvm:vm-100-disk-1", VmId = 100, Size = 1 * Gib },
                new() { VolId = "ceph:vm-100-disk-0", VmId = 100, Size = 8 * Gib },
                new() { VolId = "ceph:vm-101-disk-0", VmId = 101, Size = 32 * Gib },
                new() { VolId = "local:iso/debian.iso", Size = 600 }
            ];

            var sizes = InventoryMapper.DiskSizes(volumes);

            Assert.Multiple(() =>
            {
                Assert.That(sizes[100], Is.EqualTo(9 * Gib), "8 Go + 1 Go, le volume vu deux fois compté une fois");
                Assert.That(sizes[101], Is.EqualTo(32 * Gib));
                Assert.That(sizes, Has.Count.EqualTo(2), "sans VMID : pas un disque de VM");
            });
        }

        void Guests_WhenProxmoxListsAVmTwiceOnItsNode_ShouldKeepItOnce()
        {
            // A VM listed twice in "VMs that cannot migrate" (once out of 12).
            PveResource Vm(int id, string node) => new() { Type = "qemu", VmId = id, Name = "vm-" + id, Node = node, Status = "running" };

            var guests = InventoryMapper.Guests(TestData.Datacenter(), [Vm(101, "pve1"), Vm(101, "pve1"), Vm(102, "pve1"), Vm(102, "pve2")]);

            Assert.That(guests.Select(g => (g.Node, g.VmId)), Is.EqualTo(new[] { ("pve1", 101), ("pve1", 102), ("pve2", 102) }),
                "même nœud : une seule ; deux nœuds (migration en cours) : gardées, chacune son nœud");
        }

        void Guests_ShouldMapTypeTagsHaAndTemplate()
        {
            var guests = InventoryMapper.Guests(TestData.Datacenter(), _Resources);

            Assert.Multiple(() =>
            {
                Assert.That(guests, Has.Count.EqualTo(4));
                Assert.That(guests.Single(g => g.VmId == 200).Type, Is.EqualTo(GuestType.Lxc));
                Assert.That(guests.Single(g => g.VmId == 100).Tags, Is.EqualTo(new[] { "prod", "web" }));
                Assert.That(guests.Single(g => g.VmId == 100).HaState, Is.EqualTo("started"));
                Assert.That(guests.Single(g => g.VmId == 9000).IsTemplate, Is.True);
                Assert.That(guests.Single(g => g.VmId == 100).Pool, Is.EqualTo("acme"));
                Assert.That(guests.Single(g => g.VmId == 101).Pool, Is.Null);
            });
        }

        void WithDiskSizes_WhenTheSumIsKnown_ShouldReplaceTheBootDiskButNeverLowerIt()
        {
            IReadOnlyList<GuestSummary> guests = [.. InventoryMapper.Guests(TestData.Datacenter(), _Resources).Select(g => g with { DiskTotal = 8 * Gib })];
            var sizes = new Dictionary<int, long> { [100] = 9 * Gib, [101] = 4 * Gib };

            var shown = InventoryMapper.WithDiskSizes(guests, sizes);

            Assert.Multiple(() =>
            {
                Assert.That(shown.Single(g => g.VmId == 100).DiskTotal, Is.EqualTo(9 * Gib), "tous les disques, pas le seul disque de démarrage");
                Assert.That(shown.Single(g => g.VmId == 101).DiskTotal, Is.EqualTo(8 * Gib), "un stockage illisible ne fait pas baisser le chiffre");
                Assert.That(shown.Single(g => g.VmId == 200).DiskTotal, Is.EqualTo(8 * Gib), "sans lecture : la valeur de Proxmox");
                Assert.That(InventoryMapper.WithDiskSizes(guests, null), Is.SameAs(guests));
            });
        }

        void Nodes_ShouldCountGuestsWithoutTemplatesAndAttachIp()
        {
            var dc = TestData.Datacenter();
            var guests = InventoryMapper.Guests(dc, _Resources);
            var nodes = InventoryMapper.Nodes(dc, _Resources, [new PveClusterStatusItem { Type = "node", Name = "n1", Ip = "10.0.0.11" }], guests);

            var n1 = nodes.Single(n => n.Name == "n1");
            Assert.Multiple(() =>
            {
                Assert.That(n1.Ip, Is.EqualTo("10.0.0.11"));
                Assert.That(n1.GuestCount, Is.EqualTo(2), "web et dns, sans le modèle tpl (comme la page Nœud)");
                Assert.That(n1.RunningGuestCount, Is.EqualTo(2));
            });
        }

        void Cluster_WhenStandaloneNode_ShouldHaveNoClusterName()
        {
            var (name, quorate) = InventoryMapper.Cluster([new PveClusterStatusItem { Type = "node", Name = "pve" }]);
            Assert.Multiple(() =>
            {
                Assert.That(name, Is.Null);
                Assert.That(quorate, Is.Null);
            });
        }

        void StatsUnavailable_WhenMaxMemAndMaxCpuAreMissingOrZero_ShouldBeTrue(long? maxMemGib, double? maxCpu, bool expected) =>
            Assert.That(InventoryMapper.StatsUnavailable(new PveResource
            {
                Type = "node", Node = "n", Status = "online", MaxMem = maxMemGib is { } gib ? gib * Gib : null, MaxCpu = maxCpu
            }), Is.EqualTo(expected));
    }
}
