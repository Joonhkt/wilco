using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Maintenance and storage areas: defects fixed, each kept by a test.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class MaintenanceAndStorageCountsTests
{
    private static MaintenanceCheckDto Check(string code, MaintenanceCheckStatus status, string message) =>
        new() { Code = code, Label = code, Status = status, Message = message };

    private static MaintenancePreviewDto Preview(string node, string? blocked, params MaintenanceCheckDto[] checks) =>
        new() { Datacenter = new DatacenterRef("dc", "Labo", DatacenterProtection.Test), Node = node, Blocked = blocked, Checks = checks };

    // Maintenance: plan "Impossible at step 1", Run greyed out, but the test said "It passes, 2 questions at launch".
    [Test]
    public void Server_WhenStuckGuestsAndThePlanStepIsImpossible_ShouldBlockLikeThePlan()
    {
        var stuck = Check(MaintenancePlanner.NonMigratableCode, MaintenanceCheckStatus.Blocking, "1 VM en marche ne peut pas quitter pve-demo2");
        var step = new ClusterPlanStepDto { Number = 1, Node = "pve-demo2", Verdict = ClusterPlanVerdict.Impossible, Reason = "vm-windows sans place" };
        var line = ClusterSimulationRules.Server(ClusterMaintenanceAction.Reboot, new ClusterUpdateNodeDto { Node = "pve-demo2", Online = true, Packages = 2 },
            Preview("pve-demo2", stuck.Message, stuck), step);
        var result = ClusterSimulationRules.Assemble([ClusterSimulationRules.Datacenter(armed: true, null, []), line]);
        Assert.Multiple(() =>
        {
            Assert.That(line.Status, Is.EqualTo(MaintenanceCheckStatus.Blocking));
            Assert.That(line.Asks, Is.False);
            Assert.That(line.Reason, Is.EqualTo("vm-windows sans place"));
            Assert.That(result.Passes, Is.False);
            Assert.That(result.Summary, Is.Not.EqualTo(Messages.ClusterSimulation_PassAsks_One));
        });
    }

    private static readonly TimeSpan _Offset = TimeSpan.FromHours(1);

    private static DateTimeOffset At(int day, int hour, int minute = 0) => new(2026, 11, day, hour, minute, 0, _Offset);

    // Storage: the history of a new backup counted the manual backup from before and two runs of an old backup.
    [Test]
    public void Runs_WhenTasksStartedBeforeTheJobWasCreated_ShouldNotBeItsRuns()
    {
        var job = new BackupJobDto
        {
            Id = "backup-1a2b3c4d-5e6f", Schedule = "21:00", Enabled = false, Storage = "nas", Selection = BackupSelection.VmIds, VmIds = [109],
            Comment = "t4-stockage-job"
        };
        const string command = "INFO: starting new backup job: vzdump 109 --storage nas --mode snapshot --compress zstd";
        var night = new VzdumpTask("pve-demo2", "UPID:pve-demo2:1:1:1:vzdump:109:root@pam:", At(13, 2, 10), At(13, 2, 28), "OK", command);
        var manual = new VzdumpTask("pve-demo2", "UPID:pve-demo2:2:2:2:vzdump:109:wilco@pve!app:", At(13, 7, 40), At(13, 7, 42), "OK", command);
        var runNow = new VzdumpTask("pve-demo2", "UPID:pve-demo2:3:3:3:vzdump:109:wilco@pve!app:", At(13, 7, 52), At(13, 7, 53), "OK", command);
        var created = BackupPlannerRules.Created([job], [("t4-stockage-job", At(13, 7, 45), "Créé : vmid=109; storage=nas"), ("t4-stockage-job", At(13, 7, 50), "Modifié : x")]);
        var runs = BackupPlannerRules.Runs("dc", [job], new Dictionary<string, IReadOnlyList<DateTimeOffset>> { [job.Id] = [] }, [night, manual, runNow],
            TimeSpan.FromMinutes(2), created);
        Assert.Multiple(() =>
        {
            Assert.That(created[job.Id], Is.EqualTo(At(13, 7, 45)));
            Assert.That(runs.Where(r => r.JobId == job.Id).SelectMany(r => r.Tasks).Select(t => t.Upid), Is.EqualTo(new[] { runNow.Upid }));
            Assert.That(runs.Count(r => r.Manual), Is.EqualTo(2));
        });
    }

    // Storage: "Written" of a run to the NAS added up the data read (3 GB) and the archive (280 MB).
    [Test]
    public void Written_WhenAFileBackupTellsTransferredAndArchiveSize_ShouldCountTheArchiveOnly()
    {
        string[] log =
        [
            "INFO: Starting Backup of VM 109 (qemu)",
            "INFO: transferred 3.00 GiB in 12 seconds (256.0 MiB/s)",
            "INFO: archive file size: 280MB",
            "INFO: Finished Backup of VM 109 (00:00:14)"
        ];
        Assert.That(BackupPlannerRules.Written(log), Is.EqualTo(280L << 20));
    }

    // Maintenance: test result with 12 lines and 2 warnings against 11 and 1 in the verdict; vm-windows named twice.
    [Test]
    public void Node_WhenAVmIsShutDownByChoice_ShouldNameItOnceAndCountItAsInformation()
    {
        var shutdown = Check("shutdown-chosen", MaintenanceCheckStatus.Info, "1 VM sera éteinte pendant la maintenance") with { Guests = ["vm-windows (104)"] };
        var preview = Preview("pve-demo2", null, shutdown, Check("quorum", MaintenanceCheckStatus.Ok, "Quorum gardé")) with
        {
            Guests = [new MaintenanceGuestDto { VmId = 104, Name = "vm-windows", Status = "running", Blocker = MaintenanceBlocker.NoRoom, ShutdownChosen = true }]
        };
        var result = ClusterSimulationRules.Node("pve-demo2", armed: true, null, preview, shutdownAll: false);
        Assert.Multiple(() =>
        {
            Assert.That(result.Lines.Count(l => l.Label.Contains("vm-windows", StringComparison.Ordinal) || l.Guests.Any(g => g.Contains("vm-windows", StringComparison.Ordinal))),
                Is.EqualTo(1));
            Assert.That(result.Lines.Count(l => l.Status == MaintenanceCheckStatus.Warning), Is.Zero);
        });
    }

    // Maintenance: "Reboot vm-windows (104)" for a stopped VM, and "1 VM of 1 back".
    [Test]
    public void ReturnStep_WhenOneVmWasShutDown_ShouldSayPowerOnAndAgreeInNumber()
    {
        Assert.Multiple(() =>
        {
            Assert.That(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Step_Restart, "vm-windows", 104), Is.EqualTo("Rallumer vm-windows (104)"));
            Assert.That(MaintenanceReturnCheck.Summary(1, [], "pve-demo2").Message, Is.EqualTo("1 VM sur 1 revenue sur pve-demo2."));
            Assert.That(MaintenanceReturnCheck.Summary(3, [], "pve-demo2").Message, Is.EqualTo("3 VM sur 3 revenues sur pve-demo2."));
        });
    }

    // Storage: "Used (usable)" 197.5 GB next to "Stored data" 199.1 GB (replication rounded before the division).
    [Test]
    public void CephNet_WhenTheReplicationIsNotRound_ShouldGiveTheStoredDataAsNetUsed()
    {
        const long gb = 1_000_000_000L;
        var net = DatacenterSheetRules.CephNet(new CephCapacityDto { Total = 900 * gb, Used = 544_500_000_000L, Stored = 199_100_000_000L })!;
        Assert.Multiple(() =>
        {
            Assert.That(net.Used, Is.EqualTo(199_100_000_000L).Within(1));
            Assert.That(net.Replication, Is.EqualTo(2.7));
        });
    }

    // Data that takes less room than its three copies (zeros, compression): 180 of raw space hold 60, not 65.
    [Test]
    public void CephNet_WhenTheDataTakesLessThanItsCopies_ShouldNotCountMoreRoomThanTheCopiesLeave()
    {
        const long gb = 1_000_000_000L;
        var pools = new[] { new CephPoolDto { Name = "vm", Size = 3, StoredBytes = 7 * gb }, new CephPoolDto { Name = "empty", Size = 2 } };
        var capacity = new CephCapacityDto { Total = 180 * gb, Used = 18 * gb, Stored = 7 * gb, Copies = CephPoolRules.AverageCopies(pools) };
        Assert.Multiple(() =>
        {
            Assert.That(DatacenterSheetRules.CephNet(capacity)!.Total, Is.EqualTo(60 * gb).Within(1));
            Assert.That(DatacenterSheetRules.CephNet(capacity)!.Used, Is.EqualTo(7 * gb).Within(1));
            Assert.That(CephPoolRules.AverageCopies([]), Is.Null);
        });
    }
}
