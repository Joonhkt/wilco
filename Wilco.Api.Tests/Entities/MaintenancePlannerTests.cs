using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Pure rules of the "Node maintenance" wizard: dependencies, presets, title, update mode, load, Ceph, plan.</summary>
[TestFixture]
public sealed class MaintenancePlannerTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ShutDownNames_WhenResumedAfterVmsWereShutDown_ShouldCountThemWithThoseStillToStop", ShutDownNames_WhenResumedAfterVmsWereShutDown_ShouldCountThemWithThoseStillToStop),
            ("Plan_WhenRecoveringAfterAnInterruptedMaintenance_ShouldSayItRestartsTheVmsLeftShutDown", Plan_WhenRecoveringAfterAnInterruptedMaintenance_ShouldSayItRestartsTheVmsLeftShutDown),
            ("Normalize_WhenOnlyShutDownVmsWait_ShouldKeepRecoverAndPlanTheirRestart", Normalize_WhenOnlyShutDownVmsWait_ShouldKeepRecoverAndPlanTheirRestart),
            ("PowerSentAt_WhenTheRebootOrShutdownStepSucceeded_ShouldGiveItsTimeSoTheResumeDoesNotResendIt (false)", () => PowerSentAt_WhenTheRebootOrShutdownStepSucceeded_ShouldGiveItsTimeSoTheResumeDoesNotResendIt(false)),
            ("PowerSentAt_WhenTheRebootOrShutdownStepSucceeded_ShouldGiveItsTimeSoTheResumeDoesNotResendIt (true)", () => PowerSentAt_WhenTheRebootOrShutdownStepSucceeded_ShouldGiveItsTimeSoTheResumeDoesNotResendIt(true)),
            ("Targets_ShouldCountGuestsAlreadyThereArrivalsAndTheRamAddedByRunningOnes", Targets_ShouldCountGuestsAlreadyThereArrivalsAndTheRamAddedByRunningOnes),
            ("ReturnLoad_ShouldAddTheRamOfRunningVmsComingBackAndIgnoreThoseLeftWhereTheyAre", ReturnLoad_ShouldAddTheRamOfRunningVmsComingBackAndIgnoreThoseLeftWhereTheyAre),
            ("Plan_ShouldStartWithTheChecksAndFollowTheOrderOfTheOperations", Plan_ShouldStartWithTheChecksAndFollowTheOrderOfTheOperations),
            ("Validator_ShouldRefuseUnknownValuesNoOperationAndOutOfRangeParallelism", Validator_ShouldRefuseUnknownValuesNoOperationAndOutOfRangeParallelism),
            ("ConsoleUpgradeAllowed_WhenTheIdentityIsAToken_ShouldRefuseEvenForRootAtPam", ConsoleUpgradeAllowed_WhenTheIdentityIsAToken_ShouldRefuseEvenForRootAtPam),
            ("LaunchedMoves_WhenTheJobStoppedWhileFollowingMigrations_ShouldGiveTheGuestsToRecordForTheReturn", LaunchedMoves_WhenTheJobStoppedWhileFollowingMigrations_ShouldGiveTheGuestsToRecordForTheReturn),
            ("Targets_WhenAHostIsExcluded_ShouldListItInPlaceMarkedExcludedWithNothingArriving", Targets_WhenAHostIsExcluded_ShouldListItInPlaceMarkedExcludedWithNothingArriving),
            ("LoadFits_ShouldCountOnlyTheOtherOnlineNodesMinusTheirReserve", LoadFits_ShouldCountOnlyTheOtherOnlineNodesMinusTheirReserve),
            ("Blocking_ShouldOnlySuspendWhenTheNextOperationsDependOnIt", Blocking_ShouldOnlySuspendWhenTheNextOperationsDependOnIt),
            ("ManualActions_WhenGuestsAreUnderHaAndTheUpdateIsByHand_ShouldListHaMaintenanceUpdateAndHaExit", ManualActions_WhenGuestsAreUnderHaAndTheUpdateIsByHand_ShouldListHaMaintenanceUpdateAndHaExit),
            ("CephPrecheck_WhenOnlyHarmlessAlertsRemain_ShouldWarnWithoutBlocking", CephPrecheck_WhenOnlyHarmlessAlertsRemain_ShouldWarnWithoutBlocking),
            ("Targets_WhenAHostIsFullAndReceivesNothing_ShouldListItGreyedWithItsRam", Targets_WhenAHostIsFullAndReceivesNothing_ShouldListItGreyedWithItsRam),
            ("UpdateMode_ShouldKeepTheRequestedModeWhenAvailableElseTheFirstAvailable", UpdateMode_ShouldKeepTheRequestedModeWhenAvailableElseTheFirstAvailable),
            ("CephSettled_ShouldWaitForAllOsdsCleanPgsAndNoNewAlert", CephSettled_ShouldWaitForAllOsdsCleanPgsAndNoNewAlert),
            ("HaMoves_WhenAnHaGuestStaysInThePlan_ShouldSayTheHaMovesItAnyway", HaMoves_WhenAnHaGuestStaysInThePlan_ShouldSayTheHaMovesItAnyway),
            ("HaBlocked_WhenLocalCdMountedOnAnHaGuest_ShouldLeaveTheChoiceToTheWizard", HaBlocked_WhenLocalCdMountedOnAnHaGuest_ShouldLeaveTheChoiceToTheWizard),
            ("Plan_WhenReturningAfterAShutdown_ShouldExitTheHaMaintenanceLeftAndRemoveTheNooutLeft", Plan_WhenReturningAfterAShutdown_ShouldExitTheHaMaintenanceLeftAndRemoveTheNooutLeft),
            ("NothingToUpdate_ShouldRefuseOnlyAnUpToDateNodeWithoutForcedReboot (0, false, MaintenanceRebootMode.IfRequired, false, true)", () => NothingToUpdate_ShouldRefuseOnlyAnUpToDateNodeWithoutForcedReboot(0, false, MaintenanceRebootMode.IfRequired, false, true)),
            ("NothingToUpdate_ShouldRefuseOnlyAnUpToDateNodeWithoutForcedReboot (3, false, MaintenanceRebootMode.IfRequired, false, false)", () => NothingToUpdate_ShouldRefuseOnlyAnUpToDateNodeWithoutForcedReboot(3, false, MaintenanceRebootMode.IfRequired, false, false)),
            ("NothingToUpdate_ShouldRefuseOnlyAnUpToDateNodeWithoutForcedReboot (0, true, MaintenanceRebootMode.IfRequired, false, false)", () => NothingToUpdate_ShouldRefuseOnlyAnUpToDateNodeWithoutForcedReboot(0, true, MaintenanceRebootMode.IfRequired, false, false)),
            ("NothingToUpdate_ShouldRefuseOnlyAnUpToDateNodeWithoutForcedReboot (0, false, MaintenanceRebootMode.Always, false, false)", () => NothingToUpdate_ShouldRefuseOnlyAnUpToDateNodeWithoutForcedReboot(0, false, MaintenanceRebootMode.Always, false, false)),
            ("NothingToUpdate_ShouldRefuseOnlyAnUpToDateNodeWithoutForcedReboot (0, false, MaintenanceRebootMode.IfRequired, true, false)", () => NothingToUpdate_ShouldRefuseOnlyAnUpToDateNodeWithoutForcedReboot(0, false, MaintenanceRebootMode.IfRequired, true, false)),
            ("NothingToEvacuate_ShouldRefuseOnlyAnEvacuationAloneOnAnEmptyNode", NothingToEvacuate_ShouldRefuseOnlyAnEvacuationAloneOnAnEmptyNode),
            ("NothingToEvacuate_WhenNoGuestLeaves_ShouldRefuseButKeepAStuckRunningVm", NothingToEvacuate_WhenNoGuestLeaves_ShouldRefuseButKeepAStuckRunningVm),
            ("NothingToReturn_ShouldRefuseOnlyARecoverWithNothingToBringBack", NothingToReturn_ShouldRefuseOnlyARecoverWithNothingToBringBack),
            ("PresetLit_WhenTheEvacuationWasAdded_ShouldLightTheEffectivePreset", PresetLit_WhenTheEvacuationWasAdded_ShouldLightTheEffectivePreset),
            ("Normalize_WhenShutdownOnBusyNode_ShouldAddEvacuateThenControlAndHaExitForThePowerOn", Normalize_WhenShutdownOnBusyNode_ShouldAddEvacuateThenControlAndHaExitForThePowerOn),
            ("EvacuateSummary_WhenSomeGuestsStay_ShouldCountThemInsteadOfSayingEmpty", EvacuateSummary_WhenSomeGuestsStay_ShouldCountThemInsteadOfSayingEmpty),
            ("Plan_WhenTheNodeGoesDown_ShouldAnnounceTheGuardBeforeTheUpdateAndTheReboot", Plan_WhenTheNodeGoesDown_ShouldAnnounceTheGuardBeforeTheUpdateAndTheReboot),
            ("WithExcluded_WhenHostsAreExcluded_ShouldAddThemWithTheirReasonAndKeepKnownReasons", WithExcluded_WhenHostsAreExcluded_ShouldAddThemWithTheirReasonAndKeepKnownReasons),
            ("Plan_WhenShuttingDown_ShouldSayTheJobWaitsForThePowerOn", Plan_WhenShuttingDown_ShouldSayTheJobWaitsForThePowerOn),
            ("Title_ShouldNameTheVisibleOperationsInOrder", Title_ShouldNameTheVisibleOperationsInOrder),
            ("Verbs_ShouldKeepTheGestureOperationsInOrder", Verbs_ShouldKeepTheGestureOperationsInOrder),
            ("CephPrecheck_WhenPgsAreNotCleanAndTheNodeGoesDown_ShouldBlock", CephPrecheck_WhenPgsAreNotCleanAndTheNodeGoesDown_ShouldBlock),
            ("ManualSent_WhenAnImposedOperationIsMarkedByHand_ShouldSendItAsByHand", ManualSent_WhenAnImposedOperationIsMarkedByHand_ShouldSendItAsByHand),
            ("StaysRunningOnNode_ShouldExcludeMigratedChosenToStopAndHaMovedGuests", StaysRunningOnNode_ShouldExcludeMigratedChosenToStopAndHaMovedGuests),
            ("FocusColumns_WhenEvacuating_ShouldKeepTheEvacuationThenTheHaMaintenanceOnly", FocusColumns_WhenEvacuating_ShouldKeepTheEvacuationThenTheHaMaintenanceOnly),
            ("Normalize_WhenShutdownWithEverythingElse_ShouldKeepWhatComesAfterTheShutdown", Normalize_WhenShutdownWithEverythingElse_ShouldKeepWhatComesAfterTheShutdown),
            ("Request_WhenShutdownWithoutReboot_ShouldPass", Request_WhenShutdownWithoutReboot_ShouldPass),
            ("UnavailableTargets_ShouldListNodesInMaintenanceOrHaMaintenanceButNeverTheSource", UnavailableTargets_ShouldListNodesInMaintenanceOrHaMaintenanceButNeverTheSource),
            ("StuckNames_WhenManyGuests_ShouldLimitTheNamesAndNeverRepeatAReason", StuckNames_WhenManyGuests_ShouldLimitTheNamesAndNeverRepeatAReason),
            ("StuckByReason_WhenGuestsShareAReason_ShouldGroupThemAndNeverCutAName", StuckByReason_WhenGuestsShareAReason_ShouldGroupThemAndNeverCutAName),
            ("StuckByReason_WhenAReasonIsEmpty_ShouldSayNoReasonWasGiven", StuckByReason_WhenAReasonIsEmpty_ShouldSayNoReasonWasGiven),
            ("LocalResourceLabel_ShouldSayTheKindOfDeviceAndKeepTheProxmoxId", LocalResourceLabel_ShouldSayTheKindOfDeviceAndKeepTheProxmoxId),
            ("ReasonOrRaw_WhenThePlanGivesNoReason_ShouldFallBackOnTheRawProxmoxConstraints", ReasonOrRaw_WhenThePlanGivesNoReason_ShouldFallBackOnTheRawProxmoxConstraints),
            ("MovingCount_WhenGuestsAreMigratableHaMovedOrStuck_ShouldGiveOneCountForEverySummary", MovingCount_WhenGuestsAreMigratableHaMovedOrStuck_ShouldGiveOneCountForEverySummary),
            ("Normalize_WhenTheEvacuationShutsVmsDownWithoutReturn_ShouldAddTheReturn", Normalize_WhenTheEvacuationShutsVmsDownWithoutReturn_ShouldAddTheReturn),
            ("Plan_WhenTheNodeIsAlreadyInHaMaintenance_ShouldLeaveIt", Plan_WhenTheNodeIsAlreadyInHaMaintenance_ShouldLeaveIt),
            ("Plan_WhenControllingWithoutNooutAndOneVmToRestart_ShouldNotPromiseNooutAndShouldAgree", Plan_WhenControllingWithoutNooutAndOneVmToRestart_ShouldNotPromiseNooutAndShouldAgree),
            ("Columns_WhenListed_ShouldShareOneColumnBetweenRebootAndShutdown", Columns_WhenListed_ShouldShareOneColumnBetweenRebootAndShutdown),
            ("FlowCurve_ShouldGoFromTheMiddleToEachRowOrBack", FlowCurve_ShouldGoFromTheMiddleToEachRowOrBack),
            ("NextNodeToUpdate_WhenStoppingANodeBreaksQuorumOrNoneNeedsReboot_ShouldBeNull", NextNodeToUpdate_WhenStoppingANodeBreaksQuorumOrNoneNeedsReboot_ShouldBeNull),
            ("Normalize_WhenUpdatingANodeThatStillRunsGuests_ShouldAddTheEvacuationAndTheReturn", Normalize_WhenUpdatingANodeThatStillRunsGuests_ShouldAddTheEvacuationAndTheReturn),
            ("Plan_WhenNooutWasAlreadySet_ShouldLeaveItSet", Plan_WhenNooutWasAlreadySet_ShouldLeaveItSet),
            ("ConcurrencyCheck_WhenAnotherNodeOfTheClusterIsInMaintenance_ShouldBlockNamingIt", ConcurrencyCheck_WhenAnotherNodeOfTheClusterIsInMaintenance_ShouldBlockNamingIt),
            ("DownGuard_WhenQuorumAndCephHold_ShouldPassSayingBoth", DownGuard_WhenQuorumAndCephHold_ShouldPassSayingBoth),
            ("DownGuard_WhenCephIsAskedBeforeTheStop_ShouldBlockOnARefusalAndNeverOnAnUnreadAnswer", DownGuard_WhenCephIsAskedBeforeTheStop_ShouldBlockOnARefusalAndNeverOnAnUnreadAnswer),
            ("UpdateMode_WhenTheSshKeyIsAvailable_ShouldPreferIt", UpdateMode_WhenTheSshKeyIsAvailable_ShouldPreferIt),
            ("All_WhenListed_ShouldIncludeHaMaintenanceAndHaExitButNotShutdown", All_WhenListed_ShouldIncludeHaMaintenanceAndHaExitButNotShutdown),
            ("ClusterRebootHeading_ShouldNameTheToolOpenedByRebootFromTheDatacenter", ClusterRebootHeading_ShouldNameTheToolOpenedByRebootFromTheDatacenter),
            ("ClusterBreadcrumbHeading_ShouldNameTheWholeClusterWizardWhateverThePreset", ClusterBreadcrumbHeading_ShouldNameTheWholeClusterWizardWhateverThePreset),
            ("Normalize_WhenTheNodeIsAlreadyEmpty_ShouldNotForceAnEvacuation", Normalize_WhenTheNodeIsAlreadyEmpty_ShouldNotForceAnEvacuation),
            ("Normalize_WhenPreparing_ShouldAlwaysControlAtTheEnd", Normalize_WhenPreparing_ShouldAlwaysControlAtTheEnd),
            ("Normalize_WhenHaMaintenanceWithoutHaExit_ShouldAddHaExit", Normalize_WhenHaMaintenanceWithoutHaExit_ShouldAddHaExit),
            ("Normalize_WhenRebootAndShutdown_ShouldKeepShutdown", Normalize_WhenRebootAndShutdown_ShouldKeepShutdown),
            ("ConcurrencyCheck_WhenOnlyThisNodeOrNoneIsInMaintenance_ShouldPass", ConcurrencyCheck_WhenOnlyThisNodeOrNoneIsInMaintenance_ShouldPass),
            ("ConcurrencyCheck_WhenThisNodeMaintenanceIsSuspendedAtPreview_ShouldCountAsRunning", ConcurrencyCheck_WhenThisNodeMaintenanceIsSuspendedAtPreview_ShouldCountAsRunning),
            ("DownGuard_WhenCephWasPresentButIsNowUnreadable_ShouldBlockRatherThanRebootBlind", DownGuard_WhenCephWasPresentButIsNowUnreadable_ShouldBlockRatherThanRebootBlind),
            ("ManualActions_WhenTheSshKeyExists_ShouldLeaveOnlyAnUpdateByHand", ManualActions_WhenTheSshKeyExists_ShouldLeaveOnlyAnUpdateByHand),
            ("Plan_WhenTheHaMovesGuestsThePlanLeaves_ShouldSaySo", Plan_WhenTheHaMovesGuestsThePlanLeaves_ShouldSaySo),
            ("UnknownTargets_WhenOnlineNodesHaveNoRam_ShouldNameThemExceptTheSourceAndOfflineOnes", UnknownTargets_WhenOnlineNodesHaveNoRam_ShouldNameThemExceptTheSourceAndOfflineOnes),
            ("Order_WhenListed_ShouldPlaceHaMaintenanceAfterEvacuateAndHaExitBetweenControlAndReturn", Order_WhenListed_ShouldPlaceHaMaintenanceAfterEvacuateAndHaExitBetweenControlAndReturn),
            ("Normalize_ShouldKeepReturnOnlyWhenGuestsWaitOrLeave (0, false, false)", () => Normalize_ShouldKeepReturnOnlyWhenGuestsWaitOrLeave(0, false, false)),
            ("Normalize_ShouldKeepReturnOnlyWhenGuestsWaitOrLeave (2, false, true)", () => Normalize_ShouldKeepReturnOnlyWhenGuestsWaitOrLeave(2, false, true)),
            ("Normalize_ShouldKeepReturnOnlyWhenGuestsWaitOrLeave (0, true, true)", () => Normalize_ShouldKeepReturnOnlyWhenGuestsWaitOrLeave(0, true, true)),
            ("RebootModeFor_WhenAnotherPresetFollowsReboot_ShouldDropTheForcedAlways", RebootModeFor_WhenAnotherPresetFollowsReboot_ShouldDropTheForcedAlways),
            ("PresetSelected_WhenTheWizardUnchecksHaMaintenance_ShouldKeepEachPresetAloneSelected", PresetSelected_WhenTheWizardUnchecksHaMaintenance_ShouldKeepEachPresetAloneSelected),
            ("Normalize_WhenUpdatePresetOnABusyNode_ShouldEvacuateUpdateAndReturn", Normalize_WhenUpdatePresetOnABusyNode_ShouldEvacuateUpdateAndReturn),
            ("Normalize_WhenNoVmIsShutDown_ShouldLeaveTheReturnUnchecked", Normalize_WhenNoVmIsShutDown_ShouldLeaveTheReturnUnchecked),
            ("CephPrecheck_WhenAPgIsOnlyDeepScrubbing_ShouldNotBlock", CephPrecheck_WhenAPgIsOnlyDeepScrubbing_ShouldNotBlock),
            ("DownGuard_WhenAnOsdWentDownSinceTheChecks_ShouldBlock", DownGuard_WhenAnOsdWentDownSinceTheChecks_ShouldBlock),
            ("NextNodeToUpdate_WhenSeveralNeedReboot_ShouldPickTheOneWithFewestGuests", NextNodeToUpdate_WhenSeveralNeedReboot_ShouldPickTheOneWithFewestGuests),
            ("FocusColumns_WhenReturning_ShouldKeepControlHaExitAndReturn", FocusColumns_WhenReturning_ShouldKeepControlHaExitAndReturn),
            ("Normalize_ShouldDropUnknownFlags", Normalize_ShouldDropUnknownFlags),
            ("WizardPath_ShouldEscapeTheNodeAndKeepThePreset", WizardPath_ShouldEscapeTheNodeAndKeepThePreset),
            ("LegacyEvacuatePath_ShouldOpenTheMaintenanceWizardInEvacuateMode", LegacyEvacuatePath_ShouldOpenTheMaintenanceWizardInEvacuateMode),
            ("CephPrecheck_WhenAnOsdIsAlreadyDown_ShouldBlock", CephPrecheck_WhenAnOsdIsAlreadyDown_ShouldBlock),
            ("Request_WhenRebootAndShutdown_ShouldFail", Request_WhenRebootAndShutdown_ShouldFail),
            ("""TokenUser_ShouldKeepTheAccountWithoutTheTokenName ("wilco@pve!wilco", "wilco@pve")""", () => TokenUser_ShouldKeepTheAccountWithoutTheTokenName("wilco@pve!wilco", "wilco@pve")),
            ("""TokenUser_ShouldKeepTheAccountWithoutTheTokenName (" root@pam!x ", "root@pam")""", () => TokenUser_ShouldKeepTheAccountWithoutTheTokenName(" root@pam!x ", "root@pam")),
            ("""TokenUser_ShouldKeepTheAccountWithoutTheTokenName ("root@pam", "root@pam")""", () => TokenUser_ShouldKeepTheAccountWithoutTheTokenName("root@pam", "root@pam")),
            ("""TokenUser_ShouldKeepTheAccountWithoutTheTokenName (null, "")""", () => TokenUser_ShouldKeepTheAccountWithoutTheTokenName(null, "")),
            ("FrisePerRow_WhenMoreThanTenPositions_ShouldWrapAtTen (9, 9)", () => FrisePerRow_WhenMoreThanTenPositions_ShouldWrapAtTen(9, 9)),
            ("FrisePerRow_WhenMoreThanTenPositions_ShouldWrapAtTen (10, 10)", () => FrisePerRow_WhenMoreThanTenPositions_ShouldWrapAtTen(10, 10)),
            ("FrisePerRow_WhenMoreThanTenPositions_ShouldWrapAtTen (14, 10)", () => FrisePerRow_WhenMoreThanTenPositions_ShouldWrapAtTen(14, 10)),
            ("FrisePerRow_WhenMoreThanTenPositions_ShouldWrapAtTen (0, 1)", () => FrisePerRow_WhenMoreThanTenPositions_ShouldWrapAtTen(0, 1)),
            ("FriseGroups_WhenTheWholeFrise_ShouldListPrepareAndAfterUnderTheirStageAndKeepTheOthersAlone", FriseGroups_WhenTheWholeFrise_ShouldListPrepareAndAfterUnderTheirStageAndKeepTheOthersAlone),
            ("FriseGroups_WhenAPresetIsChosen_ShouldLightTheStagesOfItsOperationsOnly", FriseGroups_WhenAPresetIsChosen_ShouldLightTheStagesOfItsOperationsOnly),
            ("FriseGroups_WhenAToolOrTheHostBackupNarrowsTheFrise_ShouldDropTheEmptyStages", FriseGroups_WhenAToolOrTheHostBackupNarrowsTheFrise_ShouldDropTheEmptyStages),
            ("NeedsEmptyNode_WhenTheNodeGoesDown_ShouldBeTrue (MaintenanceOperations.Shutdown, true)", () => NeedsEmptyNode_WhenTheNodeGoesDown_ShouldBeTrue(MaintenanceOperations.Shutdown, true)),
            ("NeedsEmptyNode_WhenTheNodeGoesDown_ShouldBeTrue (MaintenanceOperations.Reboot, true)", () => NeedsEmptyNode_WhenTheNodeGoesDown_ShouldBeTrue(MaintenanceOperations.Reboot, true)),
            ("NeedsEmptyNode_WhenTheNodeGoesDown_ShouldBeTrue (MaintenanceOperations.Update, true)", () => NeedsEmptyNode_WhenTheNodeGoesDown_ShouldBeTrue(MaintenanceOperations.Update, true)),
            ("NeedsEmptyNode_WhenTheNodeGoesDown_ShouldBeTrue (MaintenanceOperations.HaMaintenance | MaintenanceOperations.Evacuate, false)", () => NeedsEmptyNode_WhenTheNodeGoesDown_ShouldBeTrue(MaintenanceOperations.HaMaintenance | MaintenanceOperations.Evacuate, false)),
            ("NodeGoesDown_WhenUpdatingInPlace_ShouldKeepTheNodeUpAndDropTheDownOnlyTexts", NodeGoesDown_WhenUpdatingInPlace_ShouldKeepTheNodeUpAndDropTheDownOnlyTexts),
            ("NothingToUpdate_WhenUpdatingInPlace_ShouldNotPointToTheHiddenRebootSetting", NothingToUpdate_WhenUpdatingInPlace_ShouldNotPointToTheHiddenRebootSetting),
            ("Plan_WhenACdIsEjectedBeforeMigrating_ShouldListTheEjectStep", Plan_WhenACdIsEjectedBeforeMigrating_ShouldListTheEjectStep),
            ("HaExitAsked_WhenTheNodeIsOrWillBeInHaMaintenance_ShouldAskForTheCommand (MaintenanceOperations.HaMaintenance | MaintenanceOperations.HaExit, true, false, true)", () => HaExitAsked_WhenTheNodeIsOrWillBeInHaMaintenance_ShouldAskForTheCommand(MaintenanceOperations.HaMaintenance | MaintenanceOperations.HaExit, true, false, true)),
            ("HaExitAsked_WhenTheNodeIsOrWillBeInHaMaintenance_ShouldAskForTheCommand (MaintenanceOperations.HaMaintenance | MaintenanceOperations.HaExit, true, true, false)", () => HaExitAsked_WhenTheNodeIsOrWillBeInHaMaintenance_ShouldAskForTheCommand(MaintenanceOperations.HaMaintenance | MaintenanceOperations.HaExit, true, true, false)),
            ("HaExitAsked_WhenTheNodeIsOrWillBeInHaMaintenance_ShouldAskForTheCommand (MaintenanceOperations.HaMaintenance | MaintenanceOperations.HaExit, false, false, false)", () => HaExitAsked_WhenTheNodeIsOrWillBeInHaMaintenance_ShouldAskForTheCommand(MaintenanceOperations.HaMaintenance | MaintenanceOperations.HaExit, false, false, false)),
            ("HaExitAsked_WhenTheNodeIsOrWillBeInHaMaintenance_ShouldAskForTheCommand (MaintenanceOperations.HaExit, false, true, true)", () => HaExitAsked_WhenTheNodeIsOrWillBeInHaMaintenance_ShouldAskForTheCommand(MaintenanceOperations.HaExit, false, true, true)),
            ("HaExitAsked_WhenTheNodeIsOrWillBeInHaMaintenance_ShouldAskForTheCommand (MaintenanceOperations.HaExit, true, false, false)", () => HaExitAsked_WhenTheNodeIsOrWillBeInHaMaintenance_ShouldAskForTheCommand(MaintenanceOperations.HaExit, true, false, false)),
            ("""WizardNode_WhenReadingAnOrigin_ShouldGiveTheChosenNode ("/tools?dc=dc1&tool=maintenance&choice=pve-node-03", "pve-node-03")""", () => WizardNode_WhenReadingAnOrigin_ShouldGiveTheChosenNode("/tools?dc=dc1&tool=maintenance&choice=pve-node-03", "pve-node-03")),
            ("""WizardNode_WhenReadingAnOrigin_ShouldGiveTheChosenNode ("/tools?dc=dc%201&tool=maintenance&choice=pve%20x&ops=return", "pve x")""", () => WizardNode_WhenReadingAnOrigin_ShouldGiveTheChosenNode("/tools?dc=dc%201&tool=maintenance&choice=pve%20x&ops=return", "pve x")),
            ("""WizardNode_WhenReadingAnOrigin_ShouldGiveTheChosenNode ("/tools?dc=dc1&tool=maintenance", null)""", () => WizardNode_WhenReadingAnOrigin_ShouldGiveTheChosenNode("/tools?dc=dc1&tool=maintenance", null)),
            ("WizardNode_WhenReadingAnOrigin_ShouldGiveTheChosenNode (null, null)", () => WizardNode_WhenReadingAnOrigin_ShouldGiveTheChosenNode(null, null)),
            ("""Preset_ShouldMapNamesToOperations ("all", MaintenanceOperations.All)""", () => Preset_ShouldMapNamesToOperations("all", MaintenanceOperations.All)),
            ("""Preset_ShouldMapNamesToOperations (" Evacuate ", MaintenanceOperations.Evacuate)""", () => Preset_ShouldMapNamesToOperations(" Evacuate ", MaintenanceOperations.Evacuate)),
            ("""Preset_ShouldMapNamesToOperations ("update", MaintenanceOperations.Prepare | MaintenanceOperations.HaMaintenance | MaintenanceOperations.BackupHost | MaintenanceOperations.Update | MaintenanceOperations.Reboot | MaintenanceOperations.Control | MaintenanceOperations.HaExit)""", () => Preset_ShouldMapNamesToOperations("update", MaintenanceOperations.Prepare | MaintenanceOperations.HaMaintenance | MaintenanceOperations.BackupHost | MaintenanceOperations.Update | MaintenanceOperations.Reboot
                        | MaintenanceOperations.Control | MaintenanceOperations.HaExit)),
            ("""Preset_ShouldMapNamesToOperations ("RETURN", MaintenanceOperations.Control | MaintenanceOperations.HaExit | MaintenanceOperations.Return)""", () => Preset_ShouldMapNamesToOperations("RETURN", MaintenanceOperations.Control | MaintenanceOperations.HaExit | MaintenanceOperations.Return)),
            ("""Preset_ShouldMapNamesToOperations ("reboot", MaintenanceOperations.Prepare | MaintenanceOperations.HaMaintenance | MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot | MaintenanceOperations.Control | MaintenanceOperations.HaExit | MaintenanceOperations.Return)""", () => Preset_ShouldMapNamesToOperations("reboot", MaintenanceOperations.Prepare | MaintenanceOperations.HaMaintenance | MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot
                        | MaintenanceOperations.Control | MaintenanceOperations.HaExit | MaintenanceOperations.Return)),
            ("""Preset_ShouldMapNamesToOperations ("shutdown", MaintenanceOperations.Prepare | MaintenanceOperations.HaMaintenance | MaintenanceOperations.Evacuate | MaintenanceOperations.Shutdown | MaintenanceOperations.Control | MaintenanceOperations.HaExit | MaintenanceOperations.Return)""", () => Preset_ShouldMapNamesToOperations("shutdown", MaintenanceOperations.Prepare | MaintenanceOperations.HaMaintenance | MaintenanceOperations.Evacuate
                          | MaintenanceOperations.Shutdown | MaintenanceOperations.Control | MaintenanceOperations.HaExit | MaintenanceOperations.Return)),
            ("QuorumCheck_ShouldOnlyBlockWhenTheNodeGoesDownAndTheQuorumWouldBeLost (true, true, MaintenanceCheckStatus.Blocking)", () => QuorumCheck_ShouldOnlyBlockWhenTheNodeGoesDownAndTheQuorumWouldBeLost(true, true, MaintenanceCheckStatus.Blocking)),
            ("QuorumCheck_ShouldOnlyBlockWhenTheNodeGoesDownAndTheQuorumWouldBeLost (true, false, MaintenanceCheckStatus.Info)", () => QuorumCheck_ShouldOnlyBlockWhenTheNodeGoesDownAndTheQuorumWouldBeLost(true, false, MaintenanceCheckStatus.Info)),
            ("QuorumCheck_ShouldOnlyBlockWhenTheNodeGoesDownAndTheQuorumWouldBeLost (null, true, MaintenanceCheckStatus.Warning)", () => QuorumCheck_ShouldOnlyBlockWhenTheNodeGoesDownAndTheQuorumWouldBeLost(null, true, MaintenanceCheckStatus.Warning)),
            ("QuorumCheck_ShouldOnlyBlockWhenTheNodeGoesDownAndTheQuorumWouldBeLost (false, true, MaintenanceCheckStatus.Ok)", () => QuorumCheck_ShouldOnlyBlockWhenTheNodeGoesDownAndTheQuorumWouldBeLost(false, true, MaintenanceCheckStatus.Ok)),
            ("DownGuard_WhenAnotherNodeWentDownAndTheQuorumWouldBeLost_ShouldBlockEvenWithoutCeph", DownGuard_WhenAnotherNodeWentDownAndTheQuorumWouldBeLost_ShouldBlockEvenWithoutCeph),
            ("DownGuard_WhenTheQuorumIsUnknown_ShouldBlockWhereThePlanOnlyWarns", DownGuard_WhenTheQuorumIsUnknown_ShouldBlockWhereThePlanOnlyWarns),
            ("Targets_WhenNothingMoves_ShouldBeEmpty", Targets_WhenNothingMoves_ShouldBeEmpty),
            ("""AllPresetLabel_WhenUpdatesArePendingOrNot_ShouldNameWhatTheNodeWillDo (true, "Mettre à jour puis redémarrer")""", () => AllPresetLabel_WhenUpdatesArePendingOrNot_ShouldNameWhatTheNodeWillDo(true, "Mettre à jour puis redémarrer")),
            ("""AllPresetLabel_WhenUpdatesArePendingOrNot_ShouldNameWhatTheNodeWillDo (false, "Tout")""", () => AllPresetLabel_WhenUpdatesArePendingOrNot_ShouldNameWhatTheNodeWillDo(false, "Tout")),
            ("RebootModeFor_WhenThePresetIsReboot_ShouldAlwaysReboot (MaintenanceRebootMode.IfRequired)", () => RebootModeFor_WhenThePresetIsReboot_ShouldAlwaysReboot(MaintenanceRebootMode.IfRequired)),
            ("RebootModeFor_WhenThePresetIsReboot_ShouldAlwaysReboot (MaintenanceRebootMode.Never)", () => RebootModeFor_WhenThePresetIsReboot_ShouldAlwaysReboot(MaintenanceRebootMode.Never)),
            ("RebootModeFor_WhenThePresetIsReboot_ShouldAlwaysReboot (MaintenanceRebootMode.Always)", () => RebootModeFor_WhenThePresetIsReboot_ShouldAlwaysReboot(MaintenanceRebootMode.Always)),
            ("Preset_WhenAbsentOrUnknown_ShouldBeNull (null)", () => Preset_WhenAbsentOrUnknown_ShouldBeNull(null)),
            ("""Preset_WhenAbsentOrUnknown_ShouldBeNull ("")""", () => Preset_WhenAbsentOrUnknown_ShouldBeNull("")),
            ("""Preset_WhenAbsentOrUnknown_ShouldBeNull ("tout")""", () => Preset_WhenAbsentOrUnknown_ShouldBeNull("tout")));

        void PowerSentAt_WhenTheRebootOrShutdownStepSucceeded_ShouldGiveItsTimeSoTheResumeDoesNotResendIt(bool shutdown)
        {
            // Resume after Reboot or Stop, the node was restarted a 2nd time; the resume now only waits for its return.
            var sent = new DateTimeOffset(2026, 10, 18, 1, 12, 0, TimeSpan.Zero);
            var label = string.Format(System.Globalization.CultureInfo.CurrentCulture, shutdown ? Messages.Maintenance_Step_NodeShutdown : Messages.Maintenance_Step_Reboot,
                "pve1");
            var job = new JobDto
            {
                Id = "j1", Tool = ToolIds.Maintenance, Title = "Maintenance de pve1", DatacenterId = "dc", DatacenterName = "DC", RequestedBy = "a@x.example",
                State = JobState.Interrupted,
                Steps =
                [
                    new JobStepDto { Index = 0, Label = label, State = JobState.Ok, StartedAt = sent.AddSeconds(-2), EndedAt = sent },
                    new JobStepDto { Index = 1, Label = "Attendre le retour de pve1", State = JobState.Cancelled }
                ]
            };

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceResume.PowerSentAt(job, "pve1", shutdown), Is.EqualTo(sent));
                Assert.That(MaintenanceResume.PowerSentAt(job, "pve2", shutdown), Is.Null, "autre nœud");
                Assert.That(MaintenanceResume.PowerSentAt(job with { Steps = [job.Steps[0] with { State = JobState.Error }] }, "pve1", shutdown), Is.Null,
                    "envoi en échec : à refaire");
            });
        }

        void ShutDownNames_WhenResumedAfterVmsWereShutDown_ShouldCountThemWithThoseStillToStop()
        {
            // 3 VMs stopped, Resume: the check only named one (the only per-VM choice).
            var already = MaintenancePlanner.AlreadyShutDown([(102, "ve2-b"), (103, "vf2-c1"), (102, "ve2-b"), (107, "rallumée")], new HashSet<int> { 102, 103 });
            Assert.Multiple(() =>
            {
                Assert.That(already, Is.EqualTo(new Dictionary<int, string> { [102] = "ve2-b", [103] = "vf2-c1" }), "encore arrêtées, une fois chacune");
                Assert.That(MaintenancePlanner.ShutDownNames([(141050, "vm-test-3"), (103, "vf2-c1")], already),
                    Is.EqualTo(new[] { "ve2-b (102)", "vf2-c1 (103)", "vm-test-3 (141050)" }));
            });
        }

        void ReturnLoad_ShouldAddTheRamOfRunningVmsComingBackAndIgnoreThoseLeftWhereTheyAre()
        {
            var (arriving, added) = MaintenancePlanner.ReturnLoad([(4L << 30, true, false), (2L << 30, true, true), (8L << 30, false, false)]);

            Assert.Multiple(() =>
            {
                Assert.That(arriving, Is.EqualTo(2), "la VM laissée où elle est ne revient pas");
                Assert.That(added, Is.EqualTo(4L << 30), "seule la VM en marche qui revient ajoute de la RAM");
            });
        }

        void Targets_ShouldCountGuestsAlreadyThereArrivalsAndTheRamAddedByRunningOnes()
        {
            const long gib = 1L << 30;
            var nodes = new[]
            {
                new MaintenanceNodeLoad("n1", true, 40 * gib, 64 * gib), new MaintenanceNodeLoad("n2", true, 10 * gib, 64 * gib),
                new MaintenanceNodeLoad("n3", true, 20 * gib, 64 * gib), new MaintenanceNodeLoad("n4", true, 5 * gib, 64 * gib)
            };
            var guests = new[]
            {
                Guest(1, "n2", "running"), Guest(2, "n2", "running"), Guest(3, "n2", "stopped"), Guest(4, "n2", "stopped", template: true),
                Guest(5, "n3", "running"), Guest(6, "n1", "running")
            };

            var targets = MaintenancePlanner.Targets("n1", nodes, guests, [("n3", 4 * gib, true), ("n2", 8 * gib, true), ("n2", 16 * gib, false)]);

            Assert.Multiple(() =>
            {
                Assert.That(targets.Select(t => t.Node), Is.EqualTo(new[] { "n2", "n3" }), "par nom, n4 ne reçoit rien");
                Assert.That((targets[0].Running, targets[0].Stopped, targets[0].Arriving), Is.EqualTo((2, 1, 2)), "template exclu");
                Assert.That(targets[0].MemAdded, Is.EqualTo(8 * gib), "une VM arrêtée n'ajoute pas de RAM");
                Assert.That((targets[0].MemUsed, targets[0].MemTotal), Is.EqualTo((10 * gib, 64 * gib)));
                Assert.That((targets[1].Running, targets[1].Arriving, targets[1].MemAdded), Is.EqualTo((1, 1, 4 * gib)));
            });
        }

        void Plan_ShouldStartWithTheChecksAndFollowTheOrderOfTheOperations()
        {
            var facts = new MaintenanceFacts(CephPresent: true, CephNooutAlready: false, HaManaged: true, Migratable: 4, ToShutdown: 1, PendingReturn: 0,
                MaintenanceUpdateMode.Console, MaintenanceRebootMode.IfRequired, RebootRequired: true, KernelUpdatePending: false, Parallelism: 2);

            var plan = MaintenancePlanner.Plan("pve-node-02", MaintenanceOperations.All, facts);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Select(p => p.Label), Is.EqualTo(new[]
                {
                    Messages.Maintenance_Op_Checks, Messages.Maintenance_Op_Prepare, Messages.Maintenance_Op_Evacuate, Messages.Maintenance_Op_HaMaintenance,
                    Messages.Maintenance_Op_BackupHost, Messages.Maintenance_Op_Update, Messages.Maintenance_Op_Reboot, Messages.Maintenance_Op_Control, Messages.Maintenance_Op_HaExit,
                    Messages.Maintenance_Op_Return
                }));
                Assert.That(plan[1].Actions, Is.EqualTo(new[] { Messages.Maintenance_Plan_NooutSet }), "Préparer : noout seulement");
                Assert.That(plan[3].Actions.Single(), Does.Contain("node-maintenance enable pve-node-02"));
                Assert.That(plan[5].Actions, Has.Member(Messages.Maintenance_Plan_UpdateConsole));
                Assert.That(plan[7].Actions, Has.Member(Messages.Maintenance_Plan_NooutUnset), "noout posé ici : retiré au contrôle");
                Assert.That(plan[7].Actions, Has.None.Contains("node-maintenance"), "la sortie HA est sa propre sous-tâche");
                Assert.That(plan[8].Actions.Single(), Does.Contain("node-maintenance disable pve-node-02"));
                Assert.That(plan[9].Actions, Has.Some.Contains("4"), "les VM évacuées reviennent");
            });
        }

        void Validator_ShouldRefuseUnknownValuesNoOperationAndOutOfRangeParallelism()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest(), 10), Is.Null);
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { Operations = MaintenanceOperations.None }, 10),
                    Is.EqualTo(Messages.Maintenance_NoOperation));
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { Reboot = (MaintenanceRebootMode)42 }, 10),
                    Is.EqualTo(Messages.Maintenance_Validation_Unknown));
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { UpdateMode = (MaintenanceUpdateMode)9 }, 10),
                    Is.EqualTo(Messages.Maintenance_Validation_Unknown));
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { Operations = (MaintenanceOperations)1024 }, 10),
                    Is.EqualTo(Messages.Maintenance_Validation_Unknown));
                // Chosen packages: in place only, and names alone.
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { Operations = MaintenancePlanner.UpdateOnly, UpdateInPlace = true, Packages = ["openssl"] }, 10), Is.Null);
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { Operations = MaintenancePlanner.UpdateOnly, Packages = ["openssl"] }, 10), Is.Not.Null);
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { Operations = MaintenancePlanner.UpdateOnly, UpdateInPlace = true, Packages = ["openssl;reboot"] }, 10), Is.Not.Null);
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { Parallelism = 11 }, 10), Is.Not.Null);
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { Parallelism = -1 }, 10), Is.Not.Null);
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { Parallelism = 0 }, 10), Is.Null, "0 : la valeur proposée par défaut");
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { LocalDiskParallelism = 9 }, 10), Is.Not.Null, "au-delà du maximum des disques locaux");
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { LocalDiskParallelism = -1 }, 10), Is.Not.Null);
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { LocalDiskParallelism = 3 }, 10), Is.Null);
            });
        }

        void ConsoleUpgradeAllowed_WhenTheIdentityIsAToken_ShouldRefuseEvenForRootAtPam()
        {
            (string? authId, bool allowed)[] table =
            [
                ("root@pam", true),
                (" root@pam ", true),
                ("root@pam!wilco", false),
                ("root@pam!", false),
                ("wilco@pve!wilco", false),
                ("admin@pam!wilco", false),
                ("root@pve!wilco", false),
                ("root@pve", false),
                ("", false),
                (null, false),
            ];
            var fautes = new List<string>();
            foreach (var (authId, allowed) in table)
                try { ConsoleUpgradeAllowed_WhenTheIdentityIsAToken_ShouldRefuseEvenForRootAtPamCas(authId, allowed); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({authId}, {allowed}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void LaunchedMoves_WhenTheJobStoppedWhileFollowingMigrations_ShouldGiveTheGuestsToRecordForTheReturn()
        {
            // API restarted during the evacuation: the ongoing migrations finished without the job; the resume no longer saw them, "Bring back" forgot them.
            var job = new JobDto
            {
                Id = "j1", Tool = ToolIds.Maintenance, Title = "Maintenance de pve1", DatacenterId = "dc", DatacenterName = "DC", RequestedBy = "a@x.example",
                State = JobState.Interrupted,
                Steps =
                [
                    new JobStepDto { Index = 0, Label = "web (101) pve1 → pve2", State = JobState.Ok, Upid = "UPID:pve1:01:02:6ADAB75C:qmigrate:101:c@pve!c:" },
                    new JobStepDto { Index = 1, Label = "db (104) pve1 → pve2", State = JobState.Error, Upid = "UPID:pve1:01:02:6ADAB75C:qmigrate:104:c@pve!c:" },
                    new JobStepDto { Index = 2, Label = "ct (105) pve1 → pve2", State = JobState.Cancelled, Upid = "UPID:pve1:01:02:6ADAB75C:vzmigrate:105:c@pve!c:" },
                    new JobStepDto { Index = 3, Label = "dns (200) pve1 → pve2", State = JobState.Error },
                    new JobStepDto { Index = 4, Label = "back (300) pve2 → pve1", State = JobState.Error, Upid = "UPID:pve2:01:02:6ADAB75C:qmigrate:300:c@pve!c:" },
                    new JobStepDto { Index = 5, Label = "Sauvegarde", State = JobState.Error, Upid = "UPID:pve1:01:02:6ADAB75C:vzdump:106:c@pve!c:" }
                ]
            };

            Assert.That(MaintenanceResume.LaunchedMoves(job, "pve1"), Is.EqualTo(new[] { 104, 105 }),
                "aboutie : déjà notée ; sans tâche : rien de parti ; autre nœud ou autre geste : ignorés");
        }

        void Targets_WhenAHostIsExcluded_ShouldListItInPlaceMarkedExcludedWithNothingArriving()
        {
            const long gib = 1L << 30;
            var nodes = new[]
            {
                new MaintenanceNodeLoad("n1", true, 40 * gib, 64 * gib), new MaintenanceNodeLoad("n2", true, 10 * gib, 64 * gib),
                new MaintenanceNodeLoad("n3", true, 20 * gib, 64 * gib), new MaintenanceNodeLoad("n4", false, 0, 64 * gib)
            };
            var guests = new[] { Guest(1, "n3", "running"), Guest(2, "n3", "stopped") };

            // n3 excluded (a residual arrival towards it is ignored), n4 offline and n1 (evacuated) ignored.
            var targets = MaintenancePlanner.Targets("n1", nodes, guests, [("n2", 4 * gib, true), ("n3", 2 * gib, true)], ["n3", "n4", "n1"]);

            Assert.Multiple(() =>
            {
                Assert.That(targets.Select(t => t.Node), Is.EqualTo(new[] { "n2", "n3" }), "par nom, l'exclu à sa place");
                Assert.That(targets[0].Excluded, Is.False);
                Assert.That((targets[1].Excluded, targets[1].Arriving, targets[1].MemAdded), Is.EqualTo((true, 0, 0L)));
                Assert.That((targets[1].Running, targets[1].Stopped, targets[1].MemUsed), Is.EqualTo((1, 1, 20 * gib)), "ce qu'il porte déjà");
            });
        }

        void LoadFits_ShouldCountOnlyTheOtherOnlineNodesMinusTheirReserve()
        {
            const long gib = 1L << 30;
            MaintenanceNodeLoad[] nodes =
            [
                new("n1", true, 60 * gib, 100 * gib), // 90 - 60 = 30 GiB of room with a 10% reserve
                new("n2", true, 95 * gib, 100 * gib), // above the reserve: 0
                new("n3", false, 0, 100 * gib), // offline
                new("n4", true, 0, 100 * gib) // the emptied node itself
            ];

            var fits = MaintenancePlanner.LoadFits(nodes, "n4", 30 * gib, 10);
            var tooMuch = MaintenancePlanner.LoadFits(nodes, "n4", 30 * gib + 1, 10);

            Assert.Multiple(() =>
            {
                Assert.That(fits, Is.EqualTo((true, 30 * gib, 30 * gib)));
                Assert.That(tooMuch.Fits, Is.False);
            });
        }

        void Blocking_ShouldOnlySuspendWhenTheNextOperationsDependOnIt()
        {
            (MaintenanceOperations operation, MaintenanceOperations operations, bool blocking)[] table =
            [
                (MaintenanceOperations.Evacuate, MaintenanceOperations.All, true),
                (MaintenanceOperations.Evacuate, MaintenanceOperations.Evacuate, false),
                (MaintenanceOperations.Evacuate, MaintenanceOperations.Evacuate | MaintenanceOperations.Return, false),
                (MaintenanceOperations.Evacuate, MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot, true),
                (MaintenanceOperations.Return, MaintenanceOperations.All, false),
                (MaintenanceOperations.Update, MaintenanceOperations.All, true),
                (MaintenanceOperations.Prepare, MaintenanceOperations.Prepare | MaintenanceOperations.Control, true),
            ];
            var fautes = new List<string>();
            foreach (var (operation, operations, blocking) in table)
                try { Blocking_ShouldOnlySuspendWhenTheNextOperationsDependOnItCas(operation, operations, blocking); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({operation}, {operations}, {blocking}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void ManualActions_WhenGuestsAreUnderHaAndTheUpdateIsByHand_ShouldListHaMaintenanceUpdateAndHaExit()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.ManualActions(MaintenanceOperations.All, haManaged: true, MaintenanceUpdateMode.Manual),
                    Is.EqualTo(new[] { MaintenanceOperations.HaMaintenance, MaintenanceOperations.Update, MaintenanceOperations.HaExit }));
                Assert.That(MaintenancePlanner.ManualActions(MaintenanceOperations.All, haManaged: false, MaintenanceUpdateMode.Semaphore), Is.Empty);
                Assert.That(MaintenancePlanner.ManualActions(MaintenanceOperations.All, haManaged: true, MaintenanceUpdateMode.Semaphore),
                    Is.EqualTo(new[] { MaintenanceOperations.HaMaintenance, MaintenanceOperations.HaExit }));
                Assert.That(MaintenancePlanner.ManualActions(MaintenanceOperations.All, haManaged: true, MaintenanceUpdateMode.Semaphore, haMaintenanceAlready: true),
                    Is.Empty, "déjà en maintenance HA : rien à poser, laissée à la fin");
                Assert.That(MaintenancePlanner.ManualActions(MaintenancePlanner.ReturnOnly, haManaged: false, MaintenanceUpdateMode.Semaphore, haMaintenanceAlready: true),
                    Is.EqualTo(new[] { MaintenanceOperations.HaExit }), "après un arrêt : la maintenance HA laissée est levée");
                Assert.That(MaintenancePlanner.ManualActions(MaintenanceOperations.Evacuate, haManaged: true, MaintenanceUpdateMode.Manual), Is.Empty,
                    "« Évacuer seulement » : ni maintenance HA ni mise à jour");
            });
        }

        void CephPrecheck_WhenOnlyHarmlessAlertsRemain_ShouldWarnWithoutBlocking()
        {
            CephCheckDto[] checks =
            [
                new() { Code = "OSDMAP_FLAGS", Message = "noout flag(s) set" },
                new() { Code = "POOL_TOO_FEW_PGS", Message = "1 pools have too few placement groups" },
                new() { Code = "RECENT_CRASH", Message = "1 daemons have recently crashed", Muted = true }
            ];

            var (status, message) = MaintenancePlanner.CephPrecheck("HEALTH_WARN", checks, Pgs(("active+clean", 161)), Osds(12, 12), true);
            var (healthy, _) = MaintenancePlanner.CephPrecheck("HEALTH_OK", [checks[0]], Pgs(("active+clean", 161)), Osds(12, 12), true);

            Assert.Multiple(() =>
            {
                Assert.That(status, Is.EqualTo(MaintenanceCheckStatus.Info), "alertes déjà là : une info, la référence du contrôle final");
                Assert.That(message, Does.Contain("POOL_TOO_FEW_PGS").And.Not.Contain("OSDMAP_FLAGS").And.Not.Contain("RECENT_CRASH"));
                Assert.That(healthy, Is.EqualTo(MaintenanceCheckStatus.Ok), "noout posé n'est pas un problème");
            });
        }

        void Targets_WhenAHostIsFullAndReceivesNothing_ShouldListItGreyedWithItsRam()
        {
            // The full host (pve1 at 86%) did not appear in "Where the VMs go".
            const long gib = 1L << 30;
            var nodes = new[]
            {
                new MaintenanceNodeLoad("n1", true, 10 * gib, 64 * gib), new MaintenanceNodeLoad("pve1", true, 55 * gib, 64 * gib),
                new MaintenanceNodeLoad("n3", true, 10 * gib, 64 * gib), new MaintenanceNodeLoad("off", false, 0, 64 * gib)
            };

            var targets = MaintenancePlanner.Targets("n1", nodes, [], [("n3", 2 * gib, true)], idle: ["n1", "pve1", "n3", "off"]);

            Assert.Multiple(() =>
            {
                Assert.That(targets.Select(t => (t.Node, t.Idle)), Is.EqualTo(new[] { ("n3", false), ("pve1", true) }),
                    "ni le nœud évacué, ni un hôte hors ligne, ni un hôte qui reçoit");
                Assert.That((targets[1].Arriving, targets[1].MemUsed), Is.EqualTo((0, 55 * gib)));
            });
        }

        void UpdateMode_ShouldKeepTheRequestedModeWhenAvailableElseTheFirstAvailable()
        {
            IReadOnlyCollection<MaintenanceUpdateModeDto> modes =
            [
                new() { Mode = MaintenanceUpdateMode.Semaphore, Available = false },
                new() { Mode = MaintenanceUpdateMode.Console, Available = true },
                new() { Mode = MaintenanceUpdateMode.Manual, Available = true }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.UpdateMode(null, modes), Is.EqualTo(MaintenanceUpdateMode.Console), "premier disponible");
                Assert.That(MaintenancePlanner.UpdateMode(MaintenanceUpdateMode.Manual, modes), Is.EqualTo(MaintenanceUpdateMode.Manual));
                Assert.That(MaintenancePlanner.UpdateMode(MaintenanceUpdateMode.Semaphore, modes), Is.EqualTo(MaintenanceUpdateMode.Console), "indisponible : repli");
                Assert.That(MaintenancePlanner.UpdateMode(null, []), Is.EqualTo(MaintenanceUpdateMode.Manual), "toujours possible à la main");
            });
        }

        void CephSettled_ShouldWaitForAllOsdsCleanPgsAndNoNewAlert()
        {
            var baseline = MaintenancePlanner.Baseline([new CephCheckDto { Code = "POOL_TOO_FEW_PGS", Message = "x" }]);
            CephCheckDto[] same = [new() { Code = "POOL_TOO_FEW_PGS", Message = "x" }, new() { Code = "OSDMAP_FLAGS", Message = "noout" }];
            CephCheckDto[] fresh = [.. same, new() { Code = "SLOW_OPS", Message = "slow ops" }];
            var clean = Pgs(("active+clean", 161));

            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.CephSettled(same, clean, Osds(12, 12), baseline).Healthy, Is.True);
                Assert.That(MaintenancePlanner.CephSettled(same, clean, Osds(12, 8), baseline).Healthy, Is.False, "OSD du nœud pas encore revenus");
                Assert.That(MaintenancePlanner.CephSettled(same, Pgs(("active+clean", 107), ("active+undersized+degraded", 54)), Osds(12, 12), baseline).Healthy,
                    Is.False);
                Assert.That(MaintenancePlanner.CephSettled(fresh, clean, Osds(12, 12), baseline), Is.EqualTo((false,
                    string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Ceph_NewAlerts, ObjectList.Block(["SLOW_OPS"])))));
            });
        }

        void HaBlocked_WhenLocalCdMountedOnAnHaGuest_ShouldLeaveTheChoiceToTheWizard()
        {
            const MaintenanceOperations withHa = MaintenanceOperations.HaMaintenance | MaintenanceOperations.Evacuate;
            string[] iso = ["local:iso/debian.iso"];

            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.HaMoves("started", false, withHa, false, MaintenancePlanner.HaBlocked(0, iso, ejectChosen: false)), Is.False,
                    "CD local : la HA échouerait, la VM reste proposée « Retirer le CD »");
                Assert.That(MaintenancePlanner.HaBlocked(0, iso, ejectChosen: true), Is.False, "CD retiré : plus rien ne la bloque");
                Assert.That(MaintenancePlanner.HaBlocked(1, [], ejectChosen: false), Is.True, "snapshot sur disque local");
                Assert.That(MaintenancePlanner.HaBlocked(0, [], ejectChosen: false), Is.False);
            });
        }

        void HaMoves_WhenAnHaGuestStaysInThePlan_ShouldSayTheHaMovesItAnyway()
        {
            const MaintenanceOperations withHa = MaintenanceOperations.HaMaintenance | MaintenanceOperations.Evacuate;

            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.HaMoves("started", false, withHa, false), Is.True, "hôtes exclus : la HA ne les suit pas");
                Assert.That(MaintenancePlanner.HaMoves("stopped", false, withHa, false), Is.True);
                Assert.That(MaintenancePlanner.HaMoves("started", true, withHa, false), Is.False, "le plan la déplace déjà");
                Assert.That(MaintenancePlanner.HaMoves(null, false, withHa, false), Is.False, "hors HA : elle reste");
                Assert.That(MaintenancePlanner.HaMoves("ignored", false, withHa, false), Is.False);
                Assert.That(MaintenancePlanner.HaMoves("started", false, MaintenanceOperations.Evacuate, false), Is.False, "sans maintenance HA");
                Assert.That(MaintenancePlanner.HaMoves("started", false, withHa, true), Is.False, "déjà en maintenance HA");
                Assert.That(MaintenancePlanner.HaMoves("started", false, withHa, false, blocked: true), Is.False, "snapshot sur un disque local : la HA échouerait aussi");
            });
        }

        void Plan_WhenReturningAfterAShutdown_ShouldExitTheHaMaintenanceLeftAndRemoveTheNooutLeft()
        {
            var facts = new MaintenanceFacts(true, true, true, 0, 0, 3, MaintenanceUpdateMode.Manual, MaintenanceRebootMode.IfRequired, false, false, 1,
                HaMaintenanceAlready: true, NooutSetByUnfinishedMaintenance: true);

            var plan = MaintenancePlanner.Plan("n1", MaintenancePlanner.ReturnOnly, facts);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Select(p => p.Operation), Is.EqualTo(new[]
                {
                    MaintenanceOperations.None, MaintenanceOperations.Control, MaintenanceOperations.HaExit, MaintenanceOperations.Return
                }));
                Assert.That(plan[1].Actions, Has.Member(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Plan_NooutLeftover, "n1")));
                Assert.That(plan[2].Actions.Single(), Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Plan_HaDisable, "n1")));
            });
        }

        void NothingToEvacuate_ShouldRefuseOnlyAnEvacuationAloneOnAnEmptyNode()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.NothingToEvacuate("n1", MaintenancePlanner.EvacuateOnly, 0), Does.Contain("n1"), "nœud vide, évacuer seul");
                Assert.That(MaintenancePlanner.NothingToEvacuate("n1", MaintenancePlanner.EvacuateOnly, 2), Is.Null, "des VM à évacuer");
                Assert.That(MaintenancePlanner.NothingToEvacuate("n1", MaintenanceOperations.All, 0), Is.Null, "mise à jour et redémarrage voulus : le nœud vide convient");
            });
        }

        void NothingToEvacuate_WhenNoGuestLeaves_ShouldRefuseButKeepAStuckRunningVm()
        {
            var stopped = new MaintenanceGuestDto { VmId = 1, Name = "a", Status = "stopped" };
            var stuck = new MaintenanceGuestDto { VmId = 2, Name = "b", Status = "running" };
            var kept = new MaintenanceGuestDto { VmId = 3, Name = "c", Status = "running", StayChosen = true };
            var leaving = new MaintenanceGuestDto { VmId = 4, Name = "d", Status = "running", Migratable = true };
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.GuestsLeaving([stopped, kept]), Is.Zero, "éteinte laissée, en marche laissée par choix");
                Assert.That(MaintenancePlanner.GuestsLeaving([stopped, stuck]), Is.EqualTo(1), "en marche bloquée : sa question reste à poser");
                Assert.That(MaintenancePlanner.GuestsLeaving([stopped, leaving]), Is.EqualTo(1));
                Assert.That(MaintenancePlanner.NothingToEvacuate("n1", MaintenancePlanner.EvacuateOnly, 2, 0), Does.Contain("n1").And.Not.Contain("n'a ni VM"), "2 VM qui restent");
                Assert.That(MaintenancePlanner.NothingToEvacuate("n1", MaintenancePlanner.EvacuateOnly, 2, 1), Is.Null);
                Assert.That(MaintenancePlanner.NothingToEvacuate("n1", MaintenanceOperations.All, 2, 0), Is.Null, "évacuation combinée à la mise à jour");
            });
        }

        void NothingToReturn_ShouldRefuseOnlyARecoverWithNothingToBringBack()
        {
            var asked = MaintenancePlanner.ReturnOnly;
            var effective = MaintenancePlanner.Normalize(asked, nodeEmpty: true, pendingReturn: 0).Operations;
            var withReturn = MaintenancePlanner.Normalize(asked, nodeEmpty: true, pendingReturn: 1).Operations;
            var interrupted = MaintenancePlanner.Normalize(asked, nodeEmpty: true, pendingReturn: 0, shutDownNoted: 2).Operations;
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.NothingToReturn("n1", asked, effective, false), Does.Contain("n1"), "rien à ramener");
                Assert.That(MaintenancePlanner.NothingToReturn("n1", asked, withReturn, false), Is.Null, "une VM évacuée attend");
                Assert.That(MaintenancePlanner.NothingToReturn("n1", asked, interrupted, false), Is.Null, "VM restées éteintes : « Récupérer » les rallume");
                Assert.That(MaintenancePlanner.NothingToReturn("n1", asked, effective, true), Is.Null, "nœud en maintenance HA : il en sort");
                Assert.That(MaintenancePlanner.NothingToReturn("n1", MaintenanceOperations.All, MaintenanceOperations.All, false), Is.Null);
            });
        }

        void PresetLit_WhenTheEvacuationWasAdded_ShouldLightTheEffectivePreset()
        {
            var presets = new[] { MaintenanceOperations.All, MaintenancePlanner.UpdateEmptyNode, MaintenancePlanner.EvacuateOnly };
            var emptyNodePreset = MaintenancePlanner.UpdateEmptyNode;
            var added = MaintenancePlanner.Normalize(emptyNodePreset, nodeEmpty: false, pendingReturn: 0).Operations;
            Assert.Multiple(() =>
            {
                Assert.That(presets.Where(p => MaintenancePlanner.PresetLit(emptyNodePreset, added, p)), Is.EqualTo(new[] { MaintenanceOperations.All }), "nœud chargé : le cycle complet");
                Assert.That(presets.Where(p => MaintenancePlanner.PresetLit(emptyNodePreset, emptyNodePreset, p)), Is.EqualTo(new[] { emptyNodePreset }), "rien d'ajouté");
                Assert.That(presets.Where(p => MaintenancePlanner.PresetLit(MaintenancePlanner.EvacuateOnly, MaintenancePlanner.EvacuateOnly | MaintenanceOperations.Return, p)),
                    Is.EqualTo(new[] { MaintenancePlanner.EvacuateOnly }), "le retour ajouté après « Évacuer » ne déplace pas l'allumage");
            });
        }

        void NothingToUpdate_ShouldRefuseOnlyAnUpToDateNodeWithoutForcedReboot(int packages, bool rebootRequired, MaintenanceRebootMode reboot, bool firmware,
        bool refused)
        {
            var updates = new NodeUpdatesDto
            {
                Node = "n1", Online = true, RebootRequired = rebootRequired,
                Packages = Enumerable.Range(0, packages).Select(i => new PackageUpdateDto { Package = $"p{i}" }).ToList()
            };

            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.NothingToUpdate("n1", MaintenancePlanner.UpdateEmptyNode, reboot, updates, firmware) is not null, Is.EqualTo(refused));
                Assert.That(MaintenancePlanner.NothingToUpdate("n1", MaintenanceOperations.Evacuate, reboot, updates, firmware), Is.Null, "pas de mise à jour cochée");
                Assert.That(MaintenancePlanner.NothingToUpdate("n1", MaintenancePlanner.UpdateEmptyNode, reboot, updates with { Error = "illisible" }, firmware), Is.Null);
            });
        }

        void Normalize_WhenShutdownOnBusyNode_ShouldAddEvacuateThenControlAndHaExitForThePowerOn()
        {
            var requested = MaintenanceOperations.Prepare | MaintenanceOperations.HaMaintenance | MaintenanceOperations.Shutdown;

            var (operations, adjustments) = MaintenancePlanner.Normalize(requested, nodeEmpty: false, pendingReturn: 3);

            Assert.Multiple(() =>
            {
                Assert.That(operations, Is.EqualTo(requested | MaintenanceOperations.Evacuate | MaintenanceOperations.Control | MaintenanceOperations.HaExit),
                    "le job attend le rallumage, puis contrôle et sort de maintenance");
                Assert.That(adjustments, Is.EqualTo(new[]
                {
                    Messages.Maintenance_Adjust_EvacuateAdded, Messages.Maintenance_Adjust_AfterShutdown, Messages.Maintenance_Adjust_HaExitAdded
                }));
            });
        }

        void EvacuateSummary_WhenSomeGuestsStay_ShouldCountThemInsteadOfSayingEmpty()
        {
            static MaintenanceGuestDto G(bool migratable) => new() { VmId = 1, Migratable = migratable };

            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.EvacuateSummary([]), Is.EqualTo("nœud vide"));
                Assert.That(MaintenancePlanner.EvacuateSummary([G(true), G(true)]), Is.EqualTo("2 VM"));
                Assert.That(MaintenancePlanner.EvacuateSummary([G(false)]), Is.EqualTo("0 VM, 1 reste"), "pas « nœud vide »");
                Assert.That(MaintenancePlanner.EvacuateSummary([G(true), G(false), G(false)]), Is.EqualTo("1 VM, 2 restent"));
                Assert.That(MaintenancePlanner.EvacuateSummary([G(true), new MaintenanceGuestDto { VmId = 2, HaMoved = true }]), Is.EqualTo("2 VM"),
                    "déplacée par la HA : elle part aussi");
            });
        }

        void Plan_WhenTheNodeGoesDown_ShouldAnnounceTheGuardBeforeTheUpdateAndTheReboot()
        {
            var facts = new MaintenanceFacts(true, false, false, 2, 0, 0, MaintenanceUpdateMode.Manual, MaintenanceRebootMode.IfRequired, true, false, 2);

            var plan = MaintenancePlanner.Plan("n1", MaintenanceOperations.Update | MaintenanceOperations.Reboot, facts);
            var never = MaintenancePlanner.Plan("n1", MaintenanceOperations.Reboot, facts with { Reboot = MaintenanceRebootMode.Never });
            var containers = MaintenancePlanner.Plan("n1", MaintenanceOperations.Evacuate, facts with { Restarted = ["web-ct"] });
            Assert.That(containers.SelectMany(s => s.Actions), Has.Some.Contains("web-ct"), "a container restarts: said in the plan, not only under \"Why?\"");
            Assert.That(containers.Single(s => s.Operation == MaintenanceOperations.Evacuate).Actions[0], Does.EndWith(Messages.Maintenance_Plan_Restarts_One), "without unfolding");
            var withCd = MaintenancePlanner.Plan("n1", MaintenanceOperations.Evacuate, facts with { Restarted = ["web-ct"], EjectCd = ["db02"] });
            Assert.That(withCd.Single(s => s.Operation == MaintenanceOperations.Evacuate).Actions[0], Does.StartWith(Messages.Maintenance_Plan_Restarts_One).And.EndWith("db02"), "never glued to the names");

            var guard = string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Plan_GuardWatch, "n1");
            Assert.Multiple(() =>
            {
                Assert.That(plan[1].Actions, Has.Member(guard), "mise à jour");
                Assert.That(plan[2].Actions[0], Is.EqualTo(guard), "redémarrage");
                Assert.That(never[1].Actions, Has.No.Member(guard), "pas de redémarrage : pas de garde");
            });
        }

        void WithExcluded_WhenHostsAreExcluded_ShouldAddThemWithTheirReasonAndKeepKnownReasons()
        {
            var unavailable = new Dictionary<string, string> { ["n2"] = "en maintenance HA" };

            var merged = MaintenancePlanner.WithExcluded(unavailable, ["n2", "n3", "n3", "n1", " "], "n1");

            Assert.Multiple(() =>
            {
                Assert.That(merged.Keys, Is.EquivalentTo(new[] { "n2", "n3" }), "ni le nœud évacué, ni un nom vide");
                Assert.That(merged["n2"], Is.EqualTo("en maintenance HA"), "raison connue gardée");
                Assert.That(merged["n3"], Is.EqualTo("exclu du plan"));
                Assert.That(MaintenancePlanner.WithExcluded(unavailable, null, "n1"), Is.EquivalentTo(unavailable));
            });
        }

        void Plan_WhenShuttingDown_ShouldSayTheJobWaitsForThePowerOn()
        {
            var facts = new MaintenanceFacts(true, false, true, 2, 0, 0, MaintenanceUpdateMode.Manual, MaintenanceRebootMode.IfRequired, false, false, 1);

            var plan = MaintenancePlanner.Plan("n1", MaintenanceOperations.Evacuate | MaintenanceOperations.Shutdown, facts);

            var shutdown = plan.Single(p => p.Operation == MaintenanceOperations.Shutdown);
            Assert.Multiple(() =>
            {
                Assert.That(shutdown.Label, Is.EqualTo(Messages.Maintenance_Op_Shutdown));
                Assert.That(shutdown.Actions[0], Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Plan_GuardWatch, "n1")));
                Assert.That(shutdown.Actions[^1], Does.Contain("rallumage de n1"));
            });
        }

        void Verbs_ShouldKeepTheGestureOperationsInOrder()
        {
            Assert.That(MaintenancePlanner.Verbs(MaintenanceOperations.All), Does.Not.Contain(MaintenanceOperations.Prepare).And.Not.Contain(MaintenanceOperations.Control)
                .And.Contain(MaintenanceOperations.Evacuate).And.Contain(MaintenanceOperations.Return), "une ligne par opération, jamais le titre répété");
            Assert.That(MaintenancePlanner.Verbs(MaintenanceOperations.None), Is.Empty);
        }

        void Title_ShouldNameTheVisibleOperationsInOrder()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.Title("pve-node-01", MaintenanceOperations.All),
                    Is.EqualTo("Maintenance de pve-node-01 : évacuer, mettre à jour, redémarrer, récupérer"));
                Assert.That(MaintenancePlanner.Title("pve-node-01", MaintenanceOperations.Prepare | MaintenanceOperations.Control),
                    Is.EqualTo("Maintenance de pve-node-01"));
                Assert.That(MaintenancePlanner.Title("pve-node-01", MaintenanceOperations.HaMaintenance | MaintenanceOperations.Evacuate | MaintenanceOperations.Shutdown),
                    Is.EqualTo("Maintenance de pve-node-01 : évacuer, arrêter"));
            });
        }

        void CephPrecheck_WhenPgsAreNotCleanAndTheNodeGoesDown_ShouldBlock()
        {
            var pgs = Pgs(("active+clean", 158), ("active+recovering+degraded", 3));

            var (blocking, message) = MaintenancePlanner.CephPrecheck("HEALTH_WARN", [], pgs, Osds(12, 12), nodeGoesDown: true);
            var (warning, _) = MaintenancePlanner.CephPrecheck("HEALTH_WARN", [], pgs, Osds(12, 12), nodeGoesDown: false);

            Assert.Multiple(() =>
            {
                Assert.That(blocking, Is.EqualTo(MaintenanceCheckStatus.Blocking));
                Assert.That(message, Does.Contain("158 PG sur 161").And.Contain("3 active+recovering+degraded"));
                Assert.That(warning, Is.EqualTo(MaintenanceCheckStatus.Warning), "évacuer seulement : le nœud reste allumé");
            });
        }

        void ManualSent_WhenAnImposedOperationIsMarkedByHand_ShouldSendItAsByHand()
        {
            const MaintenanceOperations requested = MaintenanceOperations.Update;
            const MaintenanceOperations effective = MaintenanceOperations.Update | MaintenanceOperations.Evacuate | MaintenanceOperations.Control;

            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.ManualSent(MaintenanceOperations.Evacuate, requested, effective), Is.EqualTo(MaintenanceOperations.Evacuate),
                    "Évacuer imposé par la mise à jour, marqué à la main : le feu vert est attendu");
                Assert.That(MaintenancePlanner.ManualSent(MaintenanceOperations.Return, requested, effective), Is.EqualTo(MaintenanceOperations.None),
                    "opération ni cochée ni imposée : sa marque ne part pas");
            });
        }

        void StaysRunningOnNode_ShouldExcludeMigratedChosenToStopAndHaMovedGuests()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.StaysRunningOnNode(true, false, false, false), Is.True, "en marche, ne part pas, sans raison dite ailleurs");
                Assert.That(MaintenancePlanner.StaysRunningOnNode(true, true, false, false), Is.False, "migrée");
                Assert.That(MaintenancePlanner.StaysRunningOnNode(true, false, true, false), Is.False, "éteinte par choix : le tableau dit « éteinte »");
                Assert.That(MaintenancePlanner.StaysRunningOnNode(true, false, false, true), Is.False, "déplacée par la HA");
                Assert.That(MaintenancePlanner.StaysRunningOnNode(false, false, false, false), Is.False, "arrêtée");
            });
        }

        void FocusColumns_WhenEvacuating_ShouldKeepTheEvacuationThenTheHaMaintenanceOnly()
        {
            // "Evacuate a node" in the maintenance wizard, reduced timeline.
            var columns = MaintenancePlanner.FocusColumns(MaintenancePlanner.EvacuateSteps).Select(c => c[0]);

            Assert.Multiple(() =>
            {
                Assert.That(columns, Is.EqualTo(new[] { MaintenanceOperations.Evacuate, MaintenanceOperations.HaMaintenance }), "évacuer, puis HA");
                Assert.That(MaintenancePlanner.FocusPreset(MaintenancePlanner.EvacuateSteps), Is.EqualTo(MaintenancePlanner.EvacuateOnly), "maintenance HA : une option");
                Assert.That(MaintenancePlanner.FocusColumns(null), Is.EqualTo(MaintenancePlanner.Columns), "maintenance : toute la frise");
            });
        }

        void Normalize_WhenShutdownWithEverythingElse_ShouldKeepWhatComesAfterTheShutdown()
        {
            var (operations, adjustments) = MaintenancePlanner.Normalize(MaintenanceOperations.All & ~MaintenanceOperations.Reboot | MaintenanceOperations.Shutdown,
                nodeEmpty: true, pendingReturn: 2);

            Assert.Multiple(() =>
            {
                Assert.That(operations & MaintenancePlanner.AfterShutdown, Is.EqualTo(MaintenancePlanner.AfterShutdown), "rallumer, contrôler, récupérer");
                Assert.That(operations.HasFlag(MaintenanceOperations.Shutdown), Is.True);
                Assert.That(adjustments, Is.Empty);
            });
        }

        void Request_WhenShutdownWithoutReboot_ShouldPass()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { Operations = MaintenanceOperations.Shutdown }, 10), Is.Null);
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { Operations = MaintenanceOperations.All & ~MaintenanceOperations.Reboot | MaintenanceOperations.Shutdown }, 10),
                    Is.Null);
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate, Reboot = MaintenanceRebootMode.Never }, 10),
                    Is.Null, "« jamais » reste accepté par l'API");
            });
        }

        void UnavailableTargets_ShouldListNodesInMaintenanceOrHaMaintenanceButNeverTheSource()
        {
            var active = new Dictionary<string, string> { ["n1"] = "Maintenance de n1", ["n2"] = "Maintenance de n2 : mettre à jour" };

            var unavailable = MaintenancePlanner.UnavailableTargets("n1", active, ["n3", "n1"]);

            Assert.Multiple(() =>
            {
                Assert.That(unavailable.Keys, Is.EquivalentTo(new[] { "n2", "n3" }));
                Assert.That(unavailable["n2"], Does.Contain("Maintenance de n2 : mettre à jour"));
                Assert.That(unavailable["n3"], Is.EqualTo(Messages.Placement_NodeHaMaintenance));
            });
        }

        void StuckByReason_WhenGuestsShareAReason_ShouldGroupThemAndNeverCutAName()
        {
            var names = Enumerable.Range(1, 12).Select(i => ($"vm-{i}", (string?)"Disque local (local-lvm).")).ToList();
            names.Add(("pci-vm", "Carte PCI passée (hostpci0)"));
            names.Insert(1, ("vm-x", "Disque local (local-lvm)"));

            var text = MaintenancePlanner.StuckByReason(names);

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.StartWith("Disque local (local-lvm) :\nvm-1\nvm-x\nvm-2\nvm-3"));
                Assert.That(text, Does.Contain("vm-12\nCarte PCI passée (hostpci0) : pci-vm"));
                Assert.That(text, Does.Not.Contain("…").And.Not.Contain("autres"));
                Assert.That(text.Split(ObjectList.Separator).Count(l => l.Contains(" :", StringComparison.Ordinal)), Is.EqualTo(2), "deux raisons, chacune sur sa ligne");
            });
        }

        void LocalResourceLabel_ShouldSayTheKindOfDeviceAndKeepTheProxmoxId()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.LocalResourceLabel("hostpci0"), Is.EqualTo("PCI hostpci0"));
                Assert.That(MaintenancePlanner.LocalResourceLabel("usb2"), Is.EqualTo("USB usb2"));
                Assert.That(MaintenancePlanner.LocalResourceLabel("serial0"), Is.EqualTo("port série serial0"));
                Assert.That(MaintenancePlanner.LocalResourceLabel("parallel0"), Is.EqualTo("port parallèle parallel0"));
                Assert.That(MaintenancePlanner.LocalResourceLabel("virtiofs1"), Is.EqualTo("dossier partagé du nœud virtiofs1"));
                Assert.That(MaintenancePlanner.LocalResourceLabel("dev0"), Is.EqualTo("périphérique du nœud dev0"));
                Assert.That(MaintenancePlanner.LocalResourceLabel("ivshmem"), Is.EqualTo("mémoire partagée ivshmem"));
                Assert.That(MaintenancePlanner.LocalResourceLabel("hostusb"), Is.EqualTo("USB hostusb"));
                Assert.That(MaintenancePlanner.LocalResourceLabel("Permission check failed"), Is.EqualTo("Permission check failed"));
                Assert.That(MaintenancePlanner.LocalResourceLabels(["hostpci0", "usb0"]), Is.EqualTo("PCI hostpci0, USB usb0"));
            });
        }

        void StuckByReason_WhenAReasonIsEmpty_ShouldSayNoReasonWasGiven()
        {
            var text = MaintenancePlanner.StuckByReason([("a", null), ("b", "  "), ("c", "Snapshot (s1)")]);

            Assert.That(text, Is.EqualTo($"{Messages.Maintenance_Reason_Unknown} :\na\nb\nSnapshot (s1) : c"));
        }

        void ReasonOrRaw_WhenThePlanGivesNoReason_ShouldFallBackOnTheRawProxmoxConstraints()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.ReasonOrRaw(" déjà dite ", [], [], false, []), Is.EqualTo("déjà dite"));
                Assert.That(MaintenancePlanner.ReasonOrRaw(null, ["hostpci0", "usb1"], ["local-lvm"], true, []), Does.Contain("PCI hostpci0, USB usb1"));
                Assert.That(MaintenancePlanner.ReasonOrRaw("", [], ["local-lvm"], false, ["s1"]), Does.Contain("s1"));
                Assert.That(MaintenancePlanner.ReasonOrRaw(null, [], ["local-lvm"], true, []), Is.EqualTo(Messages.Maintenance_Reason_Locked));
                Assert.That(MaintenancePlanner.ReasonOrRaw(null, [], ["local-lvm", "zfs"], false, []), Does.Contain("local-lvm\nzfs"));
                Assert.That(MaintenancePlanner.ReasonOrRaw(null, [], [], false, []), Is.EqualTo(Messages.Maintenance_Reason_Unknown).And.Not.Empty);
            });
        }

        void StuckNames_WhenManyGuests_ShouldLimitTheNamesAndNeverRepeatAReason()
        {
            var names = new List<string> { "vm-db-a", "vm-db-b", "vm-sec-a" };
            names.AddRange(Enumerable.Range(1, 46).Select(i => $"vm-{i}"));

            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.StuckNames(names, 3), Is.EqualTo("vm-db-a, vm-db-b, vm-sec-a + 46 autres"));
                Assert.That(MaintenancePlanner.StuckNames(["a", "b"], 5), Is.EqualTo("a, b"));
                Assert.That(MaintenancePlanner.StuckNames(["a", "b"], 5), Does.Not.Contain("RAM"));
            });
        }

        void MovingCount_WhenGuestsAreMigratableHaMovedOrStuck_ShouldGiveOneCountForEverySummary()
        {
            MaintenanceGuestDto[] guests =
            [
                new() { VmId = 1, Name = "a", Migratable = true }, new() { VmId = 2, Name = "b", Migratable = true },
                new() { VmId = 3, Name = "c", Migratable = false, HaMoved = true }, new() { VmId = 4, Name = "d", Migratable = false }
            ];
            Assert.That(MaintenancePlanner.MovingCount(guests), Is.EqualTo(3));
            Assert.That(MaintenancePlanner.EvacuateSummary(guests), Does.Contain("3").And.Contain("1"));
            Assert.That(MaintenancePlanner.MovingCount([]), Is.Zero);
        }

        void Normalize_WhenTheEvacuationShutsVmsDownWithoutReturn_ShouldAddTheReturn()
        {
            // VMs stopped during the maintenance, "Bring back" unticked: never started again; it is imposed.
            var (operations, adjustments) = MaintenancePlanner.Normalize(MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot, nodeEmpty: false,
                pendingReturn: 0, shutDownByEvacuation: 2);

            Assert.Multiple(() =>
            {
                Assert.That(operations.HasFlag(MaintenanceOperations.Return), Is.True);
                Assert.That(adjustments, Is.EqualTo(new[] { Messages.Maintenance_Adjust_ReturnAdded }));
            });
        }

        void Plan_WhenTheNodeIsAlreadyInHaMaintenance_ShouldLeaveIt()
        {
            var facts = new MaintenanceFacts(false, false, true, 0, 0, 0, MaintenanceUpdateMode.Manual, MaintenanceRebootMode.IfRequired, false, false, 1,
                HaMaintenanceAlready: true);

            var plan = MaintenancePlanner.Plan("n1", MaintenanceOperations.HaMaintenance | MaintenanceOperations.HaExit, facts);

            Assert.Multiple(() =>
            {
                Assert.That(plan[1].Actions.Single(), Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Plan_HaAlready, "n1")));
                Assert.That(plan[2].Actions.Single(), Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Plan_HaKept, "n1")));
            });
        }

        void Plan_WhenControllingWithoutNooutAndOneVmToRestart_ShouldNotPromiseNooutAndShouldAgree()
        {
            var facts = new MaintenanceFacts(true, false, false, 0, 1, 0, MaintenanceUpdateMode.Manual, MaintenanceRebootMode.IfRequired, false, false, 1);

            var plan = MaintenancePlanner.Plan("n1", MaintenancePlanner.ReturnOnly, facts);
            var actions = plan.SelectMany(p => p.Actions).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(actions, Has.None.Contains("noout"), "noout pas posé : rien à retirer");
                Assert.That(actions, Has.Member(Messages.Maintenance_Plan_RestartOne));
            });
        }

        void Plan_WhenRecoveringAfterAnInterruptedMaintenance_ShouldSayItRestartsTheVmsLeftShutDown()
        {
            // "Bring back" starts the 4 VMs left stopped again, the plan only said "Bring back 4 VMs".
            var facts = new MaintenanceFacts(false, false, false, 0, 0, 4, MaintenanceUpdateMode.Manual, MaintenanceRebootMode.IfRequired, false, false, 1,
                ShutDownNoted: 4);

            var actions = MaintenancePlanner.Plan("n1", MaintenancePlanner.ReturnOnly, facts).SelectMany(p => p.Actions).ToList();

            Assert.That(actions, Has.Member(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Plan_Restart, 4)));
        }

        void Normalize_WhenOnlyShutDownVmsWait_ShouldKeepRecoverAndPlanTheirRestart()
        {
            // No VM evacuated, 2 VMs left stopped: "Bring back" stayed removed (nothing to bring back).
            var (operations, _) = MaintenancePlanner.Normalize(MaintenancePlanner.ReturnOnly, nodeEmpty: true, pendingReturn: 0, shutDownNoted: 2);
            var facts = new MaintenanceFacts(false, false, false, 0, 0, 0, MaintenanceUpdateMode.Manual, MaintenanceRebootMode.IfRequired, false, false, 1,
                ShutDownNoted: 2);
            var actions = MaintenancePlanner.Plan("n1", operations, facts).Single(p => p.Operation == MaintenanceOperations.Return).Actions;
            Assert.Multiple(() =>
            {
                Assert.That(operations.HasFlag(MaintenanceOperations.Return), Is.True, "Récupérer offert");
                Assert.That(MaintenancePlanner.Normalize(MaintenancePlanner.ReturnOnly, true, 0).Operations.HasFlag(MaintenanceOperations.Return), Is.False,
                    "rien à ramener ni à rallumer : retiré");
                Assert.That(actions, Has.Member(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Plan_Restart, 2)));
            });
        }

        void Columns_WhenListed_ShouldShareOneColumnBetweenRebootAndShutdown()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.Columns, Has.Count.EqualTo(9));
                Assert.That(MaintenancePlanner.Columns[5], Is.EqualTo(new[] { MaintenanceOperations.Reboot, MaintenanceOperations.Shutdown }));
                Assert.That(MaintenancePlanner.Columns.Where(c => c.Count == 1).Select(c => c[0]), Has.None.EqualTo(MaintenanceOperations.Shutdown));
                Assert.That(MaintenancePlanner.ColumnCount, Is.EqualTo(10), "Vérifier, puis les neuf colonnes");
            });
        }

        void FlowCurve_ShouldGoFromTheMiddleToEachRowOrBack()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.FlowCurve(0, 2, fanIn: false), Is.EqualTo(("M0 50 C50 50 50 25 100 25", 37.5)));
                Assert.That(MaintenancePlanner.FlowCurve(1, 2, fanIn: false), Is.EqualTo(("M0 50 C50 50 50 75 100 75", 62.5)));
                Assert.That(MaintenancePlanner.FlowCurve(0, 1, fanIn: false).Path, Is.EqualTo("M0 50 C50 50 50 50 100 50"));
                Assert.That(MaintenancePlanner.FlowCurve(2, 3, fanIn: true).Path, Is.EqualTo("M0 83.33 C50 83.33 50 50 100 50"));
            });
        }

        void NextNodeToUpdate_WhenStoppingANodeBreaksQuorumOrNoneNeedsReboot_ShouldBeNull()
        {
            Assert.Multiple(() =>
            {
                // Three nodes with one offline: stopping one more leaves 1 out of 3.
                Assert.That(MaintenancePlanner.NextNodeToUpdate([("a", true, true, 1), ("b", true, false, 2), ("c", false, false, 0)]), Is.Null);
                Assert.That(MaintenancePlanner.NextNodeToUpdate([("a", true, false, 1), ("b", true, false, 2), ("c", true, false, 0)]), Is.Null);
                Assert.That(MaintenancePlanner.NextNodeToUpdate([("solo", true, true, 4)]), Is.EqualTo("solo"));
            });
        }

        void Normalize_WhenUpdatingANodeThatStillRunsGuests_ShouldAddTheEvacuationAndTheReturn()
        {
            var (operations, adjustments) = MaintenancePlanner.Normalize(MaintenanceOperations.Update, nodeEmpty: false, pendingReturn: 0);

            Assert.Multiple(() =>
            {
                Assert.That(operations, Is.EqualTo(MaintenanceOperations.Update | MaintenanceOperations.Evacuate | MaintenanceOperations.Return),
                    "les VM vidées pour la mise à jour reviennent à la fin");
                Assert.That(adjustments, Is.EqualTo(new[] { Messages.Maintenance_Adjust_EvacuateReturnAdded }));
            });
        }

        void Plan_WhenNooutWasAlreadySet_ShouldLeaveItSet()
        {
            var facts = new MaintenanceFacts(true, CephNooutAlready: true, false, 0, 0, 0, MaintenanceUpdateMode.Manual, MaintenanceRebootMode.Never, false, false, 1);

            var plan = MaintenancePlanner.Plan("n", MaintenanceOperations.Prepare | MaintenanceOperations.Control, facts);

            Assert.Multiple(() =>
            {
                Assert.That(plan[1].Actions, Has.Member(Messages.Maintenance_Plan_NooutAlready));
                Assert.That(plan[2].Actions, Has.No.Member(Messages.Maintenance_Plan_NooutUnset));
            });
        }

        void ConcurrencyCheck_WhenAnotherNodeOfTheClusterIsInMaintenance_ShouldBlockNamingIt()
        {
            var active = new Dictionary<string, string> { ["pve-node-01"] = "Maintenance de pve-node-01 : mettre à jour" };

            var (status, message) = MaintenancePlanner.ConcurrencyCheck("pve-node-02", active);

            Assert.Multiple(() =>
            {
                Assert.That(status, Is.EqualTo(MaintenanceCheckStatus.Blocking), "un seul nœud à la fois par cluster");
                Assert.That(message, Does.Contain("pve-node-01").And.Contain("Maintenance de pve-node-01 : mettre à jour").And.Contain("pve-node-02"));
                // "Zone by zone": in the job, the servers of its group do not count; any other node, and the preview, still refuse.
                var zone = new Dictionary<string, string> { ["pve-node-01"] = "Mise à jour du cluster", ["pve-node-02"] = "Mise à jour du cluster" };
                Assert.That(MaintenancePlanner.ConcurrencyCheck("pve-node-02", zone, inOwnJob: true, ownGroup: ["pve-node-01", "pve-node-02"]).Status,
                    Is.EqualTo(MaintenanceCheckStatus.Ok), "le serveur du même groupe redémarre avec lui");
                Assert.That(MaintenancePlanner.ConcurrencyCheck("pve-node-02", new Dictionary<string, string>(zone) { ["pve-node-03"] = "Maintenance de pve-node-03" },
                    inOwnJob: true, ownGroup: ["pve-node-01", "pve-node-02"]).Message, Does.Contain("pve-node-03"), "un nœud hors du groupe refuse toujours");
                Assert.That(MaintenancePlanner.ConcurrencyCheck("pve-node-03", zone, inOwnJob: false, ownGroup: ["pve-node-01", "pve-node-03"]).Status,
                    Is.EqualTo(MaintenanceCheckStatus.Blocking), "jamais à l'aperçu");
            });
        }

        void DownGuard_WhenQuorumAndCephHold_ShouldPassSayingBoth()
        {
            var ceph = MaintenancePlanner.CephPrecheck("HEALTH_OK", [], Pgs(("active+clean", 161)), Osds(12, 12), nodeGoesDown: true);

            var (status, message) = MaintenancePlanner.DownGuard("n1", Quorum(false), cephPresent: true, ceph, null);

            Assert.Multiple(() =>
            {
                Assert.That(status, Is.EqualTo(MaintenanceCheckStatus.Ok));
                Assert.That(message, Does.Contain("Quorum gardé").And.Contain("161 PG"));
            });
        }

        // "ok-to-stop": a refusal from the OSDs or the monitor blocks (the guard waits); an answer not read is neither a yes nor a refusal,
        // the previous guard decides alone and says so; the MDS never blocks; not asked, or without Ceph: the previous guard, word for word.
        void DownGuard_WhenCephIsAskedBeforeTheStop_ShouldBlockOnARefusalAndNeverOnAnUnreadAnswer()
        {
            var healthy = MaintenancePlanner.CephPrecheck("HEALTH_OK", [], Pgs(("active+clean", 161)), Osds(12, 12), nodeGoesDown: true);
            var degraded = MaintenancePlanner.CephPrecheck("HEALTH_WARN", [], Pgs(("active+clean", 150), ("active+undersized", 11)), Osds(12, 12), nodeGoesDown: true);
            CephStopVerdict yes = new(CephStopAnswer.Yes, null), unread = new(CephStopAnswer.Unknown, "pas de clé SSH");
            CephStopVerdict no = new(CephStopAnswer.No, "unsafe to stop osd(s) at this time (2 PGs are or would become offline)");
            CephStopReading Stop(CephStopVerdict osds, CephStopVerdict monitors, CephStopVerdict mds) => new(osds, monitors, mds, [3, 4], ["n1"], ["n1"], false);
            var before = MaintenancePlanner.DownGuard("n1", Quorum(false), cephPresent: true, healthy, null);
            (string Name, QuorumDto Quorum, bool Ceph, (MaintenanceCheckStatus, string)? Precheck, CephStopReading? Stop, MaintenanceCheckStatus Status, string? Ends)[] cases =
            [
                ("pas demandé", Quorum(false), true, healthy, null, MaintenanceCheckStatus.Ok, null),
                ("Ceph dit oui", Quorum(false), true, healthy, Stop(yes, yes, yes), MaintenanceCheckStatus.Ok, " Ceph accepte l'arrêt de n1."),
                ("OSD refusés", Quorum(false), true, healthy, Stop(no, yes, yes), MaintenanceCheckStatus.Blocking, "(2 PGs are or would become offline)."),
                ("moniteur refusé", Quorum(false), true, healthy, Stop(yes, no, yes), MaintenanceCheckStatus.Blocking, "(2 PGs are or would become offline)."),
                ("MDS sans secours : jamais bloquant", Quorum(false), true, healthy, Stop(yes, yes, no), MaintenanceCheckStatus.Ok, " Ceph accepte l'arrêt de n1."),
                ("réponse pas lue", Quorum(false), true, healthy, Stop(unread, unread, unread), MaintenanceCheckStatus.Info, " Arrêt sûr non vérifié : pas de clé SSH."),
                ("pas lue, un moniteur lu", Quorum(false), true, healthy, Stop(unread, yes, yes), MaintenanceCheckStatus.Info, " Arrêt sûr non vérifié : pas de clé SSH."),
                ("pas lue, quorum inconnu : le refus d'avant", Quorum(null), true, healthy, Stop(unread, unread, unread), MaintenanceCheckStatus.Blocking,
                    " Arrêt sûr non vérifié : pas de clé SSH."),
                ("oui de Ceph, PG dégradés : toujours bloquant", Quorum(false), true, degraded, Stop(yes, yes, yes), MaintenanceCheckStatus.Blocking, null),
                ("sans Ceph : jamais lu", Quorum(false), false, null, Stop(no, no, no), MaintenanceCheckStatus.Ok, null)
            ];

            Assert.Multiple(() =>
            {
                foreach (var c in cases)
                {
                    var (status, message) = MaintenancePlanner.DownGuard("n1", c.Quorum, c.Ceph, c.Precheck, null, c.Stop);
                    var old = MaintenancePlanner.DownGuard("n1", c.Quorum, c.Ceph, c.Precheck, null);

                    Assert.That(status, Is.EqualTo(c.Status), c.Name);
                    // The previous guard stays entirely at the head: Ceph's sentence is only added to it.
                    Assert.That(message, Does.StartWith(old.Message), c.Name);
                    if (c.Ends is null && c.Status != MaintenanceCheckStatus.Blocking)
                        Assert.That(message, Is.EqualTo(old.Message), c.Name);
                    else if (c.Ends is not null)
                        Assert.That(message, Does.EndWith(c.Ends), c.Name);
                }

                Assert.That(MaintenancePlanner.DownGuard("n1", Quorum(false), cephPresent: true, healthy, null, null), Is.EqualTo(before), "au mot près sans la demande");
                // MDS: active with a standby elsewhere, it hands over; without a standby, a warning, never a refusal; no active one (or not read): nothing.
                Assert.That(MaintenancePlanner.MdsHandOver("n1", Stop(yes, yes, yes) with { MdsStandby = true }) is ({ Count: 1 } names, false, "") && names[0] == "n1", Is.True);
                Assert.That(MaintenancePlanner.MdsHandOver("n1", Stop(yes, yes, no)) is (_, true, var alone) && alone.Contains("Aucun MDS de secours", StringComparison.Ordinal) && alone.Contains("n1", StringComparison.Ordinal), Is.True);
                Assert.That(MaintenancePlanner.MdsHandOver("n1", Stop(yes, yes, yes) with { ActiveMds = [] }) is ({ Count: 0 }, false, var none) && none.Contains("Aucun MDS actif", StringComparison.Ordinal), Is.True);
                Assert.That(MaintenancePlanner.MdsHandOver("n1", null) is ({ Count: 0 }, false, _), Is.True, "pas lu : rien n'est tenté");
                // Step in the plan only if the cluster has an MDS; not read: kept.
                Assert.That(MaintenancePlanner.MdsStepWanted(Stop(yes, yes, yes) with { ClusterHasMds = false }), Is.False, "sans CephFS : pas d'étape");
                Assert.That(MaintenancePlanner.MdsStepWanted(Stop(yes, yes, yes)) && MaintenancePlanner.MdsStepWanted(null), Is.True);
                // Name read from Proxmox outside the script's form: never passed as an argument of "ceph-mds-fail", reported as a warning.
                Assert.That(MaintenancePlanner.MdsHandOver("n1", Stop(yes, yes, yes) with { ActiveMds = ["n1", "x;reboot"], MdsStandby = true })
                    is ({ Count: 1 } valid, true, var refused) && valid[0] == "n1" && refused.Contains("x;reboot", StringComparison.Ordinal), Is.True);
            });
        }

        void UpdateMode_WhenTheSshKeyIsAvailable_ShouldPreferIt()
        {
            IReadOnlyCollection<MaintenanceUpdateModeDto> modes =
            [
                new() { Mode = MaintenanceUpdateMode.Ssh, Available = true },
                new() { Mode = MaintenanceUpdateMode.Semaphore, Available = true },
                new() { Mode = MaintenanceUpdateMode.Manual, Available = true }
            ];

            Assert.That(MaintenancePlanner.UpdateMode(null, modes), Is.EqualTo(MaintenanceUpdateMode.Ssh));
        }

        void All_WhenListed_ShouldIncludeHaMaintenanceAndHaExitButNotShutdown()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceOperations.All.HasFlag(MaintenanceOperations.HaMaintenance | MaintenanceOperations.HaExit), Is.True);
                Assert.That(MaintenanceOperations.All.HasFlag(MaintenanceOperations.Shutdown), Is.False, "Redémarrer plutôt qu'Arrêter d'office");
                Assert.That(MaintenanceOperations.Known, Is.EqualTo(MaintenanceOperations.All | MaintenanceOperations.Shutdown));
            });
        }

        void ClusterRebootHeading_ShouldNameTheToolOpenedByRebootFromTheDatacenter()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.ClusterRebootHeading(MaintenancePlanner.ClusterChoice, "reboot"), Is.EqualTo("Redémarrer le cluster"));
                Assert.That(MaintenancePlanner.ClusterRebootHeading(MaintenancePlanner.ClusterChoice, null), Is.Null, "mise à jour du cluster");
                Assert.That(MaintenancePlanner.ClusterRebootHeading("pve1", "reboot"), Is.Null, "un seul nœud");
            });
        }

        void ClusterBreadcrumbHeading_ShouldNameTheWholeClusterWizardWhateverThePreset()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.ClusterBreadcrumbHeading(MaintenancePlanner.ClusterChoice, "reboot"), Is.EqualTo("Redémarrer le cluster"));
                Assert.That(MaintenancePlanner.ClusterBreadcrumbHeading(MaintenancePlanner.ClusterChoice, null), Is.EqualTo("Maintenance du datacenter"));
                Assert.That(MaintenancePlanner.ClusterBreadcrumbHeading(MaintenancePlanner.ClusterChoice, "update"), Is.EqualTo("Maintenance du datacenter"));
                Assert.That(MaintenancePlanner.ClusterBreadcrumbHeading("pve1", null), Is.Null, "un seul nœud");
            });
        }

        void Normalize_WhenTheNodeIsAlreadyEmpty_ShouldNotForceAnEvacuation()
        {
            var (operations, adjustments) = MaintenancePlanner.Normalize(MaintenanceOperations.Update | MaintenanceOperations.Reboot, nodeEmpty: true, pendingReturn: 0);

            Assert.Multiple(() =>
            {
                Assert.That(operations, Is.EqualTo(MaintenanceOperations.Update | MaintenanceOperations.Reboot));
                Assert.That(adjustments, Is.Empty);
            });
        }

        void Normalize_WhenPreparing_ShouldAlwaysControlAtTheEnd()
        {
            var (operations, adjustments) = MaintenancePlanner.Normalize(MaintenanceOperations.Prepare, nodeEmpty: true, pendingReturn: 0);

            Assert.Multiple(() =>
            {
                Assert.That(operations.HasFlag(MaintenanceOperations.Control), Is.True, "noout est retiré au contrôle");
                Assert.That(adjustments, Is.EqualTo(new[] { Messages.Maintenance_Adjust_ControlAdded }));
            });
        }

        void Normalize_WhenHaMaintenanceWithoutHaExit_ShouldAddHaExit()
        {
            var (operations, adjustments) = MaintenancePlanner.Normalize(MaintenanceOperations.HaMaintenance, nodeEmpty: true, pendingReturn: 0);

            Assert.Multiple(() =>
            {
                Assert.That(operations, Is.EqualTo(MaintenanceOperations.HaMaintenance | MaintenanceOperations.HaExit));
                Assert.That(adjustments, Is.EqualTo(new[] { Messages.Maintenance_Adjust_HaExitAdded }));
            });
        }

        void Normalize_WhenRebootAndShutdown_ShouldKeepShutdown()
        {
            var (operations, adjustments) = MaintenancePlanner.Normalize(MaintenanceOperations.Reboot | MaintenanceOperations.Shutdown, nodeEmpty: true, pendingReturn: 0);

            Assert.Multiple(() =>
            {
                Assert.That(operations, Is.EqualTo(MaintenanceOperations.Shutdown | MaintenanceOperations.Control), "le rallumage est attendu, puis contrôlé");
                Assert.That(adjustments, Is.EqualTo(new[] { Messages.Maintenance_Adjust_RebootOrShutdown, Messages.Maintenance_Adjust_AfterShutdown }));
            });
        }

        void ConcurrencyCheck_WhenOnlyThisNodeOrNoneIsInMaintenance_ShouldPass()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.ConcurrencyCheck("n1", new Dictionary<string, string>()).Status, Is.EqualTo(MaintenanceCheckStatus.Ok));
                Assert.That(MaintenancePlanner.ConcurrencyCheck("n1", new Dictionary<string, string> { ["n1"] = "en cours" }).Status,
                    Is.EqualTo(MaintenanceCheckStatus.Ok), "sa propre maintenance (vérifications refaites dans le job) ne la bloque pas");
            });
        }

        void ConcurrencyCheck_WhenThisNodeMaintenanceIsSuspendedAtPreview_ShouldCountAsRunning()
        {
            var active = new Dictionary<string, string> { ["n1"] = "Maintenance de n1" };
            var (status, message) = MaintenancePlanner.ConcurrencyCheck("n1", active, inOwnJob: false);
            Assert.Multiple(() =>
            {
                Assert.That(status, Is.EqualTo(MaintenanceCheckStatus.Blocking), "job du nœud suspendu à une question : pas « seul »");
                Assert.That(message, Does.Contain("Maintenance de n1").And.Not.EqualTo(Messages.Maintenance_Check_ConcurrencyNone));
                Assert.That(MaintenancePlanner.ConcurrencyCheck("n1", active).Status, Is.EqualTo(MaintenanceCheckStatus.Ok), "dans son propre job : rien");
            });
        }

        void DownGuard_WhenCephWasPresentButIsNowUnreadable_ShouldBlockRatherThanRebootBlind()
        {
            var (status, message) = MaintenancePlanner.DownGuard("n1", Quorum(false), cephPresent: true, null, "délai dépassé");

            Assert.Multiple(() =>
            {
                Assert.That(status, Is.EqualTo(MaintenanceCheckStatus.Blocking));
                Assert.That(message, Does.Contain("délai dépassé"));
            });
        }

        void ManualActions_WhenTheSshKeyExists_ShouldLeaveOnlyAnUpdateByHand()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.ManualActions(MaintenanceOperations.All, haManaged: true, MaintenanceUpdateMode.Ssh, sshReady: true), Is.Empty);
                Assert.That(MaintenancePlanner.ManualActions(MaintenanceOperations.All, haManaged: true, MaintenanceUpdateMode.Manual, sshReady: true),
                    Is.EqualTo(new[] { MaintenanceOperations.Update }), "mise à jour choisie à la main : elle le reste");
            });
        }

        void Plan_WhenTheHaMovesGuestsThePlanLeaves_ShouldSaySo()
        {
            var facts = new MaintenanceFacts(false, false, true, 1, 0, 0, MaintenanceUpdateMode.Manual, MaintenanceRebootMode.IfRequired, false, false, 2,
                SshReady: true, HaMoved: 2);

            var plan = MaintenancePlanner.Plan("pve1", MaintenanceOperations.HaMaintenance | MaintenanceOperations.Evacuate, facts);

            Assert.That(plan.Single(s => s.Operation == MaintenanceOperations.HaMaintenance).Actions,
                Has.Some.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Plan_HaMoves, 2, 95)));
        }

        void UnknownTargets_WhenOnlineNodesHaveNoRam_ShouldNameThemExceptTheSourceAndOfflineOnes()
        {
            MaintenanceNodeLoad[] nodes =
            [
                new("src", true, 0, 0), new("b-blind", true, 0, 0), new("a-blind", true, 0, 0), new("down", false, 0, 0), new("seen", true, 1, 64)
            ];

            Assert.That(MaintenancePlanner.UnknownTargets(nodes, "src"), Is.EqualTo(new[] { "a-blind", "b-blind" }));
        }

        void Order_WhenListed_ShouldPlaceHaMaintenanceAfterEvacuateAndHaExitBetweenControlAndReturn() =>
            Assert.That(MaintenancePlanner.Order, Is.EqualTo(new[]
            {
                MaintenanceOperations.Prepare, MaintenanceOperations.Evacuate, MaintenanceOperations.HaMaintenance, MaintenanceOperations.BackupHost, MaintenanceOperations.Update,
                MaintenanceOperations.Reboot, MaintenanceOperations.Shutdown, MaintenanceOperations.Control, MaintenanceOperations.HaExit, MaintenanceOperations.Return
            }));

        void Normalize_ShouldKeepReturnOnlyWhenGuestsWaitOrLeave(int pendingReturn, bool evacuate, bool kept)
        {
            var requested = MaintenanceOperations.Return | (evacuate ? MaintenanceOperations.Evacuate : MaintenanceOperations.None);

            var (operations, _) = MaintenancePlanner.Normalize(requested, nodeEmpty: true, pendingReturn);

            Assert.That(operations.HasFlag(MaintenanceOperations.Return), Is.EqualTo(kept));
        }

        void RebootModeFor_WhenAnotherPresetFollowsReboot_ShouldDropTheForcedAlways()
        {
            Assert.That(MaintenancePlanner.RebootModeFor(MaintenanceOperations.All, MaintenanceRebootMode.Always), Is.EqualTo(MaintenanceRebootMode.IfRequired));
            Assert.That(MaintenancePlanner.RebootModeFor(MaintenanceOperations.All, MaintenanceRebootMode.Never), Is.EqualTo(MaintenanceRebootMode.Never));
        }

        void PresetSelected_WhenTheWizardUnchecksHaMaintenance_ShouldKeepEachPresetAloneSelected()
        {
            // Without a VM under HA, the wizard unticks the HA maintenance; the clicked preset must remain the only one lit.
            MaintenanceOperations[] presets =
            [
                MaintenanceOperations.All, MaintenancePlanner.UpdateOnly, MaintenancePlanner.RebootOnly, MaintenancePlanner.EvacuateOnly,
                MaintenancePlanner.UpdateEmptyNode, MaintenancePlanner.ReturnOnly
            ];
            foreach (var preset in presets)
            {
                var adjusted = preset & ~(MaintenanceOperations.HaMaintenance | MaintenanceOperations.HaExit);
                Assert.That(presets.Where(p => MaintenancePlanner.PresetSelected(adjusted, p)), Is.EqualTo(new[] { preset }), preset.ToString());
                Assert.That(presets.Where(p => MaintenancePlanner.PresetSelected(preset, p)), Is.EqualTo(new[] { preset }), preset.ToString());
            }

            Assert.That(MaintenancePlanner.PresetSelected(MaintenanceOperations.All & ~MaintenanceOperations.Return, MaintenanceOperations.All), Is.False);
        }

        void Normalize_WhenUpdatePresetOnABusyNode_ShouldEvacuateUpdateAndReturn()
        {
            var (operations, _) = MaintenancePlanner.Normalize(MaintenancePlanner.Preset(MaintenancePlanner.PresetUpdate)!.Value, nodeEmpty: false, pendingReturn: 0);

            Assert.That(operations, Is.EqualTo(MaintenancePlanner.UpdateEmptyNode | MaintenanceOperations.Evacuate | MaintenanceOperations.Return));
        }

        void Normalize_WhenNoVmIsShutDown_ShouldLeaveTheReturnUnchecked()
        {
            var (operations, _) = MaintenancePlanner.Normalize(MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot, nodeEmpty: false, pendingReturn: 0);

            Assert.That(operations.HasFlag(MaintenanceOperations.Return), Is.False);
        }

        void CephPrecheck_WhenAPgIsOnlyDeepScrubbing_ShouldNotBlock()
        {
            var (status, _) = MaintenancePlanner.CephPrecheck("HEALTH_OK", [], Pgs(("active+clean", 936), ("active+clean+scrubbing+deep", 1)), Osds(12, 12), true);

            Assert.That(status, Is.Not.EqualTo(MaintenanceCheckStatus.Blocking), "un scrub profond est une vérification de fond, pas un PG malade");
        }

        void DownGuard_WhenAnOsdWentDownSinceTheChecks_ShouldBlock()
        {
            var ceph = MaintenancePlanner.CephPrecheck("HEALTH_WARN", [], Pgs(("active+clean", 161)), Osds(12, 11), nodeGoesDown: true);

            Assert.That(MaintenancePlanner.DownGuard("n1", Quorum(false), cephPresent: true, ceph, null).Status, Is.EqualTo(MaintenanceCheckStatus.Blocking));
        }

        void NextNodeToUpdate_WhenSeveralNeedReboot_ShouldPickTheOneWithFewestGuests()
        {
            var next = MaintenancePlanner.NextNodeToUpdate([("pve1", true, true, 12), ("pve2", true, true, 3), ("pve3", true, false, 0), ("pve4", true, true, 9), ("pve5", true, false, 1)]);
            Assert.That(next, Is.EqualTo("pve2"));
        }

        void FocusColumns_WhenReturning_ShouldKeepControlHaExitAndReturn() =>
            Assert.That(MaintenancePlanner.FocusColumns(MaintenancePlanner.ReturnOnly).Select(c => c[0]),
                Is.EqualTo(new[] { MaintenanceOperations.Control, MaintenanceOperations.HaExit, MaintenanceOperations.Return }));

        void Normalize_ShouldDropUnknownFlags() =>
            Assert.That(MaintenancePlanner.Normalize((MaintenanceOperations)(1 << 10) | MaintenanceOperations.Evacuate, true, 0).Operations,
                Is.EqualTo(MaintenanceOperations.Evacuate));

        void WizardPath_ShouldEscapeTheNodeAndKeepThePreset() =>
            Assert.That(MaintenancePlanner.WizardPath("dc 1", "pve-node-03", MaintenancePlanner.PresetReturn),
                Is.EqualTo("/tools?dc=dc%201&tool=maintenance&choice=pve-node-03&ops=return"));

        void LegacyEvacuatePath_ShouldOpenTheMaintenanceWizardInEvacuateMode() =>
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.LegacyEvacuatePath("dc1", "pve-node-03", null), Is.EqualTo("/tools?tool=maintenance&dc=dc1&choice=pve-node-03&ops=evacuate"));
                Assert.That(MaintenancePlanner.LegacyEvacuatePath(null, null, 7), Is.EqualTo("/tools?tool=maintenance&ops=evacuate&schedule=7"));
            });

        void CephPrecheck_WhenAnOsdIsAlreadyDown_ShouldBlock() =>
            Assert.That(MaintenancePlanner.CephPrecheck("HEALTH_WARN", [], Pgs(("active+clean", 161)), Osds(12, 11), true).Status,
                Is.EqualTo(MaintenanceCheckStatus.Blocking));

        void Request_WhenRebootAndShutdown_ShouldFail() =>
            Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { Operations = MaintenanceOperations.All | MaintenanceOperations.Shutdown }, 10),
                Is.EqualTo(Messages.Maintenance_Validation_RebootOrShutdown));

        void TokenUser_ShouldKeepTheAccountWithoutTheTokenName(string? tokenId, string expected) =>
            Assert.That(MaintenancePlanner.TokenUser(tokenId), Is.EqualTo(expected));

        void FrisePerRow_WhenMoreThanTenPositions_ShouldWrapAtTen(int positions, int expected) =>
            Assert.That(MaintenancePlanner.FrisePerRow(positions), Is.EqualTo(expected));

        void FriseGroups_WhenTheWholeFrise_ShouldListPrepareAndAfterUnderTheirStageAndKeepTheOthersAlone()
        {
            var groups = MaintenancePlanner.FriseGroups(MaintenancePlanner.Columns);
            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => g.Stage), Is.EqualTo(new[]
                {
                    MaintenanceFriseStage.Prepare, MaintenanceFriseStage.BackupHost, MaintenanceFriseStage.Update, MaintenanceFriseStage.Power, MaintenanceFriseStage.After
                }), "Préparer, Sauvegarder l'hôte, Mettre à jour, Redémarrer ou Arrêter, Après l'opération");
                Assert.That(groups[0].Items, Is.EqualTo(new[] { MaintenanceOperations.Prepare, MaintenanceOperations.Evacuate, MaintenanceOperations.HaMaintenance }),
                    "sous Préparer : Ceph noout, Évacuer, Mettre en maintenance");
                Assert.That(groups[3].Items, Is.EqualTo(new[] { MaintenanceOperations.Reboot, MaintenanceOperations.Shutdown }), "la fourche reste");
                Assert.That(groups[4].Items, Is.EqualTo(new[] { MaintenanceOperations.Control, MaintenanceOperations.HaExit, MaintenanceOperations.Return }),
                    "sous Après l'opération : Contrôle Ceph, Sortie de maintenance, Récupérer");
                Assert.That(groups.Where(g => g.HasDetails).Select(g => g.Stage), Is.EqualTo(new[] { MaintenanceFriseStage.Prepare, MaintenanceFriseStage.After }));
                Assert.That(groups.SelectMany(g => g.Items), Is.EqualTo(MaintenancePlanner.Order), "aucune opération perdue ni déplacée");
            });
        }

        void FriseGroups_WhenAPresetIsChosen_ShouldLightTheStagesOfItsOperationsOnly()
        {
            var groups = MaintenancePlanner.FriseGroups(MaintenancePlanner.Columns);
            // Prepare, Back up, Update, Reboot or Stop, After the operation.
            (MaintenanceOperations Preset, bool[] On)[] cases =
            [
                (MaintenanceOperations.All, [true, true, true, true, true]),
                (MaintenancePlanner.UpdateOnly, [false, true, true, false, false]),
                (MaintenancePlanner.RebootOnly, [true, false, false, true, true]),
                (MaintenancePlanner.EvacuateOnly, [true, false, false, false, false]),
                (MaintenancePlanner.UpdateEmptyNode, [true, true, true, true, true]),
                (MaintenancePlanner.ReturnOnly, [false, false, false, false, true])
            ];
            Assert.Multiple(() =>
            {
                foreach (var (preset, on) in cases)
                    Assert.That(groups.Select(g => g.IsOn(preset)), Is.EqualTo(on), preset.ToString());
                Assert.That(groups[0].Items.Select(o => MaintenancePlanner.UpdateEmptyNode.HasFlag(o)), Is.EqualTo(new[] { true, false, true }),
                    "nœud déjà vide : Préparer allumée, Évacuer seule éteinte dessous");
                Assert.That(groups[4].Items.Select(o => MaintenancePlanner.UpdateEmptyNode.HasFlag(o)), Is.EqualTo(new[] { true, true, false }),
                    "nœud déjà vide : rien à récupérer");
                Assert.That(groups.Single(g => g.Stage == MaintenanceFriseStage.Power).IsOn(MaintenanceOperations.Shutdown), Is.True, "Arrêter allume la fourche");
            });
        }

        void FriseGroups_WhenAToolOrTheHostBackupNarrowsTheFrise_ShouldDropTheEmptyStages()
        {
            var evacuate = MaintenancePlanner.FriseGroups(MaintenancePlanner.FocusColumns(MaintenancePlanner.EvacuateSteps));
            var returning = MaintenancePlanner.FriseGroups(MaintenancePlanner.FocusColumns(MaintenancePlanner.ReturnOnly));
            var noBackup = MaintenancePlanner.FriseGroups([.. MaintenancePlanner.Columns.Where(c => !c.Contains(MaintenanceOperations.BackupHost))]);
            Assert.Multiple(() =>
            {
                Assert.That(evacuate.Select(g => (g.Stage, g.Items.Count)), Is.EqualTo(new[] { (MaintenanceFriseStage.Prepare, 2) }), "Évacuer un nœud");
                Assert.That(evacuate[0].Items, Is.EqualTo(new[] { MaintenanceOperations.Evacuate, MaintenanceOperations.HaMaintenance }));
                Assert.That(returning.Select(g => (g.Stage, g.Items.Count)), Is.EqualTo(new[] { (MaintenanceFriseStage.After, 3) }), "Réintégrer un nœud");
                Assert.That(noBackup.Select(g => g.Stage), Has.None.EqualTo(MaintenanceFriseStage.BackupHost), "réglage coupé : pas de grand rond");
                Assert.That(noBackup, Has.Count.EqualTo(4));
            });
        }

        void NeedsEmptyNode_WhenTheNodeGoesDown_ShouldBeTrue(MaintenanceOperations operations, bool expected) =>
            Assert.That(MaintenancePlanner.NeedsEmptyNode(operations), Is.EqualTo(expected));

        // "Update only": nothing migrates, the node does not go down; a reboot or a stop always brings it down.
        void NodeGoesDown_WhenUpdatingInPlace_ShouldKeepTheNodeUpAndDropTheDownOnlyTexts()
        {
            var facts = new MaintenanceFacts(true, false, false, 0, 0, 0, MaintenanceUpdateMode.Ssh, MaintenanceRebootMode.IfRequired, false, false, 2, UpdateInPlace: true);
            var plan = MaintenancePlanner.Plan("n1", MaintenancePlanner.UpdateOnly, facts);
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.NodeGoesDown(MaintenancePlanner.UpdateOnly, updateInPlace: true), Is.False);
                Assert.That(MaintenancePlanner.NodeGoesDown(MaintenancePlanner.UpdateOnly, updateInPlace: false), Is.True);
                Assert.That(MaintenancePlanner.NodeGoesDown(MaintenanceOperations.Update | MaintenanceOperations.Reboot, updateInPlace: true), Is.True, "un redémarrage descend toujours");
                Assert.That(MaintenancePlanner.NodeGoesDown(MaintenanceOperations.Update | MaintenanceOperations.Shutdown, updateInPlace: true), Is.True, "un arrêt descend toujours");
                Assert.That(plan[0].Actions, Is.EqualTo(new[] { Messages.Maintenance_Plan_ChecksInPlace }), "ni place ailleurs ni VM non migrables");
                Assert.That(plan[2].Actions, Has.No.Member(Messages.Maintenance_Plan_UpdateEmpty), "pas de refus si une VM tourne");
                Assert.That(plan[2].Actions, Has.Member(Messages.Maintenance_Plan_UpdateInPlace));
                Assert.That(MaintenancePlanner.Plan("n1", MaintenancePlanner.UpdateOnly, facts with { UpdateInPlace = false })[2].Actions, Has.Member(Messages.Maintenance_Plan_UpdateEmpty));
            });
        }

        // The "Reboot: always" setting is not shown without "Reboot": the reason does not quote it, no package is enough.
        void NothingToUpdate_WhenUpdatingInPlace_ShouldNotPointToTheHiddenRebootSetting()
        {
            var upToDate = new NodeUpdatesDto { Node = "n1", Online = true };
            var inPlace = MaintenancePlanner.NothingToUpdate("n1", MaintenancePlanner.UpdateOnly, MaintenanceRebootMode.IfRequired, upToDate, false);
            Assert.Multiple(() =>
            {
                Assert.That(inPlace, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_NothingToUpdateInPlace, "n1")));
                Assert.That(MaintenancePlanner.NothingToUpdate("n1", MaintenancePlanner.UpdateOnly, MaintenanceRebootMode.IfRequired, upToDate with { RebootRequired = true }, false),
                    Is.Not.Null, "sans redémarrage prévu, un noyau en attente ne donne rien à faire");
                Assert.That(MaintenancePlanner.NothingToUpdate("n1", MaintenancePlanner.UpdateOnly, MaintenanceRebootMode.IfRequired, upToDate with { Packages = [new PackageUpdateDto { Package = "p" }] }, false),
                    Is.Null, "un paquet en attente");
                Assert.That(MaintenancePlanner.NothingToUpdate("n1", MaintenancePlanner.UpdateEmptyNode, MaintenanceRebootMode.IfRequired, upToDate, false),
                    Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_NothingToUpdate, "n1")), "avec redémarrage : le réglage est cité");
            });
        }

        // "Remove the CD then migrate": the job removes the CD before the migration, the plan says so.
        void Plan_WhenACdIsEjectedBeforeMigrating_ShouldListTheEjectStep()
        {
            var facts = new MaintenanceFacts(true, false, false, 2, 0, 0, MaintenanceUpdateMode.Ssh, MaintenanceRebootMode.IfRequired, false, false, 2, EjectCd: ["nav-cd"]);
            var plan = MaintenancePlanner.Plan("n1", MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot, facts);
            var evacuate = plan.Single(p => p.Operation == MaintenanceOperations.Evacuate).Actions;
            Assert.Multiple(() =>
            {
                Assert.That(evacuate[0], Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Plan_EjectCd, ObjectList.Block(["nav-cd"]))));
                Assert.That(MaintenancePlanner.Plan("n1", MaintenanceOperations.Evacuate, facts with { EjectCd = [] })
                    .Single(p => p.Operation == MaintenanceOperations.Evacuate).Actions.Any(a => a.Contains("CD", StringComparison.Ordinal)), Is.False);
            });
        }

        void HaExitAsked_WhenTheNodeIsOrWillBeInHaMaintenance_ShouldAskForTheCommand(MaintenanceOperations operations, bool haManaged, bool already,
        bool expected) =>
            Assert.That(MaintenancePlanner.HaExitAsked(operations, haManaged, already), Is.EqualTo(expected));

        void WizardNode_WhenReadingAnOrigin_ShouldGiveTheChosenNode(string? origin, string? expected) =>
            Assert.That(MaintenancePlanner.WizardNode(origin), Is.EqualTo(expected));

        void Preset_ShouldMapNamesToOperations(string name, MaintenanceOperations expected) =>
            Assert.That(MaintenancePlanner.Preset(name), Is.EqualTo(expected));

        void QuorumCheck_ShouldOnlyBlockWhenTheNodeGoesDownAndTheQuorumWouldBeLost(bool? breaks, bool goesDown, MaintenanceCheckStatus expected)
        {
            var (status, message) = MaintenancePlanner.QuorumCheck("n1", Quorum(breaks), goesDown);
            Assert.That(status, Is.EqualTo(expected));
            if (breaks == false && !goesDown)
                Assert.That(message, Does.Not.Contain("l'arrêt"), "réintégration : le nœud ne s'arrête pas");
        }

        void DownGuard_WhenAnotherNodeWentDownAndTheQuorumWouldBeLost_ShouldBlockEvenWithoutCeph() =>
            Assert.That(MaintenancePlanner.DownGuard("n1", Quorum(true), cephPresent: false, null, null).Status, Is.EqualTo(MaintenanceCheckStatus.Blocking));

        void DownGuard_WhenTheQuorumIsUnknown_ShouldBlockWhereThePlanOnlyWarns()
        {
            Assert.That(MaintenancePlanner.DownGuard("n1", Quorum(null), cephPresent: false, null, null).Status, Is.EqualTo(MaintenanceCheckStatus.Blocking));
            Assert.That(MaintenancePlanner.QuorumCheck("n1", Quorum(null), nodeGoesDown: true).Status, Is.EqualTo(MaintenanceCheckStatus.Warning));
            Assert.That(MaintenancePlanner.QuorumStopCheck("n1", Quorum(false)).Status, Is.EqualTo(MaintenanceCheckStatus.Ok));
        }

        void Targets_WhenNothingMoves_ShouldBeEmpty() =>
            Assert.That(MaintenancePlanner.Targets("n1", [new MaintenanceNodeLoad("n2", true, 1, 2)], [], []), Is.Empty);

        void AllPresetLabel_WhenUpdatesArePendingOrNot_ShouldNameWhatTheNodeWillDo(bool pending, string expected) =>
            Assert.That(MaintenancePlanner.AllPresetLabel(pending), Is.EqualTo(expected));

        void RebootModeFor_WhenThePresetIsReboot_ShouldAlwaysReboot(MaintenanceRebootMode current) =>
            Assert.That(MaintenancePlanner.RebootModeFor(MaintenancePlanner.RebootOnly, current), Is.EqualTo(MaintenanceRebootMode.Always));

        void Preset_WhenAbsentOrUnknown_ShouldBeNull(string? name) => Assert.That(MaintenancePlanner.Preset(name), Is.Null);
    }

    private static void ConsoleUpgradeAllowed_WhenTheIdentityIsAToken_ShouldRefuseEvenForRootAtPamCas(string? authId, bool allowed) =>
        Assert.That(MaintenancePlanner.ConsoleUpgradeAllowed(authId), Is.EqualTo(allowed));

    private static void Blocking_ShouldOnlySuspendWhenTheNextOperationsDependOnItCas(MaintenanceOperations operation, MaintenanceOperations operations, bool blocking) =>
        Assert.That(MaintenancePlanner.Blocking(operation, operations), Is.EqualTo(blocking));

    [Test]
    [SetCulture("fr-FR")]
    [SetUICulture("fr-FR")]
    public void StaleLocks_WhenALockIsHeldByNoRunningTask_ShouldListItAndWarn()
    {
        GuestSummary Guest(int id, string? lockName, bool template = false) =>
            new() { DatacenterId = "dc", DatacenterName = "Paris", VmId = id, Name = $"vm{id}", Node = "n1", Lock = lockName, IsTemplate = template };
        // 102: ongoing backup of the node (vzdump job without a number): it holds the VM; 101: lock left; 103: free; 104: suspended.
        TaskDto[] tasks = [new() { Upid = "UPID:n1:vzdump", DatacenterId = "dc", DatacenterName = "Paris", Node = "n1", Type = "vzdump", State = TaskState.Running }];

        var stale = MaintenancePlanner.StaleLocks([Guest(101, "backup"), Guest(103, null), Guest(104, "suspended"), Guest(105, "backup", template: true)], "n1", []);
        var held = MaintenancePlanner.StaleLocks([Guest(102, "backup")], "n1", tasks);

        Assert.Multiple(() =>
        {
            Assert.That(stale, Is.EqualTo(new[] { new MaintenanceLockDto(101, "vm101", "backup") }));
            Assert.That(held, Is.Empty, "une sauvegarde en cours tient la VM : pas un verrou resté");
            Assert.That(MaintenancePlanner.LockCheck(stale), Is.EqualTo((MaintenanceCheckStatus.Warning,
                "La VM ne partirait pas (l'évacuation l'attendrait) : retirez le verrou avant de lancer. Verrou resté sans tâche : vm101 (101) « backup »")));
            Assert.That(MaintenancePlanner.LockCheck([]), Is.Null);
        });
    }

    [Test]
    [SetUICulture("fr-FR")]
    public void IdleReasons_ShouldSayWhyAHostReceivesNothing()
    {
        var refusals = new Dictionary<string, string> { ["n4"] = "Stockage absent du nœud n4 : local-lvm" };

        Assert.Multiple(() =>
        {
            Assert.That(MaintenancePlanner.IdleReasons(refusals, guestsStuck: false)("n4"), Is.EqualTo("Stockage absent du nœud n4 : local-lvm"));
            Assert.That(MaintenancePlanner.IdleReasons(refusals, guestsStuck: true)("n2"), Is.EqualTo("place insuffisante"));
            Assert.That(MaintenancePlanner.IdleReasons(null, guestsStuck: false)("n2"), Is.EqualTo("plus chargé que les nœuds choisis"));
            Assert.That(MaintenancePlanner.Targets("n1", [new MaintenanceNodeLoad("n4", true, 1, 64)], [], [], idle: ["n4"],
                idleReason: MaintenancePlanner.IdleReasons(refusals, false)).Single().IdleReason, Does.Contain("local-lvm"));
        });
    }

    // ------------------------------------------------------------------------------------------------

    private static GuestSummary Guest(int vmId, string node, string status, bool template = false) =>
        new() { DatacenterId = "dc1", DatacenterName = "Paris", VmId = vmId, Name = $"vm{vmId}", Node = node, Status = status, IsTemplate = template };

    private static CephPgSummaryDto Pgs(params (string State, int Count)[] states) =>
        new() { Total = states.Sum(s => s.Count), States = states.Select(s => new CephPgStateDto { State = s.State, Count = s.Count }).ToList() };

    private static CephOsdCountsDto Osds(int total, int up) => new() { Total = total, Up = up, In = total };

    private static QuorumDto Quorum(bool? nodeLossBreaksQuorum) =>
        new() { Nodes = 3, OnlineNodes = 3, QDevice = QDeviceState.Absent, NodeLossBreaksQuorum = nodeLossBreaksQuorum, QDeviceError = "QDevice illisible" };
}
