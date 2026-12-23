using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Node maintenance redone (PO's answers): VMs grouped by fate, HA group opened on its own
///     when a VM risks exceeding the cap, "To decide", icon per shared step, buttons and countdown of a question.
/// </summary>
[TestFixture]
public sealed class MaintenanceFateRulesTests
{
    private static MaintenanceGuestDto Guest(int id, string status = "running", bool migratable = false, bool haMoved = false, bool noRoom = false,
        bool shutdown = false, bool stay = false, bool retried = false) => new()
    {
        VmId = id, Name = $"vm{id}", Status = status, Migratable = migratable, Target = migratable ? "pve2" : null, HaMoved = haMoved, Ha = haMoved, NoRoom = noRoom,
        ShutdownChosen = shutdown, StayChosen = stay, RetriedAtTurn = retried
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Of_WhenTheGuestVaries_ShouldSayItsFate", Of_WhenTheGuestVaries_ShouldSayItsFate),
            ("Groups_WhenGuestsShareAFate_ShouldKeepTheScreenOrderAndSkipEmptyGroups", Groups_WhenGuestsShareAFate_ShouldKeepTheScreenOrderAndSkipEmptyGroups),
            ("OpenByDefault_WhenAnHaVmRisksGoingAboveTheCeiling_ShouldOpenTheHaGroup", OpenByDefault_WhenAnHaVmRisksGoingAboveTheCeiling_ShouldOpenTheHaGroup),
            ("Pending_WhenNothingIsChosenAndItBlocksOrAsks_ShouldWaitForAChoice", Pending_WhenNothingIsChosenAndItBlocksOrAsks_ShouldWaitForAChoice),
            ("Outcome_WhenTriedAtItsTurn_ShouldNotSayShutDown", Outcome_WhenTriedAtItsTurn_ShouldNotSayShutDown),
            ("PhaseIcon_WhenAMaintenanceJob_ShouldBeTheIconOfTheWizardFrise", PhaseIcon_WhenAMaintenanceJob_ShouldBeTheIconOfTheWizardFrise),
            ("Tone_WhenTheChoiceHasNone_ShouldFallBackOnDanger", Tone_WhenTheChoiceHasNone_ShouldFallBackOnDanger),
            ("Countdown_WhenTheQuestionHasADefault_ShouldSayItAndTheTimeLeft", Countdown_WhenTheQuestionHasADefault_ShouldSayItAndTheTimeLeft),
            ("ShortLabel_WhenVmsAreTriedAtTheirTurn_ShouldNotCountThemAsNonMigratable", ShortLabel_WhenVmsAreTriedAtTheirTurn_ShouldNotCountThemAsNonMigratable));

        void Of_WhenTheGuestVaries_ShouldSayItsFate()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceFateRules.Of(Guest(1, migratable: true), false), Is.EqualTo(MaintenanceFate.Migrated));
                Assert.That(MaintenanceFateRules.Of(Guest(2, haMoved: true, shutdown: true), true), Is.EqualTo(MaintenanceFate.HaMoved), "une VM que la HA déplace n'est jamais éteinte");
                Assert.That(MaintenanceFateRules.Of(Guest(3, migratable: true, shutdown: true), false), Is.EqualTo(MaintenanceFate.ShutDown));
                Assert.That(MaintenanceFateRules.Of(Guest(4, stay: true), true), Is.EqualTo(MaintenanceFate.Stays));
                Assert.That(MaintenanceFateRules.Of(Guest(5, retried: true), true), Is.EqualTo(MaintenanceFate.Retried), "tentée d'abord, pas « éteinte »");
                Assert.That(MaintenanceFateRules.Of(Guest(6), true), Is.EqualTo(MaintenanceFate.ShutDown), "choix global « les éteindre »");
                Assert.That(MaintenanceFateRules.Of(Guest(7), false), Is.EqualTo(MaintenanceFate.Stays), "choix global « refuser »");
                Assert.That(MaintenanceFateRules.Of(Guest(8, "stopped", migratable: true), false), Is.EqualTo(MaintenanceFate.Migrated));
                Assert.That(MaintenanceFateRules.Of(Guest(9, "stopped"), true), Is.EqualTo(MaintenanceFate.Stays), "une VM arrêtée laissée n'est pas « éteinte »");
            });
        }

        void Groups_WhenGuestsShareAFate_ShouldKeepTheScreenOrderAndSkipEmptyGroups()
        {
            var groups = MaintenanceFateRules.Groups([Guest(1), Guest(2, haMoved: true), Guest(3, migratable: true), Guest(4, migratable: true)], true);

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => g.Fate), Is.EqualTo(new[] { MaintenanceFate.Migrated, MaintenanceFate.HaMoved, MaintenanceFate.ShutDown }));
                Assert.That(groups[0].Guests.Select(g => g.VmId), Is.EqualTo(new[] { 3, 4 }));
            });
        }

        // PO: "Moved by HA" folded by default, OPENED on its own when one of its VMs risks exceeding the cap on its target.
        void OpenByDefault_WhenAnHaVmRisksGoingAboveTheCeiling_ShouldOpenTheHaGroup()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceFateRules.OpenByDefault(MaintenanceFate.HaMoved, [Guest(1, haMoved: true), Guest(2, "stopped", haMoved: true)]), Is.False, "replié");
                Assert.That(MaintenanceFateRules.OpenByDefault(MaintenanceFate.HaMoved, [Guest(1, haMoved: true), Guest(3, haMoved: true, noRoom: true)]), Is.True, "risque : ouvert");
                Assert.That(MaintenanceFateRules.OpenByDefault(MaintenanceFate.Migrated, [Guest(1, migratable: true)]), Is.False);
                Assert.That(MaintenanceFateRules.OpenByDefault(MaintenanceFate.ShutDown, [Guest(1, shutdown: true)]), Is.True, "le groupe qui porte un choix");
                Assert.That(MaintenanceFateRules.HaAtRisk([Guest(1, haMoved: true), Guest(3, haMoved: true, noRoom: true), Guest(4, noRoom: true)]).Select(g => g.VmId),
                    Is.EqualTo(new[] { 3 }));
            });
        }

        void Pending_WhenNothingIsChosenAndItBlocksOrAsks_ShouldWaitForAChoice()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceFateRules.Pending(MaintenanceBlockerOutcome.Asked, false), Is.True);
                Assert.That(MaintenanceFateRules.Pending(MaintenanceBlockerOutcome.Blocks, false), Is.True);
                Assert.That(MaintenanceFateRules.Pending(MaintenanceBlockerOutcome.Blocks, true), Is.False, "« Laisser » choisi : plus rien à décider");
                Assert.That(MaintenanceFateRules.Pending(MaintenanceBlockerOutcome.ShutDown, false), Is.False, "le choix global répond");
                Assert.That(MaintenanceFateRules.Pending(MaintenanceBlockerOutcome.Retried, false), Is.False);
                // "Evacuate", a VM that will stay by default: the card stays open, "Test, then launch" does not wait for it.
                Assert.That(MaintenanceFateRules.Unanswered(MaintenanceBlockerOutcome.StaysPartial, false), Is.True);
                Assert.That(MaintenanceFateRules.Unanswered(MaintenanceBlockerOutcome.StaysRunning, false), Is.False, "« Laisser » choisi");
            });
        }

        void Outcome_WhenTriedAtItsTurn_ShouldNotSayShutDown()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceBlockerRules.Outcome(Guest(1, retried: true), shutdownAll: true), Is.EqualTo(MaintenanceBlockerOutcome.Retried));
                Assert.That(MaintenanceBlockerRules.Outcome(Guest(1, retried: true, shutdown: true), shutdownAll: true), Is.EqualTo(MaintenanceBlockerOutcome.ShutDown), "choisie une à une : éteinte");
                Assert.That(MaintenanceBlockerRules.OutcomeText(MaintenanceBlockerOutcome.Retried), Does.Contain("éteinte seulement si aucune place"));
            });
        }

        // The icons of the maintenance steps also serve the migration: a single mapping.
        void PhaseIcon_WhenAMaintenanceJob_ShouldBeTheIconOfTheWizardFrise()
        {
            var job = new JobDto
            {
                Id = "m1", Tool = ToolIds.Maintenance, Title = "Maintenance de pve1", DatacenterId = "dc", DatacenterName = "Paris", RequestedBy = "alice", State = JobState.Running
            };
            JobPhaseDto Phase(string label, string? group = null) => new() { Label = label, Group = group };

            Assert.Multiple(() =>
            {
                foreach (var operation in MaintenancePlanner.Columns.SelectMany(c => c))
                    Assert.That(MaintenanceWizardLabelRules.PhaseIcon(job, Phase(MaintenancePlanner.Label(operation))), Is.EqualTo(MaintenanceWizardLabelRules.StepIcon(operation)), operation.ToString());
                Assert.That(MaintenanceWizardLabelRules.PhaseIcon(job, Phase("pve2 : " + MaintenancePlanner.Label(MaintenanceOperations.Evacuate), "pve2")),
                    Is.EqualTo(MaintenanceWizardLabelRules.StepIcon(MaintenanceOperations.Evacuate)), "tout le cluster : sous le nom du serveur");
                Assert.That(MaintenanceWizardLabelRules.PlanIcon(MaintenanceOperations.None), Is.EqualTo(MaintenanceWizardLabelRules.VerifyIcon));
                Assert.That(MaintenanceWizardLabelRules.PlanIcon(MaintenanceOperations.Evacuate), Is.EqualTo(MaintenanceWizardLabelRules.StepIcon(MaintenanceOperations.Evacuate)));
                Assert.That(MaintenanceWizardLabelRules.PhaseIcon(job, Phase("Autre chose")), Is.Null);
                Assert.That(MaintenanceWizardLabelRules.PhaseIcon(job with { Tool = ToolIds.Migration }, Phase(MaintenancePlanner.Label(MaintenanceOperations.Evacuate))), Is.Null, "autre outil");
            });
        }

        void Tone_WhenTheChoiceHasNone_ShouldFallBackOnDanger()
        {
            Assert.Multiple(() =>
            {
                Assert.That(JobQuestionRules.Tone(new JobManualChoiceDto("a", "Essayer quand même", "bi-arrow-left-right", Tone: ActionTone.Violet)), Is.EqualTo(ActionTone.Violet));
                Assert.That(JobQuestionRules.Tone(new JobManualChoiceDto("b", "Éteindre", "bi-power", Danger: true)), Is.EqualTo(ActionTone.Red));
                Assert.That(JobQuestionRules.Tone(new JobManualChoiceDto("c", "Continuer", "bi-play-fill")), Is.EqualTo(ActionTone.Blue));
            });
        }

        void Countdown_WhenTheQuestionHasADefault_ShouldSayItAndTheTimeLeft()
        {
            var now = new DateTimeOffset(2026, 11, 12, 19, 42, 0, TimeSpan.Zero);
            var manual = new JobManualActionDto
            {
                Instruction = "vm-dc-a ne tient pas", Choices = [new JobManualChoiceDto("leave-ha", "Laisser la HA", "bi-shield-check"), new JobManualChoiceDto("shutdown", "Éteindre", "bi-power", true)],
                DefaultChoice = "leave-ha", RequestedAt = now, DefaultAt = now.AddMinutes(15)
            };

            Assert.Multiple(() =>
            {
                Assert.That(JobQuestionRules.Countdown(manual, now.AddSeconds(320)), Is.EqualTo("Sans réponse, « Laisser la HA » dans 9 min 40"));
                Assert.That(JobQuestionRules.Countdown(manual, now.AddMinutes(14).AddSeconds(20)), Is.EqualTo("Sans réponse, « Laisser la HA » dans 40 s"));
                Assert.That(JobQuestionRules.Countdown(manual, now.AddMinutes(16)), Does.Contain("est retenu"));
                Assert.That(JobQuestionRules.Countdown(manual with { DefaultChoice = null, DefaultAt = null }, now), Is.Null, "pas de choix par défaut : pas de compte à rebours");
                Assert.That(JobQuestionRules.Countdown(manual with { Resolution = JobManualResolution.Done }, now), Is.Null, "déjà répondue");
                Assert.That(JobQuestionRules.Remaining(TimeSpan.FromMinutes(125)), Is.EqualTo("2 h 05"));
            });
        }

        // PO: the "N VMs will be stopped" line no longer counts those that are tried first (pills included).
        void ShortLabel_WhenVmsAreTriedAtTheirTurn_ShouldNotCountThemAsNonMigratable()
        {
            var preview = new MaintenancePreviewDto { Datacenter = new DatacenterRef("dc", "DC", DatacenterProtection.Test), Node = "pve1", Guests = [Guest(1, retried: true), Guest(2, retried: true), Guest(3)] };
            var retried = new MaintenanceCheckDto { Code = MaintenancePlanner.RetriedCode, Label = "Tentées au moment voulu", Status = MaintenanceCheckStatus.Warning, Guests = ["vm1", "vm2"] };
            var stuck = new MaintenanceCheckDto { Code = MaintenancePlanner.NonMigratableCode, Label = "VM non migrables", Status = MaintenanceCheckStatus.Warning, Guests = ["vm3"] };

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardStepRules.ShortLabel(retried, preview, []), Is.EqualTo("2 tentées au moment voulu"));
                Assert.That(MaintenanceWizardStepRules.ShortLabel(stuck, preview, []), Is.EqualTo("1 non migrable"));
                Assert.That(MaintenanceWizardStepRules.StuckRunning(preview), Is.EqualTo(1));
            });
        }
    }
}
