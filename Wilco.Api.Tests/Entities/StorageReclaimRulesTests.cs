using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class StorageReclaimRulesTests
{
    private static ReclaimBackupDto B(string volId, int? vm, long ctime, long size, bool shielded = false) => new(volId, vm, null, ctime, size, shielded);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Split_WhenSeveralBackupsPerVm_ShouldNeverOfferTheLatestAProtectedOneOrOneWithoutVm", Split_WhenSeveralBackupsPerVm_ShouldNeverOfferTheLatestAProtectedOneOrOneWithoutVm),
            ("Foreign_WhenTwoClustersShareAVmIdOnOneStorage_ShouldSetApartTheBackupsWhoseNotesNameAnotherGuest", Foreign_WhenTwoClustersShareAVmIdOnOneStorage_ShouldSetApartTheBackupsWhoseNotesNameAnotherGuest),
            ("Preselect_WhenItemsAreGiven_ShouldTakeTheOldestJustEnough", Preselect_WhenItemsAreGiven_ShouldTakeTheOldestJustEnough),
            ("Split_WhenTheVmIsUnknownHere_ShouldKeepItsBackupsAsWithoutKnownVm", Split_WhenTheVmIsUnknownHere_ShouldKeepItsBackupsAsWithoutKnownVm),
            ("Need_WhenAboveOrUnderTheThreshold_ShouldGiveWhatBringsItStrictlyUnder", Need_WhenAboveOrUnderTheThreshold_ShouldGiveWhatBringsItStrictlyUnder),
            ("StillValid_WhenACheckedVolumeLeftTheList_ShouldBeFalse", StillValid_WhenACheckedVolumeLeftTheList_ShouldBeFalse),
            ("FormatParse_WhenRoundTripped_ShouldKeepOrderWithoutDuplicates", FormatParse_WhenRoundTripped_ShouldKeepOrderWithoutDuplicates));

        void Split_WhenSeveralBackupsPerVm_ShouldNeverOfferTheLatestAProtectedOneOrOneWithoutVm()
        {
            var (items, kept) = StorageReclaimRules.Split([
                B("a1", 100, 10, 5), B("a2", 100, 20, 6), B("a0", 100, 30, 9, shielded: true), B("b1", 101, 10, 7), B("x", null, 1, 9), B("c1", 102, 50, 1), B("c0", 102, 40, 1)
            ]);
            Assert.That(items.Select(b => b.VolId), Is.EqualTo(new[] { "a1", "c0" }));
            Assert.That(kept.Single(b => b.VolId == "a2").Kept, Is.EqualTo(StorageReclaimRules.KeptLatest));
            Assert.That(kept.Single(b => b.VolId == "a0").Kept, Is.EqualTo(StorageReclaimRules.KeptProtected));
            Assert.That(kept.Single(b => b.VolId == "b1").Kept, Is.EqualTo(StorageReclaimRules.KeptLatest));
            Assert.That(kept.Single(b => b.VolId == "x").Kept, Is.EqualTo(StorageReclaimRules.KeptOrphan));
            Assert.That(kept.Single(b => b.VolId == "c1").Kept, Is.EqualTo(StorageReclaimRules.KeptLatest));
        }

        void Foreign_WhenTwoClustersShareAVmIdOnOneStorage_ShouldSetApartTheBackupsWhoseNotesNameAnotherGuest()
        {
            var names = new Dictionary<int, string> { [100] = "web01" };
            (string, int?, string?)[] backups = [("a", 100, "web01"), ("b", 100, "db-autre"), ("c", 100, null), ("d", 100, "Web01 (nuit)")];
            Assert.That(StorageReclaimRules.Foreign(backups, names), Is.EquivalentTo(new[] { "b" }));
            // A name contained in another name ("web" in "web-prod") is not the VM.
            Assert.That(StorageReclaimRules.Foreign([("a", 101, "web"), ("b", 101, "web-prod")], new Dictionary<int, string> { [101] = "web" }), Is.EquivalentTo(new[] { "b" }));
            // Notes without the VM name (custom template): nothing to assert.
            Assert.That(StorageReclaimRules.Foreign([("a", 100, "x"), ("b", 100, "y")], names), Is.Empty);
        }

        void Preselect_WhenItemsAreGiven_ShouldTakeTheOldestJustEnough()
        {
            ReclaimBackupDto[] items = [B("new", 1, 30, 100), B("old", 1, 10, 50), B("mid", 2, 20, 40)];
            Assert.That(StorageReclaimRules.Preselect(items, 60), Is.EqualTo(new[] { "old", "mid" }));
            Assert.That(StorageReclaimRules.Preselect(items, 50), Is.EqualTo(new[] { "old" }));
            Assert.That(StorageReclaimRules.Preselect(items, 0), Is.Empty);
            Assert.That(StorageReclaimRules.Preselect(items, 10_000), Has.Count.EqualTo(3));
        }

        void Split_WhenTheVmIsUnknownHere_ShouldKeepItsBackupsAsWithoutKnownVm()
        {
            // Storage shared with another cluster: VM 100 of the other one is not ours, its backups are never offered.
            var (items, kept) = StorageReclaimRules.Split([B("o1", 100, 10, 5), B("o2", 100, 20, 5), B("m1", 101, 10, 5), B("m2", 101, 20, 5)], new HashSet<int> { 101 });
            Assert.That(items.Select(b => b.VolId), Is.EqualTo(new[] { "m1" }));
            Assert.That(kept.Where(b => b.VolId.StartsWith('o')).Select(b => b.Kept), Is.All.EqualTo(StorageReclaimRules.KeptOrphan));
            Assert.That(kept.Single(b => b.VolId == "m2").Kept, Is.EqualTo(StorageReclaimRules.KeptLatest));
        }

        void Need_WhenAboveOrUnderTheThreshold_ShouldGiveWhatBringsItStrictlyUnder()
        {
            Assert.That(StorageReclaimRules.Need(930, 1000, 85), Is.EqualTo(81));
            Assert.That(StorageReclaimRules.Need(850, 1000, 85), Is.EqualTo(1));
            Assert.That(StorageReclaimRules.Need(849, 1000, 85), Is.Zero);
            Assert.That(StorageReclaimRules.Need(10, 0, 85), Is.Zero);
        }

        void StillValid_WhenACheckedVolumeLeftTheList_ShouldBeFalse()
        {
            ReclaimBackupDto[] items = [B("a", 1, 1, 1), B("b", 1, 2, 1)];
            Assert.That(StorageReclaimRules.StillValid(["a"], items), Is.True);
            Assert.That(StorageReclaimRules.StillValid(["a", "z"], items), Is.False);
            Assert.That(StorageReclaimRules.StillValid([], items), Is.False);
        }

        void FormatParse_WhenRoundTripped_ShouldKeepOrderWithoutDuplicates()
        {
            var shown = StorageReclaimRules.Format(["s:backup/a", "s:backup/b", "s:backup/a"]);
            Assert.That(StorageReclaimRules.Parse(shown), Is.EqualTo(new[] { "s:backup/a", "s:backup/b" }));
            Assert.That(StorageReclaimRules.Parse(null), Is.Empty);
            Assert.That(StorageReclaimRules.After(930, 1000, 80), Is.EqualTo(0.85).Within(1e-9));
        }
    }
}
