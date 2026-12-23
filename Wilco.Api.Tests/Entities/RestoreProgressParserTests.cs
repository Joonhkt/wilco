using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Restore progress read from the log: PBS backup (disk after disk) and vzdump VMA (overall share).</summary>
[TestFixture]
public sealed class RestoreProgressParserTests
{
    private const double Gib = 1024d * 1024 * 1024;

    /// <summary>Start of a PBS restore of two disks (32 GiB and 8 GiB), in the Proxmox VE 8 format: volumes created, then one disk at a time.</summary>
    private static readonly string[] _PbsStart =
    [
        "new volume ID is 'local-lvm:vm-201-disk-0'",
        "new volume ID is 'local-lvm:vm-201-disk-1'",
        "restore proxmox backup image: /usr/bin/pbs-restore --repository root@pam@pbs.lab:store1 vm/150011/2026-10-24T08:00:03Z drive-scsi0.img.fidx /dev/pve/vm-201-disk-0 --verbose --format raw --skip-zero",
        "connecting to repository 'root@pam@pbs.lab:store1'",
        "open block backend for target '/dev/pve/vm-201-disk-0'",
        "starting to restore snapshot 'vm/150011/2026-10-24T08:00:03Z'",
        "download and verify backup index"
    ];

    private static readonly string[] _PbsFirstHalf =
    [
        .. _PbsStart,
        "progress 1% (read 343932928 bytes, zeroes = 2% (8388608 bytes), duration 3 sec)",
        "progress 25% (read 8589934592 bytes, zeroes = 5% (440401920 bytes), duration 30 sec)"
    ];

    private static readonly string[] _PbsFirstDone =
    [
        .. _PbsFirstHalf,
        "progress 100% (read 34359738368 bytes, zeroes = 7% (2415919104 bytes), duration 120 sec)",
        "restore image complete (bytes=34359738368, duration=120.45s, speed=272.04MB/s)",
        "restore proxmox backup image: /usr/bin/pbs-restore --repository root@pam@pbs.lab:store1 vm/150011/2026-10-24T08:00:03Z drive-scsi1.img.fidx /dev/pve/vm-201-disk-1 --verbose --format raw --skip-zero",
        "progress 50% (read 4294967296 bytes, zeroes = 0% (0 bytes), duration 10 sec)"
    ];

    /// <summary>Restore of a two-disk vzdump (VMA) archive: "DEV:" at the start, a single share for the whole.</summary>
    private static readonly string[] _Vma =
    [
        "restore vma archive: zstd -q -d -c /mnt/pve/nas/dump/vzdump-qemu-150011-2026_10_24-08_00_03.vma.zst | vma extract -v -r /var/tmp/vzdumptmp4242.fifo - /var/tmp/vzdumptmp4242",
        "CFG: size: 612 name: qemu-server.conf",
        "DEV: dev_id=1 size: 34359738368 devname: drive-scsi0",
        "DEV: dev_id=2 size: 8589934592 devname: drive-scsi1",
        "CTIME: Sat Oct 24 08:00:04 2026",
        "  Logical volume \"vm-201-disk-0\" created.",
        "new volume ID is 'local-lvm:vm-201-disk-0'",
        "  Logical volume \"vm-201-disk-1\" created.",
        "new volume ID is 'local-lvm:vm-201-disk-1'",
        "map 'drive-scsi0' to '/dev/pve/vm-201-disk-0' (write zeros = 0)",
        "map 'drive-scsi1' to '/dev/pve/vm-201-disk-1' (write zeros = 0)",
        "progress 1% (read 429496320 bytes, duration 2 sec)",
        "progress 40% (read 17179869184 bytes, duration 80 sec)"
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenTheFirstPbsDiskIsDone_ShouldWeighTheSecondBySizeAndCountRemainingSteps", Parse_WhenTheFirstPbsDiskIsDone_ShouldWeighTheSecondBySizeAndCountRemainingSteps),
            ("Parse_WhenAPbsDiskIsRunning_ShouldGiveItsPercentRateAndWeightedGlobal", Parse_WhenAPbsDiskIsRunning_ShouldGiveItsPercentRateAndWeightedGlobal),
            ("Parse_WhenAVmaRestoreProgresses_ShouldGiveOneGlobalShareForEveryDisk", Parse_WhenAVmaRestoreProgresses_ShouldGiveOneGlobalShareForEveryDisk),
            ("Parse_WhenAPbsRestoreStarts_ShouldKnowEveryDiskBeforeTheFirstProgressLine", Parse_WhenAPbsRestoreStarts_ShouldKnowEveryDiskBeforeTheFirstProgressLine),
            ("Parse_WhenTaskProgressReadsARestore_ShouldCarryTheRestoreAndItsGlobalShare", Parse_WhenTaskProgressReadsARestore_ShouldCarryTheRestoreAndItsGlobalShare),
            ("Parse_WhenAVmaRestoreEnds_ShouldShowEveryDiskDone", Parse_WhenAVmaRestoreEnds_ShouldShowEveryDiskDone),
            ("Parse_WhenOnlyTheProgressLineIsKnown_ShouldGiveTheGlobalWithoutDisks", Parse_WhenOnlyTheProgressLineIsKnown_ShouldGiveTheGlobalWithoutDisks),
            ("Parse_WhenAVmaRestoreHasNotReadYet_ShouldListTheDisksWaiting", Parse_WhenAVmaRestoreHasNotReadYet_ShouldListTheDisksWaiting),
            ("RestoreDiskLabel_WhenTheDiskIsNotNamedYet_ShouldUseItsRank", RestoreDiskLabel_WhenTheDiskIsNotNamedYet_ShouldUseItsRank),
            ("RestoreDiskText_WhenTheDiskStarted_ShouldAddItsSizeButNotBefore", RestoreDiskText_WhenTheDiskStarted_ShouldAddItsSizeButNotBefore),
            ("ProgressText_WhenAMigrationHasNoRestore_ShouldKeepItsText", ProgressText_WhenAMigrationHasNoRestore_ShouldKeepItsText),
            ("Parse_WhenTheLogIsNotARestore_ShouldGiveNothing", Parse_WhenTheLogIsNotARestore_ShouldGiveNothing));

        void Parse_WhenTheFirstPbsDiskIsDone_ShouldWeighTheSecondBySizeAndCountRemainingSteps()
        {
            var restore = RestoreProgressParser.Parse(_PbsFirstDone, TimeSpan.FromSeconds(140));

            Assert.Multiple(() =>
            {
                Assert.That(restore!.Disks.Select(d => d.State), Is.EqualTo(new[] { RestoreDiskState.Done, RestoreDiskState.Running }));
                Assert.That(restore.Disks[0].TotalBytes, Is.EqualTo(32 * Gib), "taille exacte de « restore image complete »");
                Assert.That(restore.Disks[1].TotalBytes, Is.EqualTo(8 * Gib).Within(1));
                Assert.That(restore.DisksDone, Is.EqualTo(1));
                Assert.That(restore.DisksLeft, Is.EqualTo(1));
                Assert.That(restore.Fraction, Is.EqualTo((32 + 4) / 40d).Within(1e-9), "pondéré par la taille : 36 Gio sur 40 Gio");
                Assert.That(restore.BytesPerSecond, Is.EqualTo((36 * Gib) / (120.45 + 10)).Within(1), "lu sur le temps de lecture des deux disques");
            });
        }

        void Parse_WhenAPbsDiskIsRunning_ShouldGiveItsPercentRateAndWeightedGlobal()
        {
            var restore = RestoreProgressParser.Parse(_PbsFirstHalf, TimeSpan.FromSeconds(35));

            Assert.Multiple(() =>
            {
                Assert.That(restore!.Disks[0].Fraction, Is.EqualTo(0.25).Within(1e-9));
                Assert.That(restore.Disks[0].TotalBytes, Is.EqualTo(32 * Gib).Within(1), "taille déduite de « read » et du pourcentage");
                Assert.That(restore.Disks[1].TotalBytes, Is.EqualTo(32 * Gib).Within(1), "disque pas commencé : taille estimée par la moyenne");
                Assert.That(restore.Fraction, Is.EqualTo(0.125).Within(1e-9), "8 Gio sur 64 Gio");
                Assert.That(restore.BytesPerSecond, Is.EqualTo(8 * Gib / 30).Within(1));
                Assert.That(restore.Remaining!.Value.TotalSeconds, Is.EqualTo(56 * Gib / (8 * Gib / 30)).Within(0.5));
            });
        }

        void Parse_WhenAVmaRestoreProgresses_ShouldGiveOneGlobalShareForEveryDisk()
        {
            var restore = RestoreProgressParser.Parse(_Vma, TimeSpan.FromSeconds(90));

            Assert.Multiple(() =>
            {
                Assert.That(restore!.Fraction, Is.EqualTo(0.4).Within(1e-9));
                Assert.That(restore.Disks.Select(d => (d.Name, d.TotalBytes)), Is.EqualTo(new[] { ("scsi0", (double?)(32 * Gib)), ("scsi1", 8 * Gib) }));
                Assert.That(restore.Disks.Select(d => d.Fraction), Is.EqualTo(new[] { 0.4, 0.4 }));
                Assert.That(restore.BytesPerSecond, Is.EqualTo(17179869184d / 80).Within(1));
                Assert.That(restore.Remaining!.Value.TotalSeconds, Is.EqualTo(120).Within(0.5), "80 s pour 40 % : 120 s pour les 60 % restants");
                Assert.That(restore.DisksLeft, Is.EqualTo(2));
            });
        }

        void Parse_WhenAPbsRestoreStarts_ShouldKnowEveryDiskBeforeTheFirstProgressLine()
        {
            var restore = RestoreProgressParser.Parse(_PbsStart, TimeSpan.FromSeconds(5));

            Assert.Multiple(() =>
            {
                Assert.That(restore!.Disks.Select(d => d.Name), Is.EqualTo(new[] { "scsi0", "" }), "le 2e disque n'est pas encore nommé");
                Assert.That(restore.Disks.Select(d => d.State), Is.EqualTo(new[] { RestoreDiskState.Running, RestoreDiskState.Waiting }));
                Assert.That(restore.DisksLeft, Is.EqualTo(2));
                Assert.That(restore.Fraction, Is.Zero);
                Assert.That(restore.Remaining, Is.Null, "rien lu : pas d'estimation");
            });
        }

        void Parse_WhenTaskProgressReadsARestore_ShouldCarryTheRestoreAndItsGlobalShare()
        {
            var progress = TaskProgressParser.Parse(_PbsFirstDone, TimeSpan.FromSeconds(140));

            Assert.Multiple(() =>
            {
                Assert.That(progress.Restore, Is.Not.Null);
                Assert.That(progress.Fraction, Is.EqualTo(0.9).Within(1e-9), "la part globale, pas les 50 % du disque en cours");
                Assert.That(progress.BytesPerSecond, Is.EqualTo(progress.Restore!.BytesPerSecond));
                Assert.That(GuestSheetRules.ProgressText(progress, "qmrestore"), Does.StartWith("90 % · ").And.Contain("Mo/s").And.Contain("1 disque restant"));
            });
        }

        void Parse_WhenAVmaRestoreEnds_ShouldShowEveryDiskDone()
        {
            var restore = RestoreProgressParser.Parse([.. _Vma, "progress 100% (read 42949672960 bytes, duration 200 sec)", "total bytes read 42949672960, sparse bytes 5 (0%)"],
                TimeSpan.FromSeconds(210));

            Assert.Multiple(() =>
            {
                Assert.That(restore!.Fraction, Is.EqualTo(1));
                Assert.That(restore.DisksLeft, Is.Zero);
                Assert.That(restore.Remaining, Is.EqualTo(TimeSpan.Zero));
            });
        }

        void Parse_WhenOnlyTheProgressLineIsKnown_ShouldGiveTheGlobalWithoutDisks()
        {
            var restore = RestoreProgressParser.Parse(["progress 10% (read 3435986944 bytes, duration 10 sec)"], TimeSpan.FromMinutes(3));

            Assert.Multiple(() =>
            {
                Assert.That(restore!.Disks, Is.Empty);
                Assert.That(restore.Fraction, Is.EqualTo(0.1).Within(1e-9));
                Assert.That(restore.BytesPerSecond, Is.EqualTo(343598694.4).Within(1));
            });
        }

        void Parse_WhenAVmaRestoreHasNotReadYet_ShouldListTheDisksWaiting()
        {
            var restore = RestoreProgressParser.Parse(_Vma[..11], TimeSpan.FromSeconds(4));

            Assert.Multiple(() =>
            {
                Assert.That(restore!.Disks.Select(d => d.State), Is.All.EqualTo(RestoreDiskState.Waiting));
                Assert.That(restore.Fraction, Is.Zero);
            });
        }

        void RestoreDiskLabel_WhenTheDiskIsNotNamedYet_ShouldUseItsRank()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuestSheetRules.RestoreDiskLabel(new RestoreDisk("scsi0", null, 0, RestoreDiskState.Running), 1), Is.EqualTo("scsi0"));
                Assert.That(GuestSheetRules.RestoreDiskLabel(new RestoreDisk("", null, 0, RestoreDiskState.Waiting), 2), Is.EqualTo("disque 2"));
            });
        }

        void RestoreDiskText_WhenTheDiskStarted_ShouldAddItsSizeButNotBefore()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuestSheetRules.RestoreDiskText(new RestoreDisk("scsi0", 32 * Gib, 0.5, RestoreDiskState.Running), 1), Is.EqualTo("scsi0 · 32,0 Go"));
                Assert.That(GuestSheetRules.RestoreDiskText(new RestoreDisk("", 32 * Gib, 0, RestoreDiskState.Waiting), 2), Is.EqualTo("disque 2"), "taille seulement estimée : non montrée");
            });
        }

        void ProgressText_WhenAMigrationHasNoRestore_ShouldKeepItsText()
        {
            var progress = TaskProgressParser.Parse(["2026-10-07 18:12:26 migration active, transferred 8.2 GiB of 32.0 GiB VM-state, 345.4 MiB/s"], TimeSpan.FromSeconds(26));

            Assert.That(progress.Restore, Is.Null);
        }

        void Parse_WhenTheLogIsNotARestore_ShouldGiveNothing() =>
            Assert.That(RestoreProgressParser.Parse(["INFO:  42% (10.1 GiB of 24.0 GiB) in 2m 6s, read: 165.0 MiB/s, write: 98.0 MiB/s"], TimeSpan.FromMinutes(3)), Is.Null);
    }
}
