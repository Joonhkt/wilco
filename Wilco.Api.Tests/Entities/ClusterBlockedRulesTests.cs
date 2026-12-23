using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Entities;

/// <summary>Cluster maintenance and blocking step: resume after partial failures, "not started" steps, locked VM, three-choice question.</summary>
[TestFixture]
public sealed class ClusterBlockedRulesTests
{
    private const long Gib = 1L << 30;
    private static readonly Dictionary<string, IReadOnlyList<string>> _NoRefusal = new();

    private static JobDto Partial() => new()
    {
        Id = "j1", Tool = ToolIds.Maintenance, Title = "Mise à jour du cluster", DatacenterId = "dc", DatacenterName = "DC", RequestedBy = "a@x.example",
        State = JobState.Warning, EndedAt = DateTimeOffset.UnixEpoch, ResumeData = "{}",
        Phases =
        [
            new JobPhaseDto { Index = 0, Label = "n1 : Vérifier", Planned = true, State = JobState.Ok },
            new JobPhaseDto { Index = 1, Label = "n2 : Vérifier", Planned = true, State = JobState.Error, ContinuedBy = "a@x.example" },
            new JobPhaseDto { Index = 2, Label = "n2 : Évacuer", Planned = true, State = JobState.Ok }
        ],
        Steps =
        [
            new JobStepDto { Index = 0, Label = "Quorum", Phase = 0, State = JobState.Ok },
            new JobStepDto { Index = 1, Label = "Vérifications de n2", Phase = 1, State = JobState.Error, Message = "VM verrouillée" },
            new JobStepDto { Index = 2, Label = "web → n3", Phase = 2, State = JobState.Ok }
        ]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NotLaunched_WhenAResumeRedidThePhase_ShouldCountOnlyTheStepsNeverRedone", NotLaunched_WhenAResumeRedidThePhase_ShouldCountOnlyTheStepsNeverRedone),
            ("Evacuation_WhenProxmoxLocksTheVm_ShouldSayLockedInsteadOfLocalResourcesAndMoveItWhenForced", Evacuation_WhenProxmoxLocksTheVm_ShouldSayLockedInsteadOfLocalResourcesAndMoveItWhenForced),
            ("BlockedByStuckGuests_WhenTheFirstBlockingCheckIsTheNonMigratableOne_ShouldLetTheJobAskInsteadOfRefusing", BlockedByStuckGuests_WhenTheFirstBlockingCheckIsTheNonMigratableOne_ShouldLetTheJobAskInsteadOfRefusing),
            ("CanResume_WhenTheJobEndedWithPartialFailures_ShouldRestartFromTheFailedStep", CanResume_WhenTheJobEndedWithPartialFailures_ShouldRestartFromTheFailedStep));

        void NotLaunched_WhenAResumeRedidThePhase_ShouldCountOnlyTheStepsNeverRedone()
        {
            var resumed = JobResume.Prepare(Partial() with { State = JobState.Error }, "b@x.example", DateTimeOffset.UnixEpoch);
            // Resume: subtask 1 is scheduled again (later step), 2 is still waiting for its turn.
            var redone = resumed with
            {
                Steps = [.. resumed.Steps, new JobStepDto { Index = 3, Label = "Vérifications de n2", Phase = 1, State = JobState.Ok }],
                State = JobState.Ok
            };
            Assert.Multiple(() =>
            {
                Assert.That(resumed.Steps.Where(s => s.Phase == 1).All(s => s.Resumed), Is.True);
                Assert.That(JobRules.NotLaunched(resumed), Is.EqualTo(1), "la sous-tâche pas encore refaite garde son étape non lancée");
                Assert.That(JobRules.NotLaunched(redone), Is.EqualTo(0), "refaite : plus comptée");
                Assert.That(JobRules.NotLaunched(redone with { Steps = [.. redone.Steps, new JobStepDto { Index = 4, Label = "Jamais lancée", Phase = 2, State = JobState.Skipped }] }),
                    Is.EqualTo(1), "une étape jamais lancée reste comptée");
            });
        }

        void Evacuation_WhenProxmoxLocksTheVm_ShouldSayLockedInsteadOfLocalResourcesAndMoveItWhenForced()
        {
            var nodes = new[] { new PlacementNode("n1", true, 10 * Gib, 64 * Gib), new PlacementNode("n2", true, 10 * Gib, 64 * Gib) };
            var locked = new EvacuationCandidate(7, true, 2 * Gib, 4 * Gib, null, _NoRefusal, [], Locked: "backup");

            var refused = EvacuationPlanner.Plan("n1", nodes, [locked], 10).Single();
            var forced = EvacuationPlanner.Plan("n1", nodes, [locked], 10, forced: new HashSet<int> { 7 }).Single();
            var force = EvacuationPlanner.ForceTargets("n1", nodes, [locked], 10);
            Assert.Multiple(() =>
            {
                Assert.That(refused.Target, Is.Null);
                Assert.That(refused.Reasons, Is.EqualTo(new[] { string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Placement_VmLocked, "backup") }));
                Assert.That(refused.Reasons[0], Does.StartWith("VM verrouillée (backup)").And.Not.Contain("ressources locales"));
                Assert.That(forced.Target, Is.EqualTo("n2"), "« déplacer quand même » : sa migration attendra le verrou");
                Assert.That(force, Does.ContainKey(7), "l'hôte proposé pour la déplacer quand même");
            });
        }

        void BlockedByStuckGuests_WhenTheFirstBlockingCheckIsTheNonMigratableOne_ShouldLetTheJobAskInsteadOfRefusing()
        {
            var checks = new[]
            {
                new MaintenanceCheckDto { Code = "quorum", Label = "Quorum", Status = MaintenanceCheckStatus.Ok, Message = "ok" },
                new MaintenanceCheckDto { Code = MaintenancePlanner.NonMigratableCode, Label = "VM non migrables", Status = MaintenanceCheckStatus.Blocking, Message = "1 VM bloque" },
                new MaintenanceCheckDto { Code = "load", Label = "Charge", Status = MaintenanceCheckStatus.Blocking, Message = "trop chargé" }
            };
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.BlockedByStuckGuests(checks, "1 VM bloque"), Is.True);
                Assert.That(MaintenancePlanner.BlockedByStuckGuests(checks, "autre raison"), Is.False, "bloquée pour une autre raison (autre opération en cours…)");
                Assert.That(MaintenancePlanner.BlockedByStuckGuests(checks.Take(1), null), Is.False);
                Assert.That(MaintenancePlanner.BlockedByStuckGuests([checks[0], checks[2], checks[1]], "trop chargé"), Is.False, "une autre vérification bloque en premier");
            });
        }

        void CanResume_WhenTheJobEndedWithPartialFailures_ShouldRestartFromTheFailedStep()
        {
            var job = Partial();
            Assert.Multiple(() =>
            {
                Assert.That(JobResume.CanResume(job), Is.True, "« Reprendre » aussi après « Échecs partiels »");
                Assert.That(JobResume.FirstToRedo(job), Is.EqualTo(1), "repart du geste en échec");
                Assert.That(JobResume.CanResume(job with { Phases = [.. job.Phases.Select(p => p with { State = JobState.Ok, ContinuedBy = null })], Steps = [.. job.Steps.Select(s => s with { State = JobState.Ok })] }),
                    Is.False, "rien à refaire");
            });
        }
    }
}
