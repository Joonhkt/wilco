using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Restoring a backup: start during the copy (<c>live-restore</c>) and bandwidth limit (<c>bwlimit</c>).</summary>
[TestFixture]
public sealed class RestoreOptionsRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("IsPbsVolume_ShouldTellAPbsVolumeFromAVzdumpFile", IsPbsVolume_ShouldTellAPbsVolumeFromAVzdumpFile),
            ("Refusal_WhenLiveRestoreOnANasFileOrAContainer_ShouldRefuse", Refusal_WhenLiveRestoreOnANasFileOrAContainer_ShouldRefuse),
            ("Refusal_WhenTheLimitIsOutOfBounds_ShouldRefuse", Refusal_WhenTheLimitIsOutOfBounds_ShouldRefuse),
            ("Apply_WhenOptionsAreGiven_ShouldWriteLiveRestoreAndTheLimitInKib", Apply_WhenOptionsAreGiven_ShouldWriteLiveRestoreAndTheLimitInKib),
            ("Apply_WhenNothingIsGiven_ShouldLeaveTheFormAsBefore", Apply_WhenNothingIsGiven_ShouldLeaveTheFormAsBefore),
            ("Detail_ShouldNameTheOptionsOrBeNull", Detail_ShouldNameTheOptionsOrBeNull));

        void IsPbsVolume_ShouldTellAPbsVolumeFromAVzdumpFile()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RestoreOptionsRules.IsPbsVolume("pbs-nas:backup/vm/101/2026-11-10T02:00:00Z"), Is.True);
                Assert.That(RestoreOptionsRules.IsPbsVolume("pbs-nas:backup/ct/141/2026-11-10T02:00:00Z"), Is.True);
                Assert.That(RestoreOptionsRules.IsPbsVolume("nas:backup/vzdump-qemu-101-2026_11_10-02_00_00.vma.zst"), Is.False);
                Assert.That(RestoreOptionsRules.IsPbsVolume(null), Is.False);
            });
        }

        void Refusal_WhenLiveRestoreOnANasFileOrAContainer_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RestoreOptionsRules.Refusal(true, null, true, "nas:backup/vzdump-qemu-101-2026_11_10-02_00_00.vma.zst"), Is.EqualTo(Messages.Validation_LiveRestore));
                Assert.That(RestoreOptionsRules.Refusal(true, null, false, "pbs-nas:backup/ct/141/2026-11-10T02:00:00Z"), Is.EqualTo(Messages.Validation_LiveRestore));
                Assert.That(RestoreOptionsRules.Refusal(true, 50, true, "pbs-nas:backup/vm/101/2026-11-10T02:00:00Z"), Is.Null);
                Assert.That(RestoreOptionsRules.Refusal(false, null, false, "nas:backup/vzdump-lxc-141.tar.zst"), Is.Null);
            });
        }

        void Refusal_WhenTheLimitIsOutOfBounds_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RestoreOptionsRules.Refusal(false, 0, true, null), Is.EqualTo(Messages.Validation_Bwlimit));
                Assert.That(RestoreOptionsRules.Refusal(false, 10_241, true, null), Is.EqualTo(Messages.Validation_Bwlimit));
                Assert.That(RestoreOptionsRules.Refusal(false, 10_240, true, null), Is.Null);
                Assert.That(RestoreOptionsRules.Refusal(false, 1, true, null), Is.Null);
            });
        }

        void Apply_WhenOptionsAreGiven_ShouldWriteLiveRestoreAndTheLimitInKib()
        {
            var form = new Dictionary<string, string?> { ["vmid"] = "101" };
            RestoreOptionsRules.Apply(form, true, 50);
            Assert.That(form, Is.EqualTo(new Dictionary<string, string?> { ["vmid"] = "101", ["live-restore"] = "1", ["bwlimit"] = "51200" }));
        }

        void Apply_WhenNothingIsGiven_ShouldLeaveTheFormAsBefore()
        {
            var form = new Dictionary<string, string?> { ["vmid"] = "101" };
            RestoreOptionsRules.Apply(form, false, null);
            Assert.That(form, Is.EqualTo(new Dictionary<string, string?> { ["vmid"] = "101" }));
        }

        void Detail_ShouldNameTheOptionsOrBeNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RestoreOptionsRules.Detail(false, null), Is.Null);
                Assert.That(RestoreOptionsRules.Detail(true, 50), Does.Contain(Messages.Restore_Detail_Live).And.Contain("50"));
            });
        }
    }
}
