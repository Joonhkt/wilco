using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class GuestSheetRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 6, 12, 0, 0, TimeSpan.Zero);

    private static readonly (double fraction, HealthSeverity? expected)[] Usage_WhenFractionCrossesThresholds_ShouldGiveItsSeverityCases =
    [
        (0.2, null),
        (0.699, null),
        (0.7, HealthSeverity.Warning),
        (0.89, HealthSeverity.Warning),
        (0.9, HealthSeverity.Critical),
        (1.2, HealthSeverity.Critical),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("OnbootMismatch_WhenTemplateOrHa_ShouldOnlyWarnWhenOnbootDecides", OnbootMismatch_WhenTemplateOrHa_ShouldOnlyWarnWhenOnbootDecides),
            ("Usage_WhenFractionCrossesThresholds_ShouldGiveItsSeverity", Usage_WhenFractionCrossesThresholds_ShouldGiveItsSeverity),
            ("BackupAge_WhenLastBackupAges_ShouldTurnOrangeThenRed", BackupAge_WhenLastBackupAges_ShouldTurnOrangeThenRed),
            ("IsLockingTask_WhenTypeGiven_ShouldSayIfItHoldsTheVm", IsLockingTask_WhenTypeGiven_ShouldSayIfItHoldsTheVm),
            ("LockTitle_WhenLockOrTaskGiven_ShouldNameIt", LockTitle_WhenLockOrTaskGiven_ShouldNameIt),
            ("PowerTask_WhenAShutdownRunsFromProxmox_ShouldBeFoundAndOnlyLetTheForcedStop", PowerTask_WhenAShutdownRunsFromProxmox_ShouldBeFoundAndOnlyLetTheForcedStop),
            ("""IsSameGuest_WhenDatacenterOrVmIdDiffers_ShouldBeAnotherGuest ("dc", 101, true)""", () => IsSameGuest_WhenDatacenterOrVmIdDiffers_ShouldBeAnotherGuest("dc", 101, true)),
            ("""IsSameGuest_WhenDatacenterOrVmIdDiffers_ShouldBeAnotherGuest ("dc2", 101, false)""", () => IsSameGuest_WhenDatacenterOrVmIdDiffers_ShouldBeAnotherGuest("dc2", 101, false)),
            ("""IsSameGuest_WhenDatacenterOrVmIdDiffers_ShouldBeAnotherGuest ("dc", 102, false)""", () => IsSameGuest_WhenDatacenterOrVmIdDiffers_ShouldBeAnotherGuest("dc", 102, false)),
            ("ShouldOpenChainedDialog_WhenTheSheetStillShowsThePreviousVm_ShouldWaitForTheTargetVm", ShouldOpenChainedDialog_WhenTheSheetStillShowsThePreviousVm_ShouldWaitForTheTargetVm),
            ("LockingTask_WhenSeveralTasksRun_ShouldTakeTheLatestLockingOne", LockingTask_WhenSeveralTasksRun_ShouldTakeTheLatestLockingOne),
            ("CanMoveDisks_WhenRightAndMovableDiskVary_ShouldNeedBoth (true, true, true)", () => CanMoveDisks_WhenRightAndMovableDiskVary_ShouldNeedBoth(true, true, true)),
            ("CanMoveDisks_WhenRightAndMovableDiskVary_ShouldNeedBoth (false, true, false)", () => CanMoveDisks_WhenRightAndMovableDiskVary_ShouldNeedBoth(false, true, false)),
            ("CanMoveDisks_WhenRightAndMovableDiskVary_ShouldNeedBoth (true, false, false)", () => CanMoveDisks_WhenRightAndMovableDiskVary_ShouldNeedBoth(true, false, false)),
            ("""Settling_WhenTheSheetShowsAnotherVm_ShouldIgnoreTheEndedTaskOfThePreviousOne ("dc", 104, true)""", () => Settling_WhenTheSheetShowsAnotherVm_ShouldIgnoreTheEndedTaskOfThePreviousOne("dc", 104, true)),
            ("""Settling_WhenTheSheetShowsAnotherVm_ShouldIgnoreTheEndedTaskOfThePreviousOne ("dc", 105, false)""", () => Settling_WhenTheSheetShowsAnotherVm_ShouldIgnoreTheEndedTaskOfThePreviousOne("dc", 105, false)),
            ("""Settling_WhenTheSheetShowsAnotherVm_ShouldIgnoreTheEndedTaskOfThePreviousOne ("lyon", 104, false)""", () => Settling_WhenTheSheetShowsAnotherVm_ShouldIgnoreTheEndedTaskOfThePreviousOne("lyon", 104, false)),
            ("Settling_WhenTheShutdownFailed_ShouldLiftShuttingDownAtOnce (TaskState.Error, false)", () => Settling_WhenTheShutdownFailed_ShouldLiftShuttingDownAtOnce(TaskState.Error, false)),
            ("Settling_WhenTheShutdownFailed_ShouldLiftShuttingDownAtOnce (TaskState.Ok, true)", () => Settling_WhenTheShutdownFailed_ShouldLiftShuttingDownAtOnce(TaskState.Ok, true)),
            ("PowerTaskDetail_WhenLaunchedFromTheWilco_ShouldNameThePerson", PowerTaskDetail_WhenLaunchedFromTheWilco_ShouldNameThePerson),
            ("""WholePercent_WhenFractionGiven_ShouldRoundToAWholeNumber (0.234, "23 %")""", () => WholePercent_WhenFractionGiven_ShouldRoundToAWholeNumber(0.234, "23 %")),
            ("""WholePercent_WhenFractionGiven_ShouldRoundToAWholeNumber (0.618, "62 %")""", () => WholePercent_WhenFractionGiven_ShouldRoundToAWholeNumber(0.618, "62 %")),
            ("""WholePercent_WhenFractionGiven_ShouldRoundToAWholeNumber (1.4, "100 %")""", () => WholePercent_WhenFractionGiven_ShouldRoundToAWholeNumber(1.4, "100 %")),
            ("""WholePercent_WhenFractionGiven_ShouldRoundToAWholeNumber (-0.1, "0 %")""", () => WholePercent_WhenFractionGiven_ShouldRoundToAWholeNumber(-0.1, "0 %")),
            ("BackupAge_WhenNoBackup_ShouldBeCritical", BackupAge_WhenNoBackup_ShouldBeCritical),
            ("""AgeLabel_WhenAgeGiven_ShouldBeShort (10, "1 min")""", () => AgeLabel_WhenAgeGiven_ShouldBeShort(10, "1 min")),
            ("""AgeLabel_WhenAgeGiven_ShouldBeShort (35 * 60, "35 min")""", () => AgeLabel_WhenAgeGiven_ShouldBeShort(35 * 60, "35 min")),
            ("""AgeLabel_WhenAgeGiven_ShouldBeShort (6 * 3600 + 1200, "6h20")""", () => AgeLabel_WhenAgeGiven_ShouldBeShort(6 * 3600 + 1200, "6h20")),
            ("""AgeLabel_WhenAgeGiven_ShouldBeShort (47 * 3600, "1j 23h")""", () => AgeLabel_WhenAgeGiven_ShouldBeShort(47 * 3600, "1j 23h")),
            ("""AgeLabel_WhenAgeGiven_ShouldBeShort (3 * 86400 + 3600, "3j 1h")""", () => AgeLabel_WhenAgeGiven_ShouldBeShort(3 * 86400 + 3600, "3j 1h")),
            ("LockingTask_WhenNothingLocksTheVm_ShouldBeNull", LockingTask_WhenNothingLocksTheVm_ShouldBeNull),
            ("RemainingLabel_WhenRemainingGiven_ShouldReadNaturally (null, null)", () => RemainingLabel_WhenRemainingGiven_ShouldReadNaturally(null, null)),
            ("""RemainingLabel_WhenRemainingGiven_ShouldReadNaturally (20, "moins d'une minute")""", () => RemainingLabel_WhenRemainingGiven_ShouldReadNaturally(20, "moins d'une minute")),
            ("""RemainingLabel_WhenRemainingGiven_ShouldReadNaturally (70, "environ 1 minute")""", () => RemainingLabel_WhenRemainingGiven_ShouldReadNaturally(70, "environ 1 minute")),
            ("""RemainingLabel_WhenRemainingGiven_ShouldReadNaturally (185, "environ 3 minutes")""", () => RemainingLabel_WhenRemainingGiven_ShouldReadNaturally(185, "environ 3 minutes")),
            ("""RemainingLabel_WhenRemainingGiven_ShouldReadNaturally (4210, "environ 1h10")""", () => RemainingLabel_WhenRemainingGiven_ShouldReadNaturally(4210, "environ 1h10")),
            ("PowerTask_WhenOnlyABackupRuns_ShouldBeNull", PowerTask_WhenOnlyABackupRuns_ShouldBeNull),
            ("""ElapsedLabel_WhenFormatting_ShouldBeShort (0, "0 s")""", () => ElapsedLabel_WhenFormatting_ShouldBeShort(0, "0 s")),
            ("""ElapsedLabel_WhenFormatting_ShouldBeShort (59, "59 s")""", () => ElapsedLabel_WhenFormatting_ShouldBeShort(59, "59 s")),
            ("""ElapsedLabel_WhenFormatting_ShouldBeShort (80, "1 min")""", () => ElapsedLabel_WhenFormatting_ShouldBeShort(80, "1 min")),
            ("""ElapsedLabel_WhenFormatting_ShouldBeShort (3900, "1h05")""", () => ElapsedLabel_WhenFormatting_ShouldBeShort(3900, "1h05")),
            ("""Settling_WhenAPowerTaskJustEnded_ShouldWaitForTheNewState ("qmstart", "stopped", 1, true)""", () => Settling_WhenAPowerTaskJustEnded_ShouldWaitForTheNewState("qmstart", "stopped", 1, true)),
            ("""Settling_WhenAPowerTaskJustEnded_ShouldWaitForTheNewState ("qmstart", "running", 1, false)""", () => Settling_WhenAPowerTaskJustEnded_ShouldWaitForTheNewState("qmstart", "running", 1, false)),
            ("""Settling_WhenAPowerTaskJustEnded_ShouldWaitForTheNewState ("qmstart", "stopped", 11, false)""", () => Settling_WhenAPowerTaskJustEnded_ShouldWaitForTheNewState("qmstart", "stopped", 11, false)),
            ("""Settling_WhenAPowerTaskJustEnded_ShouldWaitForTheNewState ("qmshutdown", "running", 2, true)""", () => Settling_WhenAPowerTaskJustEnded_ShouldWaitForTheNewState("qmshutdown", "running", 2, true)),
            ("""Settling_WhenAPowerTaskJustEnded_ShouldWaitForTheNewState ("qmshutdown", "stopped", 2, false)""", () => Settling_WhenAPowerTaskJustEnded_ShouldWaitForTheNewState("qmshutdown", "stopped", 2, false)),
            ("""PowerBlocker_WhenTheStateForbidsTheAction_ShouldSayWhy (PowerAction.Start, "running", "Déjà en marche")""", () => PowerBlocker_WhenTheStateForbidsTheAction_ShouldSayWhy(PowerAction.Start, "running", "Déjà en marche")),
            ("""PowerBlocker_WhenTheStateForbidsTheAction_ShouldSayWhy (PowerAction.Shutdown, "stopped", "Déjà arrêtée")""", () => PowerBlocker_WhenTheStateForbidsTheAction_ShouldSayWhy(PowerAction.Shutdown, "stopped", "Déjà arrêtée")),
            ("""PowerBlocker_WhenTheStateForbidsTheAction_ShouldSayWhy (PowerAction.Start, "paused", "En pause : Reprendre d'abord")""", () => PowerBlocker_WhenTheStateForbidsTheAction_ShouldSayWhy(PowerAction.Start, "paused", "En pause : Reprendre d'abord")));

        void OnbootMismatch_WhenTemplateOrHa_ShouldOnlyWarnWhenOnbootDecides()
        {
            var fautes = new List<string>();
            foreach (var (onboot, status, template, ha, haState, expected) in OnbootMismatch_WhenTemplateOrHa_ShouldOnlyWarnWhenOnbootDecidesCases)
            {
                try { Check(onboot, status, template, ha, haState, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({onboot}, {status}, {template}, {ha}, {haState}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(bool onboot, string status, bool template, bool ha, string? haState, bool expected)
            {
                var guest = new GuestDetailDto
                {
                    Datacenter = new DatacenterRef("dc", "DC", DatacenterProtection.Production), Onboot = onboot, HaManaged = ha, HaState = haState,
                    Summary = new GuestSummary { DatacenterId = "dc", DatacenterName = "DC", VmId = 104, Name = "vm", Node = "pve1", Status = status, IsTemplate = template }
                };
                Assert.That(GuestSheetRules.OnbootMismatch(guest), Is.EqualTo(expected));
            }
        }

        void Usage_WhenFractionCrossesThresholds_ShouldGiveItsSeverity()
        {
            var fautes = new List<string>();
            foreach (var (fraction, expected) in Usage_WhenFractionCrossesThresholds_ShouldGiveItsSeverityCases)
            {
                try { Check(fraction, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({fraction}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(double fraction, HealthSeverity? expected)
            {
                Assert.That(GuestSheetRules.Usage(fraction, 70, 90), Is.EqualTo(expected));
            }
        }

        void BackupAge_WhenLastBackupAges_ShouldTurnOrangeThenRed()
        {
            var fautes = new List<string>();
            foreach (var (hours, expected) in BackupAge_WhenLastBackupAges_ShouldTurnOrangeThenRedCases)
            {
                try { Check(hours, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({hours}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(double hours, HealthSeverity? expected)
            {
                Assert.That(GuestSheetRules.BackupAge(_Now.AddHours(-hours), _Now, 24, 48), Is.EqualTo(expected));
            }
        }

        void IsLockingTask_WhenTypeGiven_ShouldSayIfItHoldsTheVm()
        {
            var fautes = new List<string>();
            foreach (var (type, expected) in IsLockingTask_WhenTypeGiven_ShouldSayIfItHoldsTheVmCases)
            {
                try { Check(type, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({type}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? type, bool expected)
            {
                Assert.That(GuestSheetRules.IsLockingTask(type), Is.EqualTo(expected));
            }
        }

        void LockTitle_WhenLockOrTaskGiven_ShouldNameIt()
        {
            var fautes = new List<string>();
            foreach (var (lockName, taskType, expected) in LockTitle_WhenLockOrTaskGiven_ShouldNameItCases)
            {
                try { Check(lockName, taskType, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({lockName}, {taskType}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? lockName, string? taskType, string expected)
            {
                Assert.That(GuestSheetRules.LockTitle(lockName, taskType), Is.EqualTo(expected));
            }
        }

        void PowerTask_WhenAShutdownRunsFromProxmox_ShouldBeFoundAndOnlyLetTheForcedStop()
        {
            var task = GuestSheetRules.PowerTask([Power("qmstart", TaskState.Ok, _Now.AddMinutes(-9)), Power("qmshutdown", TaskState.Running, _Now.AddSeconds(-80))]);
            Assert.Multiple(() =>
            {
                Assert.That(task?.Type, Is.EqualTo("qmshutdown"));
                Assert.That(GuestSheetRules.PowerTaskLabel(task!.Type), Is.EqualTo("arrêt en cours"));
                Assert.That(GuestSheetRules.PowerTaskDetail(task, _Now), Is.EqualTo("depuis 1 min · lancé dans Proxmox"));
                Assert.That(GuestSheetRules.AllowedDuringPowerTask(PowerAction.Stop), Is.True);
                Assert.That(GuestSheetRules.AllowedDuringPowerTask(PowerAction.Start), Is.False);
                Assert.That(GuestSheetRules.AllowedDuringPowerTask(PowerAction.Reboot), Is.False);
            });
        }

        void IsSameGuest_WhenDatacenterOrVmIdDiffers_ShouldBeAnotherGuest(string datacenterId, int vmId, bool expected)
        {
            var shown = new GuestDetailDto
            {
                Datacenter = new DatacenterRef("dc", "DC", DatacenterProtection.Production),
                Summary = new GuestSummary { DatacenterId = "dc", DatacenterName = "DC", VmId = 101, Name = "web-01", Node = "pve1", Status = "running" }
            };

            Assert.Multiple(() =>
            {
                Assert.That(GuestSheetRules.IsSameGuest(shown, datacenterId, vmId), Is.EqualTo(expected));
                Assert.That(GuestSheetRules.IsSameGuest(null, datacenterId, vmId), Is.False);
            });
        }

        void ShouldOpenChainedDialog_WhenTheSheetStillShowsThePreviousVm_ShouldWaitForTheTargetVm()
        {
            // Health chain 141050 then 141070: the address moves to 141070 while the page is still that of 141050.
            GuestDetailDto Sheet(int vmId) => new()
            {
                Datacenter = new DatacenterRef("dc", "DC", DatacenterProtection.Production),
                Summary = new GuestSummary { DatacenterId = "dc", DatacenterName = "DC", VmId = vmId, Name = "vm-test-3", Node = "pve1", Status = "running" }
            };

            Assert.Multiple(() =>
            {
                Assert.That(GuestSheetRules.ShouldOpenChainedDialog(Sheet(141050), "dc", 141070, false), Is.False);
                Assert.That(GuestSheetRules.ShouldOpenChainedDialog(null, "dc", 141070, false), Is.False);
                Assert.That(GuestSheetRules.ShouldOpenChainedDialog(Sheet(141070), "dc", 141070, false), Is.True);
                Assert.That(GuestSheetRules.ShouldOpenChainedDialog(Sheet(141070), "dc", 141070, true), Is.False);
            });
        }

        void LockingTask_WhenSeveralTasksRun_ShouldTakeTheLatestLockingOne()
        {
            var tasks = new[]
            {
                Task("UPID:a", "vzdump", TaskState.Running, -10),
                Task("UPID:b", "qmmove", TaskState.Running, -2),
                Task("UPID:c", "vncproxy", TaskState.Running, -1),
                Task("UPID:d", "qmigrate", TaskState.Ok, 0)
            };

            Assert.That(GuestSheetRules.LockingTask(tasks)?.Upid, Is.EqualTo("UPID:b"));
        }

        void CanMoveDisks_WhenRightAndMovableDiskVary_ShouldNeedBoth(bool right, bool movable, bool expected)
        {
            var guest = new GuestDetailDto
            {
                Datacenter = new DatacenterRef("dc", "DC", DatacenterProtection.Production),
                Summary = new GuestSummary { DatacenterId = "dc", DatacenterName = "DC", VmId = 101, Name = "web-01", Node = "pve1", Status = "running" },
                Disks = [new GuestDisk { Key = "ide2", IsCdrom = true }, new GuestDisk { Key = "scsi0", Movable = movable }],
                Functions = right ? [Capabilities.VmDisks] : [Capabilities.VmPower]
            };

            Assert.That(GuestSheetRules.CanMoveDisks(guest), Is.EqualTo(expected));
        }

        void Settling_WhenTheSheetShowsAnotherVm_ShouldIgnoreTheEndedTaskOfThePreviousOne(string datacenterId, int vmId, bool expected)
        {
            // Start of 104 just finished, page moved to another stopped VM: no "starting" on it.
            var shown = new GuestDetailDto
            {
                Datacenter = new DatacenterRef(datacenterId, "DC", DatacenterProtection.Production),
                Summary = new GuestSummary { DatacenterId = datacenterId, DatacenterName = "DC", VmId = vmId, Name = "vm", Node = "pve1", Status = "stopped" }
            };
            Assert.That(GuestSheetRules.Settling(Power("qmstart", TaskState.Running, _Now.AddSeconds(-5)), shown, TimeSpan.FromSeconds(1)), Is.EqualTo(expected));
        }

        void Settling_WhenTheShutdownFailed_ShouldLiftShuttingDownAtOnce(TaskState state, bool expected)
        {
            // Failed Shut down (timeout): the VM stays running, "stopping" does not wait 10 s for a state that will not come.
            var shown = new GuestDetailDto
            {
                Datacenter = new DatacenterRef("dc", "DC", DatacenterProtection.Production),
                Summary = new GuestSummary { DatacenterId = "dc", DatacenterName = "DC", VmId = 104, Name = "vm", Node = "pve1", Status = "running" }
            };
            Assert.That(GuestSheetRules.Settling(Power("qmshutdown", state, _Now.AddSeconds(-5)), shown, TimeSpan.FromSeconds(1)), Is.EqualTo(expected));
        }

        void PowerTaskDetail_WhenLaunchedFromTheWilco_ShouldNameThePerson() =>
            Assert.That(GuestSheetRules.PowerTaskDetail(Power("qmreboot", TaskState.Running, _Now.AddSeconds(-40), "Alice"), _Now),
                Is.EqualTo("depuis 40 s · lancé par Alice"));

        void WholePercent_WhenFractionGiven_ShouldRoundToAWholeNumber(double fraction, string expected) =>
            Assert.That(GuestSheetRules.WholePercent(fraction), Is.EqualTo(expected));

        void BackupAge_WhenNoBackup_ShouldBeCritical() =>
            Assert.That(GuestSheetRules.BackupAge(null, _Now, 24, 48), Is.EqualTo(HealthSeverity.Critical));

        void AgeLabel_WhenAgeGiven_ShouldBeShort(int seconds, string expected) =>
            Assert.That(GuestSheetRules.AgeLabel(TimeSpan.FromSeconds(seconds)), Is.EqualTo(expected));

        void LockingTask_WhenNothingLocksTheVm_ShouldBeNull() =>
            Assert.That(GuestSheetRules.LockingTask([Task("UPID:a", "qmstart", TaskState.Running, 0), Task("UPID:b", "vzdump", TaskState.Ok, -5)]), Is.Null);

        void RemainingLabel_WhenRemainingGiven_ShouldReadNaturally(int? seconds, string? expected) =>
            Assert.That(GuestSheetRules.RemainingLabel(seconds is { } s ? TimeSpan.FromSeconds(s) : null), Is.EqualTo(expected));

        void PowerTask_WhenOnlyABackupRuns_ShouldBeNull() =>
            Assert.That(GuestSheetRules.PowerTask([Power("vzdump", TaskState.Running, _Now)]), Is.Null);

        void ElapsedLabel_WhenFormatting_ShouldBeShort(int seconds, string expected) =>
            Assert.That(GuestSheetRules.ElapsedLabel(TimeSpan.FromSeconds(seconds)), Is.EqualTo(expected));

        void Settling_WhenAPowerTaskJustEnded_ShouldWaitForTheNewState(string type, string status, int seconds, bool expected) =>
            Assert.That(GuestSheetRules.Settling(type, status, TimeSpan.FromSeconds(seconds)), Is.EqualTo(expected));

        void PowerBlocker_WhenTheStateForbidsTheAction_ShouldSayWhy(PowerAction action, string status, string expected) =>
            Assert.That(GuestSheetRules.PowerBlocker(action, status), Is.EqualTo(expected));
    }

    private static readonly (double hours, HealthSeverity? expected)[] BackupAge_WhenLastBackupAges_ShouldTurnOrangeThenRedCases =
    [
        (6, null),
        (23.9, null),
        (24, HealthSeverity.Warning),
        (47, HealthSeverity.Warning),
        (48, HealthSeverity.Critical),
        (200, HealthSeverity.Critical),
    ];

    private static readonly (string? type, bool expected)[] IsLockingTask_WhenTypeGiven_ShouldSayIfItHoldsTheVmCases =
    [
        ("vzdump", true),
        ("qmigrate", true),
        ("qmmove", true),
        ("move_volume", true),
        ("qmsnapshot", true),
        ("qmstart", false),
        ("vncproxy", false),
        (null, false),
    ];

    private static readonly (string? lockName, string? taskType, string expected)[] LockTitle_WhenLockOrTaskGiven_ShouldNameItCases =
    [
        ("backup", null, "Sauvegarde en cours"),
        ("migrate", "qmigrate", "Migration en cours"),
        (null, "qmmove", "Déplacement de disque en cours"),
        (null, "qmrestore", "Restauration en cours"),
        (null, "qmsnapshot", "Snapshot en cours"),
        (null, "qmfoo", "Tâche en cours"),
    ];

    private static TaskDto Task(string upid, string type, TaskState state, int minutes) => new()
    {
        Upid = upid, DatacenterId = "dc", DatacenterName = "DC", Node = "pve1", Type = type, State = state, StartedAt = _Now.AddMinutes(minutes)
    };

    // ------------------------------------------------------------------ start, stop or restart in progress

    private static TaskDto Power(string type, TaskState state, DateTimeOffset started, string? by = null) => new()
    {
        Upid = $"UPID:pve1:1:1:1:{type}:104:root@pam:", DatacenterId = "dc", DatacenterName = "Paris", Node = "pve1", Type = type, TargetId = "104",
        State = state, StartedAt = started, RequestedBy = by
    };

    private static readonly (bool onboot, string status, bool template, bool ha, string? haState, bool expected)[] OnbootMismatch_WhenTemplateOrHa_ShouldOnlyWarnWhenOnbootDecidesCases =
    [
        (true, "running", false, false, null, false),
        (false, "running", false, false, null, true),
        (true, "stopped", false, false, null, true),
        (true, "stopped", true, false, null, false),
        (false, "running", false, true, "started", false),
        (true, "stopped", false, true, "stopped", false),
        (false, "running", false, true, "ignored", true),
    ];
}
