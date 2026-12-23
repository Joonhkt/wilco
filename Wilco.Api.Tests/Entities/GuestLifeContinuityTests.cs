using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     "Take its place" (PO: "Same VM"): a VM deleted then put back under its number from its own
///     backup continues its life, its backups stay its own; a number taken by another VM always opens a new life.
/// </summary>
[TestFixture]
public sealed class GuestLifeContinuityTests
{
    private const int VmId = 141055;
    private static readonly TimeSpan _Margin = TimeSpan.FromSeconds(60);
    private static readonly DateTimeOffset _Born = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _Backup = new(2026, 11, 10, 12, 7, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _Deleted = _Backup.AddMinutes(30);
    private static readonly DateTimeOffset _Returned = _Deleted.AddMinutes(10);

    private static GuestCreationRow Row(long id, string action, string entity, DateTimeOffset at, string? details = null) =>
        new(id, action, "ana", "lab", entity, details) { At = at };

    private static GuestCreationRow Cloned(DateTimeOffset at) => Row(1, AuditActions.Clone, "9000", at, $"9000 → {VmId} « f2-vm-a »; lié");

    private static GuestCreationRow Destroyed(long id, DateTimeOffset at) => Row(id, AuditActions.Destroy, $"{VmId}", at, $"f2-vm-a ({VmId}); disques purgés");

    private static GuestCreationRow Restored(long id, DateTimeOffset at, string archive) =>
        Row(id, AuditActions.Restore, $"{VmId}", at, $"archive={archive}; nouvelle machine={VmId}; nœud=pve-demo1; nom=f2-vm-a; stockage=origine; start=False");

    private static string Pbs(int backupId, DateTimeOffset time) => PbsRestoreRules.VolId("pbs-demo", "vm", $"{backupId}", time);

    private static (string? Type, string? Status, DateTimeOffset Start) Task(string type, DateTimeOffset start) => (type, "OK", start);

    /// <summary>Clone, backup, deletion (log + qmdestroy task), "Take its place" from that backup.</summary>
    private static IReadOnlyList<GuestCreationRow> ReturnedRows(string? archive = null) =>
        [Restored(3, _Returned, archive ?? Pbs(VmId, _Backup)), Destroyed(2, _Deleted), Cloned(_Born)];

    private static readonly (string?, string?, DateTimeOffset)[] _DeletionTask = [Task("qmdestroy", _Deleted.AddSeconds(2))];

    [Test]
    public void LifeStart_WhenPutBackInPlaceFromItsOwnBackup_ShouldContinueTheOriginalLife()
    {
        var start = GuestCreationRules.LifeStart(ReturnedRows(), VmId, _DeletionTask);

        Assert.That(start, Is.EqualTo(_Born));
        Assert.That(GuestCreationRules.FromAudit(ReturnedRows(), VmId), Is.EqualTo(_Born), "même règle sans les tâches (PBS › Contenu)");
    }

    [Test]
    public void Ownership_WhenPutBackInPlace_ShouldKeepItsBackupsItsOwnAndOfferThemWithTheVm()
    {
        var created = new GuestCreation(GuestCreationRules.LifeStart(ReturnedRows(), VmId, _DeletionTask), null);

        Assert.That(GuestCreationRules.Ownership(_Backup, created, _Margin), Is.EqualTo(BackupOwnership.Own));
        Assert.That(GuestCreationRules.Deletable([(_Backup, false)], created, _Margin, mixed: false), Is.EqualTo(new[] { _Backup }));
    }

    /// <summary>"With its backups" never takes another VM's file or one without a number.</summary>
    [Test]
    public void DeletableFiles_WhenTheFileIsOfAnotherVmOrHasNoNumber_ShouldKeepIt()
    {
        var created = new GuestCreation(_Born, null);
        BackupDto File(string name) => new() { VolId = $"nas:backup/{name}", Storage = "nas", Created = _Backup };
        var backups = new[] { File($"vzdump-qemu-{VmId}-2026_11_10-12_07_00.vma.zst"), File("vzdump-qemu-142-2026_11_10-12_07_00.vma.zst"), File("copie.vma.zst") };

        var deletable = GuestCreationRules.DeletableFiles(backups, new HashSet<string>(StringComparer.Ordinal) { "nas" }, created, _Margin, VmId);

        Assert.That(deletable.Select(b => b.VolId), Is.EqualTo(new[] { $"nas:backup/vzdump-qemu-{VmId}-2026_11_10-12_07_00.vma.zst" }));
    }

    [Test]
    public void OwnSince_WhenTheNumberWasReused_ShouldMatchOwnershipAtItsBoundary()
    {
        var created = new GuestCreation(_Born, _Born.AddHours(-1));
        var since = GuestCreationRules.OwnSince(created, _Margin);

        Assert.That(since, Is.EqualTo(_Born));
        Assert.That(GuestCreationRules.Ownership(since!.Value.AddSeconds(-1), created, _Margin), Is.EqualTo(BackupOwnership.Earlier));
        Assert.That(GuestCreationRules.Ownership(since.Value, created, _Margin), Is.EqualTo(BackupOwnership.Own));
        Assert.That(GuestCreationRules.OwnSince(null, _Margin), Is.Null, "création inconnue : rien n'est écarté");
    }

    [Test]
    public void LifeStart_WhenPutBackFromAFileArchive_ShouldContinueTheOriginalLife()
    {
        var start = GuestCreationRules.LifeStart(ReturnedRows($"nas:backup/vzdump-qemu-{VmId}-2026_11_10-12_07_00.vma.zst"), VmId, _DeletionTask);

        Assert.That(start, Is.EqualTo(_Born));
    }

    [Test]
    public void LifeStart_WhenDeletedAgainAfterItsReturn_ShouldStartAtTheNewDeletionAsAnyDeletedVm()
    {
        var again = _Returned.AddHours(1);
        IReadOnlyList<GuestCreationRow> rows = [Destroyed(4, again), .. ReturnedRows()];

        Assert.That(GuestCreationRules.LifeStart(rows, VmId, [.. _DeletionTask, Task("qmdestroy", again.AddSeconds(2))]), Is.EqualTo(again.AddSeconds(2)));
        Assert.That(GuestCreationRules.FromAudit(rows, VmId), Is.EqualTo(again));
    }

    [Test]
    public void EndedLifeStart_WhenTheVmIsDeleted_ShouldStartAtItsBirthSoItsBackupsStayItsOwn()
    {
        IReadOnlyList<GuestCreationRow> rows = [Destroyed(2, _Deleted), Cloned(_Born)];
        var created = new GuestCreation(GuestCreationRules.EndedLifeStart(rows, VmId, _DeletionTask), null);

        Assert.That(created.Exact, Is.EqualTo(_Born));
        Assert.That(GuestCreationRules.Ownership(_Backup, created, _Margin), Is.EqualTo(BackupOwnership.Own), "« Ce qui reste d'elle » garde sa sauvegarde");
        Assert.That(GuestCreationRules.Ownership(_Backup, new GuestCreation(GuestCreationRules.LifeStart(rows, VmId, _DeletionTask), null), _Margin),
            Is.EqualTo(BackupOwnership.Earlier), "pour une VM qui reprendrait le n°, la règle ne change pas");
    }

    [Test]
    public void EndedLifeStart_WhenDeletedAgainAfterItsReturn_ShouldStillStartAtItsOriginalBirth()
    {
        var again = _Returned.AddHours(1);
        IReadOnlyList<GuestCreationRow> rows = [Destroyed(4, again), .. ReturnedRows()];

        Assert.That(GuestCreationRules.EndedLifeStart(rows, VmId, [.. _DeletionTask, Task("qmdestroy", again.AddSeconds(2))]), Is.EqualTo(_Born));
    }

    [Test]
    public void EndedLifeStart_WhenAnotherVmLivedOnTheNumberBefore_ShouldStartAtTheLastVmSoOlderBackupsStayEarlier()
    {
        var reborn = _Deleted.AddMinutes(5);
        var gone = reborn.AddHours(1);
        IReadOnlyList<GuestCreationRow> rows = [Destroyed(4, gone), Row(3, AuditActions.VmCreate, $"{VmId}", reborn), Destroyed(2, _Deleted), Cloned(_Born)];
        var created = new GuestCreation(GuestCreationRules.EndedLifeStart(rows, VmId, [.. _DeletionTask, Task("qmdestroy", gone.AddSeconds(2))]), null);

        Assert.That(created.Exact, Is.EqualTo(reborn));
        Assert.That(GuestCreationRules.Ownership(_Backup, created, _Margin), Is.EqualTo(BackupOwnership.Earlier));
    }

    [Test]
    public void EndedLifeStart_WhenOnlyATaskSaysTheLastVmWasCreated_ShouldStartAtThatTask()
    {
        var reborn = _Deleted.AddMinutes(5);
        IReadOnlyList<GuestCreationRow> rows = [Destroyed(2, _Deleted), Cloned(_Born)];

        Assert.That(GuestCreationRules.EndedLifeStart(rows, VmId, [.. _DeletionTask, Task("qmcreate", reborn), Task("qmdestroy", reborn.AddHours(1))]),
            Is.EqualTo(reborn));
    }

    [Test]
    public void EndedLifeStart_WhenNoBirthIsKnown_ShouldBeUnknownSoEveryBackupIsKept()
    {
        IReadOnlyList<GuestCreationRow> rows = [Destroyed(2, _Deleted)];

        Assert.That(GuestCreationRules.EndedLifeStart(rows, VmId, _DeletionTask), Is.Null);
    }

    [Test]
    public void LifeStart_WhenTheOriginalBirthIsUnknown_ShouldStayUnknownAsBeforeItsDeletion()
    {
        IReadOnlyList<GuestCreationRow> rows = [Restored(3, _Returned, Pbs(VmId, _Backup)), Destroyed(2, _Deleted)];

        Assert.That(GuestCreationRules.LifeStart(rows, VmId, _DeletionTask), Is.Null);
    }

    [Test]
    public void LifeStart_WhenANewVmTookTheNumber_ShouldOpenANewLifeAndKeepTheOldBackupsEarlier()
    {
        var reborn = _Returned;
        IReadOnlyList<GuestCreationRow> rows = [Row(3, AuditActions.VmCreate, $"{VmId}", reborn), Destroyed(2, _Deleted), Cloned(_Born)];
        var created = new GuestCreation(GuestCreationRules.LifeStart(rows, VmId, _DeletionTask), null);

        Assert.That(created.Exact, Is.EqualTo(reborn));
        Assert.That(GuestCreationRules.Ownership(_Backup, created, _Margin), Is.EqualTo(BackupOwnership.Earlier));
        Assert.That(GuestCreationRules.Deletable([(_Backup, false)], created, _Margin, mixed: false), Is.Empty);
    }

    [Test]
    public void LifeStart_WhenTheNumberWasRestoredFromAnotherVmBackup_ShouldOpenANewLife()
    {
        var start = GuestCreationRules.LifeStart(ReturnedRows(Pbs(200, _Backup)), VmId, _DeletionTask);

        Assert.That(start, Is.EqualTo(_Returned));
    }

    [Test]
    public void LifeStart_WhenAnotherVmLivedOnTheNumberSinceTheBackup_ShouldOpenANewLifeAndNeverOfferItsBackups()
    {
        // Backup of the 1st VM, deletion, another VM on the number (backed up), deleted, then the 1st put back: life cut, new life.
        var other = _Deleted.AddMinutes(1);
        var otherBackup = other.AddMinutes(1);
        var otherDeleted = other.AddMinutes(2);
        var back = other.AddMinutes(3);
        IReadOnlyList<GuestCreationRow> rows =
        [
            Restored(5, back, Pbs(VmId, _Backup)), Destroyed(4, otherDeleted), Row(3, AuditActions.VmCreate, $"{VmId}", other), Destroyed(2, _Deleted),
            Cloned(_Born)
        ];
        var created = new GuestCreation(GuestCreationRules.LifeStart(rows, VmId, [Task("qmcreate", other.AddSeconds(1))]), null);

        Assert.That(created.Exact, Is.EqualTo(back));
        Assert.That(GuestCreationRules.Deletable([(_Backup, false), (otherBackup, false)], created, _Margin, mixed: false), Is.Empty);
    }

    [Test]
    public void LifeStart_WhenOnlyATaskSaysAnotherVmWasCreatedSinceTheBackup_ShouldOpenANewLife()
    {
        var start = GuestCreationRules.LifeStart(ReturnedRows(), VmId, [.. _DeletionTask, Task("qmcreate", _Deleted.AddMinutes(1))]);

        Assert.That(start, Is.EqualTo(_Returned));
    }

    [Test]
    public void LifeStart_WhenTheNumberIsReusedLater_ShouldNotBeOfferedToOrphanDeletion()
    {
        // After the return: deleted again, another VM takes the number; the 1st one's backup is "earlier VM", never orphaned.
        var again = _Returned.AddHours(1);
        var reborn = again.AddMinutes(5);
        IReadOnlyList<GuestCreationRow> rows = [Row(5, AuditActions.VmCreate, $"{VmId}", reborn), Destroyed(4, again), .. ReturnedRows()];
        var created = new GuestCreation(GuestCreationRules.LifeStart(rows, VmId, _DeletionTask), null);
        var current = new GuestSummary
        {
            DatacenterId = "lab", DatacenterName = "Labo", VmId = VmId, Type = GuestType.Qemu, Name = "autre", Node = "pve-demo1", Status = "running"
        };
        var writer = new PbsWriterDto
        {
            DatacenterId = "lab", DatacenterName = "Labo", Storage = "pbs-demo", Datastore = "backups", Namespace = "", Username = "bkp@pbs", Server = "10.0.0.4"
        };
        var match = PbsContentRules.MarkEarlierGuest(PbsContentRules.Match("vm", $"{VmId}", "", [writer], [current]), "f2-vm-a", _Backup, created, _Margin);

        Assert.That(created.Exact, Is.EqualTo(reborn));
        Assert.That(match.OfEarlierGuest, Is.True);
        Assert.That(PbsSheetRules.Orphans(new PbsDatastoreContentDto
        {
            Store = "backups", Groups = [new PbsGroupDto { BackupType = "vm", BackupId = $"{VmId}", Count = 1, Match = match }]
        }), Is.Empty);
    }

    [Test]
    public void RowsByVmId_WhenTwoNumbersShareRows_ShouldGiveEachNumberTheSameLifeAsTheWholeJournal()
    {
        var t0 = new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);
        GuestCreationRow[] journal =
        [
            Cloned(t0),
            Destroyed(2, t0.AddHours(1)),
            Row(3, AuditActions.Clone, $"{VmId}", t0.AddHours(2), $"{VmId} → 9001 « copie »; lié"),
            Restored(4, t0.AddHours(3), Pbs(VmId, t0.AddMinutes(30))),
            Row(5, AuditActions.Destroy, "9001", t0.AddHours(4), "copie (9001)"),
        ];

        var rowsOf = Wilco.Api.Proxmox.GuestCreationReader.RowsByVmId(journal);

        Assert.Multiple(() =>
        {
            foreach (var id in new[] { VmId, 9000, 9001 })
            {
                Assert.That(GuestCreationRules.LifeStart(rowsOf[id], id, []), Is.EqualTo(GuestCreationRules.LifeStart(journal, id, [])), $"n° {id}");
                Assert.That(GuestCreationRules.EndedLifeStart(rowsOf[id], id, []), Is.EqualTo(GuestCreationRules.EndedLifeStart(journal, id, [])), $"n° {id} fini");
            }
        });
    }
}
