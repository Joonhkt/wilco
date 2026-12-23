using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Jobs tab of the Tasks page: the remaining time and the done part of a running job, as in My tasks.</summary>
[TestFixture]
public sealed class JobLiveRulesTests
{
    private static readonly DateTimeOffset _Start = new(2026, 10, 24, 10, 0, 0, TimeSpan.Zero);

    private static JobDto Job(string tool, params JobState[] steps) => new()
    {
        Id = "j", Tool = tool, Title = "t", DatacenterId = "dc", DatacenterName = "DC", RequestedBy = "me", StartedAt = _Start,
        State = steps.All(s => s is JobState.Ok) ? JobState.Ok : JobState.Running,
        Steps = [.. steps.Select((s, i) => new JobStepDto { Index = i, Label = $"étape {i}", State = s })]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Remaining_WhenNothingIsDoneOrTheJobIsOver_ShouldNotGuess", Remaining_WhenNothingIsDoneOrTheJobIsOver_ShouldNotGuess),
            ("StepFraction_ShouldBeFinishedStepsOverTotal", StepFraction_ShouldBeFinishedStepsOverTotal),
            ("Remaining_WhenTheLogGivesAnEstimate_ShouldUseIt", Remaining_WhenTheLogGivesAnEstimate_ShouldUseIt),
            ("Remaining_WhenOnlyStepsAreKnown_ShouldApplyTheAveragePaceToTheRest", Remaining_WhenOnlyStepsAreKnown_ShouldApplyTheAveragePaceToTheRest),
            ("Remaining_WhenABulkJobHasFinishedSomeVms_ShouldUseItsEstimatedEnd", Remaining_WhenABulkJobHasFinishedSomeVms_ShouldUseItsEstimatedEnd));

        void Remaining_WhenNothingIsDoneOrTheJobIsOver_ShouldNotGuess()
        {
            Assert.Multiple(() =>
            {
                Assert.That(JobLiveRules.Remaining(Job(ToolIds.GuestRestore, JobState.Running, JobState.Pending), null, _Start.AddMinutes(1)), Is.Null, "aucune étape finie");
                Assert.That(JobLiveRules.Remaining(Job(ToolIds.GuestRestore, JobState.Ok, JobState.Ok), null, _Start.AddMinutes(1)), Is.Null, "job fini");
            });
        }

        void StepFraction_ShouldBeFinishedStepsOverTotal()
        {
            Assert.Multiple(() =>
            {
                Assert.That(JobLiveRules.StepFraction(Job(ToolIds.GuestRestore, JobState.Ok, JobState.Running, JobState.Pending, JobState.Pending)), Is.EqualTo(0.25));
                Assert.That(JobLiveRules.StepFraction(Job(ToolIds.GuestRestore)), Is.Null);
            });
        }

        void Remaining_WhenTheLogGivesAnEstimate_ShouldUseIt()
        {
            var job = Job(ToolIds.GuestRestore, JobState.Running, JobState.Pending);

            var remaining = JobLiveRules.Remaining(job, new TaskProgress(0.4, TimeSpan.FromMinutes(3), null), _Start.AddMinutes(2));

            Assert.That(remaining, Is.EqualTo(TimeSpan.FromMinutes(3)));
        }

        void Remaining_WhenOnlyStepsAreKnown_ShouldApplyTheAveragePaceToTheRest()
        {
            var job = Job(ToolIds.GuestRestore, JobState.Ok, JobState.Ok, JobState.Running, JobState.Pending);

            var remaining = JobLiveRules.Remaining(job, null, _Start.AddMinutes(10));

            Assert.That(remaining, Is.EqualTo(TimeSpan.FromMinutes(10)), "2 étapes en 10 min : 5 min chacune, 2 restantes");
        }

        void Remaining_WhenABulkJobHasFinishedSomeVms_ShouldUseItsEstimatedEnd()
        {
            var job = Job(ToolIds.BulkPower, JobState.Ok, JobState.Running, JobState.Pending, JobState.Pending);

            var remaining = JobLiveRules.Remaining(job, null, _Start.AddMinutes(3));

            Assert.That(remaining, Is.EqualTo(TimeSpan.FromMinutes(9)), "1 VM en 3 min : 3 restantes");
        }
    }
}
