using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Http;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Action queued behind the lock of a VM: the wait is a precondition, the action never goes after a wait that failed.</summary>
[TestFixture]
public sealed class GuestLockWaiterStepsTests
{
    [TestCase(GuestType.Qemu, AuditActions.SnapshotCreate, "1141")]
    [TestCase(GuestType.Lxc, AuditActions.SnapshotCreate, "1241")]
    [TestCase(GuestType.Qemu, AuditActions.Start, "1111")]
    public async Task RunAsync_WhenTheVmIsBusyAndTheActionQueued_ShouldKeepItsNumberAndMakeTheWaitAPrecondition(GuestType type, string action, string expected)
    {
        var guests = Substitute.For<IGuestOperationsService>();
        var datacenter = TestData.Datacenter();
        guests.GetLockAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestLockInfo(datacenter, "web1", "sauvegarde", null) { Type = type });
        IReadOnlyList<JobStep>? steps = null;
        OperationCode? code = null;
        var jobs = Substitute.For<IJobRunner>();
        jobs.GetRecent().Returns([]);
        jobs.StartAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), Arg.Do<IReadOnlyList<JobStep>>(s => steps = s), Arg.Any<int>(),
            Arg.Any<string?>(), Arg.Do<OperationCode?>(c => code = c)).Returns(new JobDto
            {
                Id = "job1", Tool = ToolIds.LockWait, Title = "t", DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "u1@x"
            });
        using var waiter = new GuestLockWaiter(guests, jobs, null!, Substitute.For<IInventoryService>(), TimeProvider.System, null!, null!, null!,
            new QueuedRight(new HttpContextAccessor(), null!, null!, null!));

        await waiter.RunAsync("dc1", 101, new AppUser("u1", "u1@x", [], null, null), action,
            _ => throw new GuestLockedException("busy"), true, CancellationToken.None);

        Assert.That(steps, Has.Count.EqualTo(2));
        Assert.That(steps![0].Guard, Is.True);
        Assert.That(code?.ToString(), Is.EqualTo(expected), "the queued action is still the one signed in its window");
    }
}
