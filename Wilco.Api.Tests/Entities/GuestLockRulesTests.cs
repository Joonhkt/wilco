using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class GuestLockRulesTests
{
    private static TaskDto Task(string type, TaskState state) => new()
    {
        Upid = $"UPID:pve1:1:1:1:{type}:100:root@pam:", DatacenterId = "dc", DatacenterName = "Paris", Node = "pve1", Type = type, TargetId = "100",
        State = state, StartedAt = DateTimeOffset.UnixEpoch
    };

    private static readonly (string? message, string? expected)[] LockedByProxmox_WhenProxmoxRefusesALockedVm_ShouldGiveTheLockCases =
    [
        ("Proxmox « Lyon Lab » a répondu : VM is locked (migrate)", "migrate"),
        ("Proxmox \"Lyon Lab\" replied: VM 103 is locked (backup)", "backup"),
        ("CT 210 is locked (snapshot-delete)", "snapshot-delete"),
        ("VM 103 is locked (suspended)", null),
        ("VM 103 already running", null),
        (null, null),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("OriginErrors_WhenAJobBackedUpSeveralVms_ShouldKeepTheLinesOfThisVmFirst", OriginErrors_WhenAJobBackedUpSeveralVms_ShouldKeepTheLinesOfThisVmFirst),
            ("LockedByProxmox_WhenProxmoxRefusesALockedVm_ShouldGiveTheLock", LockedByProxmox_WhenProxmoxRefusesALockedVm_ShouldGiveTheLock),
            ("PendingWait_WhenAnActionAlreadyWaitsOnThisVm_ShouldFindItOnly", PendingWait_WhenAnActionAlreadyWaitsOnThisVm_ShouldFindItOnly),
            ("IsStale_WhenABackupJobOfItsNodeRuns_ShouldBeHeldNotStale", IsStale_WhenABackupJobOfItsNodeRuns_ShouldBeHeldNotStale),
            ("Reason_WhenAShutdownOrARebootRuns_ShouldRefuseWhileItHoldsTheConfiguration", Reason_WhenAShutdownOrARebootRuns_ShouldRefuseWhileItHoldsTheConfiguration),
            ("OriginTask_WhenTheLockStayed_ShouldPickTheLatestFinishedTaskOfItsKind", OriginTask_WhenTheLockStayed_ShouldPickTheLatestFinishedTaskOfItsKind),
            ("IsLocked_WhenTheVmIsOnlyHibernated_ShouldNotBlock", IsLocked_WhenTheVmIsOnlyHibernated_ShouldNotBlock),
            ("""HibernatedReason_WhenTheVmSleepsOnDisk_ShouldGreyChangesButNotTheBusyLock ("suspended", true)""", () => HibernatedReason_WhenTheVmSleepsOnDisk_ShouldGreyChangesButNotTheBusyLock("suspended", true)),
            ("""HibernatedReason_WhenTheVmSleepsOnDisk_ShouldGreyChangesButNotTheBusyLock ("backup", false)""", () => HibernatedReason_WhenTheVmSleepsOnDisk_ShouldGreyChangesButNotTheBusyLock("backup", false)),
            ("HibernatedReason_WhenTheVmSleepsOnDisk_ShouldGreyChangesButNotTheBusyLock (null, false)", () => HibernatedReason_WhenTheVmSleepsOnDisk_ShouldGreyChangesButNotTheBusyLock(null, false)),
            ("HoldingTask_WhenARebootRuns_ShouldHoldTheVm", HoldingTask_WhenARebootRuns_ShouldHoldTheVm),
            ("Reason_WhenAMigrationRuns_ShouldRefuseAndNameTheTask", Reason_WhenAMigrationRuns_ShouldRefuseAndNameTheTask),
            ("Reason_WhenTheConfigurationIsLockedByABackup_ShouldRefuse", Reason_WhenTheConfigurationIsLockedByABackup_ShouldRefuse),
            ("Reason_WhenTheLockingTaskIsOver_ShouldLetTheWriteThrough", Reason_WhenTheLockingTaskIsOver_ShouldLetTheWriteThrough));

        void OriginErrors_WhenAJobBackedUpSeveralVms_ShouldKeepTheLinesOfThisVmFirst()
        {
            string[] log =
            [
                "INFO: Starting Backup of VM 100 (qemu)", "ERROR: VM 100 qmp command 'backup' failed - got timeout",
                "ERROR: Backup of VM 1001 failed - storage full", "ERROR: Backup of VM 100 failed - VM 100 qmp command 'backup' failed - got timeout",
                "TASK ERROR: job errors"
            ];
            Assert.Multiple(() =>
            {
                Assert.That(GuestLockRules.OriginErrors(log, 100), Is.EqualTo(new[] { log[1], log[3] }), "ni la VM 1001 ni le bilan du job");
                Assert.That(GuestLockRules.OriginErrors(["TASK ERROR: migration aborted"], 100), Is.EqualTo(new[] { "TASK ERROR: migration aborted" }),
                    "aucune ligne de la VM : les erreurs de la tâche");
                Assert.That(GuestLockRules.OriginErrors(["INFO: ok"], 100), Is.Empty);
            });
        }

        void LockedByProxmox_WhenProxmoxRefusesALockedVm_ShouldGiveTheLock()
        {
            var fautes = new List<string>();
            foreach (var (message, expected) in LockedByProxmox_WhenProxmoxRefusesALockedVm_ShouldGiveTheLockCases)
            {
                try { Check(message, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({message}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? message, string? expected)
            {
                // Two actions at the same instant: the second passes the lock reading, Proxmox refuses it; the application says so in its own words.
                Assert.That(GuestLockRules.LockedByProxmox(message), Is.EqualTo(expected));
            }
        }

        void PendingWait_WhenAnActionAlreadyWaitsOnThisVm_ShouldFindItOnly()
        {
            JobDto Wait(string origin, JobState state) => new()
            {
                Id = origin + state, Tool = ToolIds.LockWait, Title = "compta2 : Démarrer (en attente)", DatacenterId = "dc", DatacenterName = "Paris",
                RequestedBy = "a@b.example", State = state, Origin = origin
            };

            var jobs = new[] { Wait("/datacenters/dc/vms/104", JobState.Ok), Wait("/datacenters/dc/vms/105", JobState.Running) };
            Assert.Multiple(() =>
            {
                Assert.That(GuestLockRules.PendingWait(jobs, "/datacenters/dc/vms/104"), Is.Null, "celle-là est finie");
                Assert.That(GuestLockRules.PendingWait(jobs, "/datacenters/dc/vms/105")?.Origin, Is.EqualTo("/datacenters/dc/vms/105"));
            });
        }

        void IsStale_WhenABackupJobOfItsNodeRuns_ShouldBeHeldNotStale()
        {
            var running = Job("pve1", TaskState.Running, DateTimeOffset.UnixEpoch);
            Assert.Multiple(() =>
            {
                Assert.That(GuestLockRules.HoldingTask(100, "pve1", "backup", [running]), Is.EqualTo(running), "job de sauvegarde du nœud, sans n°");
                Assert.That(GuestLockRules.IsStale(100, "pve1", "backup", [running]), Is.False);
                Assert.That(GuestLockRules.IsStale(100, "pve2", "backup", [running]), Is.True, "job d'un autre nœud");
                Assert.That(GuestLockRules.IsStale(100, "pve1", "backup", [Task("vzdump", TaskState.Error)]), Is.True, "sauvegarde finie, verrou resté");
                Assert.That(GuestLockRules.IsStale(100, "pve1", "suspended", []), Is.False, "VM hibernée : pas occupée");
            });
        }

        void Reason_WhenAShutdownOrARebootRuns_ShouldRefuseWhileItHoldsTheConfiguration()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuestLockRules.Reason(null, [Task("qmshutdown", TaskState.Running)], "running"), Does.Contain("arrêt en cours"),
                    "Proxmox : « can't lock file … got timeout »");
                Assert.That(GuestLockRules.Reason(null, [Task("vzreboot", TaskState.Running)], "running"), Does.Contain("redémarrage en cours"));
                Assert.That(GuestLockRules.Reason(null, [Task("qmshutdown", TaskState.Running)], "stopped"), Is.Null,
                    "VM arrêtée : liste des tâches en retard, l'arrêt est fini");
                Assert.That(GuestLockRules.Reason(null, [Task("qmshutdown", TaskState.Ok)], "running"), Is.Null);
            });
        }

        void OriginTask_WhenTheLockStayed_ShouldPickTheLatestFinishedTaskOfItsKind()
        {
            var old = Job("pve1", TaskState.Ok, DateTimeOffset.UnixEpoch.AddDays(1));
            var failed = Job("pve1", TaskState.Error, DateTimeOffset.UnixEpoch.AddDays(2));
            var migration = Task("qmigrate", TaskState.Error) with { EndedAt = DateTimeOffset.UnixEpoch.AddDays(3) };
            Assert.Multiple(() =>
            {
                Assert.That(GuestLockRules.OriginTask(100, "pve1", "backup", [old, failed, migration]), Is.EqualTo(failed), "verrou backup : sauvegardes seulement");
                Assert.That(GuestLockRules.OriginTask(100, "pve1", "migrate", [old, failed, migration]), Is.EqualTo(migration));
                Assert.That(GuestLockRules.OriginTask(100, "pve1", "backup", []), Is.Null, "plus dans les tâches récentes");
            });
        }

        void IsLocked_WhenTheVmIsOnlyHibernated_ShouldNotBlock()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuestLockRules.IsLocked("suspended", []), Is.False, "reprise par un démarrage");
                Assert.That(GuestLockRules.IsLocked("migrate", []), Is.True);
                Assert.That(GuestLockRules.IsLocked(null, [Task("qmmove", TaskState.Running)]), Is.True, "déplacement de disque sans verrou");
            });
        }

        void HibernatedReason_WhenTheVmSleepsOnDisk_ShouldGreyChangesButNotTheBusyLock(string? lockName, bool hibernated)
        {
            // Hibernation: Proxmox refuses any modification ("VM is locked (suspended)"); the lock stays "free" for Start.
            Assert.Multiple(() =>
            {
                Assert.That(GuestLockRules.HibernatedReason(lockName), hibernated ? Is.EqualTo(Messages.Ui_Guest_HibernatedTooltip) : Is.Null);
                Assert.That(GuestLockRules.IsBusyLock("suspended"), Is.False, "Démarrer reste permis");
            });
        }

        void HoldingTask_WhenARebootRuns_ShouldHoldTheVm()
        {
            var reboot = Task("qmreboot", TaskState.Running);
            Assert.Multiple(() =>
            {
                Assert.That(GuestLockRules.HoldingTask(100, "pve1", null, [reboot], "running"), Is.EqualTo(reboot), "attente en jaune, pas d'échec brut");
                Assert.That(GuestLockRules.HoldingTask(100, "pve1", null, [Task("qmstart", TaskState.Running)], "running"), Is.Null);
            });
        }

        void Reason_WhenAMigrationRuns_ShouldRefuseAndNameTheTask() =>
            Assert.That(GuestLockRules.Reason(null, [Task("qmigrate", TaskState.Running)]),
                Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_LockedByTask, "migration en cours")));

        void Reason_WhenTheConfigurationIsLockedByABackup_ShouldRefuse() =>
            Assert.That(GuestLockRules.Reason("backup", []), Does.Contain("sauvegarde en cours"));

        void Reason_WhenTheLockingTaskIsOver_ShouldLetTheWriteThrough() =>
            Assert.That(GuestLockRules.Reason(null, [Task("qmmove", TaskState.Ok), Task("qmstart", TaskState.Running)]), Is.Null);
    }

    private static TaskDto Job(string node, TaskState state, DateTimeOffset end) => new()
    {
        Upid = $"UPID:{node}:2:2:2:vzdump::root@pam:", DatacenterId = "dc", DatacenterName = "Paris", Node = node, Type = "vzdump", TargetId = null,
        State = state, StartedAt = end.AddMinutes(-10), EndedAt = state == TaskState.Running ? null : end
    };
}
