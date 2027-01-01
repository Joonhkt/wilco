using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>What is compared when a queued step gets its turn: the machine, its configuration lines, the disk and the size that were shown.</summary>
[TestFixture]
public sealed class StepTimeRulesTests
{
    private static readonly Dictionary<string, string> _Before = new() { ["scsi0"] = "nfs:101/vm-101-disk-0.qcow2,size=32G", ["cores"] = "2", ["digest"] = "a", ["lock"] = "backup" };

    [Test]
    public void LinesChanged_WhenOnlyTheLockAndItsDigestMoved_ShouldBeFalse() =>
        Assert.That(GuestLockRules.LinesChanged(_Before, new Dictionary<string, string> { ["scsi0"] = _Before["scsi0"], ["cores"] = "2", ["digest"] = "b" }), Is.False);

    [Test]
    public void LinesChanged_WhenALineIsChangedRemovedOrAdded_ShouldBeTrue()
    {
        var moved = new Dictionary<string, string>(_Before) { ["scsi0"] = "ceph:vm-101-disk-0,size=32G" };
        var removed = new Dictionary<string, string>(_Before);
        removed.Remove("cores");
        var added = new Dictionary<string, string>(_Before) { ["scsi1"] = "nfs:101/vm-101-disk-1.qcow2,size=8G" };

        Assert.Multiple(() =>
        {
            Assert.That(GuestLockRules.LinesChanged(_Before, moved), Is.True, "déplacée");
            Assert.That(GuestLockRules.LinesChanged(_Before, removed), Is.True, "retirée");
            Assert.That(GuestLockRules.LinesChanged(_Before, added), Is.True, "ajoutée");
        });
    }

    [TestCase(AuditActions.EditDisk, true)]
    [TestCase(AuditActions.BootOrder, true)]
    [TestCase(AuditActions.SnapshotCreate, false)]
    public void BuiltFromReading_WhenTheActionIsGiven_ShouldTellThoseThatWriteWholeLines(string action, bool expected) =>
        Assert.That(GuestLockRules.BuiltFromReading(action), Is.EqualTo(expected));

    [Test]
    public void WithoutGeneration_WhenAnotherMarkerRemains_ShouldLeaveTheVmgenidOut()
    {
        var identity = new GuestIdentity("dc", 101, "web", null, "uuid=a;vmgenid=b;net0=BC:24:11:00:00:01");
        var alone = new GuestIdentity("dc", 101, "web", null, "vmgenid=b");

        Assert.Multiple(() =>
        {
            Assert.That(GuestIdentityRules.WithoutGeneration(identity).Fingerprint, Is.EqualTo("uuid=a;net0=BC:24:11:00:00:01"));
            Assert.That(GuestIdentityRules.WithoutGeneration(alone).Fingerprint, Is.EqualTo("vmgenid=b"), "seul repère : gardé");
        });
    }

    [Test]
    public void Destroyed_WhenADeletionEndedSinceTheConfirmation_ShouldBeTrueOnlyThen()
    {
        (string?, string?, string?, string?) Task(string type, string id, string upid, string? status) => (type, id, upid, status);

        Assert.Multiple(() =>
        {
            Assert.That(GuestIdentityRules.Destroyed([], [Task("qmdestroy", "101", "U1", "OK")], 101), Is.True);
            Assert.That(GuestIdentityRules.Destroyed(["U1"], [Task("qmdestroy", "101", "U1", "OK")], 101), Is.False, "déjà là à la confirmation");
            Assert.That(GuestIdentityRules.Destroyed([], [Task("qmdestroy", "102", "U1", "OK")], 101), Is.False, "autre numéro");
            Assert.That(GuestIdentityRules.Destroyed([], [Task("qmdestroy", "101", "U1", "permission denied")], 101), Is.False, "ratée");
            Assert.That(GuestIdentityRules.Destroyed([], [Task("qmrestore", "101", "U1", "OK")], 101), Is.False, "pas une suppression");
        });
    }

    [TestCase(34359738368L, 5, "37G")]
    [TestCase(34360786944L, 5, "37889M")]
    [TestCase(34359739392L, 1, "34603009K")]
    [TestCase(0L, 5, null)]
    [TestCase(null, 5, null)]
    public void GrownSize_WhenTheSizeIsKnown_ShouldBeTheFinalOne(long? current, int add, string? expected) =>
        Assert.That(GuestConfigEdit.GrownSize(current, add), Is.EqualTo(expected));

    [Test]
    public void KeptName_WhenAlreadyKept_ShouldBeNumbered() =>
        Assert.That(new[] { 1, 2, 3 }.Select(n => BackupFileRules.KeptName("/etc/hosts", n)), Is.EqualTo(new[] { "/etc/hosts.avant", "/etc/hosts.avant-2", "/etc/hosts.avant-3" }));

    [Test]
    public void IsAnother_WhenTheSerialShownIsNoLongerThere_ShouldBeTrue()
    {
        var node = new CephSetupNodeDto { Name = "pve-01", FreeDisks = [new CephFreeDiskDto { DevPath = "/dev/sdc", Serial = "S1" }, new CephFreeDiskDto { DevPath = "/dev/sdd" }] };
        CephDiskRef Shown(string dev, string? serial) => new() { Node = "pve-01", DevPath = dev, Serial = serial };

        Assert.Multiple(() =>
        {
            Assert.That(CephOsdBatchRules.IsAnother(Shown("/dev/sdc", "S1"), node), Is.False);
            Assert.That(CephOsdBatchRules.IsAnother(Shown("/dev/sdc", "S2"), node), Is.True);
            Assert.That(CephOsdBatchRules.IsAnother(Shown("/dev/sdd", "S2"), node), Is.True, "plus de n° de série");
            Assert.That(CephOsdBatchRules.IsAnother(Shown("/dev/sdc", null), node), Is.False, "rien à comparer");
        });
    }

    [Test]
    public void DiskIdentity_WhenNothingUsefulIsRead_ShouldCountAsUnknown() =>
        Assert.That(DiskIdentity.Of(" unknown ", "", " SSD ", 0), Is.EqualTo(new DiskIdentity(null, null, "SSD", null)));

    [Test]
    public void FromSeconds_WhenOutOfTheCalendar_ShouldBeTheEpoch() =>
        Assert.That(PbsUnixTime.FromSeconds(long.MaxValue), Is.EqualTo(DateTimeOffset.UnixEpoch));

    [Test]
    public void NicKey_WhenTheNumberIsTooLong_ShouldBeNoInterface() =>
        Assert.That(GuestLiveRates.NicKey("tap100i99999999999"), Is.Null);

    [Test]
    public async Task MapAsync_WhenLimited_ShouldKeepTheOrderAndNeverGoOver()
    {
        var (now, most, gate) = (0, 0, new Lock());
        var result = await BoundedParallel.MapAsync(Enumerable.Range(0, 12), 3, async n =>
        {
            lock (gate)
                most = Math.Max(most, ++now);
            await Task.Delay(5);
            lock (gate)
                now--;
            return n * 2;
        }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(Enumerable.Range(0, 12).Select(n => n * 2)));
            Assert.That(most, Is.LessThanOrEqualTo(3));
        });
    }
}
