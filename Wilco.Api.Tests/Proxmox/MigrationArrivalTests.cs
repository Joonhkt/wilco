using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Destination storage chosen by the person and RAM reserve overridden on request: one test per invariant.</summary>
[TestFixture]
public sealed class MigrationArrivalTests
{
    private const long Gib = 1L << 30;

    private static readonly StorageSummary[] _Storages =
    [
        Storage("local-zfs", "pve1", "images,rootdir", 100, 40),
        Storage("ceph-ssd", "pve2", "images", 1000, 900, shared: true),
        Storage("local-lvm", "pve2", "images,rootdir", 500, 100),
        Storage("backup", "pve2", "backup", 5000, 0),
        Storage("old-lvm", "pve2", "images", 5000, 0, active: false)
    ];

    // 1. Never a write to a storage not chosen.
    [Test]
    public void Arrival_WhenSourceStorageMissingAndNothingChosen_ShouldBeUnchosen()
    {
        var missing = MigrationStorageRules.Missing("pve2", ["local-zfs"], _Storages);
        Assert.That(MigrationStorageRules.Arrival(["local-zfs"], missing, null, null, null), Is.EqualTo(((string?)null, true)));
    }

    [Test]
    public void Arrival_WhenMapLeavesAMissingStorageOut_ShouldBeUnchosen() =>
        Assert.That(MigrationStorageRules.Arrival(["local-zfs", "nfs"], ["local-zfs", "nfs"], null,
            new Dictionary<string, string> { ["nfs"] = "ceph-ssd" }, null).Unchosen, Is.True);

    [Test]
    public void Arrival_WhenStorageChosen_ShouldSendIt() =>
        Assert.That(MigrationStorageRules.Arrival(["local-zfs"], ["local-zfs"], "local-lvm", null, null), Is.EqualTo(((string?)"local-lvm", false)));

    // 2. List: storages of the target node, active, that accept images and have the room.
    [Test]
    public void FittingChoices_WhenStorageTooSmallInactiveOrWithoutImages_ShouldLeaveItOut()
    {
        var ids = MigrationStorageRules.FittingChoices("pve2", _Storages, 200 * Gib).Select(s => s.Storage);
        Assert.That(ids, Is.EqualTo(new[] { "local-lvm" }));
    }

    // 3. The API refuses without a storage when one is needed (refusal audited in MigrateAsync on Unchosen).
    [Test]
    public void Arrival_WhenMapCoversEveryMissingStorage_ShouldBuildProxmoxValue() =>
        Assert.That(MigrationStorageRules.Arrival(["local-zfs", "nfs"], ["local-zfs"], null,
            new Dictionary<string, string> { ["local-zfs"] = "ceph-ssd", ["nfs"] = "local-lvm" }, null).Value, Is.EqualTo("local-zfs:ceph-ssd,nfs:local-lvm"));

    // 4. Shared disks: nothing changes, even if a storage is passed (bulk migration).
    [Test]
    public void Arrival_WhenNoLocalDisk_ShouldSendNothing() =>
        Assert.That(MigrationStorageRules.Arrival([], [], "ceph-ssd", null, null), Is.EqualTo(((string?)null, false)));

    [Test]
    public void Arrival_WhenLocalStorageExistsOnTarget_ShouldKeepItWithoutChoice() =>
        Assert.That(MigrationStorageRules.Arrival(["local-lvm"], [], null, null, null), Is.EqualTo(((string?)null, false)));

    // 5. Evacuation: the shared target of the maintenance, never an automatic choice of a simple migration.
    [Test]
    public void Arrival_WhenEvacuationWithoutChoice_ShouldUseEvacuationTarget() =>
        Assert.That(MigrationStorageRules.Arrival(["local-zfs"], ["local-zfs"], null, null, "ceph-ssd").Value, Is.EqualTo("ceph-ssd"));

    // 6. Bulk: the room counts the disks of all the leaving VMs.
    [Test]
    public void FittingChoices_WhenBulkBytesExceedEveryStorage_ShouldBeEmpty() =>
        Assert.That(MigrationStorageRules.FittingChoices("pve2", _Storages, 600 * Gib), Is.Empty);

    // 7. The destination storage is always written in the operation.
    [Test]
    public void TaskLabel_WhenLocalDisksMove_ShouldNameArrivalStorage()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MigrationStorageRules.TaskLabel("web01", "pve2", MigrationStorageRules.ArrivalText("ceph-ssd", ["local-zfs"])), Does.EndWith("ceph-ssd"));
            Assert.That(MigrationStorageRules.ArrivalText("a:x,b:y,c:x", ["a", "b", "c"]), Is.EqualTo("x, y"));
            Assert.That(MigrationStorageRules.ArrivalText(null, ["local-lvm"]), Is.EqualTo("local-lvm"));
            Assert.That(MigrationStorageRules.ArrivalText("ceph-ssd", []), Is.Null);
        });
    }

    // 8. "Migrate anyway" box: never ticked by default, the migration beyond the reserve only goes with it.
    [Test]
    public void CanSubmit_WhenOnlyReserveRefusesAndBoxUnchecked_ShouldBlock()
    {
        var over = Candidate(usedGib: 70, neededGib: 22);
        Assert.Multiple(() =>
        {
            Assert.That(MigrationReserveRules.CanSubmit(over, overrideChecked: false), Is.False);
            Assert.That(MigrationReserveRules.CanSubmit(over, overrideChecked: true), Is.True);
            Assert.That(new BulkMigrateRequest().OverrideReserve, Is.False);
            Assert.That(MigrationReserveRules.Ceiling(20), Is.EqualTo(80));
        });
    }

    // 9. The API only exceeds the reserve with the explicit flag, and the audit says so.
    [Test]
    public void UserReserve_WhenFlagGiven_ShouldDropReserveAndAuditIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MigrationStorageRules.UserReserve(false), Is.EqualTo(MigrateReserve.Placement));
            Assert.That(MigrationStorageRules.UserReserve(true), Is.EqualTo(MigrateReserve.None));
            Assert.That(MigrationStorageRules.ReserveNote(MigrateReserve.None, 0.92), Is.EqualTo("; réserve de RAM outrepassée : 92 % prévu"));
            Assert.That(MigrationStorageRules.ReserveNote(MigrateReserve.Placement, 0.92), Is.Empty);
        });
    }

    // 10. Never beyond the real RAM of the node: no box.
    [Test]
    public void CanOverride_WhenAboveRealRam_ShouldRefuse()
    {
        var full = Candidate(usedGib: 90, neededGib: 20);
        Assert.Multiple(() =>
        {
            Assert.That(full.FitsWithoutReserve, Is.False);
            Assert.That(MigrationReserveRules.CanOverride(full), Is.False);
            Assert.That(MigrationReserveRules.CanSubmit(full, overrideChecked: true), Is.False);
        });
    }

    // 11. Automatic actions keep the reserve: without a flag, a request uses the placement reserve.
    [Test]
    public void MigrateRequest_WhenBuiltByAutomaticGesture_ShouldKeepPlacementReserve()
    {
        var request = new MigrateRequest { TargetNode = "pve2", SharedStorage = true };
        Assert.Multiple(() =>
        {
            Assert.That(request.Reserve, Is.EqualTo(MigrateReserve.Placement));
            Assert.That(request.OverrideReserve, Is.False);
        });
    }

    private static MigrationCandidate Candidate(long usedGib, long neededGib) =>
        MemoryBudget.Candidate(new PlacementNode("pve2", true, usedGib * Gib, 100 * Gib), neededGib * Gib, null, wantsRoom: true, allowed: true, [], 20);

    // 5. Evacuation: the destination storage of the node never causes a VM that keeps its storage, present on the target, to be refused.
    [Test]
    public void EvacuationArrival_WhenTheVmCannotUseItAndItsStorageIsOnTheTarget_ShouldKeepItsStorage() =>
        Assert.That(MigrationStorageRules.EvacuationArrival("ceph-ssd", true, ["local-lvm"], []), Is.Null);

    [Test]
    public void EvacuationArrival_WhenTheVmCanUseIt_ShouldSendIt() =>
        Assert.That(MigrationStorageRules.EvacuationArrival("ceph-ssd", true, ["ceph-ssd", "local-lvm"], []), Is.EqualTo("ceph-ssd"));

    [Test]
    public void EvacuationArrival_WhenTheSourceStorageIsMissingOnTheTarget_ShouldKeepTheRequestForTheRefusal() =>
        Assert.That(MigrationStorageRules.EvacuationArrival("ceph-ssd", true, ["local-lvm"], ["local-zfs"]), Is.EqualTo("ceph-ssd"));

    [Test]
    public void EvacuationArrival_WhenNotAnEvacuation_ShouldKeepTheRequestForTheRefusal() =>
        Assert.That(MigrationStorageRules.EvacuationArrival("ceph-ssd", false, ["local-lvm"], []), Is.EqualTo("ceph-ssd"));

    private static StorageSummary Storage(string id, string node, string content, long totalGib, long usedGib, bool shared = false, bool active = true) => new()
    {
        DatacenterId = "dc", Storage = id, Node = node, Content = content, Shared = shared, Active = active, Total = totalGib * Gib, Used = usedGib * Gib
    };
}
