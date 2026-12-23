using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>SignalR echoes: a task or job received twice in the same state is only redistributed once (a single "Done" toast).</summary>
[TestFixture]
public sealed class HubEchoFilterTests
{
    private static TaskDto Task(TaskState state) => new()
    {
        Upid = "UPID:lyon-pve-01:0001:qmstart:100:root@pam!wilco:", DatacenterId = "dc", DatacenterName = "Lyon Lab", Node = "lyon-pve-01",
        State = state, StartedAt = new DateTimeOffset(2026, 10, 7, 12, 0, 0, TimeSpan.Zero)
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("IsEcho_WhenAJobAdvances_ShouldLetEachStepThrough", IsEcho_WhenAJobAdvances_ShouldLetEachStepThrough),
            ("IsEcho_WhenTheSameFinishedTaskArrivesTwice_ShouldKeepOnlyTheFirst", IsEcho_WhenTheSameFinishedTaskArrivesTwice_ShouldKeepOnlyTheFirst),
            ("IsEcho_WhenCapacityIsExceeded_ShouldForgetTheOldestTasks", IsEcho_WhenCapacityIsExceeded_ShouldForgetTheOldestTasks));

        void IsEcho_WhenAJobAdvances_ShouldLetEachStepThrough()
        {
            var filter = new HubEchoFilter();
            var job = new JobDto
            {
                Id = "j1", Tool = "labo", Title = "Labo", DatacenterId = "dc", DatacenterName = "Lyon Lab", RequestedBy = "demo",
                Steps = [new JobStepDto { Index = 0, Label = "Cloner", State = JobState.Running }]
            };
            var advanced = job with { Steps = [new JobStepDto { Index = 0, Label = "Cloner", State = JobState.Ok }] };

            Assert.Multiple(() =>
            {
                Assert.That(filter.IsEcho(job), Is.False);
                Assert.That(filter.IsEcho(job with { Steps = [new JobStepDto { Index = 0, Label = "Cloner", State = JobState.Running }] }), Is.True);
                Assert.That(filter.IsEcho(advanced), Is.False, "étape finie");
            });
        }

        void IsEcho_WhenTheSameFinishedTaskArrivesTwice_ShouldKeepOnlyTheFirst()
        {
            var filter = new HubEchoFilter();

            Assert.Multiple(() =>
            {
                Assert.That(filter.IsEcho(Task(TaskState.Running)), Is.False, "lancée");
                Assert.That(filter.IsEcho(Task(TaskState.Running)), Is.True, "écho du lancement");
                Assert.That(filter.IsEcho(Task(TaskState.Ok)), Is.False, "fin");
                Assert.That(filter.IsEcho(Task(TaskState.Ok) with { }), Is.True, "écho de la fin (copie désérialisée)");
            });
        }

        void IsEcho_WhenCapacityIsExceeded_ShouldForgetTheOldestTasks()
        {
            var filter = new HubEchoFilter(capacity: 1);
            filter.IsEcho(Task(TaskState.Ok));
            filter.IsEcho(Task(TaskState.Ok) with { Upid = "UPID:other" });

            Assert.That(filter.IsEcho(Task(TaskState.Ok)), Is.False, "oubliée au-delà de la capacité");
        }
    }
}
