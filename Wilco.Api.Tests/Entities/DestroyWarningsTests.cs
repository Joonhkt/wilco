using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Deletion ending in "TASK WARNINGS": only disks already missing, the VM is indeed deleted.</summary>
[TestFixture]
public sealed class DestroyWarningsTests
{
    private const string Missing =
        "WARN: Could not remove disk 'ceph-dev:vm-102066-disk-2', check manually: rbd error: error opening image vm-102066-disk-2: (2) No such file or directory";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("MissingDisksOnly_WhenEveryWarningIsAMissingDisk_ShouldCountThem", MissingDisksOnly_WhenEveryWarningIsAMissingDisk_ShouldCountThem),
            ("MissingDisksOnly_WhenAnotherWarningIsThere_ShouldKeepTheWarning", MissingDisksOnly_WhenAnotherWarningIsThere_ShouldKeepTheWarning));

        void MissingDisksOnly_WhenEveryWarningIsAMissingDisk_ShouldCountThem()
        {
            string[] log = ["Removing image: 100% complete...done.", Missing, Missing.Replace("disk-2", "disk-3", StringComparison.Ordinal), "TASK WARNINGS: 2"];

            Assert.Multiple(() =>
            {
                Assert.That(DestroyWarnings.MissingDisksOnly(log), Is.EqualTo(2));
                Assert.That(DestroyWarnings.Summary(4), Is.EqualTo("Supprimée · 4 disques déjà absents"));
                Assert.That(DestroyWarnings.Summary(1), Is.EqualTo("Supprimée · 1 disque déjà absent"));
            });
        }

        void MissingDisksOnly_WhenAnotherWarningIsThere_ShouldKeepTheWarning()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DestroyWarnings.MissingDisksOnly([Missing, "WARN: unable to remove HA resource"]), Is.Null);
                Assert.That(DestroyWarnings.MissingDisksOnly(["TASK OK"]), Is.Null, "aucun avertissement");
            });
        }
    }
}
