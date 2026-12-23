using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class LiveReadingsTests
{
    private static readonly DateTimeOffset _T0 = new(2026, 10, 23, 12, 0, 0, TimeSpan.Zero);

    private static PveResource Node(string name, string status = "online") =>
        new() { Id = "node/" + name, Type = "node", Node = name, Status = status, Cpu = 0.25, Mem = 8L << 30, MaxMem = 64L << 30 };

    private static PveResource Guest(int vmId, string node, long net, long disk, string status = "running") => new()
    {
        Id = $"qemu/{vmId}", Type = "qemu", VmId = vmId, Node = node, Status = status, Cpu = 0.5, Mem = 2L << 30, MaxMem = 4L << 30, NetIn = net, NetOut = net / 2,
        DiskRead = disk, DiskWrite = disk / 4
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("DetailMemory_WhenReadTwice_ShouldGiveRatesPerNicAndDiskFromTheSecondReadingAndAttachThemToTheGuest", DetailMemory_WhenReadTwice_ShouldGiveRatesPerNicAndDiskFromTheSecondReadingAndAttachThemToTheGuest),
            ("Build_WhenTheDatacenterIsFollowed_ShouldGiveOnlineNodesWithTheDiskOfTheirVmsAndNoGuest", Build_WhenTheDatacenterIsFollowed_ShouldGiveOnlineNodesWithTheDiskOfTheirVmsAndNoGuest),
            ("Build_WhenNodesWereReadOverSsh_ShouldGiveTheirStorageAndTheMissingIostatToTheWatchedNodesOnly", Build_WhenNodesWereReadOverSsh_ShouldGiveTheirStorageAndTheMissingIostatToTheWatchedNodesOnly),
            ("TopGuests_WhenANodeRunsManyVms_ShouldKeepFiveByCpuAndFiveByRamOfItsRunningVmsOnly", TopGuests_WhenANodeRunsManyVms_ShouldKeepFiveByCpuAndFiveByRamOfItsRunningVmsOnly),
            ("Ceph_WhenStatusAndOsdTreeAreRead_ShouldGiveRatesIopsAndTheLatencyOfUpOsds", Ceph_WhenStatusAndOsdTreeAreRead_ShouldGiveRatesIopsAndTheLatencyOfUpOsds),
            ("Next_WhenReadTwice_ShouldGiveRatesFromTheSecondReadingOnly", Next_WhenReadTwice_ShouldGiveRatesFromTheSecondReadingOnly),
            ("Build_WhenOnlyAVmIsFollowed_ShouldReadNoNodeAndKeepOnlyItsSeries", Build_WhenOnlyAVmIsFollowed_ShouldReadNoNodeAndKeepOnlyItsSeries),
            ("DetailsToRead_WhenADetailIsWanted_ShouldListOnlyThatRunningVmAndNotContainers", DetailsToRead_WhenADetailIsWanted_ShouldListOnlyThatRunningVmAndNotContainers),
            ("Build_WhenANodeIsFollowedByName_ShouldGiveItsTopVmsAndNoOtherNode", Build_WhenANodeIsFollowedByName_ShouldGiveItsTopVmsAndNoOtherNode),
            ("Network_WhenTheLastPointIsEmpty_ShouldTakeThePreviousOne", Network_WhenTheLastPointIsEmpty_ShouldTakeThePreviousOne),
            ("Next_WhenTheVmMovedOrRestarted_ShouldGiveNoRate", Next_WhenTheVmMovedOrRestarted_ShouldGiveNoRate),
            ("Build_WithoutSshReading_ShouldGiveNoStorage", Build_WithoutSshReading_ShouldGiveNoStorage));

        void DetailMemory_WhenReadTwice_ShouldGiveRatesPerNicAndDiskFromTheSecondReadingAndAttachThemToTheGuest()
        {
            var memory = new LiveDetailMemory();
            GuestLiveDto Reading(double seconds, long net, long ops) => new()
            {
                ReadAt = _T0.AddSeconds(seconds), DisksSupported = true, Nics = [new NicCounters("net0", net, net / 2), new NicCounters("net1", 0, 0)],
                Disks = [new DiskCounters("scsi0", ops, ops / 2, ops * 4096, ops * 2048)]
            };

            var first = memory.Next(new Dictionary<int, GuestLiveDto> { [100] = Reading(0, 1000, 100) });
            var second = memory.Next(new Dictionary<int, GuestLiveDto> { [100] = Reading(4, 9000, 500) });
            var resources = new[] { Node("n1"), Guest(100, "n1", 0, 0) };
            var sample = LiveReadings.Build("dc1", _T0, resources, [new LiveGuestPoint(100, "n1", new LiveMeasures())], LiveWants.Of([LiveTarget.ForGuestDetail("dc1", 100)]),
                new Dictionary<string, double?>(), new Dictionary<string, (double?, double?)>(), null, second);
            var forgotten = memory.Next(new Dictionary<int, GuestLiveDto>());
            var again = memory.Next(new Dictionary<int, GuestLiveDto> { [100] = Reading(8, 17000, 900) });

            Assert.Multiple(() =>
            {
                Assert.That(first[100].Nics.Select(n => n.InPerSecond), Is.All.Null, "premier relevé : pas de débit");
                Assert.That(second[100].Nics[0].InPerSecond, Is.EqualTo(2000));
                Assert.That(second[100].Nics[0].OutPerSecond, Is.EqualTo(1000));
                Assert.That(second[100].Disks[0].ReadIops, Is.EqualTo(100));
                Assert.That(sample.Guests.Single().Nics!.Select(n => n.Key), Is.EqualTo(new[] { "net0", "net1" }));
                Assert.That(sample.Guests.Single().Disks!.Single().Key, Is.EqualTo("scsi0"));
                Assert.That(forgotten, Is.Empty);
                Assert.That(again[100].Nics[0].InPerSecond, Is.Null, "VM plus suivie un instant : repart sans débit");
            });
        }

        void Build_WhenTheDatacenterIsFollowed_ShouldGiveOnlineNodesWithTheDiskOfTheirVmsAndNoGuest()
        {
            var resources = new[] { Node("n2"), Node("n1"), Node("n3", "offline"), Guest(100, "n1", 0, 0), Guest(101, "n1", 0, 0), Guest(102, "n2", 0, 0) };
            var guests = new[]
            {
                new LiveGuestPoint(100, "n1", new LiveMeasures { DiskRead = 100, DiskWrite = 10 }), new LiveGuestPoint(101, "n1", new LiveMeasures { DiskRead = 50, DiskWrite = 5 }),
                new LiveGuestPoint(102, "n2", new LiveMeasures { DiskRead = 7, DiskWrite = 1 })
            };
            var wants = LiveWants.Of([LiveTarget.ForDatacenter("dc1")]);

            var sample = LiveReadings.Build("dc1", _T0, resources, guests, wants, new Dictionary<string, double?> { ["n1"] = 0.02 },
                new Dictionary<string, (double?, double?)> { ["n1"] = (1500, 900) }, new LiveCephMeasures { ReadOps = 3 });

            Assert.Multiple(() =>
            {
                Assert.That(LiveReadings.NodesToRead(resources, wants), Is.EqualTo(new[] { "n1", "n2" }), "nœud hors ligne pas lu");
                Assert.That(sample.Nodes.Select(n => n.Node), Is.EqualTo(new[] { "n1", "n2" }));
                Assert.That(sample.Nodes[0].Measures, Is.EqualTo(new LiveMeasures
                {
                    Cpu = 0.25, MemUsed = 8L << 30, MemTotal = 64L << 30, NetIn = 1500, NetOut = 900, DiskRead = 150, DiskWrite = 15, IoWait = 0.02
                }));
                Assert.That(sample.Guests, Is.Empty);
                Assert.That(sample.Ceph?.ReadOps, Is.EqualTo(3));
            });
        }

        void Build_WhenNodesWereReadOverSsh_ShouldGiveTheirStorageAndTheMissingIostatToTheWatchedNodesOnly()
        {
            var resources = new[] { Node("n1"), Node("n2"), Node("n3", "offline") };
            var storage = new Dictionary<string, StorageIoReading>
            {
                ["n1"] = new([new LiveStorageMeasures { Name = "rpool", Kind = LiveStorageKind.Pool, ReadOps = 3 }], false),
                ["n2"] = new([], true)
            };
            var wants = LiveWants.Of([LiveTarget.ForDatacenter("dc1")]);

            var sample = LiveReadings.Build("dc1", _T0, resources, [], wants, new Dictionary<string, double?>(), new Dictionary<string, (double?, double?)>(), null, storage: storage);

            Assert.Multiple(() =>
            {
                Assert.That(sample.Nodes.Select(n => n.Node), Is.EqualTo(new[] { "n1", "n2" }), "nœud hors ligne écarté");
                Assert.That(sample.Nodes[0].Storage!.Single().Name, Is.EqualTo("rpool"));
                Assert.That(sample.Nodes[0].IostatMissing, Is.False);
                Assert.That(sample.Nodes[1].Storage, Is.Null, "rien à montrer : pas de case vide");
                Assert.That(sample.Nodes[1].IostatMissing, Is.True, "dit par l'infobulle « iostat absent du nœud »");
            });
        }

        void TopGuests_WhenANodeRunsManyVms_ShouldKeepFiveByCpuAndFiveByRamOfItsRunningVmsOnly()
        {
            var resources = new List<PveResource> { Node("n1") };
            // 8 VMs: 1 to 8 take more and more CPU and less and less RAM; one stopped, one template, one from another node.
            resources.AddRange(Enumerable.Range(1, 8).Select(i => Running(i, "n1", i / 20.0, 4, (9 - i) * (1L << 30))));
            resources.Add(Running(20, "n1", 0.99, 8, 15L << 30, "stopped"));
            resources.Add(Running(21, "n1", 0.99, 8, 15L << 30, template: 1));
            resources.Add(Running(22, "n2", 0.99, 8, 15L << 30));

            var top = LiveReadings.TopGuests(resources, "n1");

            Assert.Multiple(() =>
            {
                Assert.That(LiveTops.Cpu(top).Select(t => t.Guest.VmId), Is.EqualTo(new[] { 8, 7, 6, 5, 4 }));
                Assert.That(LiveTops.Ram(top).Select(t => t.Guest.VmId), Is.EqualTo(new[] { 1, 2, 3, 4, 5 }));
                Assert.That(top.Select(g => g.VmId), Is.EquivalentTo(new[] { 1, 2, 3, 4, 5, 6, 7, 8 }), "5 + 5 réunies, sans doublon");
                Assert.That(top.Single(g => g.VmId == 8).Cpu, Is.EqualTo(1.6).Within(1e-9), "vCPU utilisés : 0,4 sur 4");
                Assert.That(top.Single(g => g.VmId == 8).Name, Is.EqualTo("vm8"));
            });
        }

        void Ceph_WhenStatusAndOsdTreeAreRead_ShouldGiveRatesIopsAndTheLatencyOfUpOsds()
        {
            var ceph = LiveReadings.Ceph(CephFixtures.Parse(CephFixtures.ReefStatus), CephFixtures.Parse(CephFixtures.OsdTree));
            var withoutTree = LiveReadings.Ceph(CephFixtures.Parse(CephFixtures.ReefStatus), null);

            Assert.Multiple(() =>
            {
                Assert.That(ceph.ReadBytes, Is.EqualTo(1048576));
                Assert.That(ceph.WriteBytes, Is.EqualTo(4194304));
                Assert.That(ceph.ReadOps, Is.EqualTo(120));
                Assert.That(ceph.WriteOps, Is.EqualTo(340));
                Assert.That(ceph.LatencyMs, Is.GreaterThan(0));
                Assert.That(withoutTree.LatencyMs, Is.Null);
            });
        }

        void Next_WhenReadTwice_ShouldGiveRatesFromTheSecondReadingOnly()
        {
            var memory = new LiveCounterMemory();

            var first = memory.Next([Guest(100, "n1", 1000, 4000)], _T0);
            var second = memory.Next([Guest(100, "n1", 4000, 16000), Guest(101, "n1", 10, 10, "stopped")], _T0.AddSeconds(3));

            Assert.Multiple(() =>
            {
                Assert.That(first.Single().Measures.NetIn, Is.Null, "premier relevé : pas de débit");
                Assert.That(second.Single().VmId, Is.EqualTo(100), "VM arrêtée écartée");
                Assert.That(second[0].Measures.NetIn, Is.EqualTo(1000));
                Assert.That(second[0].Measures.DiskRead, Is.EqualTo(4000));
                Assert.That(second[0].Measures.DiskWrite, Is.EqualTo(1000));
            });
        }

        void Build_WhenOnlyAVmIsFollowed_ShouldReadNoNodeAndKeepOnlyItsSeries()
        {
            var resources = new[] { Node("n1"), Guest(100, "n1", 0, 0) };
            var wants = LiveWants.Of([LiveTarget.ForGuest("dc1", 100)]);

            var sample = LiveReadings.Build("dc1", _T0, resources, [new LiveGuestPoint(100, "n1", new LiveMeasures()), new LiveGuestPoint(101, "n1", new LiveMeasures())],
                wants, new Dictionary<string, double?>(), new Dictionary<string, (double?, double?)>(), new LiveCephMeasures());

            Assert.Multiple(() =>
            {
                Assert.That(LiveReadings.NodesToRead(resources, wants), Is.Empty);
                Assert.That(sample.Nodes, Is.Empty);
                Assert.That(sample.Guests.Select(g => g.VmId), Is.EqualTo(new[] { 100 }));
                Assert.That(sample.Ceph, Is.Null);
            });
        }

        void DetailsToRead_WhenADetailIsWanted_ShouldListOnlyThatRunningVmAndNotContainers()
        {
            var container = Running(102, "n1", 0.1, 1, 1L << 30) with { Type = "lxc", Id = "lxc/102" };
            var resources = new[] { Node("n1"), Running(100, "n1", 0.1, 1, 1L << 30), Running(101, "n2", 0.1, 1, 1L << 30), container, Running(103, "n1", 0.1, 1, 1L << 30, "stopped") };
            var wants = LiveWants.Of([LiveTarget.ForGuestDetail("dc1", 101), LiveTarget.ForGuestDetail("dc1", 102), LiveTarget.ForGuestDetail("dc1", 103), LiveTarget.ForGuest("dc1", 100)]);

            Assert.Multiple(() =>
            {
                Assert.That(LiveReadings.DetailsToRead(resources, wants), Is.EqualTo(new[] { (101, "n2") }), "100 n'a pas demandé le détail ; 102 est un conteneur ; 103 est arrêtée");
                Assert.That(wants.Guests, Is.EquivalentTo(new[] { 100, 101, 102, 103 }), "le détail suit aussi la VM");
                Assert.That(LiveReadings.DetailsToRead(resources, LiveWants.Of([LiveTarget.ForGuest("dc1", 101)])), Is.Empty);
            });
        }

        void Build_WhenANodeIsFollowedByName_ShouldGiveItsTopVmsAndNoOtherNode()
        {
            var resources = new[] { Node("n1"), Node("n2"), Running(1, "n1", 0.5, 2, 1L << 30), Running(2, "n2", 0.5, 2, 1L << 30) };
            var wants = LiveWants.Of([LiveTarget.ForNode("dc1", "n1"), LiveTarget.ForDatacenter("dc1")]);

            var sample = LiveReadings.Build("dc1", _T0, resources, [], wants, new Dictionary<string, double?>(), new Dictionary<string, (double?, double?)>(), null);

            Assert.Multiple(() =>
            {
                Assert.That(sample.Nodes.Single(n => n.Node == "n1").Top!.Select(t => t.VmId), Is.EqualTo(new[] { 1 }));
                Assert.That(sample.Nodes.Single(n => n.Node == "n2").Top, Is.Null, "suivi par le datacenter seulement : pas de liste");
            });
        }

        void Network_WhenTheLastPointIsEmpty_ShouldTakeThePreviousOne()
        {
            var points = new[]
            {
                new PveNodeRrdSample { Time = 120, NetIn = 200, NetOut = 100 }, new PveNodeRrdSample { Time = 60, NetIn = 1, NetOut = 1 }, new PveNodeRrdSample { Time = 180 }
            };

            Assert.That(LiveReadings.Network(points), Is.EqualTo(((double?)200, (double?)100)));
        }

        void Next_WhenTheVmMovedOrRestarted_ShouldGiveNoRate()
        {
            var memory = new LiveCounterMemory();
            memory.Next([Guest(100, "n1", 9000, 9000), Guest(101, "n1", 9000, 9000)], _T0);

            var next = memory.Next([Guest(100, "n2", 10000, 10000), Guest(101, "n1", 5, 5)], _T0.AddSeconds(3));

            Assert.That(next.Select(g => g.Measures.NetIn), Is.All.Null, "migrée : compteurs neufs ; redémarrée : compteurs repartis de zéro");
        }

        void Build_WithoutSshReading_ShouldGiveNoStorage()
        {
            var sample = LiveReadings.Build("dc1", _T0, [Node("n1")], [], LiveWants.Of([LiveTarget.ForDatacenter("dc1")]), new Dictionary<string, double?>(),
                new Dictionary<string, (double?, double?)>(), null);

            Assert.That(sample.Nodes.Single(), Has.Property("Storage").Null.And.Property("IostatMissing").False);
        }
    }

    private static PveResource Running(int vmId, string node, double cpu, double maxCpu, long mem, string status = "running", int? template = null) => new()
    {
        Id = $"qemu/{vmId}", Type = "qemu", VmId = vmId, Name = "vm" + vmId, Node = node, Status = status, Cpu = cpu, MaxCpu = maxCpu, Mem = mem, MaxMem = 16L << 30,
        Template = template
    };
}
