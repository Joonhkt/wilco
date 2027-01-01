using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>VM of a node maintenance that cannot leave for lack of RAM: who gets the question, and the three choices (pure core).</summary>
[TestFixture]
public sealed class MaintenanceStuckRulesTests
{
    private static MaintenanceGuestDto Guest(int id, string status = "running", bool migratable = false, string? force = "pve2", bool shutdown = false, bool haMoved = false, bool stay = false) =>
        new() { VmId = id, Name = $"vm{id}", Status = status, Migratable = migratable, ForceTarget = force, ShutdownChosen = shutdown, HaMoved = haMoved, StayChosen = stay };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Choices_WhenAHostCanHoldTheVm_ShouldOfferMoveShutdownIgnoreAndStopInThatOrder", Choices_WhenAHostCanHoldTheVm_ShouldOfferMoveShutdownIgnoreAndStopInThatOrder),
            ("StoppedText_WhenNoUpdateInTheMaintenance_ShouldSpeakOfTheMaintenance", StoppedText_WhenNoUpdateInTheMaintenance_ShouldSpeakOfTheMaintenance),
            ("Stuck_ShouldKeepOnlyRunningVmsThatStayForLackOfRamAndHaveNotBeenDecided", Stuck_ShouldKeepOnlyRunningVmsThatStayForLackOfRamAndHaveNotBeenDecided),
            ("NoHost_ShouldKeepOnlyRunningVmsLeftWithoutAnyHostAndNotDecided", NoHost_ShouldKeepOnlyRunningVmsLeftWithoutAnyHostAndNotDecided),
            ("Choices_WhenNoUpdateInTheMaintenance_ShouldNotSpeakOfTheUpdate", Choices_WhenNoUpdateInTheMaintenance_ShouldNotSpeakOfTheUpdate),
            ("""LeftBehind_WhenTheLaunchPreviewLeavesARunningGuest_ShouldNeverStaySilent (true, false, false, "pve-node-02", LeftBehindStep.Ask)""", () => LeftBehind_WhenTheLaunchPreviewLeavesARunningGuest_ShouldNeverStaySilent(true, false, false, "pve-node-02", LeftBehindStep.Ask)),
            ("LeftBehind_WhenTheLaunchPreviewLeavesARunningGuest_ShouldNeverStaySilent (true, false, false, null, LeftBehindStep.Refuse)", () => LeftBehind_WhenTheLaunchPreviewLeavesARunningGuest_ShouldNeverStaySilent(true, false, false, null, LeftBehindStep.Refuse)),
            ("LeftBehind_WhenTheLaunchPreviewLeavesARunningGuest_ShouldNeverStaySilent (true, true, false, null, LeftBehindStep.None)", () => LeftBehind_WhenTheLaunchPreviewLeavesARunningGuest_ShouldNeverStaySilent(true, true, false, null, LeftBehindStep.None)),
            ("LeftBehind_WhenTheLaunchPreviewLeavesARunningGuest_ShouldNeverStaySilent (true, false, true, null, LeftBehindStep.None)", () => LeftBehind_WhenTheLaunchPreviewLeavesARunningGuest_ShouldNeverStaySilent(true, false, true, null, LeftBehindStep.None)),
            ("LeftBehind_WhenTheLaunchPreviewLeavesARunningGuest_ShouldNeverStaySilent (false, false, false, null, LeftBehindStep.None)", () => LeftBehind_WhenTheLaunchPreviewLeavesARunningGuest_ShouldNeverStaySilent(false, false, false, null, LeftBehindStep.None)),
            ("ElsewhereAlone_WhenTheMigrationFailedOrRamWasRefused_ShouldAskAfterAFailure (false, 1, true)", () => ElsewhereAlone_WhenTheMigrationFailedOrRamWasRefused_ShouldAskAfterAFailure(false, 1, true)),
            ("ElsewhereAlone_WhenTheMigrationFailedOrRamWasRefused_ShouldAskAfterAFailure (false, 0, false)", () => ElsewhereAlone_WhenTheMigrationFailedOrRamWasRefused_ShouldAskAfterAFailure(false, 0, false)),
            ("ElsewhereAlone_WhenTheMigrationFailedOrRamWasRefused_ShouldAskAfterAFailure (true, 1, false)", () => ElsewhereAlone_WhenTheMigrationFailedOrRamWasRefused_ShouldAskAfterAFailure(true, 1, false)),
            ("ForceExcluded_WhenANodeJustFailed_ShouldNeverOfferItForMoveAnyway", ForceExcluded_WhenANodeJustFailed_ShouldNeverOfferItForMoveAnyway),
            ("ForceExcluded_WhenTheTargetOnlyRefusedForRam_ShouldKeepItForMoveAnyway", ForceExcluded_WhenTheTargetOnlyRefusedForRam_ShouldKeepItForMoveAnyway),
            ("Choices_WhenSnapshotsHoldTheVm_ShouldOfferToDeleteThem", Choices_WhenSnapshotsHoldTheVm_ShouldOfferToDeleteThem),
            ("Choices_WhenNoHostHoldsTheVm_ShouldNotOfferToMoveIt", Choices_WhenNoHostHoldsTheVm_ShouldNotOfferToMoveIt),
            ("Instruction_ShouldNameTheVmItsNodeAndTheRefusal", Instruction_ShouldNameTheVmItsNodeAndTheRefusal));

        void Choices_WhenAHostCanHoldTheVm_ShouldOfferMoveShutdownIgnoreAndStopInThatOrder()
        {
            var choices = MaintenanceStuckRules.Choices("pve2");

            Assert.Multiple(() =>
            {
                Assert.That(choices.Select(c => c.Id), Is.EqualTo(new[] { MaintenanceStuckRules.Move, MaintenanceStuckRules.Shutdown, MaintenanceStuckRules.Ignore, MaintenanceStuckRules.Stop }));
                Assert.That(choices[0].Label, Does.StartWith("Continuer et la déplacer quand même").And.Contain("pve2"));
                Assert.That(choices[1].Label, Is.EqualTo("Continuer et l'éteindre pendant la mise à jour"));
                Assert.That(choices[2].Label, Does.StartWith("Ignorer cette VM"), "la laisser allumée, la maintenance continue sans elle");
                Assert.That(choices[3].Label, Is.EqualTo("Arrêter la mise à jour"));
                Assert.That(choices.Select(c => c.Danger), Is.EqualTo(new[] { false, true, false, true }), "éteindre et arrêter en danger");
            });
        }

        void StoppedText_WhenNoUpdateInTheMaintenance_ShouldSpeakOfTheMaintenance() =>
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceStuckRules.StoppedText("web", "pve1", withUpdate: false), Does.StartWith("Maintenance arrêtée").And.Not.Contain("mise à jour"));
                Assert.That(MaintenanceStuckRules.StoppedText("web", "pve1", withUpdate: true), Does.StartWith("Mise à jour arrêtée"));
            });

        void Stuck_ShouldKeepOnlyRunningVmsThatStayForLackOfRamAndHaveNotBeenDecided() =>
            Assert.That(MaintenanceStuckRules.Stuck([
                Guest(1), Guest(2, status: "stopped"), Guest(3, migratable: true), Guest(4, force: null), Guest(5, shutdown: true), Guest(6, haMoved: true), Guest(7, stay: true)
            ]).Select(g => g.VmId), Is.EqualTo(new[] { 1 }));

        void NoHost_ShouldKeepOnlyRunningVmsLeftWithoutAnyHostAndNotDecided() =>
            Assert.That(MaintenanceStuckRules.NoHost([
                Guest(1), Guest(2, force: null), Guest(3, force: null, status: "stopped"), Guest(4, force: null, migratable: true), Guest(5, force: null, shutdown: true)
            ]).Select(g => g.VmId), Is.EqualTo(new[] { 2 }));

        void Choices_WhenNoUpdateInTheMaintenance_ShouldNotSpeakOfTheUpdate() =>
            Assert.That(MaintenanceStuckRules.Choices("pve2", withUpdate: false).Select(c => c.Label),
                Has.None.Contain("mise à jour"));

        void LeftBehind_WhenTheLaunchPreviewLeavesARunningGuest_ShouldNeverStaySilent(bool running, bool handled, bool haMoves, string? force,
        LeftBehindStep expected)
        {
            Assert.That(MaintenanceStuckRules.LeftBehind(running, handled, haMoves, force), Is.EqualTo(expected));
        }

        void ElsewhereAlone_WhenTheMigrationFailedOrRamWasRefused_ShouldAskAfterAFailure(bool failed, int tried, bool expected)
        {
            Assert.That(MaintenanceStuckRules.ElsewhereAlone(failed, tried), Is.EqualTo(expected));
        }

        void ForceExcluded_WhenANodeJustFailed_ShouldNeverOfferItForMoveAnyway()
        {
            Assert.That(MaintenanceStuckRules.ForceExcluded(["pve4"], ["pve2", "pve4"], failed: true), Is.EqualTo(new[] { "pve4", "pve2" }));
        }

        void ForceExcluded_WhenTheTargetOnlyRefusedForRam_ShouldKeepItForMoveAnyway()
        {
            Assert.That(MaintenanceStuckRules.ForceExcluded(["pve4"], ["pve2"], failed: false), Is.EqualTo(new[] { "pve4" }));
        }

        void Choices_WhenSnapshotsHoldTheVm_ShouldOfferToDeleteThem()
        {
            Assert.That(MaintenanceStuckRules.Choices("pve2", snapshots: true).Select(c => c.Id), Does.Contain(MaintenanceBlockerRules.DeleteSnapshots));
            Assert.That(MaintenanceStuckRules.Choices("pve2").Select(c => c.Id), Does.Not.Contain(MaintenanceBlockerRules.DeleteSnapshots), "only when a snapshot is what blocks");
        }

        void Choices_WhenNoHostHoldsTheVm_ShouldNotOfferToMoveIt() =>
            Assert.That(MaintenanceStuckRules.Choices(null).Select(c => c.Id), Is.EqualTo(new[] { MaintenanceStuckRules.Shutdown, MaintenanceStuckRules.Ignore, MaintenanceStuckRules.Stop }));

        void Instruction_ShouldNameTheVmItsNodeAndTheRefusal() =>
            Assert.That(MaintenanceStuckRules.Instruction("web (101)", "pve1", "RAM insuffisante."), Does.Contain("web (101)").And.Contain("pve1").And.Contain("RAM insuffisante."));
    }
}
