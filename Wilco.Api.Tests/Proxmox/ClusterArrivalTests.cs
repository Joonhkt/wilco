using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Cluster maintenance and card alignment: the destination storage of local disks is chosen per target node.</summary>
[TestFixture]
public sealed class ClusterArrivalTests
{
    private static readonly IReadOnlyList<StorageSummary> _Storages =
    [
        new() { DatacenterId = "dc", Storage = "local-zfs", Node = "src", Type = "zfspool", Active = true, Content = "images", Total = 1000, Used = 100 },
        new() { DatacenterId = "dc", Storage = "local-zfs", Node = "same", Type = "zfspool", Active = true, Content = "images", Total = 1000, Used = 100 },
        new() { DatacenterId = "dc", Storage = "ceph-vm", Node = "dst", Type = "rbd", Shared = true, Active = true, Content = "images", Total = 1000, Used = 100 },
        new() { DatacenterId = "dc", Storage = "ceph-small", Node = "dst", Type = "rbd", Shared = true, Active = true, Content = "images", Total = 1000, Used = 990 },
        new() { DatacenterId = "dc", Storage = "zfs-dst", Node = "dst", Type = "zfspool", Active = true, Content = "images", Total = 1000, Used = 100 }
    ];

    private static EvacuationCandidate Candidate(int vmId) =>
        new(vmId, true, 0, 0, null, new Dictionary<string, IReadOnlyList<string>>(), [], ["local-zfs"], LocalDiskTotal: 50);

    private static ClusterPlanGuest Guest(int vmId, bool running = true) =>
        new(vmId, $"vm{vmId}", GuestType.Qemu, "src", running, 0, 0, null, Candidate(vmId));

    private static ClusterPlanDto Plan(params (int VmId, string Target)[] moves) => new()
    {
        Steps = [new ClusterPlanStepDto { Number = 1, Node = "src", Guests = [.. moves.Select(m => new MaintenanceGuestDto { VmId = m.VmId, Target = m.Target, Migratable = true })] }]
    };

    [Test]
    public void ArrivalChoices_WhenTheTargetLacksTheLocalStorage_ShouldOfferItsStoragesWithRoom()
    {
        var choices = ClusterMigrationPlanner.ArrivalChoices(Plan((101, "dst"), (102, "dst")), [Guest(101), Guest(102)], _Storages);

        Assert.Multiple(() =>
        {
            Assert.That(choices.Select(c => c.Node), Is.EqualTo(new[] { "dst" }), "un choix par nœud cible");
            Assert.That(choices[0].VmIds, Is.EqualTo(new[] { 101, 102 }));
            Assert.That(choices[0].Storages.Select(s => s.Storage), Is.EquivalentTo(new[] { "ceph-vm", "zfs-dst" }), "ceph-small trop plein pour 100 o");
        });
    }

    [Test]
    public void ArrivalChoices_WhenTheTargetHasTheSameStorage_ShouldAskNothing() =>
        Assert.That(ClusterMigrationPlanner.ArrivalChoices(Plan((101, "same")), [Guest(101)], _Storages), Is.Empty);

    [Test]
    public void ArrivalChoices_WhenTheVmIsStopped_ShouldOfferOnlyStoragesOfItsType() =>
        Assert.That(ClusterMigrationPlanner.ArrivalChoices(Plan((101, "dst")), [Guest(101, running: false)], _Storages)[0].Storages.Select(s => s.Storage),
            Is.EqualTo(new[] { "zfs-dst" }));

    [Test]
    public void ArrivalChoices_WhenTheVmIsShutDownOrItsDiskMovedFirst_ShouldAskNothing()
    {
        var plan = Plan((101, "dst"), (102, "dst")) with
        {
            LocalDiskGuests =
            [
                new ClusterLocalDiskGuestDto { VmId = 101, Choice = MaintenanceLocalDisks.Shutdown },
                new ClusterLocalDiskGuestDto { VmId = 102, Choice = MaintenanceLocalDisks.MoveDisk }
            ]
        };

        Assert.That(ClusterMigrationPlanner.ArrivalChoices(plan, [Guest(101), Guest(102)], _Storages), Is.Empty);
    }

    [Test]
    public void ArrivalChoices_WhenTheVmMovesTwiceToTheSameTarget_ShouldCountItOnce()
    {
        var plan = Plan((101, "dst")) with
        {
            Steps =
            [
                new ClusterPlanStepDto { Number = 1, Node = "src", Guests = [new MaintenanceGuestDto { VmId = 101, Target = "dst", Migratable = true }] },
                new ClusterPlanStepDto { Number = 2, Node = "same", Guests = [new MaintenanceGuestDto { VmId = 101, Target = "dst", Migratable = true }] }
            ]
        };

        Assert.That(ClusterMigrationPlanner.ArrivalChoices(plan, [Guest(101)], _Storages)[0].VmIds, Is.EqualTo(new[] { 101 }));
    }

    [Test]
    public void ArrivalChoices_WhenTheVmStaysPut_ShouldAskNothing()
    {
        var plan = new ClusterPlanDto
        {
            Steps = [new ClusterPlanStepDto { Number = 1, Node = "src", Guests = [new MaintenanceGuestDto { VmId = 101, Target = "dst", Migratable = false }] }]
        };

        Assert.That(ClusterMigrationPlanner.ArrivalChoices(plan, [Guest(101)], _Storages), Is.Empty);
    }

    [Test]
    public void MissingArrival_WhenEveryTargetHasOneOfItsStorages_ShouldBeNull()
    {
        var choices = ClusterMigrationPlanner.ArrivalChoices(Plan((101, "dst")), [Guest(101)], _Storages);

        Assert.That(MigrationStorageRules.MissingArrival(choices, new Dictionary<string, string> { ["dst"] = "ceph-vm" }), Is.Null);
    }

    [Test]
    public void MissingArrival_WhenNothingIsChosen_ShouldNameTheNode()
    {
        var choices = ClusterMigrationPlanner.ArrivalChoices(Plan((101, "dst")), [Guest(101)], _Storages);

        Assert.That(MigrationStorageRules.MissingArrival(choices, new Dictionary<string, string>()), Is.EqualTo("dst"));
    }

    [Test]
    public void MissingArrival_WhenTheStorageIsNotOneOfTheTarget_ShouldNameTheNode()
    {
        var choices = ClusterMigrationPlanner.ArrivalChoices(Plan((101, "dst")), [Guest(101)], _Storages);

        Assert.That(MigrationStorageRules.MissingArrival(choices, new Dictionary<string, string> { ["dst"] = "ceph-small" }), Is.EqualTo("dst"), "plein : refusé");
    }
}
