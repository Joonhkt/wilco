using Entities.Models;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Return of a VM launched in a step: never recorded as "returned" when its migration failed.</summary>
[TestFixture]
public sealed class MaintenanceReturnMoveTests
{
    private const string _Upid = "UPID:pve2:0001:0002:0003:qmigrate:101:root@pam:";

    [TestCase(TaskState.Error, false)]
    [TestCase(TaskState.Ok, true)]
    public async Task RunAsync_WhenTheMigrationTaskEnds_ShouldMarkTheVmReturnedOnlyIfItDidNotFail(TaskState state, bool returned)
    {
        var marked = false;
        var tracker = Substitute.For<ITaskTracker>();
        tracker.WaitAsync(_Upid, Arg.Any<CancellationToken>())
            .Returns(new TaskDto { Upid = _Upid, DatacenterId = "dc1", DatacenterName = "DC", Node = "pve2", State = state, ExitStatus = "migration aborted" });
        var step = new JobStep("web (101) pve2 → pve1", (_, _) => Task.FromResult<string?>(_Upid), _ =>
        {
            marked = true;
            return Task.CompletedTask;
        });
        var context = new JobStepContext("job1", 0, _ => Task.CompletedTask, _ => Task.CompletedTask);

        var failed = await MaintenanceReturnMove.RunAsync(step, tracker, context, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(marked, Is.EqualTo(returned), "la note d'évacuation ne se ferme que si la VM est vraiment revenue");
            Assert.That(failed is null, Is.EqualTo(returned));
        });
    }
}
