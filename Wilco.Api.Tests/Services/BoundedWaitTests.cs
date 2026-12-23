using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Bounded wait of an update through the SSH key: at the timeout, apt is not cut off.</summary>
[TestFixture]
public sealed class BoundedWaitTests
{
    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("FinishedWithin_WhenTheDelayPasses_ShouldBeFalseAndLeaveTheWorkRunning", FinishedWithin_WhenTheDelayPasses_ShouldBeFalseAndLeaveTheWorkRunning),
            ("FinishedWithin_WhenTheCallerCancels_ShouldStopWaitingOnly", FinishedWithin_WhenTheCallerCancels_ShouldStopWaitingOnly),
            ("FinishedWithin_WhenTheWorkEndsInTime_ShouldBeTrue", FinishedWithin_WhenTheWorkEndsInTime_ShouldBeTrue));

        async Task FinishedWithin_WhenTheDelayPasses_ShouldBeFalseAndLeaveTheWorkRunning()
        {
            var work = new TaskCompletionSource();

            var finished = await BoundedWait.FinishedWithinAsync(work.Task, TimeSpan.FromMilliseconds(50), TimeProvider.System, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(finished, Is.False);
                Assert.That(work.Task.IsCanceled, Is.False, "le travail continue");
            });
            work.SetResult();
        }

        async Task FinishedWithin_WhenTheCallerCancels_ShouldStopWaitingOnly()
        {
            var work = new TaskCompletionSource();
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();

            await Assert.ThatAsync(() => BoundedWait.FinishedWithinAsync(work.Task, TimeSpan.FromMinutes(5), TimeProvider.System, cancel.Token),
                Throws.InstanceOf<OperationCanceledException>());
            Assert.That(work.Task.IsCompleted, Is.False);
            work.SetResult();
        }

        async Task FinishedWithin_WhenTheWorkEndsInTime_ShouldBeTrue()
        {
            Assert.That(await BoundedWait.FinishedWithinAsync(Task.CompletedTask, TimeSpan.FromSeconds(5), TimeProvider.System, CancellationToken.None), Is.True);
        }
    }
}
