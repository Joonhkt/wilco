using Entities.Services;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class BackupInventoryRulesTests
{
    private static PveNodeStorage Storage(string name, int? active = 1, int? shared = 0) => new() { Storage = name, Active = active, Shared = shared };

    private static PveStorageContent Content(int? vmId, long? ctime = 100, long? size = 5) =>
        new() { VolId = $"s:backup/vm-{vmId}", VmId = vmId, CTime = ctime, Size = size };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SelectStorages_WhenSharedStorageSeenOnAnotherNode_ShouldReadItOnce", SelectStorages_WhenSharedStorageSeenOnAnotherNode_ShouldReadItOnce),
            ("LatestByVm_WhenSeveralBackups_ShouldKeepTheNewestPerVm", LatestByVm_WhenSeveralBackups_ShouldKeepTheNewestPerVm),
            ("Flatten_WhenLineHasNoVm_ShouldDropIt", Flatten_WhenLineHasNoVm_ShouldDropIt),
            ("SelectStorages_WhenStorageInactive_ShouldSkipIt", SelectStorages_WhenStorageInactive_ShouldSkipIt),
            ("SelectStorages_WhenActiveIsUnknown_ShouldKeepIt", SelectStorages_WhenActiveIsUnknown_ShouldKeepIt),
            ("LatestByVm_WhenBackupHasNoDate_ShouldCountItAsZero", LatestByVm_WhenBackupHasNoDate_ShouldCountItAsZero),
            ("Flatten_WhenNoStorage_ShouldBeEmpty", Flatten_WhenNoStorage_ShouldBeEmpty),
            ("LatestByVm_WhenNoBackup_ShouldBeEmpty", LatestByVm_WhenNoBackup_ShouldBeEmpty),
            ("WithoutEarlierGuests_WhenVmIdReused_ShouldDropTheOldVmBackups", WithoutEarlierGuests_WhenVmIdReused_ShouldDropTheOldVmBackups),
            ("WithoutEarlierGuests_WhenTheVmIsDeleted_ShouldKeepItsBackups", WithoutEarlierGuests_WhenTheVmIsDeleted_ShouldKeepItsBackups));

        // Free number: born at 500, deleted at 40,000; dated at its birth (GuestCreationRules.EndedLifeStart, a single rule with the VM page),
        // its backups from before its deletion remain (deleted VMs); those from before the birth of a present number do not.
        void WithoutEarlierGuests_WhenTheVmIsDeleted_ShouldKeepItsBackups()
        {
            var entries = BackupInventoryRules.Flatten(["pbs"], [[Content(109, ctime: 1_000), Content(110, ctime: 1_000)]]);
            (string?, string?, DateTimeOffset)[] tasks = [("qmcreate", "OK", DateTimeOffset.FromUnixTimeSeconds(500)), ("qmdestroy", "OK", DateTimeOffset.FromUnixTimeSeconds(40_000))];
            var ended = GuestCreationRules.EndedLifeStart([], 109, tasks);
            Assert.That(ended, Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(500)));
            var created = new Dictionary<int, DateTimeOffset> { [109] = ended!.Value, [110] = DateTimeOffset.FromUnixTimeSeconds(40_000) };
            var kept = BackupInventoryRules.WithoutEarlierGuests(entries, created, TimeSpan.FromSeconds(60));
            Assert.That(kept.Select(e => e.VmId), Is.EqualTo(new[] { 109 }));
        }

        void WithoutEarlierGuests_WhenVmIdReused_ShouldDropTheOldVmBackups()
        {
            var entries = BackupInventoryRules.Flatten(["pbs"], [[Content(109, ctime: 1_000), Content(109, ctime: 50_000), Content(110, ctime: 1_000)]]);
            var created = new Dictionary<int, DateTimeOffset> { [109] = DateTimeOffset.FromUnixTimeSeconds(40_000) };
            var kept = BackupInventoryRules.WithoutEarlierGuests(entries, created, TimeSpan.FromSeconds(60));
            Assert.That(kept.Select(e => (e.VmId, e.CTime)), Is.EqualTo(new[] { (109, (long?)50_000), (110, (long?)1_000) }));
        }

        void SelectStorages_WhenSharedStorageSeenOnAnotherNode_ShouldReadItOnce()
        {
            var seen = new HashSet<string>();
            var first = BackupInventoryRules.SelectStorages([Storage("nfs", shared: 1), Storage("local")], seen);
            var second = BackupInventoryRules.SelectStorages([Storage("nfs", shared: 1), Storage("local")], seen);
            Assert.Multiple(() =>
            {
                Assert.That(first, Is.EqualTo(new[] { "nfs", "local" }));
                Assert.That(second, Is.EqualTo(new[] { "local" }));
            });
        }

        void LatestByVm_WhenSeveralBackups_ShouldKeepTheNewestPerVm()
        {
            var latest = BackupInventoryRules.LatestByVm([
                new(100, 50, 1, "a", "x"), new(100, 90, 1, "b", "y"), new(100, 70, 1, "a", "z"), new(101, 10, 1, "a", "w")
            ]);
            Assert.Multiple(() =>
            {
                Assert.That(latest[100], Is.EqualTo(90));
                Assert.That(latest[101], Is.EqualTo(10));
            });
        }

        void Flatten_WhenLineHasNoVm_ShouldDropIt()
        {
            var entries = BackupInventoryRules.Flatten(["a", "b"], [[Content(100), Content(null)], [Content(101, 200)]]);
            Assert.Multiple(() =>
            {
                Assert.That(entries.Select(e => (e.VmId, e.Storage, e.CTime)), Is.EqualTo(new[] { (100, "a", (long?)100), (101, "b", 200) }));
                Assert.That(entries[0].Size, Is.EqualTo(5));
            });
        }

        void SelectStorages_WhenStorageInactive_ShouldSkipIt() =>
            Assert.That(BackupInventoryRules.SelectStorages([Storage("a"), Storage("b", active: 0)], new HashSet<string>()), Is.EqualTo(new[] { "a" }));

        void SelectStorages_WhenActiveIsUnknown_ShouldKeepIt() =>
            Assert.That(BackupInventoryRules.SelectStorages([Storage("a", active: null)], new HashSet<string>()), Is.EqualTo(new[] { "a" }));

        void LatestByVm_WhenBackupHasNoDate_ShouldCountItAsZero() =>
            Assert.That(BackupInventoryRules.LatestByVm([new(100, null, null, "a", "x")]), Is.EqualTo(new Dictionary<int, long> { [100] = 0 }));

        void Flatten_WhenNoStorage_ShouldBeEmpty() => Assert.That(BackupInventoryRules.Flatten([], []), Is.Empty);

        void LatestByVm_WhenNoBackup_ShouldBeEmpty() => Assert.That(BackupInventoryRules.LatestByVm([]), Is.Empty);
    }
}
