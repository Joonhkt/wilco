using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Step of a migration read from the Proxmox log (real qm migrate lines).</summary>
[TestFixture]
public sealed class MigrationStagesTests
{
    private static readonly string[] _LiveWithTwoDisks =
    [
        "2026-01-05 14:27:03 starting migration of VM 5020 to node 'pve-node-02' (10.0.0.12)",
        "2026-01-05 14:27:03 found local disk 'local-lvm:vm-5020-disk-0' (attached)",
        "2026-01-05 14:27:03 found local disk 'local-lvm:vm-5020-disk-1' (attached)",
        "2026-01-05 14:27:04 starting VM 5020 on remote node 'pve-node-02'",
        "2026-01-05 14:27:06 start remote tunnel",
        "2026-01-05 14:27:07 starting storage migration",
        "2026-01-05 14:27:07 scsi0: start migration to nbd:unix:/run/qemu-server/5020_nbd.migrate:exportname=drive-scsi0",
        "drive mirror is starting for drive-scsi0",
        "drive-scsi0: transferred 2.0 GiB of 32.0 GiB (6.25%) in 2s",
        "drive-scsi0: transferred 32.0 GiB of 32.0 GiB (100.00%) in 5m 1s, ready",
        "drive mirror is starting for drive-scsi1",
        "drive-scsi1: transferred 4.0 GiB of 8.0 GiB (50.00%) in 1m 0s"
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Read_WhenTheLogIsNotAMigration_ShouldBeNull", Read_WhenTheLogIsNotAMigration_ShouldBeNull),
            ("Read_WhenOnlyStartedWithoutKnownKind_ShouldGiveThePhaseWithoutTotal", Read_WhenOnlyStartedWithoutKnownKind_ShouldGiveThePhaseWithoutTotal),
            ("Read_WhenTheSecondDiskIsCopiedOfALiveMigration_ShouldBeStep3Of5", Read_WhenTheSecondDiskIsCopiedOfALiveMigration_ShouldBeStep3Of5),
            ("Read_WhenTheFirstDiskIsCopied_ShouldBeStep2Of5", Read_WhenTheFirstDiskIsCopied_ShouldBeStep2Of5),
            ("Read_WhenTheMemoryIsCopiedAfterTwoDisks_ShouldBeStep4Of5", Read_WhenTheMemoryIsCopiedAfterTwoDisks_ShouldBeStep4Of5),
            ("Read_WhenTheMirrorIsRepeatedDuringTheMemoryCopy_ShouldStayOnTheMemory", Read_WhenTheMirrorIsRepeatedDuringTheMemoryCopy_ShouldStayOnTheMemory),
            ("Read_WhenTheMigrationCompletes_ShouldBeTheLastStepSwitch", Read_WhenTheMigrationCompletes_ShouldBeTheLastStepSwitch),
            ("Read_WhenSharedStorageLiveMigration_ShouldBePreparationMemorySwitch", Read_WhenSharedStorageLiveMigration_ShouldBePreparationMemorySwitch),
            ("Read_WhenDisksAreSeenButTheKindIsUnknown_ShouldNotInventATotal", Read_WhenDisksAreSeenButTheKindIsUnknown_ShouldNotInventATotal),
            ("Read_WhenOfflineMigrationCopiesZfsDisks_ShouldEndWithFinish", Read_WhenOfflineMigrationCopiesZfsDisks_ShouldEndWithFinish),
            ("Parse_WhenALiveMigrationLogIsParsed_ShouldCarryTheStep", Parse_WhenALiveMigrationLogIsParsed_ShouldCarryTheStep));
    }

    private static string[] Live(int count) => [.. _LiveWithTwoDisks.Take(count)];

    private static void Read_WhenTheLogIsNotAMigration_ShouldBeNull()
    {
        Assert.That(MigrationStages.Read(["INFO: starting new backup job: vzdump 100 --storage pbs-paris", "INFO:  42% (10.1 GiB of 24.0 GiB) in 1m 2s, read: 100 MiB/s"]), Is.Null);
        Assert.That(MigrationStages.Read([]), Is.Null);
    }

    private static void Read_WhenOnlyStartedWithoutKnownKind_ShouldGiveThePhaseWithoutTotal()
    {
        var stage = MigrationStages.Read(Live(3));

        Assert.That(stage, Is.EqualTo(new MigrationStage(1, null, MigrationStageKind.Preparation)));
    }

    private static void Read_WhenTheFirstDiskIsCopied_ShouldBeStep2Of5()
    {
        var stage = MigrationStages.Read(Live(9));

        Assert.That(stage, Is.EqualTo(new MigrationStage(2, 5, MigrationStageKind.Disk, 1)));
    }

    private static void Read_WhenTheSecondDiskIsCopiedOfALiveMigration_ShouldBeStep3Of5()
    {
        var stage = MigrationStages.Read(Live(12));

        Assert.That(stage, Is.EqualTo(new MigrationStage(3, 5, MigrationStageKind.Disk, 2)), "préparation, disque 1, disque 2, mémoire, bascule");
    }

    private static void Read_WhenTheMemoryIsCopiedAfterTwoDisks_ShouldBeStep4Of5()
    {
        string[] lines =
        [
            .. Live(12),
            "all 'mirror' jobs are ready",
            "switching mirror jobs to actively synced mode",
            "starting online/live migration on unix:/run/qemu-server/5020.migrate",
            "migration active, transferred 1.2 GiB of 16.0 GiB VM-state, 120.0 MiB/s"
        ];

        Assert.That(MigrationStages.Read(lines), Is.EqualTo(new MigrationStage(4, 5, MigrationStageKind.Memory)));
    }

    private static void Read_WhenTheMirrorIsRepeatedDuringTheMemoryCopy_ShouldStayOnTheMemory()
    {
        string[] lines =
        [
            .. Live(12),
            "starting online/live migration on unix:/run/qemu-server/5020.migrate",
            "drive-scsi0: transferred 32.0 GiB of 32.0 GiB (100.00%) in 5m 9s, ready",
            "migration active, transferred 4.0 GiB of 16.0 GiB VM-state, 300.0 MiB/s"
        ];

        Assert.That(MigrationStages.Read(lines)!.Kind, Is.EqualTo(MigrationStageKind.Memory));
    }

    private static void Read_WhenTheMigrationCompletes_ShouldBeTheLastStepSwitch()
    {
        string[] lines =
        [
            .. Live(12),
            "starting online/live migration on unix:/run/qemu-server/5020.migrate",
            "migration status: completed",
            "completing mirror jobs",
            "migration finished successfully (duration 00:06:02)"
        ];

        Assert.That(MigrationStages.Read(lines), Is.EqualTo(new MigrationStage(5, 5, MigrationStageKind.Switch)));
    }

    private static void Read_WhenSharedStorageLiveMigration_ShouldBePreparationMemorySwitch()
    {
        string[] start =
        [
            "starting migration of VM 100 to node 'pve2' (10.0.0.2)",
            "starting VM 100 on remote node 'pve2'",
            "start remote tunnel",
            "starting online/live migration on unix:/run/qemu-server/100.migrate",
            "migration active, transferred 1.2 GiB of 16.0 GiB VM-state, 120.0 MiB/s"
        ];

        Assert.That(MigrationStages.Read(start), Is.EqualTo(new MigrationStage(2, 3, MigrationStageKind.Memory)));
        Assert.That(MigrationStages.Read(start[..2]), Is.EqualTo(new MigrationStage(1, 3, MigrationStageKind.Preparation)));
    }

    private static void Read_WhenDisksAreSeenButTheKindIsUnknown_ShouldNotInventATotal()
    {
        string[] lines =
        [
            "starting migration of VM 150011 to node 'pve-lyon-02' (172.21.3.12)",
            "drive mirror is starting for drive-scsi0",
            "drive-scsi0: transferred 2.0 GiB of 32.0 GiB (6.25%) in 2s"
        ];

        Assert.That(MigrationStages.Read(lines), Is.EqualTo(new MigrationStage(2, null, MigrationStageKind.Disk, 1)));
    }

    private static void Read_WhenOfflineMigrationCopiesZfsDisks_ShouldEndWithFinish()
    {
        string[] lines =
        [
            "starting migration of VM 100 to node 'pve2' (10.0.0.2)",
            "found local disk 'local-zfs:vm-100-disk-0' (attached)",
            "copying local disk images",
            "full send of rpool/data/vm-100-disk-0@__migration__ estimated size is 50.2G",
            "22:34:05   2.10G   rpool/data/vm-100-disk-0@__migration__"
        ];

        Assert.That(MigrationStages.Read(lines), Is.EqualTo(new MigrationStage(2, 3, MigrationStageKind.Disk, 1)));
        Assert.That(MigrationStages.Read([.. lines, "end of migration", "migration finished successfully (duration 00:00:50)"]),
            Is.EqualTo(new MigrationStage(3, 3, MigrationStageKind.Finish)));
    }

    private static void Parse_WhenALiveMigrationLogIsParsed_ShouldCarryTheStep()
    {
        var progress = TaskProgressParser.Parse(Live(12), TimeSpan.FromMinutes(6));

        Assert.That(progress.Stage, Is.EqualTo(new MigrationStage(3, 5, MigrationStageKind.Disk, 2)));
    }
}
