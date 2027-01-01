extern alias WilcoWeb;

using Entities.Localization;
using Entities.Models;
using Entities.Services;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class PlannableActionsTests
{
    private static PlannableAction Of(PlanTargetKind target, string label) =>
        PlannableActions.All.Single(a => a.Target == target && a.Label == label);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Tone_WhenReadFromCatalogue_ShouldMatchCouleurs", Tone_WhenReadFromCatalogue_ShouldMatchCouleurs),
            ("All_WhenCountedByTarget_ShouldMatchTheExpectedCounts", All_WhenCountedByTarget_ShouldMatchTheExpectedCounts),
            ("Parameters_WhenBackup_ShouldAskStorageAndMode", Parameters_WhenBackup_ShouldAskStorageAndMode),
            ("Offered_WhenPbsOrDocker_ShouldOfferEveryAction (PlanTargetKind.Pbs, 9)", () => Offered_WhenPbsOrDocker_ShouldOfferEveryAction(PlanTargetKind.Pbs, 9)),
            ("Offered_WhenPbsOrDocker_ShouldOfferEveryAction (PlanTargetKind.Docker, 6)", () => Offered_WhenPbsOrDocker_ShouldOfferEveryAction(PlanTargetKind.Docker, 6)),
            ("Parameters_WhenVerifyingPbsGroups_ShouldAskTheDatastoreAndTheGroups", Parameters_WhenVerifyingPbsGroups_ShouldAskTheDatastoreAndTheGroups),
            ("All_WhenAvailable_ShouldBeAllowedOnItsTarget", All_WhenAvailable_ShouldBeAllowedOnItsTarget),
            ("Offered_WhenVm_ShouldCoverEveryPlannerAction", Offered_WhenVm_ShouldCoverEveryPlannerAction),
            ("Offered_WhenNode_ShouldCoverItsGesturesAndItsVms", Offered_WhenNode_ShouldCoverItsGesturesAndItsVms),
            ("Code_WhenSet_ShouldBeFourDigits", Code_WhenSet_ShouldBeFourDigits),
            ("Find_WhenNodeShutdown_ShouldReturnTheNodeLabel", Find_WhenNodeShutdown_ShouldReturnTheNodeLabel),
            ("Tone_WhenProtect_ShouldHaveNone", Tone_WhenProtect_ShouldHaveNone),
            ("All_WhenShownInEnglish_ShouldHaveEveryLabelAndHintTranslated", All_WhenShownInEnglish_ShouldHaveEveryLabelAndHintTranslated));

        void Tone_WhenReadFromCatalogue_ShouldMatchCouleurs()
        {
            (PlanTargetKind target, string label, ActionTone tone)[] cases =
            [
                (PlanTargetKind.Vm, "Forcer l'arrêt", ActionTone.Force),
                (PlanTargetKind.Vm, "Réinitialiser", ActionTone.ForceYellow),
                (PlanTargetKind.Vm, "Supprimer le dernier", ActionTone.Pale),
                (PlanTargetKind.Vm, "Revenir au dernier, puis supprimer", ActionTone.Slate),
                (PlanTargetKind.Vm, "Migrer", ActionTone.Violet),
                (PlanTargetKind.Node, "Maintenance", ActionTone.Navy),
                (PlanTargetKind.Cluster, "Rééquilibrer la RAM", ActionTone.Green),
                (PlanTargetKind.Pbs, "Purger", ActionTone.Yellow),
            ];
            var fautes = new List<string>();
            foreach (var (target, label, tone) in cases)
            {
                var obtenu = Of(target, label).Tone;
                if (!Equals(obtenu, tone))
                    fautes.Add($"({target}, {label}) : attendu {tone}, obtenu {obtenu}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void All_WhenCountedByTarget_ShouldMatchTheExpectedCounts()
        {
            (PlanTargetKind target, int count)[] cases =
            [
                (PlanTargetKind.Vm, 22),
                (PlanTargetKind.Node, 17),
                (PlanTargetKind.Cluster, 11),
                (PlanTargetKind.Datacenter, 9),
                (PlanTargetKind.Pbs, 9),
                (PlanTargetKind.Docker, 6),
            ];
            var fautes = new List<string>();
            foreach (var (target, count) in cases)
            {
                var obtenu = PlannableActions.All.Count(a => a.Target == target);
                if (!Equals(obtenu, count))
                    fautes.Add($"({target}) : attendu {count}, obtenu {obtenu}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Parameters_WhenBackup_ShouldAskStorageAndMode() =>
            Assert.That(Of(PlanTargetKind.Datacenter, "Sauvegarder toutes les VM").Parameters,
                Is.EqualTo(new[] { PlannableParameter.Storage, PlannableParameter.BackupMode }));

        void Offered_WhenPbsOrDocker_ShouldOfferEveryAction(PlanTargetKind target, int count) =>
            Assert.That(PlannableActions.Offered(target), Has.Count.EqualTo(count));

        void Parameters_WhenVerifyingPbsGroups_ShouldAskTheDatastoreAndTheGroups() =>
            Assert.That(Of(PlanTargetKind.Pbs, "Lancer un groupe de sauvegardes").Parameters, Is.EqualTo(new[] { PlannableParameter.Storage, PlannableParameter.PbsGroups }));

        void All_WhenAvailable_ShouldBeAllowedOnItsTarget() =>
            Assert.That(PlannableActions.All.Where(a => a.Available && !PlanTargetRules.Allows(a.Target, a.Step!.Value)), Is.Empty);

        void Offered_WhenVm_ShouldCoverEveryPlannerAction() =>
            Assert.That(PlannableActions.Offered(PlanTargetKind.Vm).Select(a => a.Step!.Value), Is.EquivalentTo(Enum.GetValues<ActionStepKind>().Where(PlanTargetRules.IsVmAction)));

        void Offered_WhenNode_ShouldCoverItsGesturesAndItsVms() =>
            Assert.That(PlannableActions.Offered(PlanTargetKind.Node).Select(a => a.Family).Distinct(), Is.EqualTo(new[] { "Alimentation du nœud", "Maintenance", "Entretien", "Les VM du nœud" }));

        void Code_WhenSet_ShouldBeFourDigits() =>
            Assert.That(PlannableActions.All.Where(a => a.Code is { } code && (code.Length != 4 || !code.All(char.IsAsciiDigit))), Is.Empty);

        void Find_WhenNodeShutdown_ShouldReturnTheNodeLabel() =>
            Assert.That(PlannableActions.Find(PlanTargetKind.Node, ActionStepKind.Shutdown)?.Label, Is.EqualTo("Éteindre les VM"));

        void All_WhenShownInEnglish_ShouldHaveEveryLabelAndHintTranslated() =>
            Assert.That(PlannableActions.All.SelectMany(a => new[] { a.Label, a.Hint }).Distinct().Where(t => !Text.English.ContainsKey(t)), Is.Empty,
                "libellé du planificateur sans traduction : Entities/Resources/Ui/en/*.json");

        void Tone_WhenProtect_ShouldHaveNone() => Assert.That(Of(PlanTargetKind.Vm, "Protéger").Css, Is.Empty);
    }
}
