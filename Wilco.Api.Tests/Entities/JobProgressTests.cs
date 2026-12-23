using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Overall progress of an operation on several VMs: average of the steps, never full before the end.</summary>
[TestFixture]
public sealed class JobProgressTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Overall_WhenTwoVmsRunAt60And75_ShouldAverageTo67Point5", Overall_WhenTwoVmsRunAt60And75_ShouldAverageTo67Point5),
            ("Overall_WhenNothingIsReadable_ShouldStayAtZeroWhileVmsRun", Overall_WhenNothingIsReadable_ShouldStayAtZeroWhileVmsRun),
            ("Overall_WhenStepsAreMixed_ShouldCountDoneAndFailedAsFinishedAndPendingAsZero", Overall_WhenStepsAreMixed_ShouldCountDoneAndFailedAsFinishedAndPendingAsZero),
            ("Percent_WhenARunningVmIsAt100_ShouldNotReachHundredUntilItsStepIsDone", Percent_WhenARunningVmIsAt100_ShouldNotReachHundredUntilItsStepIsDone),
            ("Percent_WhenEveryStepIsFinished_ShouldBeHundred", Percent_WhenEveryStepIsFinished_ShouldBeHundred));
    }

    private static void Overall_WhenTwoVmsRunAt60And75_ShouldAverageTo67Point5()
    {
        var job = Job(JobState.Running, JobState.Running);

        Assert.That(JobProgress.Overall(job, s => s.Index == 0 ? 0.60 : 0.75), Is.EqualTo(0.675).Within(1e-9));
        Assert.That(JobProgress.Percent(job, s => s.Index == 0 ? 0.60 : 0.75), Is.EqualTo(68), "un demi s'arrondit au-dessus");
    }

    private static void Overall_WhenNothingIsReadable_ShouldStayAtZeroWhileVmsRun()
    {
        var job = Job(JobState.Running, JobState.Running);

        Assert.That(JobProgress.Overall(job), Is.Zero, "la barre bleue ne doit pas être pleine");
        Assert.That(JobProgress.Percent(job), Is.Zero);
    }

    private static void Overall_WhenStepsAreMixed_ShouldCountDoneAndFailedAsFinishedAndPendingAsZero()
    {
        // done, failed, running at 50%, pending: (1 + 1 + 0.5 + 0) / 4
        var job = Job(JobState.Ok, JobState.Error, JobState.Running, JobState.Pending);

        Assert.That(JobProgress.Overall(job, _ => 0.5), Is.EqualTo(0.625).Within(1e-9));
    }

    private static void Percent_WhenARunningVmIsAt100_ShouldNotReachHundredUntilItsStepIsDone()
    {
        var job = Job(JobState.Ok, JobState.Running);

        Assert.That(JobProgress.Percent(job, _ => 1.0), Is.EqualTo(99));
    }

    private static void Percent_WhenEveryStepIsFinished_ShouldBeHundred()
    {
        var job = Job(JobState.Ok, JobState.Warning, JobState.Error);

        Assert.That(JobProgress.Percent(job), Is.EqualTo(100));
    }

    private static JobDto Job(params JobState[] states) => new()
    {
        Id = "j1",
        Tool = ToolIds.Migration,
        Title = "Migration de 2 VM vers pve-node-12",
        DatacenterId = "dc",
        DatacenterName = "Paris",
        RequestedBy = "alice",
        StartedAt = new DateTimeOffset(2026, 11, 2, 14, 27, 0, TimeSpan.Zero),
        State = JobState.Running,
        Steps = [.. states.Select((s, i) => new JobStepDto { Index = i, Label = $"vm-{i} ({100 + i})", State = s })]
    };
}
