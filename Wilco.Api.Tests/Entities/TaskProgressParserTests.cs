using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class TaskProgressParserTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenCephImagesAreCopied_ShouldReadTheirPercentAndNeverShowTheRawLine", Parse_WhenCephImagesAreCopied_ShouldReadTheirPercentAndNeverShowTheRawLine),
            ("Parse_WhenAMigrationCopiesLocalDisksThenRam_ShouldFollowEachPhase", Parse_WhenAMigrationCopiesLocalDisksThenRam_ShouldFollowEachPhase),
            ("Parse_WhenLiveMigrationWithoutLocalDisk_ShouldNeverGoBackAndEndAtOne", Parse_WhenLiveMigrationWithoutLocalDisk_ShouldNeverGoBackAndEndAtOne),
            ("Parse_WhenZfsSendOfOneDisk_ShouldReadPercentRateAndRemaining", Parse_WhenZfsSendOfOneDisk_ShouldReadPercentRateAndRemaining),
            ("Parse_WhenZfsSendOfTwoDisksWithTaskTimestamps_ShouldAddThemUp", Parse_WhenZfsSendOfTwoDisksWithTaskTimestamps_ShouldAddThemUp),
            ("Parse_WhenMigrationHasNothingReadable_ShouldKeepTheCleanedLastLine", Parse_WhenMigrationHasNothingReadable_ShouldKeepTheCleanedLastLine),
            ("Parse_WhenAStoppedVmDiskIsMovedByQemuImg_ShouldReadThePercentWithoutDriveName", Parse_WhenAStoppedVmDiskIsMovedByQemuImg_ShouldReadThePercentWithoutDriveName),
            ("Parse_WhenLiveMigrationTransfersRam_ShouldDeriveFractionFromTransferredState", Parse_WhenLiveMigrationTransfersRam_ShouldDeriveFractionFromTransferredState),
            ("Parse_WhenMoreRamIsTransferredThanTheVmState_ShouldLeaveTheRemainingTimeUnknown", Parse_WhenMoreRamIsTransferredThanTheVmState_ShouldLeaveTheRemainingTimeUnknown),
            ("Parse_WhenTheRamLineOfTheRecipeIsRead_ShouldGive29PercentAt345MiBPerSecond", Parse_WhenTheRamLineOfTheRecipeIsRead_ShouldGive29PercentAt345MiBPerSecond),
            ("Parse_WhenVzdumpLogsProgress_ShouldReadPercentRemainingAndStorage", Parse_WhenVzdumpLogsProgress_ShouldReadPercentRemainingAndStorage),
            ("Parse_WhenSeveralDisksAreMirrored_ShouldAddThemUp", Parse_WhenSeveralDisksAreMirrored_ShouldAddThemUp),
            ("Parse_WhenDiskMirrorReportsPercent_ShouldUseItsPercentAndDuration", Parse_WhenDiskMirrorReportsPercent_ShouldUseItsPercentAndDuration),
            ("Parse_WhenZfsClockPassesMidnight_ShouldKeepAPositiveRate", Parse_WhenZfsClockPassesMidnight_ShouldKeepAPositiveRate),
            ("Parse_WhenTheLastLineIsATechnicalProxmoxLine_ShouldKeepTheUsefulOneBefore", Parse_WhenTheLastLineIsATechnicalProxmoxLine_ShouldKeepTheUsefulOneBefore),
            ("Parse_WhenSecondDiskStarts_ShouldNotGoBackAndCountBothDisks", Parse_WhenSecondDiskStarts_ShouldNotGoBackAndCountBothDisks),
            ("Parse_WhenDisksAreAnnounced_ShouldNotReachTheEndOfTheDisksWithTheFirstOne", Parse_WhenDisksAreAnnounced_ShouldNotReachTheEndOfTheDisksWithTheFirstOne),
            ("Parse_WhenMemoryFollowsTheDisks_ShouldKeepClimbingFromTheDisksShare", Parse_WhenMemoryFollowsTheDisks_ShouldKeepClimbingFromTheDisksShare),
            ("ProgressText_WhenMigrationHasNoLogLine_ShouldBeNullButTheTaskStillCountsAsACopy", ProgressText_WhenMigrationHasNoLogLine_ShouldBeNullButTheTaskStillCountsAsACopy),
            ("Read_WhenLogIsOkOrRunningOrFailed_ShouldGiveFullBarOnlyForOk", Read_WhenLogIsOkOrRunningOrFailed_ShouldGiveFullBarOnlyForOk),
            ("Parse_WhenPlannedDisksAreKnown_ShouldCountTheFutureDiskFromTheFirstOne", Parse_WhenPlannedDisksAreKnown_ShouldCountTheFutureDiskFromTheFirstOne),
            ("Parse_WhenRestoreLogsProgress_ShouldReadItsDuration", Parse_WhenRestoreLogsProgress_ShouldReadItsDuration),
            ("Parse_WhenZfsLinesHaveNoEstimate_ShouldFallBackOnTheLastLine", Parse_WhenZfsLinesHaveNoEstimate_ShouldFallBackOnTheLastLine),
            ("ProgressText_WhenNothingReadableAndNotACopyTask_ShouldBeNull", ProgressText_WhenNothingReadableAndNotACopyTask_ShouldBeNull),
            ("""Parse_WhenTaskEndedOk_ShouldReachOneHundredPercent ("migration finished successfully")""", () => Parse_WhenTaskEndedOk_ShouldReachOneHundredPercent("migration finished successfully")),
            ("""Parse_WhenTaskEndedOk_ShouldReachOneHundredPercent ("TASK OK")""", () => Parse_WhenTaskEndedOk_ShouldReachOneHundredPercent("TASK OK")),
            ("Parse_WhenContainerBackupHasNoProgress_ShouldKeepTheStorageOnly", Parse_WhenContainerBackupHasNoProgress_ShouldKeepTheStorageOnly),
            ("Parse_WhenReadyMirrorsAreRepeated_ShouldChangeNothing", Parse_WhenReadyMirrorsAreRepeated_ShouldChangeNothing),
            ("Parse_WhenMemoryOnly_ShouldGiveTheMemoryTheRestAfterTheSmallPreCopyPart", Parse_WhenMemoryOnly_ShouldGiveTheMemoryTheRestAfterTheSmallPreCopyPart),
            ("Parse_WhenLastLineIsLong_ShouldCutItToSixtyCharacters", Parse_WhenLastLineIsLong_ShouldCutItToSixtyCharacters),
            ("Parse_WhenNoProgressLine_ShouldGiveNothing", Parse_WhenNoProgressLine_ShouldGiveNothing),
            ("Remaining_WhenTooEarly_ShouldBeUnknown (0.0, 60)", () => Remaining_WhenTooEarly_ShouldBeUnknown(0.0, 60)),
            ("Remaining_WhenTooEarly_ShouldBeUnknown (0.005, 60)", () => Remaining_WhenTooEarly_ShouldBeUnknown(0.005, 60)),
            ("Remaining_WhenDone_ShouldBeZero", Remaining_WhenDone_ShouldBeZero),
            ("""Duration_WhenProxmoxDurationGiven_ShouldReadIt ("40s", 40)""", () => Duration_WhenProxmoxDurationGiven_ShouldReadIt("40s", 40)),
            ("""Duration_WhenProxmoxDurationGiven_ShouldReadIt ("5m 30s", 330)""", () => Duration_WhenProxmoxDurationGiven_ShouldReadIt("5m 30s", 330)),
            ("""Duration_WhenProxmoxDurationGiven_ShouldReadIt ("1h 2m 3s", 3723)""", () => Duration_WhenProxmoxDurationGiven_ShouldReadIt("1h 2m 3s", 3723)),
            ("""Duration_WhenProxmoxDurationGiven_ShouldReadIt ("2m", 120)""", () => Duration_WhenProxmoxDurationGiven_ShouldReadIt("2m", 120)),
            ("""Duration_WhenUnreadable_ShouldBeNull ("")""", () => Duration_WhenUnreadable_ShouldBeNull("")),
            ("""Duration_WhenUnreadable_ShouldBeNull ("bientôt")""", () => Duration_WhenUnreadable_ShouldBeNull("bientôt")),
            ("""UsefulLine_WhenTechnicalOrEmpty_ShouldBeNull ("2026-10-27 00:10:07 conntrack state migration not supported or disabled, active")""", () => UsefulLine_WhenTechnicalOrEmpty_ShouldBeNull("2026-10-27 00:10:07 conntrack state migration not supported or disabled, active")),
            ("""UsefulLine_WhenTechnicalOrEmpty_ShouldBeNull ("2026-10-27 00:10:07 INFO: set migration_caps")""", () => UsefulLine_WhenTechnicalOrEmpty_ShouldBeNull("2026-10-27 00:10:07 INFO: set migration_caps")),
            ("UsefulLine_WhenTechnicalOrEmpty_ShouldBeNull (no content)", () => UsefulLine_WhenTechnicalOrEmpty_ShouldBeNull("no content")),
            ("UsefulLine_WhenTechnicalOrEmpty_ShouldBeNull (dd)", () => UsefulLine_WhenTechnicalOrEmpty_ShouldBeNull("disk-import: 40+43 records in")),
            ("UsefulLine_WhenTechnicalOrEmpty_ShouldBeNull (ssh command)", () => UsefulLine_WhenTechnicalOrEmpty_ShouldBeNull("2026-12-28 02:49:12 # /usr/bin/ssh -e none -o 'BatchMode=yes'")),
            ("""UsefulLine_WhenTechnicalOrEmpty_ShouldBeNull ("   ")""", () => UsefulLine_WhenTechnicalOrEmpty_ShouldBeNull("   ")),
            ("Read_WhenTheTaskEndedWithWarnings_ShouldGiveFullBar", Read_WhenTheTaskEndedWithWarnings_ShouldGiveFullBar),
            ("""Size_WhenProxmoxSizeGiven_ShouldGiveBytes ("0 B", 0)""", () => Size_WhenProxmoxSizeGiven_ShouldGiveBytes("0 B", 0)),
            ("""Size_WhenProxmoxSizeGiven_ShouldGiveBytes ("352.3 MiB", 352.3 * 1024 * 1024)""", () => Size_WhenProxmoxSizeGiven_ShouldGiveBytes("352.3 MiB", 352.3 * 1024 * 1024)),
            ("""Size_WhenProxmoxSizeGiven_ShouldGiveBytes ("16.0 GiB", 16.0 * 1024 * 1024 * 1024)""", () => Size_WhenProxmoxSizeGiven_ShouldGiveBytes("16.0 GiB", 16.0 * 1024 * 1024 * 1024)));

        void Parse_WhenCephImagesAreCopied_ShouldReadTheirPercentAndNeverShowTheRawLine()
        {
            List<string> lines =
            [
                "2026-12-31 10:00:00 starting migration of VM 100 to node 'pve2' (10.0.0.2)", "2026-12-31 10:00:00 found local disk 'rbd:vm-100-disk-0' (attached)",
                "2026-12-31 10:00:00 found local disk 'rbd:vm-100-disk-1' (attached)", "Exporting image: 50% complete...", "Importing image: 48% complete..."
            ];
            var first = TaskProgressParser.Parse(lines, TimeSpan.FromMinutes(1));
            var second = TaskProgressParser.Parse([.. lines, "Exporting image: 100% complete...done.", "Importing image: 100% complete...done.", "Exporting image: 2% complete..."], TimeSpan.FromMinutes(2));
            Assert.Multiple(() =>
            {
                Assert.That(first.Phase, Is.EqualTo(TaskProgressPhase.Disks));
                Assert.That(first.Fraction, Is.InRange(0.2, 0.25), "la moitié du premier de deux disques");
                Assert.That(second.Fraction, Is.InRange(0.45, 0.5), "le second disque ne fait pas reculer la barre");
                Assert.That(GuestSheetRules.ProgressText(first, "qmigrate"), Does.Contain("%").And.Not.Contain("image"));
            });
        }

        void Parse_WhenAMigrationCopiesLocalDisksThenRam_ShouldFollowEachPhase()
        {
            string[] disks =
            [
                "2026-10-07 18:10:00 starting migration of VM 150011 to node 'pve-lyon-02' (172.21.3.12)",
                "2026-10-07 18:10:04 starting storage migration",
                "drive mirror is starting for drive-scsi0",
                "drive-scsi0: transferred 0.0 B of 32.0 GiB (0.00%) in 0s",
                "drive-scsi0: transferred 1.0 GiB of 32.0 GiB (3.12%) in 5s"
            ];
            string[] ram =
            [
                "drive-scsi0: transferred 32.0 GiB of 32.0 GiB (100.00%) in 2m 40s, ready",
                "all 'mirror' jobs are ready",
                "2026-10-07 18:12:45 starting online/live migration on unix:/run/qemu-server/150011.migrate",
                "2026-10-07 18:12:47 migration active, transferred 8.2 GiB of 32.0 GiB VM-state, 345.4 MiB/s"
            ];

            var duringDisks = TaskProgressParser.Parse(disks, TimeSpan.FromSeconds(9));
            var duringRam = TaskProgressParser.Parse([.. disks, .. ram], TimeSpan.FromMinutes(3));

            Assert.Multiple(() =>
            {
                Assert.That(duringDisks.Phase, Is.EqualTo(TaskProgressPhase.Disks));
                Assert.That(duringDisks.Fraction, Is.EqualTo(0.95 / 32).Within(1e-9), "les disques pèsent 95 % de la barre");
                Assert.That(duringDisks.BytesPerSecond, Is.EqualTo(1024d * 1024 * 1024 / 5).Within(1), "1 Gio copié en 5 s");
                Assert.That(GuestSheetRules.ProgressText(duringDisks, "qmigrate"), Does.StartWith("copie des disques · 3 % · 204,8 Mo/s"));
                Assert.That(duringRam.Phase, Is.EqualTo(TaskProgressPhase.Memory));
                Assert.That(duringRam.Fraction, Is.EqualTo(0.95 + 0.05 * 8.2 / 32).Within(1e-9), "une seule barre : disques finis, puis la mémoire");
            });
        }

        void Parse_WhenLiveMigrationWithoutLocalDisk_ShouldNeverGoBackAndEndAtOne()
        {
            string[] journal =
            [
                "2026-10-26 10:00:00 starting migration of VM 216 to node 'pve-demo3' (10.0.0.13)",
                "2026-10-26 10:00:01 starting VM 216 on remote node 'pve-demo3'",
                "2026-10-26 10:00:03 start remote tunnel",
                "2026-10-26 10:00:04 ssh tunnel ver 1",
                "2026-10-26 10:00:04 starting online/live migration on unix:/run/qemu-server/216.migrate",
                "2026-10-26 10:00:04 set migration capabilities",
                "2026-10-26 10:00:05 migration active, transferred 116.0 MiB of 4.0 GiB VM-state, 116.7 MiB/s",
                "2026-10-26 10:00:10 migration active, transferred 1.0 GiB of 4.0 GiB VM-state, 200.0 MiB/s",
                "2026-10-26 10:00:20 migration active, transferred 3.9 GiB of 4.0 GiB VM-state, 200.0 MiB/s",
                "2026-10-26 10:00:21 migration active, transferred 3.5 GiB of 4.0 GiB VM-state, 100.0 MiB/s",
                "2026-10-26 10:00:22 migration finished successfully (duration 00:00:22)"
            ];

            var fractions = Enumerable.Range(1, journal.Length)
                .Select(count => TaskProgressParser.Parse(journal[..count], TimeSpan.FromSeconds(count)).Fraction)
                .ToList();

            // No step before the copy exceeds 5%; memory takes the rest.
            Assert.That(fractions.Take(6), Is.All.LessThanOrEqualTo(0.05));
            Assert.That(fractions, Is.All.Not.Null);
            Assert.That(fractions.Select(f => f!.Value), Is.Ordered);
            Assert.That(fractions[^1], Is.EqualTo(1));
        }

        void Parse_WhenZfsSendOfOneDisk_ShouldReadPercentRateAndRemaining()
        {
            var progress = TaskProgressParser.Parse(
            [
                "starting migration of VM 990119 to node 'pve-node-11' (10.0.0.11)",
                "full send of rpool/data/vm-990119-disk-0@__migration__ estimated size is 50G",
                "total estimated size is 50G",
                "TIME        SENT   SNAPSHOT rpool/data/vm-990119-disk-0@__migration__",
                "22:34:05   1.00G   rpool/data/vm-990119-disk-0@__migration__",
                "22:34:06   2.00G   rpool/data/vm-990119-disk-0@__migration__",
                "22:34:09   10G   rpool/data/vm-990119-disk-0@__migration__"
            ], TimeSpan.FromSeconds(30));

            Assert.That(progress.Fraction, Is.EqualTo(0.2).Within(1e-9));
            Assert.That(progress.Phase, Is.EqualTo(TaskProgressPhase.Disks));
            Assert.That(progress.Target, Is.EqualTo("pve-node-11"));
            // 10 GiB in 5 s (from 22:34:05 to 22:34:09 inclusive): 2 GiB/s, 40 GiB remain, i.e. 20 s.
            Assert.That(progress.BytesPerSecond, Is.EqualTo(2.0 * 1024 * 1024 * 1024).Within(1));
            Assert.That(progress.Remaining?.TotalSeconds, Is.EqualTo(20).Within(0.5));
            Assert.That(GuestSheetRules.ProgressText(progress, "qmigrate"), Does.StartWith("copie des disques · 20 % · "));
        }

        void Parse_WhenZfsSendOfTwoDisksWithTaskTimestamps_ShouldAddThemUp()
        {
            var progress = TaskProgressParser.Parse(
            [
                "2026-10-25 22:34:00 full send of rpool/data/vm-1-disk-0@__migration__ estimated size is 10G",
                "2026-10-25 22:34:00 total estimated size is 10G",
                "2026-10-25 22:34:01 22:34:01   10G   rpool/data/vm-1-disk-0@__migration__",
                "2026-10-25 22:34:02 full send of rpool/data/vm-1-disk-1@__migration__ estimated size is 30G",
                "2026-10-25 22:34:02 total estimated size is 30G",
                "2026-10-25 22:34:03 22:34:03   5.00G   rpool/data/vm-1-disk-1@__migration__"
            ], TimeSpan.FromSeconds(10));

            // 10 GiB + 5 GiB out of 10 + 30 GiB.
            Assert.That(progress.Fraction, Is.EqualTo(15.0 / 40).Within(1e-9));
            Assert.That(progress.Phase, Is.EqualTo(TaskProgressPhase.Disks));
            Assert.That(progress.BytesPerSecond, Is.GreaterThan(0));
        }

        void Parse_WhenMigrationHasNothingReadable_ShouldKeepTheCleanedLastLine()
        {
            var progress = TaskProgressParser.Parse(
            [
                "2026-10-25 22:34:05 starting migration of VM 990119 to node 'pve-node-11' (10.0.0.11)",
                "2026-10-25 22:34:07 INFO: starting VM 990119 on remote node 'pve-node-11'",
                "",
                "   "
            ], TimeSpan.FromSeconds(19));

            Assert.That(progress.Fraction, Is.EqualTo(0.01), "migration démarrée : un petit point fixe, pas de barre indéterminée à 30 %");
            Assert.That(progress.Phase, Is.EqualTo(TaskProgressPhase.None));
            Assert.That(progress.LastLine, Is.EqualTo("starting VM 990119 on remote node 'pve-node-11'"));
            Assert.That(GuestSheetRules.ProgressText(progress, "qmigrate"), Is.EqualTo("starting VM 990119 on remote node 'pve-node-11'"));
            Assert.That(GuestSheetRules.ProgressText(progress, "qmmove"), Is.EqualTo("starting VM 990119 on remote node 'pve-node-11'"));
        }

        void Parse_WhenAStoppedVmDiskIsMovedByQemuImg_ShouldReadThePercentWithoutDriveName()
        {
            var progress = TaskProgressParser.Parse(
            [
                "create full clone of drive scsi0 (local-lvm:vm-150011-disk-0)",
                "transferred 0.0 B of 32.0 GiB (0.00%)",
                "transferred 4.0 GiB of 32.0 GiB (12.50%)"
            ], TimeSpan.FromSeconds(10));

            Assert.Multiple(() =>
            {
                Assert.That(progress.Fraction, Is.EqualTo(0.125).Within(1e-9));
                Assert.That(progress.Remaining?.TotalSeconds, Is.EqualTo(70).Within(0.5), "au prorata du temps de la tâche, sans durée sur la ligne");
                Assert.That(GuestSheetRules.ProgressText(progress, "qmmove"), Is.EqualTo("13 % · environ 1 minute"), "12,5 % arrondi au-dessus ; pas de phase hors migration");
            });
        }

        void Parse_WhenLiveMigrationTransfersRam_ShouldDeriveFractionFromTransferredState()
        {
            var progress = TaskProgressParser.Parse(
            [
                "2026-10-06 12:00:00 starting migration of VM 100 to node 'pve-paris-03' (172.21.3.13)",
                "2026-10-06 12:00:02 migration active, transferred 352.3 MiB of 16.0 GiB VM-state, 351.2 MiB/s",
                "2026-10-06 12:00:20 migration active, transferred 4.0 GiB of 16.0 GiB VM-state, 357.8 MiB/s"
            ], TimeSpan.FromSeconds(20));

            Assert.That(progress.Fraction, Is.EqualTo(0.05 + 0.95 * 0.25).Within(1e-9), "5 % d'étapes avant la copie, la mémoire a le reste");
            Assert.That(progress.Target, Is.EqualTo("pve-paris-03"));
            Assert.That(progress.Phase, Is.EqualTo(TaskProgressPhase.Memory));
            Assert.That(progress.BytesPerSecond, Is.EqualTo(357.8 * 1024 * 1024).Within(1));
            Assert.That(progress.Remaining?.TotalSeconds, Is.EqualTo(12 * 1024 / 357.8).Within(0.1), "12 Gio restants au débit écrit par Proxmox");
        }

        void Parse_WhenMoreRamIsTransferredThanTheVmState_ShouldLeaveTheRemainingTimeUnknown()
        {
            var progress = TaskProgressParser.Parse(
            [
                "2026-10-06 12:00:20 migration active, transferred 15.9 GiB of 16.0 GiB VM-state, 357.8 MiB/s",
                "2026-10-06 12:00:40 migration active, transferred 17.2 GiB of 16.0 GiB VM-state, 120.0 MiB/s"
            ], TimeSpan.FromSeconds(40));

            Assert.Multiple(() =>
            {
                Assert.That(progress.Fraction, Is.EqualTo(0.99).Within(1e-9), "jamais 100 % tant que la migration tourne");
                Assert.That(progress.Remaining, Is.Null, "pages modifiées renvoyées : pas de « 0 s restant » figé");
                Assert.That(progress.BytesPerSecond, Is.EqualTo(120.0 * 1024 * 1024).Within(1));
            });
        }

        void Parse_WhenTheRamLineOfTheRecipeIsRead_ShouldGive29PercentAt345MiBPerSecond()
        {
            var progress = TaskProgressParser.Parse(
            [
                "2026-10-07 18:12:00 starting migration of VM 150011 to node 'pve-lyon-02' (172.21.3.12)",
                "2026-10-07 18:12:26 migration active, transferred 8.2 GiB of 32.0 GiB VM-state, 345.4 MiB/s"
            ], TimeSpan.FromSeconds(26));

            Assert.Multiple(() =>
            {
                Assert.That(GuestSheetRules.WholePercent(progress.Fraction!.Value), Is.EqualTo("29 %"));
                Assert.That(GuestSheetRules.RateLabel(progress.BytesPerSecond), Is.EqualTo("345,4 Mo/s"));
                Assert.That(GuestSheetRules.ProgressText(progress, "qmigrate"), Does.StartWith("copie de la mémoire · 29 % · 345,4 Mo/s · environ"));
            });
        }

        void Parse_WhenVzdumpLogsProgress_ShouldReadPercentRemainingAndStorage()
        {
            var progress = TaskProgressParser.Parse(
            [
                "INFO: starting new backup job: vzdump 150011 --storage pbs-paris --mode snapshot --node pve-paris-01",
                "INFO: Starting Backup of VM 150011 (qemu)",
                "INFO:   0% (316.0 MiB of 24.0 GiB) in 3s, read: 105.3 MiB/s, write: 0 B/s",
                "INFO:  42% (10.1 GiB of 24.0 GiB) in 2m 6s, read: 165.0 MiB/s, write: 98.0 MiB/s"
            ], TimeSpan.FromMinutes(10));

            Assert.That(progress.Fraction, Is.EqualTo(0.42).Within(1e-9));
            Assert.That(progress.Target, Is.EqualTo("pbs-paris"));
            // 126 s for 42%: 58% remain, i.e. 174 s (the time of the line wins over that of the task).
            Assert.That(progress.Remaining?.TotalSeconds, Is.EqualTo(174).Within(0.5));
        }

        void Parse_WhenSeveralDisksAreMirrored_ShouldAddThemUp()
        {
            var progress = TaskProgressParser.Parse(
            [
                "drive-scsi0: transferred 8.0 GiB of 32.0 GiB (25.00%) in 10s",
                "drive-scsi1: transferred 8.0 GiB of 8.0 GiB (100.00%) in 10s, ready",
                "drive-scsi0: transferred 16.0 GiB of 32.0 GiB (50.00%) in 20s"
            ], TimeSpan.FromSeconds(20));

            Assert.Multiple(() =>
            {
                Assert.That(progress.Fraction, Is.EqualTo(24d / 40).Within(1e-9), "16 + 8 Gio sur 32 + 8");
                Assert.That(progress.Remaining?.TotalSeconds, Is.EqualTo(16 / (16d / 20)).Within(0.1), "le disque fini ne compte pas dans le débit");
            });
        }

        void Parse_WhenDiskMirrorReportsPercent_ShouldUseItsPercentAndDuration()
        {
            var progress = TaskProgressParser.Parse(
            [
                "create full clone of drive scsi1 (ceph-vm:vm-150011-disk-1)",
                "drive mirror is starting for drive-scsi1",
                "drive-scsi1: transferred 2.0 GiB of 32.0 GiB (6.25%) in 2s",
                "drive-scsi1: transferred 8.0 GiB of 32.0 GiB (25.00%) in 1m 0s"
            ], TimeSpan.FromMinutes(5));

            Assert.That(progress.Fraction, Is.EqualTo(0.25).Within(1e-9));
            Assert.That(progress.Remaining?.TotalSeconds, Is.EqualTo(180).Within(0.5));
            Assert.That(progress.Target, Is.Null);
        }

        void Parse_WhenZfsClockPassesMidnight_ShouldKeepAPositiveRate()
        {
            var progress = TaskProgressParser.Parse(
            [
                "full send of rpool/data/vm-1-disk-0@__migration__ estimated size is 10G",
                "23:59:59   1.00G   rpool/data/vm-1-disk-0@__migration__",
                "00:00:01   3.00G   rpool/data/vm-1-disk-0@__migration__"
            ], TimeSpan.FromSeconds(5));

            Assert.That(progress.BytesPerSecond, Is.EqualTo(1.0 * 1024 * 1024 * 1024).Within(1), "3 Gio en 3 s");
        }

        void Parse_WhenTheLastLineIsATechnicalProxmoxLine_ShouldKeepTheUsefulOneBefore()
        {
            // The progress showed "conntrack state migration not supported or disabled, active" in raw English.
            var progress = TaskProgressParser.Parse(
            [
                "2026-10-27 00:10:05 starting migration of VM 140102 to node 'pve-demo3'",
                "2026-10-27 00:10:07 conntrack state migration not supported or disabled, active connections might get dropped"
            ], TimeSpan.FromSeconds(5));

            Assert.That(progress.LastLine, Is.EqualTo("starting migration of VM 140102 to node 'pve-demo3'"));
        }

        void Parse_WhenSecondDiskStarts_ShouldNotGoBackAndCountBothDisks()
        {
            var first = TaskProgressParser.Parse(_TwoDisksLog[..6], TimeSpan.FromMinutes(3));
            var second = TaskProgressParser.Parse(_TwoDisksLog, TimeSpan.FromMinutes(4));

            // The 1st disk (50 G) is finished, the 2nd (100 G) starts: one third of 95% (disks) at most, and never less than before.
            Assert.That(first.Fraction, Is.EqualTo(0.95).Within(1e-9));
            Assert.That(second.Fraction, Is.LessThan(0.95));
            Assert.That(second.Fraction, Is.EqualTo(0.95 * (50.0 + 525.0 / 1024) / 150).Within(1e-6));
        }

        void Parse_WhenDisksAreAnnounced_ShouldNotReachTheEndOfTheDisksWithTheFirstOne()
        {
            string[] announced = ["found local disk 'local-lvm:vm-100-disk-0' (attached)", "found local disk 'local-lvm:vm-100-disk-1' (attached)"];
            var first = TaskProgressParser.Parse([.. announced, .. _TwoDisksLog[..6]], TimeSpan.FromMinutes(3));
            var second = TaskProgressParser.Parse([.. announced, .. _TwoDisksLog], TimeSpan.FromMinutes(4));

            // The 2nd disk is estimated at the size of the 1st until it starts (half), then its real size counts.
            Assert.That(first.Fraction, Is.EqualTo(0.95 / 2).Within(1e-9));
            Assert.That(second.Fraction, Is.EqualTo(0.95 * (50.0 + 525.0 / 1024) / 150).Within(1e-6));
        }

        void Parse_WhenMemoryFollowsTheDisks_ShouldKeepClimbingFromTheDisksShare()
        {
            string[] memory = ["migration active, transferred 8.0 GiB of 16.0 GiB VM-state, 120.0 MiB/s", "mirror-scsi0: transferred 50.0 GiB of 50.0 GiB (100.00%) in 2m 5s, ready"];
            var lines = new[] { "starting migration of VM 100 to node 'pve2'", "mirror-scsi0: transferred 50.0 GiB of 50.0 GiB (100.00%) in 2m 5s, ready",
                "mirror-scsi3: transferred 100.0 GiB of 100.0 GiB (100.00%) in 4m, ready" }.Concat(memory).ToList();

            var progress = TaskProgressParser.Parse(lines, TimeSpan.FromMinutes(10));

            Assert.That(progress.Fraction, Is.EqualTo(0.95 + 0.05 * 0.5).Within(1e-9));
            Assert.That(progress.Phase, Is.EqualTo(TaskProgressPhase.Memory));
        }

        void ProgressText_WhenMigrationHasNoLogLine_ShouldBeNullButTheTaskStillCountsAsACopy()
        {
            var progress = TaskProgressParser.Parse([], TimeSpan.FromSeconds(1));

            Assert.That(GuestSheetRules.ProgressText(progress, "qmigrate"), Is.Null);
            Assert.That(GuestSheetRules.IsCopyTask("qmigrate"), Is.True);
            Assert.That(GuestSheetRules.IsCopyTask("vzdump"), Is.False);
        }

        void Read_WhenLogIsOkOrRunningOrFailed_ShouldGiveFullBarOnlyForOk()
        {
            var lines = _TwoDisksLog;
            Assert.That(TaskProgressParser.Read(new TaskLogDto { Lines = lines, State = TaskState.Ok }, TimeSpan.FromMinutes(5))!.Fraction, Is.EqualTo(1));
            Assert.That(TaskProgressParser.Read(new TaskLogDto { Lines = lines, State = TaskState.Running }, TimeSpan.FromMinutes(5))!.Fraction, Is.LessThan(0.95));
            Assert.That(TaskProgressParser.Read(new TaskLogDto { Lines = lines, State = TaskState.Error }, TimeSpan.FromMinutes(5)), Is.Null);
            Assert.That(TaskProgressParser.Read(new TaskLogDto { Lines = lines, State = TaskState.Warning, ExitStatus = TaskExitRules.InterruptedBySignal }, TimeSpan.FromMinutes(5)),
                Is.Null, "interrompue : pas une barre à 100 %");
        }

        void Parse_WhenPlannedDisksAreKnown_ShouldCountTheFutureDiskFromTheFirstOne()
        {
            const double gib = 1024.0 * 1024 * 1024;
            var progress = TaskProgressParser.Parse(_TwoDisksLog[..6], TimeSpan.FromMinutes(3), plannedDiskBytes: [50 * gib, 100 * gib]);

            // 50 G done out of 150 G: one third of the disks' share (95%).
            Assert.That(progress.Fraction, Is.EqualTo(0.95 / 3).Within(1e-9));
        }

        void Parse_WhenRestoreLogsProgress_ShouldReadItsDuration()
        {
            var progress = TaskProgressParser.Parse(["progress 10% (read 3435986944 bytes, duration 10 sec)"], TimeSpan.FromMinutes(3));

            Assert.That(progress.Fraction, Is.EqualTo(0.1).Within(1e-9));
            Assert.That(progress.Remaining?.TotalSeconds, Is.EqualTo(90).Within(0.5));
        }

        void Parse_WhenZfsLinesHaveNoEstimate_ShouldFallBackOnTheLastLine()
        {
            var progress = TaskProgressParser.Parse(["22:34:05   1.00G   rpool/data/vm-1-disk-0@__migration__"], TimeSpan.FromSeconds(5));

            Assert.That(progress.Fraction, Is.Null);
            Assert.That(progress.LastLine, Is.EqualTo("22:34:05   1.00G   rpool/data/vm-1-disk-0@__migration__"));
        }

        void ProgressText_WhenNothingReadableAndNotACopyTask_ShouldBeNull()
        {
            var progress = TaskProgressParser.Parse(["INFO: creating vzdump archive"], TimeSpan.FromSeconds(1));

            Assert.That(GuestSheetRules.ProgressText(progress, "vzdump"), Is.Null);
            Assert.That(GuestSheetRules.ProgressText(progress, "qmigrate"), Is.EqualTo("creating vzdump archive"));
        }

        void Parse_WhenTaskEndedOk_ShouldReachOneHundredPercent(string last)
        {
            var progress = TaskProgressParser.Parse([.. _TwoDisksLog, "migration active, transferred 15.0 GiB of 16.0 GiB VM-state, 120.0 MiB/s", last], TimeSpan.FromMinutes(12));

            Assert.That(progress.Fraction, Is.EqualTo(1));
            Assert.That(progress.Remaining, Is.EqualTo(TimeSpan.Zero));
        }

        void Parse_WhenContainerBackupHasNoProgress_ShouldKeepTheStorageOnly()
        {
            var progress = TaskProgressParser.Parse(["INFO: starting new backup job: vzdump 120 --storage local --mode snapshot", "INFO: creating vzdump archive"],
                TimeSpan.FromMinutes(1));

            Assert.That(progress, Is.EqualTo(new TaskProgress(null, null, "local", LastLine: "creating vzdump archive")));
        }

        void Parse_WhenReadyMirrorsAreRepeated_ShouldChangeNothing()
        {
            var once = TaskProgressParser.Parse(_TwoDisksLog, TimeSpan.FromMinutes(4));
            var repeated = TaskProgressParser.Parse([.. _TwoDisksLog, .. _TwoDisksLog[3..5], .. _TwoDisksLog[7..]], TimeSpan.FromMinutes(4));

            Assert.That(repeated.Fraction, Is.EqualTo(once.Fraction));
        }

        void Parse_WhenMemoryOnly_ShouldGiveTheMemoryTheRestAfterTheSmallPreCopyPart()
        {
            var progress = TaskProgressParser.Parse(["starting migration of VM 100 to node 'pve2'", "migration active, transferred 4.0 GiB of 16.0 GiB VM-state, 120.0 MiB/s"],
                TimeSpan.FromMinutes(1));

            Assert.That(progress.Fraction, Is.EqualTo(0.05 + 0.95 * 0.25).Within(1e-9));
        }

        void Parse_WhenLastLineIsLong_ShouldCutItToSixtyCharacters()
        {
            var progress = TaskProgressParser.Parse([new string('a', 100)], TimeSpan.FromSeconds(1));

            Assert.That(progress.LastLine, Has.Length.EqualTo(60));
        }

        void Parse_WhenNoProgressLine_ShouldGiveNothing() =>
            Assert.That(TaskProgressParser.Parse(["snapshot 'avant-maj'", "saving VM state"], TimeSpan.FromSeconds(30)),
                Is.EqualTo(new TaskProgress(null, null, null, LastLine: "saving VM state")));

        void Remaining_WhenTooEarly_ShouldBeUnknown(double fraction, int seconds) =>
            Assert.That(TaskProgressParser.Remaining(fraction, TimeSpan.FromSeconds(seconds)), Is.Null);

        void Remaining_WhenDone_ShouldBeZero() =>
            Assert.That(TaskProgressParser.Remaining(1, TimeSpan.FromSeconds(60)), Is.EqualTo(TimeSpan.Zero));

        void Duration_WhenProxmoxDurationGiven_ShouldReadIt(string text, int seconds) =>
            Assert.That(TaskProgressParser.Duration(text), Is.EqualTo(TimeSpan.FromSeconds(seconds)));

        void Duration_WhenUnreadable_ShouldBeNull(string text) =>
            Assert.That(TaskProgressParser.Duration(text), Is.Null);

        void UsefulLine_WhenTechnicalOrEmpty_ShouldBeNull(string line) =>
            Assert.That(TaskProgressParser.UsefulLine(line), Is.Null);

        void Read_WhenTheTaskEndedWithWarnings_ShouldGiveFullBar() =>
            Assert.That(TaskProgressParser.Read(new TaskLogDto { Lines = _TwoDisksLog, State = TaskState.Warning }, TimeSpan.FromMinutes(5))?.Fraction, Is.EqualTo(1));

        void Size_WhenProxmoxSizeGiven_ShouldGiveBytes(string text, double bytes) =>
            Assert.That(TaskProgressParser.Size(text), Is.EqualTo(bytes).Within(1));
    }

    private static readonly string[] _TwoDisksLog =
    [
        "2026-10-26 20:00:00 starting migration of VM 100 to node 'pve2' (10.0.0.2)",
        "2026-10-26 20:00:01 scsi0: start migration to nbd:10.0.0.2:60000:exportname=drive-scsi0",
        "drive mirror is starting for drive-scsi0",
        "mirror-scsi0: transferred 8.4 GiB of 50.0 GiB (16.88%) in 21s",
        "mirror-scsi0: transferred 50.0 GiB of 50.0 GiB (100.00%) in 2m 5s, ready",
        "all 'mirror' jobs are ready",
        "2026-10-26 20:03:54 scsi3: start migration to nbd:10.0.0.2:60000:exportname=drive-scsi3",
        "mirror-scsi0: transferred 50.0 GiB of 50.0 GiB (100.00%) in 2m 5s, ready",
        "mirror-scsi3: transferred 525.0 MiB of 100.0 GiB (0.51%) in 1s"
    ];
}
