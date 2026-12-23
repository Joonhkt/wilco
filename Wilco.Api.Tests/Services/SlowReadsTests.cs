using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Read of a datacenter within a read that covers several: returned in time, otherwise "slow, not read" (cut or left in the
/// background).</summary>
[TestFixture]
public sealed class SlowReadsTests
{
    private static readonly TimeSpan _Limit = TimeSpan.FromMilliseconds(50);

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("WithinAsync_WhenTooSlowAndKeptReading_ShouldLetTheReadFinishInTheBackground", WithinAsync_WhenTooSlowAndKeptReading_ShouldLetTheReadFinishInTheBackground),
            ("WithinAsync_WhenTooSlow_ShouldGiveUpAndCutTheRead", WithinAsync_WhenTooSlow_ShouldGiveUpAndCutTheRead),
            ("WithinAsync_WhenTheReadFailsInTime_ShouldLetTheErrorThrough", WithinAsync_WhenTheReadFailsInTime_ShouldLetTheErrorThrough),
            ("WithinAsync_WhenTheReadEndsInTime_ShouldReturnIt", WithinAsync_WhenTheReadEndsInTime_ShouldReturnIt));

        async Task WithinAsync_WhenTooSlowAndKeptReading_ShouldLetTheReadFinishInTheBackground()
        {
            var token = new CancellationTokenSource().Token;
            var later = new TaskCompletionSource<int>();
            var reading = Task.CompletedTask;

            var result = await SlowReads.WithinAsync(t =>
            {
                token = t;
                var task = later.Task;
                reading = task;
                return task;
            }, _Limit, TimeProvider.System, keepReading: true, CancellationToken.None);
            later.SetResult(7);

            Assert.Multiple(() =>
            {
                Assert.That(result.Read, Is.False);
                Assert.That(token.CanBeCanceled, Is.False, "sans le jeton de l'appelant");
                Assert.That(reading.IsCompletedSuccessfully, Is.True);
            });
        }

        async Task WithinAsync_WhenTooSlow_ShouldGiveUpAndCutTheRead()
        {
            var token = CancellationToken.None;
            var never = new TaskCompletionSource<int>();

            var result = await SlowReads.WithinAsync(t =>
            {
                token = t;
                return never.Task.WaitAsync(t);
            }, _Limit, TimeProvider.System, keepReading: false, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(result.Read, Is.False);
                Assert.That(token.IsCancellationRequested, Is.True, "lecture coupée");
            });
        }

        async Task WithinAsync_WhenTheReadFailsInTime_ShouldLetTheErrorThrough() =>
            await Assert.ThatAsync(() => SlowReads.WithinAsync<int>(async _ =>
            {
                await Task.Yield();
                throw new InvalidOperationException("injoignable");
            }, TimeSpan.FromSeconds(30), TimeProvider.System, false, CancellationToken.None), Throws.InvalidOperationException);

        async Task WithinAsync_WhenTheReadEndsInTime_ShouldReturnIt()
        {
            var result = await SlowReads.WithinAsync(_ => Task.FromResult(42), TimeSpan.FromSeconds(30), TimeProvider.System, keepReading: false, CancellationToken.None);

            Assert.That(result, Is.EqualTo((true, 42)));
        }
    }
}
