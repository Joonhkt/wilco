using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Running task longer than usual: median of the same tasks finished OK on the same target.</summary>
[TestFixture]
public sealed class TaskLongerTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static TaskDto Task(string upid, TaskState state, int startedMinutesAgo, int? minutes, string target = "100", string type = "vzdump") => new()
    {
        Upid = upid, DatacenterId = "dc", DatacenterName = "dc", Node = "pve1", Type = type, TargetId = target, State = state,
        StartedAt = _Now.AddMinutes(-startedMinutesAgo), EndedAt = minutes is { } m ? _Now.AddMinutes(-startedMinutesAgo + m) : null
    };

    private static List<TaskDto> History(int minutes = 20) =>
        [Task("h1", TaskState.Ok, 1000, minutes), Task("h2", TaskState.Ok, 900, minutes), Task("h3", TaskState.Ok, 800, minutes)];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Longer_WhenTheReferenceCountIsLowered_ShouldFlagWithFewerTasks", Longer_WhenTheReferenceCountIsLowered_ShouldFlagWithFewerTasks),
            ("Longer_WhenRunningPastTheMedian_ShouldFlagIt", Longer_WhenRunningPastTheMedian_ShouldFlagIt),
            ("Longer_WhenRunningUnderThePercent_ShouldNotFlagIt", Longer_WhenRunningUnderThePercent_ShouldNotFlagIt),
            ("Longer_WhenFewerThanThreeReferences_ShouldNotFlagIt", Longer_WhenFewerThanThreeReferences_ShouldNotFlagIt),
            ("Longer_WhenOtherTargetOrFailedReferences_ShouldIgnoreThem", Longer_WhenOtherTargetOrFailedReferences_ShouldIgnoreThem));

        void Longer_WhenTheReferenceCountIsLowered_ShouldFlagWithFewerTasks() =>
            Assert.That(TaskDisplay.Longer([.. History().Take(2), Task("run", TaskState.Running, 600, null)], _Now, 150, 2), Is.EquivalentTo(new[] { "run" }));

        void Longer_WhenRunningPastTheMedian_ShouldFlagIt() =>
            Assert.That(TaskDisplay.Longer([.. History(), Task("run", TaskState.Running, 31, null)], _Now, 150), Is.EquivalentTo(new[] { "run" }));

        void Longer_WhenRunningUnderThePercent_ShouldNotFlagIt() =>
            Assert.That(TaskDisplay.Longer([.. History(), Task("run", TaskState.Running, 29, null)], _Now, 150), Is.Empty);

        void Longer_WhenFewerThanThreeReferences_ShouldNotFlagIt() =>
            Assert.That(TaskDisplay.Longer([.. History().Take(2), Task("run", TaskState.Running, 600, null)], _Now, 150), Is.Empty);

        void Longer_WhenOtherTargetOrFailedReferences_ShouldIgnoreThem() =>
            Assert.That(TaskDisplay.Longer([.. History(), Task("x", TaskState.Error, 500, 1), Task("run", TaskState.Running, 600, null, target: "200")], _Now, 150), Is.Empty);
    }
}
