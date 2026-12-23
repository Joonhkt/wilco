using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     PBS group of an earlier VM whose number was reused (vm/108 of "vm-test-4" shown as
///     "vm-test-5"): marked "earlier VM", never orphan, so never offered to "Delete orphans".
/// </summary>
[TestFixture]
public sealed class PbsEarlierGuestTests
{
    private static readonly TimeSpan _Margin = TimeSpan.FromMinutes(10);
    private static readonly DateTimeOffset _Born = new(2026, 11, 8, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _Before = _Born.AddDays(-2);
    private static readonly DateTimeOffset _After = _Born.AddDays(1);

    private static readonly PbsWriterDto _Labo = new()
    {
        DatacenterId = "lab", DatacenterName = "Labo", Storage = "pbs-demo", Datastore = "backups", Namespace = "", Username = "bkp@pbs", Server = "10.0.0.4"
    };

    private static GuestSummary Guest(string name, int vmId = 108) => new()
    {
        DatacenterId = "lab", DatacenterName = "Labo", VmId = vmId, Type = GuestType.Qemu, Name = name, Node = "pve-demo1", Status = "running"
    };

    private static PbsGuestMatchDto Current(string name) => PbsContentRules.Match("vm", "108", "", [_Labo], [Guest(name)]);

    private static PbsGroupDto Group(PbsGuestMatchDto match) => new() { BackupType = "vm", BackupId = "108", Count = 3, Match = match };

    private static IReadOnlyList<PbsGroupDto> OfferedToOrphanDeletion(PbsGuestMatchDto match) =>
        PbsSheetRules.Orphans(new PbsDatastoreContentDto { Store = "backups", Groups = [Group(match)] });

    [Test]
    public void MarkEarlierGuest_WhenNotesNameTheCurrentVm_ShouldKeepTheCurrentVm()
    {
        var match = PbsContentRules.MarkEarlierGuest(Current("vm-test-5"), "vm-test-5", _Before, null, _Margin);

        Assert.That(match.Kind, Is.EqualTo(PbsMatchKind.Matched));
        Assert.That(match.OfEarlierGuest, Is.False);
        Assert.That(match.Name, Is.EqualTo("vm-test-5"));
    }

    [Test]
    public void MarkEarlierGuest_WhenNotesNameAnotherVm_ShouldMarkAnOldVmWithItsOwnName()
    {
        var match = PbsContentRules.MarkEarlierGuest(Current("vm-test-5"), "vm-test-4", _Before, null, _Margin);

        Assert.That(match.OfEarlierGuest, Is.True);
        Assert.That(match.Name, Is.EqualTo("vm-test-4"));
        Assert.That(match.VmId, Is.EqualTo(108));
        Assert.That(match.Kind, Is.Not.EqualTo(PbsMatchKind.Orphan));
        Assert.That(match.Note, Does.Contain("vm-test-5"));
        Assert.That(OfferedToOrphanDeletion(match), Is.Empty);
    }

    [Test]
    public void MarkEarlierGuest_WhenLastBackupPredatesTheCreationWithoutNotes_ShouldMarkAnOldVmWithoutName()
    {
        var match = PbsContentRules.MarkEarlierGuest(Current("vm-test-5"), null, _Before, new GuestCreation(_Born, null), _Margin);

        Assert.That(match.OfEarlierGuest, Is.True);
        Assert.That(match.Name, Is.Null);
        Assert.That(OfferedToOrphanDeletion(match), Is.Empty);
    }

    [Test]
    public void MarkEarlierGuest_WhenLastBackupFollowsTheCreation_ShouldKeepTheCurrentVmEvenIfRenamed()
    {
        var match = PbsContentRules.MarkEarlierGuest(Current("web-2"), "web-1", _After, new GuestCreation(_Born, null), _Margin);

        Assert.That(match.OfEarlierGuest, Is.False);
        Assert.That(match.Name, Is.EqualTo("web-2"));
    }

    [Test]
    public void MarkEarlierGuest_WhenVmRecoveredFromTheGroup_ShouldKeepTheCurrentVmAndNeverOfferItToOrphanDeletion()
    {
        // "Recover the VM": its birth is the restore, after all the group's backups; the notes carry its name.
        var match = PbsContentRules.MarkEarlierGuest(Current("vm-test-4"), "vm-test-4", _Before, new GuestCreation(_Born, null), _Margin);

        Assert.That(match.Kind, Is.EqualTo(PbsMatchKind.Matched));
        Assert.That(match.OfEarlierGuest, Is.False);
        Assert.That(OfferedToOrphanDeletion(match), Is.Empty);
    }

    [Test]
    public void MarkEarlierGuest_WhenVmRecoveredFromTheGroupWithoutNotes_ShouldNeverOfferItToOrphanDeletion()
    {
        var match = PbsContentRules.MarkEarlierGuest(Current("vm-test-4"), null, _Before, new GuestCreation(_Born, null), _Margin);

        Assert.That(match.Kind, Is.EqualTo(PbsMatchKind.Matched));
        Assert.That(OfferedToOrphanDeletion(match), Is.Empty);
    }

    [Test]
    public void MarkEarlierGuest_WhenNoVmHasTheVmId_ShouldStayOrphanAsToday()
    {
        var orphan = PbsContentRules.Match("vm", "108", "", [_Labo], [Guest("autre", 109)]);

        var match = PbsContentRules.MarkEarlierGuest(orphan, "vm-test-4", _Before, new GuestCreation(_Born, null), _Margin);

        Assert.That(match, Is.EqualTo(orphan));
        Assert.That(OfferedToOrphanDeletion(match), Has.Count.EqualTo(1));
    }

    [Test]
    public void MarkEarlierGuest_WhenNotesAreFreeTextAndCreationUnknown_ShouldKeepTheCurrentVm()
    {
        var match = PbsContentRules.MarkEarlierGuest(Current("vm-test-5"), "Sauvegarde manuelle", _Before, null, _Margin);

        Assert.That(match.OfEarlierGuest, Is.False);
        Assert.That(match.Name, Is.EqualTo("vm-test-5"));
    }

    [Test]
    public void MarkEarlierGuest_WhenOnlyMatchedByVmId_ShouldAlsoMarkAnOldVm()
    {
        var probable = PbsContentRules.Match("vm", "108", "", [], [Guest("vm-test-5")]);

        var match = PbsContentRules.MarkEarlierGuest(probable, "vm-test-4", _Before, null, _Margin);

        Assert.That(match.Kind, Is.EqualTo(PbsMatchKind.Probable));
        Assert.That(match.OfEarlierGuest, Is.True);
        Assert.That(OfferedToOrphanDeletion(match), Is.Empty);
    }
}
