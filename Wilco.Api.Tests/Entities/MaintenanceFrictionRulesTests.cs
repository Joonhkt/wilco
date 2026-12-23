using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Maintenance stops: checks in the plan, and what Wilco settles on its own along the way.</summary>
[TestFixture]
public sealed class MaintenanceFrictionRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("RecheckSeconds_WhenTheRefusalIsARunningBackupOrAnotherMaintenance_ShouldReReadElseNot", RecheckSeconds_WhenTheRefusalIsARunningBackupOrAnotherMaintenance_ShouldReReadElseNot),
            ("AfterReRead_WhenTheReturnRefusedAtPlanFitsAfterTheOtherReturns_ShouldMoveWithoutAsking", AfterReRead_WhenTheReturnRefusedAtPlanFitsAfterTheOtherReturns_ShouldMoveWithoutAsking),
            ("MissingRights_WhenTheTokenLacksPowerMgmtForAReboot_ShouldRefuseAtPlanNamingTheRight", MissingRights_WhenTheTokenLacksPowerMgmtForAReboot_ShouldRefuseAtPlanNamingTheRight),
            ("NotEmptyFirst_WhenAlreadyEmptyModeOnANodeWithRunningVms_ShouldSayNotEmpty", NotEmptyFirst_WhenAlreadyEmptyModeOnANodeWithRunningVms_ShouldSayNotEmpty),
            ("Responding_WhenTheFinalReturnCheckSeesTheVmRunningOnItsNode_ShouldLiftItsSilentWarning", Responding_WhenTheFinalReturnCheckSeesTheVmRunningOnItsNode_ShouldLiftItsSilentWarning),
            ("BackupLock_WhenABackupStartsDuringTheEvacuation_ShouldWaitBoundedThenMigrate", BackupLock_WhenABackupStartsDuringTheEvacuation_ShouldWaitBoundedThenMigrate),
            ("WaitsForBackup_WhenOnlyARunningBackupBlocksTheStartChecks_ShouldWaitElseAsk", WaitsForBackup_WhenOnlyARunningBackupBlocksTheStartChecks_ShouldWaitElseAsk),
            ("RetrySchedule_WhenAScheduledMaintenanceMeetsAPassingRefusal_ShouldRetryWithinTheWindow", RetrySchedule_WhenAScheduledMaintenanceMeetsAPassingRefusal_ShouldRetryWithinTheWindow),
            ("UpgradeUnreachable_WhenTheMirrorIsUnreachableBeforeAnyInstall_ShouldRetryWithBackoff", UpgradeUnreachable_WhenTheMirrorIsUnreachableBeforeAnyInstall_ShouldRetryWithBackoff),
            ("WaitBeforeForcing_WhenAWindowsVmIgnoresTheCleanStop_ShouldWaitForItsUpdates", WaitBeforeForcing_WhenAWindowsVmIgnoresTheCleanStop_ShouldWaitForItsUpdates),
            ("RebootAfterSkippedUpgrade_WhenTheUpdateWasSkippedOnUnreachableRepositories_ShouldReturnWithoutReboot", RebootAfterSkippedUpgrade_WhenTheUpdateWasSkippedOnUnreachableRepositories_ShouldReturnWithoutReboot),
            ("StuckReturn_WhenAVmCouldNotComeBackForLackOfRam_ShouldRetryBoundedThenLeaveIt", StuckReturn_WhenAVmCouldNotComeBackForLackOfRam_ShouldRetryBoundedThenLeaveIt),
            ("ReturnsAsBefore_WhenTheNodeHeldTheVmBeforeWithMoreLoad_ShouldBringItBackWithoutAsking", ReturnsAsBefore_WhenTheNodeHeldTheVmBeforeWithMoreLoad_ShouldBringItBackWithoutAsking),
            ("ReturnsAsBefore_WhenTheVmUsesLessThanItsTotalRam_ShouldCountTheRamItUses", ReturnsAsBefore_WhenTheVmUsesLessThanItsTotalRam_ShouldCountTheRamItUses),
            ("RetryGap_WhenNooutCannotBeRemovedAtFirst_ShouldRetryThreeTimesThenAsk", RetryGap_WhenNooutCannotBeRemovedAtFirst_ShouldRetryThreeTimesThenAsk),
            ("WaitClockSkew_WhenOnlyMonClockSkewAppearsAfterTheReboot_ShouldWaitBoundedBeforeAsking", WaitClockSkew_WhenOnlyMonClockSkewAppearsAfterTheReboot_ShouldWaitBoundedBeforeAsking),
            ("LaunchWhenClear_WhenTheOnlyRefusalIsPassing_ShouldOfferToRunOnItsOwnAfterTheClick", LaunchWhenClear_WhenTheOnlyRefusalIsPassing_ShouldOfferToRunOnItsOwnAfterTheClick),
            ("ScheduleOverlap_WhenTheChosenHourMeetsABackupOfTheNodeVms_ShouldSayItAndOfferTheNextFreeHour", ScheduleOverlap_WhenTheChosenHourMeetsABackupOfTheNodeVms_ShouldSayItAndOfferTheNextFreeHour),
            ("Staying_WhenEvacuatingAndARunningVmFitsNowhere_ShouldNameItBeforeLaunching", Staying_WhenEvacuatingAndARunningVmFitsNowhere_ShouldNameItBeforeLaunching),
            ("Staying_WhenAHostHoldsTheVmWithoutTheReserve_ShouldNotSayItStays", Staying_WhenAHostHoldsTheVmWithoutTheReserve_ShouldNotSayItStays),
            ("ConsoleMissing_WhenRebootingANodeWithoutHardwareConsole_ShouldWarnAtPlan", ConsoleMissing_WhenRebootingANodeWithoutHardwareConsole_ShouldWarnAtPlan),
            ("WindowsUpdating_WhenAWilcoWindowsUpdateRunsOnAVmOfTheNode_ShouldNameItAtPlan", WindowsUpdating_WhenAWilcoWindowsUpdateRunsOnAVmOfTheNode_ShouldNameItAtPlan)
        );
    }

    private static MaintenanceCheckDto Check(string code, MaintenanceCheckStatus status, string message) =>
        new() { Code = code, Label = code, Status = status, Message = message };

    private static void RecheckSeconds_WhenTheRefusalIsARunningBackupOrAnotherMaintenance_ShouldReReadElseNot()
    {
        MaintenanceCheckDto[] checks = [Check("node", MaintenanceCheckStatus.Ok, "en ligne"), Check("backups", MaintenanceCheckStatus.Blocking, "Sauvegarde en cours")];
        MaintenanceCheckDto[] load = [Check("load", MaintenanceCheckStatus.Blocking, "RAM")];

        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceFrictionRules.RecheckSeconds("Sauvegarde en cours", checks, false, 15), Is.EqualTo(15), "sauvegarde en cours : relue");
            Assert.That(MaintenanceFrictionRules.RecheckSeconds("Tous les nœuds en cours", [], true, 15), Is.EqualTo(15), "autre opération du cluster : relue");
            Assert.That(MaintenanceFrictionRules.RecheckSeconds("RAM", load, false, 15), Is.Null, "RAM : ne se lève pas seule");
            Assert.That(MaintenanceFrictionRules.RecheckSeconds(null, checks, false, 15), Is.Null, "rien de refusé : pas de relecture");
        });
    }

    private static void AfterReRead_WhenTheReturnRefusedAtPlanFitsAfterTheOtherReturns_ShouldMoveWithoutAsking() =>
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceFrictionRules.AfterReRead(new ToolItemDto { VmId = 141070, Name = "vm-test-3", Applicable = true }), Is.EqualTo(ReturnReRead.Move),
                "pve-demo3 à 74 % une fois les 12 autres revenues : ramenée sans question");
            Assert.That(MaintenanceFrictionRules.AfterReRead(new ToolItemDto { VmId = 141070, Name = "vm-test-3", Applicable = false, Reason = "RAM" }),
                Is.EqualTo(ReturnReRead.Ask), "la place manque encore : la question");
            Assert.That(MaintenanceFrictionRules.AfterReRead(null), Is.EqualTo(ReturnReRead.Gone), "déjà revenue : rien");
        });

    private static void MissingRights_WhenTheTokenLacksPowerMgmtForAReboot_ShouldRefuseAtPlanNamingTheRight()
    {
        var reboot = MaintenanceFrictionRules.RequiredRights("pve-demo2", MaintenancePlanner.UpdateEmptyNode, ceph: true);
        var evacuate = MaintenanceFrictionRules.RequiredRights("pve-demo2", MaintenanceOperations.Evacuate, ceph: true);
        var audit = new Dictionary<string, IReadOnlySet<string>> { ["/nodes/pve-demo2"] = new HashSet<string> { "Sys.Audit" }, ["/"] = new HashSet<string> { "Sys.Modify" } };
        var all = new Dictionary<string, IReadOnlySet<string>> { ["/nodes/pve-demo2"] = new HashSet<string> { "Sys.PowerMgmt" }, ["/"] = new HashSet<string> { "Sys.Modify" } };

        Assert.Multiple(() =>
        {
            Assert.That(reboot.Select(r => r.Privilege), Is.EqualTo(new[] { "Sys.PowerMgmt", "Sys.Modify" }), "redémarrage + noout");
            Assert.That(evacuate, Is.Empty, "évacuer seul : ni redémarrage ni noout");
            Assert.That(MaintenanceFrictionRules.MissingRights(reboot, audit), Does.Contain("Sys.PowerMgmt").And.Contain("/nodes/pve-demo2").And.Not.Contain("Sys.Modify"));
            Assert.That(MaintenanceFrictionRules.MissingRights(reboot, all), Is.Null, "rien ne manque");
        });
    }

    private static void NotEmptyFirst_WhenAlreadyEmptyModeOnANodeWithRunningVms_ShouldSayNotEmpty() =>
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceFrictionRules.NotEmptyFirst("pve-demo2", MaintenancePlanner.UpdateEmptyNode, false, 1, "Rien à mettre à jour"),
                Does.StartWith("pve-demo2").And.Contain("1"), "vm-windows en marche : « pas vide » d'abord");
            Assert.That(MaintenanceFrictionRules.NotEmptyFirst("pve-demo2", MaintenancePlanner.UpdateEmptyNode, false, 0, "Rien à mettre à jour"),
                Is.EqualTo("Rien à mettre à jour"), "nœud vide : la raison reste");
            Assert.That(MaintenanceFrictionRules.NotEmptyFirst("pve-demo2", MaintenancePlanner.UpdateEmptyNode | MaintenanceOperations.Evacuate, false, 1, "Rien"),
                Is.EqualTo("Rien"), "« Tout » évacue : la raison reste");
            Assert.That(MaintenanceFrictionRules.NotEmptyFirst("pve-demo2", MaintenancePlanner.UpdateEmptyNode, false, 1, null), Is.Null, "des paquets : rien à refuser");
        });

    private static void Responding_WhenTheFinalReturnCheckSeesTheVmRunningOnItsNode_ShouldLiftItsSilentWarning()
    {
        GuestSummary[] guests =
        [
            new() { DatacenterId = "dc", DatacenterName = "dc", VmId = 101, Name = "nav-f-med-1", Node = "pve-demo1", Status = "running" },
            new() { DatacenterId = "dc", DatacenterName = "dc", VmId = 102, Name = "stopped", Node = "pve-demo1", Status = "stopped" },
            new() { DatacenterId = "dc", DatacenterName = "dc", VmId = 103, Name = "away", Node = "pve-demo2", Status = "running" },
            new() { DatacenterId = "dc", DatacenterName = "dc", VmId = 104, Name = "other", Node = "pve-demo1", Status = "running" }
        ];

        Assert.That(MaintenanceFrictionRules.Responding(guests, "pve-demo1", [101, 102, 103]).Select(g => g.VmId), Is.EqualTo(new[] { 101 }));
    }

    private static void BackupLock_WhenABackupStartsDuringTheEvacuation_ShouldWaitBoundedThenMigrate()
    {
        var limit = TimeSpan.FromMinutes(30);
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceFrictionRules.BackupLock("backup", TimeSpan.FromSeconds(40), limit), Is.EqualTo(BackupLockStep.Wait), "sauvegarde en cours : attendre");
            Assert.That(MaintenanceFrictionRules.BackupLock(null, TimeSpan.FromSeconds(40), limit), Is.EqualTo(BackupLockStep.Migrate), "sauvegarde finie : migrer");
            Assert.That(MaintenanceFrictionRules.BackupLock("migrate", TimeSpan.Zero, limit), Is.EqualTo(BackupLockStep.Migrate), "autre verrou : suivi habituel");
            Assert.That(MaintenanceFrictionRules.BackupLock("backup", limit, limit), Is.EqualTo(BackupLockStep.GiveUp), "borne passée : tentée quand même");
        });
    }

    private static void WaitsForBackup_WhenOnlyARunningBackupBlocksTheStartChecks_ShouldWaitElseAsk()
    {
        static MaintenanceCheckDto Check(string code, MaintenanceCheckStatus status = MaintenanceCheckStatus.Blocking) =>
            new() { Code = code, Label = code, Status = status, Message = code };
        var stuck = MaintenancePlanner.NonMigratableCode;
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceFrictionRules.WaitsForBackup(Check(MaintenanceFrictionRules.BackupsCheckCode), 1, []), Is.True, "sauvegarde en cours : attendue");
            Assert.That(MaintenanceFrictionRules.WaitsForBackup(Check(stuck), 1, ["backup"]), Is.True, "VM verrouillée par elle : attendue, pas de question");
            Assert.That(MaintenanceFrictionRules.WaitsForBackup(Check(stuck), 0, ["backup"]), Is.False, "verrou resté sans sauvegarde : la question");
            Assert.That(MaintenanceFrictionRules.WaitsForBackup(Check(stuck), 1, ["backup", null]), Is.False, "une VM coincée pour une autre raison : la question");
            Assert.That(MaintenanceFrictionRules.WaitsForBackup(Check("quorum"), 1, []), Is.False, "autre refus : refus");
            Assert.That(MaintenanceFrictionRules.WaitsForBackup(Check(MaintenanceFrictionRules.BackupsCheckCode, MaintenanceCheckStatus.Warning), 1, []), Is.False, "rien de bloquant");
        });
    }

    private static void RetrySchedule_WhenAScheduledMaintenanceMeetsAPassingRefusal_ShouldRetryWithinTheWindow()
    {
        var runAt = new DateTimeOffset(2026, 11, 5, 1, 0, 0, TimeSpan.Zero);
        var hour = TimeSpan.FromHours(1);
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceFrictionRules.RetrySchedule(true, runAt, runAt.AddMinutes(12), hour), Is.True, "sauvegarde à 1 h : décalée");
            Assert.That(MaintenanceFrictionRules.RetrySchedule(true, runAt, runAt.AddMinutes(61), hour), Is.False, "fenêtre passée : refus");
            Assert.That(MaintenanceFrictionRules.RetrySchedule(false, runAt, runAt.AddMinutes(1), hour), Is.False, "refus durable : refus tout de suite");
            Assert.That(MaintenanceFrictionRules.RetrySchedule(true, runAt, runAt, TimeSpan.Zero), Is.False, "0 : aucun essai");
        });
    }

    private static void UpgradeUnreachable_WhenTheMirrorIsUnreachableBeforeAnyInstall_ShouldRetryWithBackoff() =>
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceFrictionRules.UpgradeUnreachable("Err:1 http://ftp.debian.org bookworm InRelease\n  Temporary failure resolving 'ftp.debian.org'"), Is.True,
                "miroir injoignable : relancée, « Passer » permis");
            Assert.That(MaintenanceFrictionRules.UpgradeUnreachable("Unpacking pve-manager (8.3.1)\nFailed to fetch http://x/y.deb"), Is.False,
                "déjà en train d'installer : jamais relancée seule");
            Assert.That(MaintenanceFrictionRules.UpgradeUnreachable("dpkg: error processing package pve-manager (--configure)"), Is.False, "paquet cassé : humain");
            Assert.That(MaintenanceFrictionRules.UpgradeBackoff(2, TimeSpan.FromSeconds(60)), Is.EqualTo(TimeSpan.FromSeconds(60)), "2ᵉ essai : la base");
            Assert.That(MaintenanceFrictionRules.UpgradeBackoff(3, TimeSpan.FromSeconds(60)), Is.EqualTo(TimeSpan.FromSeconds(120)), "3ᵉ essai : doublée");
        });

    private static void WaitBeforeForcing_WhenAWindowsVmIgnoresTheCleanStop_ShouldWaitForItsUpdates() =>
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceFrictionRules.WaitBeforeForcing("win11", TimeSpan.FromMinutes(30)), Is.True, "vm-windows : attendue avant de forcer");
            Assert.That(MaintenanceFrictionRules.WaitBeforeForcing("l26", TimeSpan.FromMinutes(30)), Is.False, "Linux : forcée comme avant");
            Assert.That(MaintenanceFrictionRules.WaitBeforeForcing(null, TimeSpan.FromMinutes(30)), Is.False, "ostype pas encore lu : comme avant");
            Assert.That(MaintenanceFrictionRules.WaitBeforeForcing("win10", TimeSpan.Zero), Is.False, "0 : pas d'attente");
        });

    private static void RebootAfterSkippedUpgrade_WhenTheUpdateWasSkippedOnUnreachableRepositories_ShouldReturnWithoutReboot() =>
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceFrictionRules.RebootAfterSkippedUpgrade(true, false), Is.False, "« Passer », rien d'installé : retour sans redémarrage");
            Assert.That(MaintenanceFrictionRules.RebootAfterSkippedUpgrade(true, null), Is.False, "liste illisible, rien d'installé : pas de redémarrage");
            Assert.That(MaintenanceFrictionRules.RebootAfterSkippedUpgrade(true, true), Is.True, "noyau installé plus tôt : redémarrage attendu");
            Assert.That(MaintenanceFrictionRules.RebootAfterSkippedUpgrade(false, false), Is.True, "mise à jour faite : décision habituelle");
        });

    private static void StuckReturn_WhenAVmCouldNotComeBackForLackOfRam_ShouldRetryBoundedThenLeaveIt()
    {
        var limit = TimeSpan.FromMinutes(5);
        var stuck = new ToolItemDto { VmId = 101, Name = "app-demo1", Applicable = false, Reason = "libre : 0 o" };
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceFrictionRules.StuckReturn(stuck, TimeSpan.FromSeconds(30), limit), Is.EqualTo(ReturnReRead.Wait), "RAM pas encore libre : attendre");
            Assert.That(MaintenanceFrictionRules.StuckReturn(stuck with { Applicable = true }, TimeSpan.FromSeconds(60), limit), Is.EqualTo(ReturnReRead.Move),
                "RAM libérée : ramenée au 2ᵉ essai");
            Assert.That(MaintenanceFrictionRules.StuckReturn(stuck with { ForceTarget = "pve-demo1" }, TimeSpan.FromSeconds(60), limit), Is.EqualTo(ReturnReRead.Ask),
                "seule la réserve refuse : la question");
            Assert.That(MaintenanceFrictionRules.StuckReturn(null, TimeSpan.FromSeconds(60), limit), Is.EqualTo(ReturnReRead.Gone), "revenue entre-temps");
            Assert.That(MaintenanceFrictionRules.StuckReturn(stuck, limit, limit), Is.EqualTo(ReturnReRead.GiveUp), "borne passée : laissée, dite");
            Assert.That(MaintenanceFrictionRules.StuckReturn(stuck, TimeSpan.Zero, TimeSpan.Zero), Is.EqualTo(ReturnReRead.GiveUp), "0 : aucun essai");
        });
    }

    private static void ReturnsAsBefore_WhenTheNodeHeldTheVmBeforeWithMoreLoad_ShouldBringItBackWithoutAsking()
    {
        const long gb = 1L << 30;
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceFrictionRules.ReturnsAsBefore(13 * gb, 10 * gb, 0, gb), Is.True, "vm-test-3 : nœud moins chargé qu'avant, revient");
            Assert.That(MaintenanceFrictionRules.ReturnsAsBefore(13 * gb, 12 * gb + gb / 2, 0, gb), Is.False, "le nœud a reçu autre chose : la question");
            Assert.That(MaintenanceFrictionRules.ReturnsAsBefore(0, 10 * gb, 0, gb), Is.False, "RAM d'avant pas lue (reprise) : la question");
            Assert.That(MaintenanceFrictionRules.ReturnsAsBefore(13 * gb, 10 * gb, 0, 0), Is.False, "RAM de la VM pas lue : la question");
        });
    }

    private static void ReturnsAsBefore_WhenTheVmUsesLessThanItsTotalRam_ShouldCountTheRamItUses()
    {
        const long gb = 1L << 30;
        Assert.Multiple(() =>
        {
            // Example: docker-demo1, 2 GB configured, 0.45 GB used; the node has freed 0.45 GB since it left.
            Assert.That(MaintenanceFrictionRules.ReturnsAsBefore(10 * gb, 10 * gb - gb * 45 / 100, gb * 45 / 100, 2 * gb), Is.True, "la RAM utilisée tient : nouvel essai, pas la question");
            Assert.That(MaintenanceFrictionRules.ReturnsAsBefore(10 * gb, 10 * gb - gb * 45 / 100, gb / 2, 2 * gb), Is.False, "un peu plus que libéré : la question");
        });
    }

    private static void RetryGap_WhenNooutCannotBeRemovedAtFirst_ShouldRetryThreeTimesThenAsk() =>
        Assert.Multiple(() =>
        {
            var first = TimeSpan.FromSeconds(20);
            Assert.That(MaintenanceFrictionRules.RetryGap(1, 3, first), Is.EqualTo(first), "1ᵉʳ refus : 2ᵉ essai après la base");
            Assert.That(MaintenanceFrictionRules.RetryGap(2, 3, first), Is.EqualTo(TimeSpan.FromSeconds(40)), "2ᵉ refus : doublée");
            Assert.That(MaintenanceFrictionRules.RetryGap(3, 3, first), Is.Null, "3ᵉ refus : l'action manuelle");
        });

    private static void WaitClockSkew_WhenOnlyMonClockSkewAppearsAfterTheReboot_ShouldWaitBoundedBeforeAsking() =>
        Assert.Multiple(() =>
        {
            var limit = TimeSpan.FromMinutes(5);
            Assert.That(MaintenanceFrictionRules.WaitClockSkew(["MON_CLOCK_SKEW"], true, TimeSpan.FromSeconds(70), limit), Is.True, "attendue seule");
            Assert.That(MaintenanceFrictionRules.WaitClockSkew(["MON_CLOCK_SKEW"], true, limit, limit), Is.False, "borne passée : la question");
            Assert.That(MaintenanceFrictionRules.WaitClockSkew(["MON_CLOCK_SKEW", "OSD_DOWN"], true, TimeSpan.Zero, limit), Is.False, "autre alerte : la question");
            Assert.That(MaintenanceFrictionRules.WaitClockSkew(["MON_CLOCK_SKEW"], false, TimeSpan.Zero, limit), Is.False, "sans redémarrage : la question");
        });

    private static void LaunchWhenClear_WhenTheOnlyRefusalIsPassing_ShouldOfferToRunOnItsOwnAfterTheClick() =>
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceFrictionRules.LaunchWhenClear("Sauvegarde de app-demo1 en cours", 15, null), Is.True, "sauvegarde : « Lancer dès la fin »");
            Assert.That(MaintenanceFrictionRules.LaunchWhenClear("Nœud hors ligne", null, null), Is.False, "refus durable : Lancer grisé");
            Assert.That(MaintenanceFrictionRules.LaunchWhenClear("Sauvegarde de app-demo1 en cours", 15, "job-1"), Is.False, "maintenance déjà en cours : rien");
            Assert.That(MaintenanceFrictionRules.LaunchWhenClear(null, null, null), Is.False, "rien de refusé : « Lancer » simple");
        });

    private static void ScheduleOverlap_WhenTheChosenHourMeetsABackupOfTheNodeVms_ShouldSayItAndOfferTheNextFreeHour()
    {
        var zone = TimeZoneInfo.Utc;
        BackupJobDto[] jobs = [new() { Id = "pbs-demo-soir", Schedule = "21:00", Selection = BackupSelection.All }];
        var at = new DateTimeOffset(2026, 11, 5, 20, 30, 0, TimeSpan.Zero);
        var (overlaps, free) = MaintenanceBackupRules.ScheduleOverlap(jobs, at, TimeSpan.FromHours(2), zone);
        var (none, _) = MaintenanceBackupRules.ScheduleOverlap(jobs, at.AddHours(2), TimeSpan.FromHours(2), zone);
        Assert.Multiple(() =>
        {
            Assert.That(overlaps.Select(o => o.At.Hour), Is.EqualTo(new[] { 21 }), "pbs-demo-soir à 21 h pendant la maintenance : dite");
            Assert.That(free, Is.EqualTo(new DateTimeOffset(2026, 11, 5, 22, 0, 0, TimeSpan.Zero)), "heure libre suivante : 22:00");
            Assert.That(none, Is.Empty, "22:30 : rien à dire");
        });
    }

    private static void Staying_WhenAHostHoldsTheVmWithoutTheReserve_ShouldNotSayItStays()
    {
        var pin = new MaintenanceGuestDto { VmId = 141057, Name = "pin", Status = "running", Blocker = MaintenanceBlocker.NoRoom, ForceTarget = "pve-demo2" };
        var evacuate = MaintenanceOperations.Prepare | MaintenanceOperations.Evacuate;
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceFrictionRules.Staying([pin], evacuate, false), Is.Empty, "le passage la tente (comme l'étape du plan) : pas « resteront »");
            Assert.That(MaintenanceStuckRules.Tried(true, MaintenanceBlocker.NoRoom, "pve-demo2"), Is.True, "hôte qui la tient : tentée");
            Assert.That(MaintenanceStuckRules.Tried(true, MaintenanceBlocker.NoRoom, null), Is.False, "aucun hôte : refusée, elle reste");
            Assert.That(MaintenanceStuckRules.Tried(false, MaintenanceBlocker.NoRoom, "pve-demo2"), Is.False, "arrêtée : rien");
            Assert.That(MaintenanceStuckRules.Tried(true, MaintenanceBlocker.Locked, "pve-demo2"), Is.False, "verrouillée : la raison n'est pas la RAM");
        });
    }

    private static void Staying_WhenEvacuatingAndARunningVmFitsNowhere_ShouldNameItBeforeLaunching()
    {
        var windows = new MaintenanceGuestDto { VmId = 120, Name = "vm-windows", Status = "running", Blocker = MaintenanceBlocker.NoRoom };
        var evacuate = MaintenanceOperations.Prepare | MaintenanceOperations.Evacuate;
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceFrictionRules.Staying([windows], evacuate, false), Is.EqualTo(new[] { "vm-windows (120)" }), "Évacuer : restera, dit avant");
            Assert.That(MaintenanceFrictionRules.Staying([windows with { ShutdownChosen = true }], evacuate, false), Is.Empty, "éteinte par choix : pas « restera »");
            Assert.That(MaintenanceFrictionRules.Staying([windows], evacuate | MaintenanceOperations.Reboot, false), Is.Empty, "redémarrage : refus tant que rien n'est choisi");
            Assert.That(MaintenanceFrictionRules.Staying([windows with { StayChosen = true }], evacuate | MaintenanceOperations.Reboot, false), Is.EqualTo(new[] { "vm-windows (120)" }),
                "laissée par choix : dite");
        });
    }

    private static void ConsoleMissing_WhenRebootingANodeWithoutHardwareConsole_ShouldWarnAtPlan() =>
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceFrictionRules.ConsoleMissing(MaintenanceOperations.Reboot, false), Is.True, "redémarrage sans iDRAC saisi : dit au plan");
            Assert.That(MaintenanceFrictionRules.ConsoleMissing(MaintenanceOperations.Shutdown, false), Is.True, "arrêt : dit aussi");
            Assert.That(MaintenanceFrictionRules.ConsoleMissing(MaintenanceOperations.Reboot, true), Is.False, "console saisie : rien");
            Assert.That(MaintenanceFrictionRules.ConsoleMissing(MaintenanceOperations.Evacuate, false), Is.False, "le nœud ne s'arrête pas : rien");
        });

    private static void WindowsUpdating_WhenAWilcoWindowsUpdateRunsOnAVmOfTheNode_ShouldNameItAtPlan()
    {
        GuestSummary Vm(int id, string name, string os) =>
            new() { DatacenterId = "lab", DatacenterName = "Labo", VmId = id, Name = name, Node = "pve-demo2", Status = "running", OsType = os };
        var onNode = new[] { Vm(120, "vm-windows", "win11"), Vm(101, "app-demo1", "l26") };
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceFrictionRules.WindowsUpdating(onNode, [AppLinks.Guest("lab", 120)], "lab"), Is.EqualTo(new[] { "vm-windows (120)" }), "mise à jour en cours : dit au plan");
            Assert.That(MaintenanceFrictionRules.WindowsUpdating(onNode, [AppLinks.Guest("lab", 101)], "lab"), Is.Empty, "Linux : pas une mise à jour Windows");
            Assert.That(MaintenanceFrictionRules.WindowsUpdating(onNode, [null], "lab"), Is.Empty, "aucun job sur ces VM : rien");
        });
    }

    // VM carried by the node before, refused on return (20% reserve) → retried on its own, then the question.
    private static readonly ToolItemDto RefusedAsBefore = new() { VmId = 212, Name = "web-demo2-restauree", Applicable = false, ForceTarget = "pve-demo3", ForcePercent = 81, Reason = "réserve" };

    [Test]
    public void AsBeforeRefused_WhenTheReserveStillRefusesAVmTheNodeHeldBefore_ShouldRetryThenAskNeverFailSilently() =>
        Assert.Multiple(() =>
        {
            var limit = TimeSpan.FromMinutes(5);
            Assert.That(MaintenanceFrictionRules.AsBeforeRefused(RefusedAsBefore, TimeSpan.FromSeconds(30), limit), Is.EqualTo(ReturnReRead.Move), "borne en cours : réessayée");
            Assert.That(MaintenanceFrictionRules.AsBeforeRefused(RefusedAsBefore, limit, limit), Is.EqualTo(ReturnReRead.Ask), "borne passée, réserve seule : la question");
            Assert.That(MaintenanceFrictionRules.AsBeforeRefused(RefusedAsBefore, TimeSpan.Zero, TimeSpan.Zero), Is.EqualTo(ReturnReRead.Ask), "0 min : la question tout de suite");
            Assert.That(MaintenanceFrictionRules.AsBeforeRefused(RefusedAsBefore with { ForceTarget = null }, TimeSpan.FromSeconds(30), limit), Is.EqualTo(ReturnReRead.Wait),
                "RAM physique pas libre : attendre sans essayer");
            Assert.That(MaintenanceFrictionRules.AsBeforeRefused(RefusedAsBefore with { ForceTarget = null }, limit, limit), Is.EqualTo(ReturnReRead.GiveUp),
                "RAM physique, borne passée : laissée, dite (aucune question sans geste possible)");
            Assert.That(MaintenanceFrictionRules.AsBeforeRefused(null, TimeSpan.FromSeconds(30), limit), Is.EqualTo(ReturnReRead.Gone), "revenue entre-temps");
        });

    [Test]
    public async Task RetryAsBeforeAsync_WhenTheReserveRefusesEveryTry_ShouldWaitTheWholeWindowThenAsk()
    {
        var time = new StepTime(new DateTimeOffset(2026, 11, 7, 17, 36, 0, TimeSpan.Zero));
        var start = time.GetUtcNow();
        var tries = new List<TimeSpan>();
        var waits = 0;

        var (verdict, item) = await MaintenanceFrictionRules.RetryAsBeforeAsync(RefusedAsBefore,
            _ =>
            {
                tries.Add(time.GetUtcNow() - start);
                return Task.FromResult(false);
            },
            () => Task.FromResult<ToolItemDto?>(RefusedAsBefore with { ForcePercent = 82 }),
            () =>
            {
                waits++;
                return Task.CompletedTask;
            },
            time, start, TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(30), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(verdict, Is.EqualTo(ReturnReRead.Ask), "jamais un échec muet : la question « Ramener quand même ? »");
            Assert.That(item.ForcePercent, Is.EqualTo(82), "la question montre la RAM relue");
            Assert.That(tries[0], Is.EqualTo(TimeSpan.Zero), "1er essai tout de suite");
            Assert.That(time.GetUtcNow() - start, Is.GreaterThanOrEqualTo(TimeSpan.FromMinutes(5)), "la borne de 5 min court vraiment (pas 0 s)");
            Assert.That(tries, Has.Count.EqualTo(10), "un essai toutes les 30 s pendant 5 min");
            Assert.That(waits, Is.EqualTo(1), "l'attente dite une fois");
        });
    }

    [Test]
    public async Task RetryAsBeforeAsync_WhenTheRamFreesDuringTheWindow_ShouldBringItBackWithoutAsking()
    {
        var time = new StepTime(new DateTimeOffset(2026, 11, 7, 17, 36, 0, TimeSpan.Zero));
        var start = time.GetUtcNow();
        var tries = 0;

        var (verdict, _) = await MaintenanceFrictionRules.RetryAsBeforeAsync(RefusedAsBefore, _ => Task.FromResult(++tries == 3),
            () => Task.FromResult<ToolItemDto?>(RefusedAsBefore), () => Task.CompletedTask, time, start, TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(30),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(verdict, Is.EqualTo(ReturnReRead.Move), "ramenée au 3ᵉ essai, sans question");
            Assert.That(time.GetUtcNow() - start, Is.EqualTo(TimeSpan.FromMinutes(1)), "après deux pauses de 30 s");
        });
    }

    /// <summary>Test clock: each wait moves the time forward by its duration and returns immediately.</summary>
    private sealed class StepTime(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _Now = start;

        public override DateTimeOffset GetUtcNow() => _Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _Now += dueTime;
            _ = Task.Run(() => callback(state));
            return new NoTimer();
        }

        private sealed class NoTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
