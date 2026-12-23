using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Page of a deleted VM: log read (migration, pool), grouped backups, cleanup of a scheduled backup, timeline.</summary>
[TestFixture]
public sealed class GuestRemainsRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 18, 14, 22, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Life_WhenAnEarlierVmOfTheSameNumberWasMigratedThenDeletedOutsideWilco_ShouldStopAtTheCloneBirth", Life_WhenAnEarlierVmOfTheSameNumberWasMigratedThenDeletedOutsideWilco_ShouldStopAtTheCloneBirth),
            ("WithoutGuest_WhenJobListsTheGoneVm_ShouldRemoveItAndKeepTheRest", WithoutGuest_WhenJobListsTheGoneVm_ShouldRemoveItAndKeepTheRest),
            ("Timeline_WhenJournalAndBackupsAreKnown_ShouldKeepCreationLastMigrationsBackupAndDeletionInOrder", Timeline_WhenJournalAndBackupsAreKnown_ShouldKeepCreationLastMigrationsBackupAndDeletionInOrder),
            ("LatestRestorable_WhenPbsAndFile_ShouldPreferPbsThenFile", LatestRestorable_WhenPbsAndFile_ShouldPreferPbsThenFile),
            ("PbsSnapshot_WhenVolumeIsOnPbs_ShouldGiveTypeIdAndTime", PbsSnapshot_WhenVolumeIsOnPbs_ShouldGiveTypeIdAndTime),
            ("Deleted_WhenBackupHasNoGuest_ShouldListItWithNotesNameAndGroups", Deleted_WhenBackupHasNoGuest_ShouldListItWithNotesNameAndGroups),
            ("Groups_WhenCopiesSpanStorages_ShouldGroupThemNewestFirst", Groups_WhenCopiesSpanStorages_ShouldGroupThemNewestFirst),
            ("MigrationTarget_WhenDetailsNameBothNodes_ShouldGiveTheArrival", MigrationTarget_WhenDetailsNameBothNodes_ShouldGiveTheArrival),
            ("PoolOf_WhenDeletionRecordedThePool_ShouldReadIt", PoolOf_WhenDeletionRecordedThePool_ShouldReadIt),
            ("Deleted_WhenGuestLivesInAnotherDatacenterOnSharedStorage_ShouldNotListIt", Deleted_WhenGuestLivesInAnotherDatacenterOnSharedStorage_ShouldNotListIt),
            ("Deleted_WhenGuestLivesInAnotherDatacenterOnSamePbs_ShouldNotListIt", Deleted_WhenGuestLivesInAnotherDatacenterOnSamePbs_ShouldNotListIt),
            ("Deleted_WhenOtherDatacenterWritesElsewhere_ShouldStillListIt", Deleted_WhenOtherDatacenterWritesElsewhere_ShouldStillListIt),
            ("Deleted_WhenNeighbourWritingToSameStorageIsUnreadable_ShouldNotListItsBackups", Deleted_WhenNeighbourWritingToSameStorageIsUnreadable_ShouldNotListItsBackups),
            ("Deleted_WhenVmIdTakenByAnotherGuestOrTemplate_ShouldNotListIt", Deleted_WhenVmIdTakenByAnotherGuestOrTemplate_ShouldNotListIt),
            ("Deleted_WhenGuestMovedToAnotherDatacenter_ShouldNotListIt", Deleted_WhenGuestMovedToAnotherDatacenter_ShouldNotListIt),
            ("Deleted_WhenHostBackupOrNoVmId_ShouldIgnoreIt", Deleted_WhenHostBackupOrNoVmId_ShouldIgnoreIt),
            ("Deleted_WhenNoNotes_ShouldLeaveNameUnknown", Deleted_WhenNoNotes_ShouldLeaveNameUnknown),
            ("""FileArchive_WhenVzdumpOfStorage_ShouldGiveTypeAndId ("nas", "nas:backup/vzdump-qemu-199-2026_10_17-02_00_00.vma.zst", GuestType.Qemu, "199")""", () => FileArchive_WhenVzdumpOfStorage_ShouldGiveTypeAndId("nas", "nas:backup/vzdump-qemu-199-2026_10_17-02_00_00.vma.zst", GuestType.Qemu, "199")),
            ("""FileArchive_WhenVzdumpOfStorage_ShouldGiveTypeAndId ("nas", "nas:backup/vzdump-lxc-42-2026_10_17-02_00_00.tar.zst", GuestType.Lxc, "42")""", () => FileArchive_WhenVzdumpOfStorage_ShouldGiveTypeAndId("nas", "nas:backup/vzdump-lxc-42-2026_10_17-02_00_00.tar.zst", GuestType.Lxc, "42")),
            ("""FileArchive_WhenNotAnArchiveOfStorage_ShouldBeNull ("nas", "other:backup/vzdump-qemu-199-2026_10_17.vma.zst")""", () => FileArchive_WhenNotAnArchiveOfStorage_ShouldBeNull("nas", "other:backup/vzdump-qemu-199-2026_10_17.vma.zst")),
            ("""FileArchive_WhenNotAnArchiveOfStorage_ShouldBeNull ("nas", "nas:backup/../vzdump-qemu-199-x")""", () => FileArchive_WhenNotAnArchiveOfStorage_ShouldBeNull("nas", "nas:backup/../vzdump-qemu-199-x")),
            ("""FileArchive_WhenNotAnArchiveOfStorage_ShouldBeNull ("nas", "nas:iso/debian.iso")""", () => FileArchive_WhenNotAnArchiveOfStorage_ShouldBeNull("nas", "nas:iso/debian.iso")),
            ("""FileArchive_WhenNotAnArchiveOfStorage_ShouldBeNull ("nas", "nas:backup/vzdump-qemu-abc-2026")""", () => FileArchive_WhenNotAnArchiveOfStorage_ShouldBeNull("nas", "nas:backup/vzdump-qemu-abc-2026")));

        void WithoutGuest_WhenJobListsTheGoneVm_ShouldRemoveItAndKeepTheRest()
        {
            var job = new BackupJobDto
            {
                Id = "backup-1", Selection = BackupSelection.VmIds, VmIds = [101, 25003, 102], Schedule = "21:00", Storage = "pbs", Comment = "Nocturne",
                KeepDaily = 7
            };

            var request = GuestRemainsRules.WithoutGuest(job, 25003);

            Assert.Multiple(() =>
            {
                Assert.That(GuestRemainsRules.Cites(job, 25003), Is.True);
                Assert.That(GuestRemainsRules.Cites(job with { Selection = BackupSelection.All }, 25003), Is.False, "« toutes » ne la cite pas");
                Assert.That(request.VmIds, Is.EqualTo(new[] { 101, 102 }));
                Assert.That((request.Schedule, request.Storage, request.Comment, request.KeepDaily), Is.EqualTo(("21:00", "pbs", "Nocturne", (int?)7)));
            });
        }

        void Timeline_WhenJournalAndBackupsAreKnown_ShouldKeepCreationLastMigrationsBackupAndDeletionInOrder()
        {
            GuestLifeEventDto E(GuestLifeKind kind, int daysAgo, string? node = null) => new(kind, _Now.AddDays(-daysAgo), node);

            var steps = GuestRemainsRules.Timeline(
                [E(GuestLifeKind.Deleted, 0), E(GuestLifeKind.Migrated, 30, "pve2"), E(GuestLifeKind.Migrated, 60, "pve1"), E(GuestLifeKind.Migrated, 90, "pve3"),
                 E(GuestLifeKind.Created, 400)], _Now.AddDays(-1));

            Assert.Multiple(() =>
            {
                Assert.That(steps.Select(s => s.Kind), Is.EqualTo(new[]
                {
                    GuestLifeKind.Created, GuestLifeKind.Migrated, GuestLifeKind.Migrated, GuestLifeKind.LastBackup, GuestLifeKind.Deleted
                }), "les deux dernières migrations seulement");
                Assert.That(steps[1].Node, Is.EqualTo("pve1"));
                Assert.That(GuestRemainsRules.Timeline([], null), Is.Empty);
            });
        }

        void LatestRestorable_WhenPbsAndFile_ShouldPreferPbsThenFile()
        {
            var file = new GuestRemainsBackupsDto { Storage = "nas", LastVolId = "nas:backup/vzdump-qemu-199-2026_10_17-02_00_00.vma.zst", Last = _Now };
            var pbs = new GuestRemainsBackupsDto
            {
                Storage = "pbs", LastVolId = "pbs:backup/vm/199/2026-10-16T02:00:00Z", Last = _Now.AddDays(-1), ServerId = "s1",
                Writer = new PbsWriterDto { DatacenterId = "dc1", DatacenterName = "DC1", Storage = "pbs", Datastore = "main" }
            };
            Assert.Multiple(() =>
            {
                Assert.That(GuestRemainsRules.LatestRestorable([file]), Is.SameAs(file));
                Assert.That(GuestRemainsRules.LatestRestorable([new GuestRemainsBackupsDto { Storage = "nas", LastVolId = "nas:backup/autre" }]), Is.Null);
                Assert.That(GuestRemainsRules.LatestRestorable([file, pbs]), Is.SameAs(pbs));
            });
        }

        void PbsSnapshot_WhenVolumeIsOnPbs_ShouldGiveTypeIdAndTime()
        {
            var snapshot = GuestRemainsRules.PbsSnapshot("cob-pbs1:backup/vm/25003/2026-10-17T20:00:00Z");

            Assert.Multiple(() =>
            {
                Assert.That(snapshot, Is.Not.Null);
                Assert.That((snapshot!.Value.BackupType, snapshot.Value.BackupId), Is.EqualTo(("vm", "25003")));
                Assert.That(snapshot.Value.Time, Is.EqualTo(new DateTimeOffset(2026, 10, 17, 20, 0, 0, TimeSpan.Zero)));
                Assert.That(GuestRemainsRules.PbsSnapshot("nas:backup/vzdump-qemu-25003-2026_10_17-20_00_00.vma.zst"), Is.Null);
                Assert.That(GuestRemainsRules.TypeOf("nas:backup/vzdump-lxc-200-2026_10_17-20_00_00.tar.zst"), Is.EqualTo(GuestType.Lxc));
                Assert.That(new[]
                {
                    "cob-pbs1:backup/vm/25003/2026-10-17T20:00:00Z", "pbs:backup/ct/25003/2026-10-17T20:00:00Z",
                    "nas:backup/vzdump-qemu-25003-2026_10_17-20_00_00.vma.zst", "nas:backup/vzdump-lxc-25003-2026_10_17-20_00_00.tar.zst"
                }.Select(GuestRemainsRules.VmIdOf), Is.All.EqualTo(25003), "n° tiré du volume quand Proxmox ne le donne pas");
                Assert.That(GuestRemainsRules.VmIdOf("nas:backup/copie-manuelle.vma.zst"), Is.Null);
            });
        }

        void Deleted_WhenBackupHasNoGuest_ShouldListItWithNotesNameAndGroups()
        {
            var deleted = GuestRemainsRules.Deleted([Copy(199, 3, notes: "ancien-erp\nnocturne"), Copy(199, 1), Copy(199, 2, "nas"), Copy(100, 1)], [100]);

            Assert.That(deleted, Has.Count.EqualTo(1));
            Assert.Multiple(() =>
            {
                Assert.That(deleted[0].VmId, Is.EqualTo(199));
                Assert.That(deleted[0].Name, Is.EqualTo("ancien-erp"));
                Assert.That(deleted[0].Groups.Select(g => g.Storage), Is.EqualTo(new[] { "pbs", "nas" }));
                Assert.That(deleted[0].Groups.Sum(g => g.Count), Is.EqualTo(3));
            });
        }

        void Groups_WhenCopiesSpanStorages_ShouldGroupThemNewestFirst()
        {
            BackupCopyDto Copy(int vmId, int daysAgo, string storage, long size) =>
                new("cob", vmId, _Now.AddDays(-daysAgo), size, storage, $"{storage}:backup/vm/{vmId}/{_Now.AddDays(-daysAgo):yyyy-MM-dd'T'HH:mm:ss'Z'}");

            var groups = GuestRemainsRules.Groups([Copy(25003, 40, "nas", 10), Copy(25003, 1, "pbs", 30), Copy(25003, 10, "pbs", 20), Copy(1, 1, "pbs", 99)], 25003);

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => (g.Storage, g.Count)), Is.EqualTo(new[] { ("pbs", 2), ("nas", 1) }), "seulement cette VM, le plus récent d'abord");
                Assert.That((groups[0].First, groups[0].Last, groups[0].LastSize), Is.EqualTo((_Now.AddDays(-10), _Now.AddDays(-1), (long?)30)));
            });
        }

        void MigrationTarget_WhenDetailsNameBothNodes_ShouldGiveTheArrival()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuestRemainsRules.MigrationTarget("cob-pve1 → cob-pve2; online=True; localDisks=0"), Is.EqualTo("cob-pve2"));
                Assert.That(GuestRemainsRules.MigrationTarget("sid=vm:104"), Is.Null);
                Assert.That(GuestRemainsRules.MigrationTarget(null), Is.Null);
            });
        }

        void PoolOf_WhenDeletionRecordedThePool_ShouldReadIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuestRemainsRules.PoolOf("crm-old (25003); disques purgés; pool=COB"), Is.EqualTo("COB"));
                Assert.That(GuestRemainsRules.PoolOf("crm-old (25003); disques purgés"), Is.Null, "ancienne suppression sans pool noté, ou VM sans pool");
            });
        }

        void Deleted_WhenGuestLivesInAnotherDatacenterOnSharedStorage_ShouldNotListIt()
        {
            // Same volume seen from both datacenters (shared NFS): the other one's live VM is not deleted.
            var shared = Copy(199, 3, "nas") with { VolId = "nas:backup/vzdump-qemu-199-a.vma" };
            var others = new[] { new OtherDatacenterGuests([199], [shared], false) };

            Assert.That(GuestRemainsRules.Deleted([shared], [100], others: others), Is.Empty);
        }

        void Deleted_WhenGuestLivesInAnotherDatacenterOnSamePbs_ShouldNotListIt()
        {
            var others = new[] { new OtherDatacenterGuests([199], [], true) };

            Assert.That(GuestRemainsRules.Deleted([Copy(199, 3)], [100], others: others), Is.Empty);
        }

        void Deleted_WhenOtherDatacenterWritesElsewhere_ShouldStillListIt()
        {
            var others = new[] { new OtherDatacenterGuests([199], [Copy(199, 3, "autre") with { VolId = "autre:backup/x" }], false) };

            Assert.That(GuestRemainsRules.Deleted([Copy(199, 3)], [100], others: others).Select(d => d.VmId), Is.EqualTo(new[] { 199 }));
        }

        void Deleted_WhenNeighbourWritingToSameStorageIsUnreadable_ShouldNotListItsBackups()
        {
            var deleted = GuestRemainsRules.Deleted([Copy(199, 3), Copy(250, 1, "nas")], [100], unreadStorages: ["pbs"]);

            Assert.That(deleted.Select(d => d.VmId), Is.EqualTo(new[] { 250 }), "seule la sauvegarde d'un stockage jugeable reste");
        }

        void Deleted_WhenVmIdTakenByAnotherGuestOrTemplate_ShouldNotListIt()
        {
            // 104: VMID taken over by another VM; 9000: a template, present in the inventory that was read.
            Assert.That(GuestRemainsRules.Deleted([Copy(104, 5, notes: "ancienne"), Copy(9000, 1)], [104, 9000]), Is.Empty);
        }

        void Deleted_WhenGuestMovedToAnotherDatacenter_ShouldNotListIt()
        {
            Assert.That(GuestRemainsRules.Deleted([Copy(199, 3)], [100], movedAway: [199]), Is.Empty);
        }

        void Deleted_WhenHostBackupOrNoVmId_ShouldIgnoreIt()
        {
            Assert.That(GuestRemainsRules.Deleted([Copy(0, 1), Copy(5, 1, volId: "pbs:backup/host/pve1/2026-10-17T20:00:00Z")], []), Is.Empty);
        }

        void Deleted_WhenNoNotes_ShouldLeaveNameUnknown()
        {
            Assert.That(GuestRemainsRules.Deleted([Copy(150, 1)], [])[0].Name, Is.Null);
        }

        void FileArchive_WhenVzdumpOfStorage_ShouldGiveTypeAndId(string storage, string volId, GuestType type, string id) =>
            Assert.That(PbsRestoreRules.FileArchive(storage, volId), Is.EqualTo((type, id)));

        void FileArchive_WhenNotAnArchiveOfStorage_ShouldBeNull(string storage, string volId) =>
            Assert.That(PbsRestoreRules.FileArchive(storage, volId), Is.Null);
    }

    private static BackupCopyDto Copy(int vmId, int daysAgo, string storage = "pbs", string? notes = null, string? volId = null) =>
        new("dc1", vmId, _Now.AddDays(-daysAgo), 100, storage, volId ?? $"{storage}:backup/vm/{vmId}/{_Now.AddDays(-daysAgo):yyyy-MM-ddTHH:mm:ssZ}", notes);

    private static void Life_WhenAnEarlierVmOfTheSameNumberWasMigratedThenDeletedOutsideWilco_ShouldStopAtTheCloneBirth()
    {
        // No. 140101: earlier VM migrated twice (deleted outside Wilco), then a clone created and deleted the same day.
        GuestCreationRow Row(long id, string action, string entity, string? details, DateTimeOffset at) => new(id, action, "u", "labo", entity, details) { At = at };
        var rows = new[]
        {
            Row(5, AuditActions.Destroy, "140101", null, _Now.AddDays(16).AddHours(1)),
            Row(4, AuditActions.Clone, "9001", "9001 → 140101 « nav-sauvegardes-new »", _Now.AddDays(16)),
            Row(3, AuditActions.Migrate, "140101", "pve-demo2 → pve-demo3; online=1", _Now.AddDays(12)),
            Row(2, AuditActions.Migrate, "140101", "pve-demo1 → pve-demo2; online=1", _Now.AddDays(12).AddHours(-1))
        };
        Assert.That(GuestRemainsRules.Life(rows, 140101).Select(e => e.Kind), Is.EqualTo(new[] { GuestLifeKind.Deleted, GuestLifeKind.Created }));
    }

    [Test]
    public void EchecDeLectureEstRelu()
    {
        var one = new DeletedGuestDto { DatacenterId = "dc1", VmId = 100, Name = "web-01", LastStorage = "local" };
        Assert.Multiple(() =>
        {
            Assert.That(GuestRemainsRules.MustReadDeleted(true, null), Is.True, "jamais lue");
            Assert.That(GuestRemainsRules.MustReadDeleted(true, []), Is.True, "liste vide : peut-être un échec, relue");
            Assert.That(GuestRemainsRules.MustReadDeleted(true, [one]), Is.False, "lue avec des VM : gardée");
            Assert.That(GuestRemainsRules.MustReadDeleted(false, [one]), Is.True, "« Relire » relit toujours");
        });
    }
}
