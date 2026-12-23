using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Chosen steps of a maintenance (read from the job) and estimated end.</summary>
[TestFixture]
public sealed class MaintenanceChosenStepsTests
{
    private static readonly DateTimeOffset _Start = new(2026, 11, 2, 16, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Of_WhenOnlyThreeStepsWereChecked_ShouldListThemInTheWizardOrder", Of_WhenOnlyThreeStepsWereChecked_ShouldListThemInTheWizardOrder),
            ("Of_WhenAStepFailed_ShouldBeRedAndWhenRunningBlue", Of_WhenAStepFailed_ShouldBeRedAndWhenRunningBlue),
            ("Of_WhenTheJobHasNoResumeData_ShouldBeEmpty", Of_WhenTheJobHasNoResumeData_ShouldBeEmpty),
            ("Combine_WhenSeveralServersRun_ShouldTakeTheWorst", Combine_WhenSeveralServersRun_ShouldTakeTheWorst),
            ("Remaining_WhenTooEarly_ShouldBeNull", Remaining_WhenTooEarly_ShouldBeNull),
            ("Remaining_WhenAQuarterIsDoneAfter10Minutes_ShouldBe30Minutes", Remaining_WhenAQuarterIsDoneAfter10Minutes_ShouldBe30Minutes),
            ("Remaining_WhenFinishedOrFull_ShouldBeNull", Remaining_WhenFinishedOrFull_ShouldBeNull),
            ("Remaining_WhenAlmostDone_ShouldNeverBeInThePast", Remaining_WhenAlmostDone_ShouldNeverBeInThePast),
            ("Remaining_WhenTheCurrentStepIsAKnownWait_ShouldIncludeWhatIsLeftOfIt", Remaining_WhenTheCurrentStepIsAKnownWait_ShouldIncludeWhatIsLeftOfIt));
    }

    private static void Remaining_WhenTheCurrentStepIsAKnownWait_ShouldIncludeWhatIsLeftOfIt()
    {
        // The remainder said "~1 min more" during a 5 min wait.
        var now = _Start.AddMinutes(10);
        var watch = new JobWatchDto { Reason = "Ceph", Measure = "HEALTH_WARN", StartedAt = now.AddMinutes(-1), MeasuredAt = now, NextCheckAt = now, Deadline = now.AddMinutes(4) };
        var waiting = new JobDto
        {
            Id = "j", Tool = ToolIds.Maintenance, Title = "t", DatacenterId = "dc", DatacenterName = "DC", RequestedBy = "a", StartedAt = _Start,
            Steps = [new JobStepDto { Index = 0, Label = "Ceph", State = JobState.Running, Watch = watch }]
        };
        var expected = waiting with { Steps = [new JobStepDto { Index = 0, Label = "Windows", State = JobState.Running, StartedAt = now.AddMinutes(-2), ExpectedSeconds = 300 }] };
        var person = waiting with
        {
            Steps = [new JobStepDto { Index = 0, Label = "Feu vert", State = JobState.Waiting, Manual = new JobManualActionDto { Instruction = "Lancer", Gate = true } }]
        };
        Assert.Multiple(() =>
        {
            Assert.That(JobEta.Remaining(waiting, now, 0.9), Is.EqualTo(TimeSpan.FromMinutes(4)), "au moins ce qui reste de l'attente");
            Assert.That(JobEta.Remaining(expected, now, 0.9), Is.EqualTo(TimeSpan.FromMinutes(3)), "durée attendue de l'étape");
            Assert.That(JobEta.Remaining(waiting, now, 0.25), Is.EqualTo(TimeSpan.FromMinutes(30)), "l'extrapolation plus longue l'emporte");
            Assert.That(JobEta.Remaining(person, now, 0.5), Is.Null, "attend une personne : fin inconnue");
        });
    }

    private static void Of_WhenOnlyThreeStepsWereChecked_ShouldListThemInTheWizardOrder()
    {
        var ops = MaintenanceOperations.Return | MaintenanceOperations.Evacuate | MaintenanceOperations.Update;
        var job = Job(ops, Phase(0, MaintenanceOperations.Evacuate, JobState.Ok), Phase(1, MaintenanceOperations.Update, JobState.Running),
            Phase(2, MaintenanceOperations.Return, JobState.Pending));

        var chosen = MaintenanceChosenSteps.Of(job);

        Assert.That(chosen.Select(c => (c.Operation, c.State)), Is.EqualTo(new[]
        {
            (MaintenanceOperations.Evacuate, JobState.Ok), (MaintenanceOperations.Update, JobState.Running), (MaintenanceOperations.Return, JobState.Pending)
        }));
    }

    private static void Of_WhenAStepFailed_ShouldBeRedAndWhenRunningBlue()
    {
        var job = Job(MaintenanceOperations.Evacuate | MaintenanceOperations.Update, Phase(0, MaintenanceOperations.Evacuate, JobState.Error), Phase(1, MaintenanceOperations.Update, JobState.Pending));

        var chosen = MaintenanceChosenSteps.Of(job);

        Assert.That(JobStepProgress.Tone(chosen[0].State), Is.EqualTo(JobStepTone.Failed));
        Assert.That(JobStepProgress.Tone(chosen[1].State), Is.EqualTo(JobStepTone.Running));
    }

    private static void Of_WhenTheJobHasNoResumeData_ShouldBeEmpty() =>
        Assert.That(MaintenanceChosenSteps.Of(Job(MaintenanceOperations.None)), Is.Empty);

    private static void Combine_WhenSeveralServersRun_ShouldTakeTheWorst()
    {
        Assert.That(MaintenanceChosenSteps.Combine([JobState.Ok, JobState.Running], false), Is.EqualTo(JobState.Running));
        Assert.That(MaintenanceChosenSteps.Combine([JobState.Ok, JobState.Pending], false), Is.EqualTo(JobState.Pending));
        Assert.That(MaintenanceChosenSteps.Combine([JobState.Ok, JobState.Skipped], false), Is.EqualTo(JobState.Ok));
        Assert.That(MaintenanceChosenSteps.Combine([JobState.Ok, JobState.Error, JobState.Running], false), Is.EqualTo(JobState.Error));
        Assert.That(MaintenanceChosenSteps.Combine([], true), Is.EqualTo(JobState.Ok), "étape retirée par l'API (rien à récupérer) : faite avec le job");
    }

    private static void Remaining_WhenTooEarly_ShouldBeNull()
    {
        Assert.That(JobEta.Remaining(_Start, _Start.AddSeconds(50), 0.5, false), Is.Null, "moins d'une minute");
        Assert.That(JobEta.Remaining(_Start, _Start.AddMinutes(10), 0.04, false), Is.Null, "moins de 5 %");
    }

    private static void Remaining_WhenAQuarterIsDoneAfter10Minutes_ShouldBe30Minutes() =>
        Assert.That(JobEta.Remaining(_Start, _Start.AddMinutes(10), 0.25, false), Is.EqualTo(TimeSpan.FromMinutes(30)));

    private static void Remaining_WhenFinishedOrFull_ShouldBeNull()
    {
        Assert.That(JobEta.Remaining(_Start, _Start.AddMinutes(10), 0.5, true), Is.Null);
        Assert.That(JobEta.Remaining(_Start, _Start.AddMinutes(10), 1, false), Is.Null);
    }

    private static void Remaining_WhenAlmostDone_ShouldNeverBeInThePast() =>
        Assert.That(JobEta.Remaining(_Start, _Start.AddMinutes(10), 0.99, false)!.Value, Is.GreaterThan(TimeSpan.Zero));

    private static JobPhaseDto Phase(int index, MaintenanceOperations operation, JobState state) =>
        new() { Index = index, Label = $"pve1 : {MaintenancePlanner.Label(operation)}", Group = "pve1", State = state };

    private static JobDto Job(MaintenanceOperations operations, params JobPhaseDto[] phases) => new()
    {
        Id = "m1", Tool = ToolIds.Maintenance, Title = "Maintenance de pve1", DatacenterId = "dc", DatacenterName = "Paris", RequestedBy = "alice",
        StartedAt = _Start, State = JobState.Running, Phases = phases,
        ResumeData = operations == MaintenanceOperations.None ? null : MaintenanceResume.Serialize(new MaintenanceResumeData { Node = "pve1", Operations = operations })
    };
}
