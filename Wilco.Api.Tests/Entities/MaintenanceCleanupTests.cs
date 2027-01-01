using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Cleanup by hand after a maintenance stopped before "Check": noout and HA maintenance left in place.</summary>
[TestFixture]
public sealed class MaintenanceCleanupTests
{
    private const string HaEnable = "ha-manager crm-command node-maintenance enable pve-node-03";
    private const string HaDisable = "ha-manager crm-command node-maintenance disable pve-node-03";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("HandledNoout_WhenTheNooutStepsWereOnlyPlannedOrFailed_ShouldBeFalseSoTheOlderLeftoverIsStillFound", HandledNoout_WhenTheNooutStepsWereOnlyPlannedOrFailed_ShouldBeFalseSoTheOlderLeftoverIsStillFound),
            ("Pending_WhenShutdownWithoutReturn_ShouldListPowerOnWithoutCommand", Pending_WhenShutdownWithoutReturn_ShouldListPowerOnWithoutCommand),
            ("Pending_WhenHaExitDetectedOrFoundNotInMaintenance_ShouldBeEmpty", Pending_WhenHaExitDetectedOrFoundNotInMaintenance_ShouldBeEmpty),
            ("LeftNoout_WhenControlRemovedItOrTheJobRuns_ShouldBeFalse", LeftNoout_WhenControlRemovedItOrTheJobRuns_ShouldBeFalse),
            ("Pending_WhenInterruptedAfterPreparing_ShouldAskToUnsetNooutAndLeaveHaMaintenance", Pending_WhenInterruptedAfterPreparing_ShouldAskToUnsetNooutAndLeaveHaMaintenance),
            ("Pending_WhenStillRunningOrNotAMaintenance_ShouldBeEmpty", Pending_WhenStillRunningOrNotAMaintenance_ShouldBeEmpty),
            ("Pending_WhenControlRemovedEverything_ShouldBeEmpty", Pending_WhenControlRemovedEverything_ShouldBeEmpty),
            ("Pending_WhenNooutWasAlreadySetOrHaMaintenanceSkipped_ShouldNotAskAnything", Pending_WhenNooutWasAlreadySetOrHaMaintenanceSkipped_ShouldNotAskAnything),
            ("Pending_WhenNooutWasSetByHand_ShouldAskToUnsetIt", Pending_WhenNooutWasSetByHand_ShouldAskToUnsetIt),
            ("Pending_WhenHaDetected_ShouldListDisable", Pending_WhenHaDetected_ShouldListDisable));

        void HandledNoout_WhenTheNooutStepsWereOnlyPlannedOrFailed_ShouldBeFalseSoTheOlderLeftoverIsStillFound()
        {
            // Bring back interrupted before having removed noout: its "remove noout" line exists, but it did nothing.
            var planned = Job(JobState.Cancelled, Step(Messages.Maintenance_Step_NooutUnset, JobState.Cancelled, null));
            var failed = Job(JobState.Error, Step(Messages.Maintenance_Step_NooutUnset, JobState.Error, null));
            var removed = Job(JobState.Ok, Step(Messages.Maintenance_Step_NooutUnset, JobState.Ok, Messages.Maintenance_NooutUnset));
            // OK steps that set or removed nothing: "already set", "left as is", Ceph absent.
            var already = Job(JobState.Ok, Step(Messages.Maintenance_Step_NooutSet, JobState.Ok, Messages.Maintenance_NooutAlready),
                Step(Messages.Maintenance_Step_NooutUnset, JobState.Ok, Messages.Maintenance_NooutKept));
            var leftover = Job(JobState.Ok, Step(Messages.Maintenance_Step_NooutUnset, JobState.Ok, string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_NooutLeftoverUnset, "pve-01", "x")));

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceCleanup.HandledNoout(planned), Is.False);
                Assert.That(MaintenanceCleanup.HandledNoout(failed), Is.False);
                Assert.That(MaintenanceCleanup.HandledNoout(removed), Is.True);
                Assert.That(MaintenanceCleanup.HandledNoout(already), Is.False);
                Assert.That(MaintenanceCleanup.HandledNoout(leftover), Is.True);
            });
        }

        void Pending_WhenShutdownWithoutReturn_ShouldListPowerOnWithoutCommand()
        {
            var job = Job(JobState.Ok,
                Step(Messages.Maintenance_Step_NooutSet, JobState.Ok, Messages.Maintenance_NooutSet),
                Manual("Maintenance HA", HaEnable, JobManualResolution.Detected),
                Step(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Step_NodeShutdown, "pve-node-03"), JobState.Ok, "arrêt demandé"))
                with { Origin = "/tools?dc=dc&tool=maintenance&choice=pve-node-03" };

            var leftovers = MaintenanceCleanup.Pending(job);

            Assert.Multiple(() =>
            {
                Assert.That(leftovers.Select(l => l.Command), Is.EqualTo(new[] { MaintenanceCleanup.NooutUnset, HaDisable, null }));
                Assert.That(leftovers[^1].Instruction, Does.Contain("pve-node-03").And.Contain("Reprendre"));
                Assert.That(MaintenanceCleanup.LeftNoout(job), Is.True, "« Contrôler » du préréglage Récupérer le retirera");
            });
        }

        void Pending_WhenHaExitDetectedOrFoundNotInMaintenance_ShouldBeEmpty()
        {
            var detected = Job(JobState.Ok, Manual("Maintenance HA", HaEnable, JobManualResolution.Done), Manual("Fin", HaDisable, JobManualResolution.Detected));
            var notIn = Job(JobState.Ok, Manual("Maintenance HA", HaEnable, JobManualResolution.Done),
                Step(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Step_HaDisable, "pve-node-03"), JobState.Ok, "pas en maintenance"));

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceCleanup.Pending(detected), Is.Empty);
                Assert.That(MaintenanceCleanup.Pending(notIn), Is.Empty, "« Sortir de maintenance » ne l'y a pas vu");
            });
        }

        void LeftNoout_WhenControlRemovedItOrTheJobRuns_ShouldBeFalse()
        {
            var removed = Job(JobState.Ok, Step(Messages.Maintenance_Step_NooutSet, JobState.Ok, Messages.Maintenance_NooutSet),
                Step(Messages.Maintenance_Step_NooutUnset, JobState.Ok, Messages.Maintenance_NooutUnset));
            var running = Job(JobState.Running, Step(Messages.Maintenance_Step_NooutSet, JobState.Ok, Messages.Maintenance_NooutSet));

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceCleanup.LeftNoout(removed), Is.False);
                Assert.That(MaintenanceCleanup.LeftNoout(running), Is.False);
            });
        }

        void Pending_WhenInterruptedAfterPreparing_ShouldAskToUnsetNooutAndLeaveHaMaintenance()
        {
            var job = Job(JobState.Cancelled,
                Step(Messages.Maintenance_Step_NooutSet, JobState.Ok, Messages.Maintenance_NooutSet),
                Manual("Maintenance HA", HaEnable, JobManualResolution.Done),
                Step(Messages.Maintenance_Step_NooutUnset, JobState.Skipped, null),
                Manual("Fin de la maintenance HA", HaDisable, null, JobState.Skipped));

            var leftovers = MaintenanceCleanup.Pending(job);

            Assert.That(leftovers.Select(l => l.Command), Is.EqualTo(new[] { "ceph osd unset noout", HaDisable }));
        }

        void Pending_WhenStillRunningOrNotAMaintenance_ShouldBeEmpty()
        {
            var steps = new[] { Step(Messages.Maintenance_Step_NooutSet, JobState.Ok, Messages.Maintenance_NooutSet) };

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceCleanup.Pending(Job(JobState.Running, steps)), Is.Empty, "« Contrôler » peut encore le retirer");
                Assert.That(MaintenanceCleanup.Pending(Job(JobState.Cancelled, steps) with { Tool = ToolIds.Evacuate }), Is.Empty);
            });
        }

        void Pending_WhenControlRemovedEverything_ShouldBeEmpty()
        {
            var job = Job(JobState.Ok,
                Step(Messages.Maintenance_Step_NooutSet, JobState.Ok, Messages.Maintenance_NooutSet),
                Manual("Maintenance HA", HaEnable, JobManualResolution.Done),
                Step(Messages.Maintenance_Step_NooutUnset, JobState.Ok, Messages.Maintenance_NooutUnset),
                Manual("Fin de la maintenance HA", HaDisable, JobManualResolution.Done));

            Assert.That(MaintenanceCleanup.Pending(job), Is.Empty);
        }

        void Pending_WhenNooutWasAlreadySetOrHaMaintenanceSkipped_ShouldNotAskAnything()
        {
            // noout already set before the maintenance: it stays so on purpose; HA maintenance passed: nothing to lift.
            var job = Job(JobState.Error,
                Step(Messages.Maintenance_Step_NooutSet, JobState.Ok, Messages.Maintenance_NooutAlready),
                Manual("Maintenance HA", HaEnable, JobManualResolution.Skipped));

            Assert.That(MaintenanceCleanup.Pending(job), Is.Empty);
        }

        void Pending_WhenNooutWasSetByHand_ShouldAskToUnsetIt()
        {
            var job = Job(JobState.Cancelled, Manual(Messages.Maintenance_Step_NooutSet, "ceph osd set noout", JobManualResolution.Done));

            Assert.That(MaintenanceCleanup.Pending(job).Single().Instruction, Is.EqualTo(Messages.Maintenance_Cleanup_Noout));
        }

        void Pending_WhenHaDetected_ShouldListDisable()
        {
            var job = Job(JobState.Cancelled, Manual("Maintenance HA", HaEnable, JobManualResolution.Detected));

            Assert.That(MaintenanceCleanup.Pending(job).Select(l => l.Command), Is.EqualTo(new[] { HaDisable }), "constatée par l'application : posée");
        }
    }

    private static JobDto Job(JobState state, params JobStepDto[] steps) => new()
    {
        Id = "job", Tool = ToolIds.Maintenance, Title = "Maintenance de pve-node-03", DatacenterId = "dc", DatacenterName = "DC", RequestedBy = "moi",
        State = state, Steps = steps.Select((s, i) => s with { Index = i }).ToList()
    };

    private static JobStepDto Step(string label, JobState state, string? message) => new() { Label = label, State = state, Message = message };

    private static JobStepDto Manual(string label, string command, JobManualResolution? resolution, JobState state = JobState.Ok) => new()
    {
        Label = label, State = resolution is null ? state : JobState.Ok,
        Manual = new JobManualActionDto { Instruction = label, Command = command, Resolution = resolution }
    };


    [TestCase(JobState.Error, true)]
    [TestCase(JobState.Ok, false)]
    public void Pending_WhenBackupsWerePaused_ShouldAskToTurnThemBackOnUnlessResumed(JobState resumed, bool left)
    {
        var paused = Step(Messages.Maintenance_Step_BackupsPause, JobState.Ok, string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_BackupsPaused, "nuit"));

        Assert.That(MaintenanceCleanup.Pending(Job(JobState.Error, paused, Step(Messages.Maintenance_Step_BackupsResume, resumed, null))).Select(l => l.Instruction),
            Is.EqualTo(left ? new[] { Messages.Maintenance_Cleanup_Backups } : []));
    }

    [Test]
    public void LeftNoout_WhenTheClusterWasStoppedOnItsSecondServer_ShouldReadTheLastStep()
    {
        JobStepDto At(int index, string label, string message) => Step(label, JobState.Ok, message) with { Index = index };
        JobStepDto[] steps =
        [
            At(1, Messages.Maintenance_Step_NooutSet, Messages.Maintenance_NooutSet), At(5, Messages.Maintenance_Step_NooutUnset, Messages.Maintenance_NooutUnset),
            At(9, Messages.Maintenance_Step_NooutSet, Messages.Maintenance_NooutSet)
        ];

        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceCleanup.LeftNoout(Job(JobState.Cancelled, steps)), Is.True, "posé à nouveau pour le second serveur");
            Assert.That(MaintenanceCleanup.LeftNoout(Job(JobState.Ok, steps[..2])), Is.False);
        });
    }

    [Test]
    public void Covers_WhenTheMaintenanceIsOfTheClusterOrOfTheNode_ShouldBeTrueOnlyThen()
    {
        var job = Job(JobState.Ok);
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceCleanup.Covers(job with { Origin = MaintenancePlanner.WizardPath("dc", MaintenancePlanner.ClusterChoice, MaintenancePlanner.PresetReboot) }, "pve1"), Is.True);
            Assert.That(MaintenanceCleanup.Covers(job with { Origin = AppLinks.Datacenter(job.DatacenterId) }, "pve1"), Is.True, "lancée depuis la page du datacenter");
            Assert.That(MaintenanceCleanup.Covers(job with { Origin = MaintenancePlanner.WizardPath("dc", "pve1") }, "pve1"), Is.True);
            Assert.That(MaintenanceCleanup.Covers(job with { Origin = MaintenancePlanner.WizardPath("dc", "pve2") }, "pve1"), Is.False);
            Assert.That(MaintenanceCleanup.Covers(job with { Origin = null }, "pve1"), Is.False);
        });
    }
}
