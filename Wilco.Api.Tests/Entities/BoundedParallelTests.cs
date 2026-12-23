using System.Diagnostics;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Logs: bounded parallel reads, a slow source does not hold back the others.</summary>
[TestFixture]
public sealed class BoundedParallelTests
{
    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("MapAsync_WhenSourcesAreSlow_ShouldReadThemInParallelNotOneAfterTheOther", MapAsync_WhenSourcesAreSlow_ShouldReadThemInParallelNotOneAfterTheOther),
            ("WithinAsync_WhenWorkIsTooSlow_ShouldReturnFallbackAtTheDelayNotAtTheEndOfTheWork", WithinAsync_WhenWorkIsTooSlow_ShouldReturnFallbackAtTheDelayNotAtTheEndOfTheWork),
            ("MapAsync_WhenOneSourceNeverAnswers_ShouldGiveItsTimeoutValueAndKeepTheOthers", MapAsync_WhenOneSourceNeverAnswers_ShouldGiveItsTimeoutValueAndKeepTheOthers),
            ("MapAsync_WhenLimitIsTwo_ShouldNeverRunMoreThanTwoAtOnce", MapAsync_WhenLimitIsTwo_ShouldNeverRunMoreThanTwoAtOnce),
            ("WithinAsync_WhenCallerCancels_ShouldStayCancelled", WithinAsync_WhenCallerCancels_ShouldStayCancelled),
            ("MapAsync_WhenCallerCancels_ShouldStopInsteadOfReturningTimeouts", MapAsync_WhenCallerCancels_ShouldStopInsteadOfReturningTimeouts),
            ("WithinAsync_WhenWorkIsFast_ShouldReturnItsValue", WithinAsync_WhenWorkIsFast_ShouldReturnItsValue));

        async Task MapAsync_WhenSourcesAreSlow_ShouldReadThemInParallelNotOneAfterTheOther()
        {
            var items = Enumerable.Range(1, 8).ToList();
            var clock = Stopwatch.StartNew();

            var results = await BoundedParallel.MapAsync(items, 8, TimeSpan.FromSeconds(10), async (n, ct) =>
            {
                await Task.Delay(300, ct);
                return n * 2;
            }, _ => -1, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(results, Is.EqualTo(items.Select(n => n * 2)));
                // One by one: 8 x 300 ms = 2.4 s; in parallel: a little over 300 ms.
                Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromMilliseconds(1500)));
            });
        }

        async Task WithinAsync_WhenWorkIsTooSlow_ShouldReturnFallbackAtTheDelayNotAtTheEndOfTheWork()
        {
            var clock = Stopwatch.StartNew();

            var result = await BoundedParallel.WithinAsync(async ct =>
            {
                await Task.Delay(5000, ct);
                return "lu";
            }, TimeSpan.FromMilliseconds(200), "repli", CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.EqualTo("repli"));
                // Before: the Docker read waited for SSH to end (5 s here); after: the timeout (0.2 s) and no more.
                Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromMilliseconds(2000)));
            });
        }

        async Task MapAsync_WhenOneSourceNeverAnswers_ShouldGiveItsTimeoutValueAndKeepTheOthers()
        {
            var clock = Stopwatch.StartNew();

            var results = await BoundedParallel.MapAsync(new[] { 1, 2, 3 }, 3, TimeSpan.FromMilliseconds(200), async (n, ct) =>
            {
                if (n == 2)
                    await Task.Delay(Timeout.Infinite, ct);
                return n;
            }, n => -n, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(results, Is.EqualTo(new[] { 1, -2, 3 }));
                Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));
            });
        }

        async Task MapAsync_WhenLimitIsTwo_ShouldNeverRunMoreThanTwoAtOnce()
        {
            var running = 0;
            var peak = 0;

            await BoundedParallel.MapAsync(Enumerable.Range(1, 6).ToList(), 2, TimeSpan.FromSeconds(10), async (n, ct) =>
            {
                var now = Interlocked.Increment(ref running);
                InterlockedMax(ref peak, now);
                await Task.Delay(50, ct);
                Interlocked.Decrement(ref running);
                return n;
            }, _ => -1, CancellationToken.None);

            Assert.That(peak, Is.EqualTo(2));
        }

        async Task WithinAsync_WhenCallerCancels_ShouldStayCancelled()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Task.Run(() => Assert.ThrowsAsync<TaskCanceledException>(async () => await BoundedParallel.WithinAsync(async ct =>
            {
                await Task.Delay(5000, ct);
                return "lu";
            }, TimeSpan.FromSeconds(5), "repli", cts.Token)));
        }

        async Task MapAsync_WhenCallerCancels_ShouldStopInsteadOfReturningTimeouts()
        {
            using var stop = new CancellationTokenSource(100);

            await Assert.ThrowsAsync<TaskCanceledException>(async () => await BoundedParallel.MapAsync(new[] { 1 }, 1, TimeSpan.FromSeconds(30),
                async (n, ct) =>
                {
                    await Task.Delay(Timeout.Infinite, ct);
                    return n;
                }, n => -n, stop.Token));
        }

        async Task WithinAsync_WhenWorkIsFast_ShouldReturnItsValue()
        {
            var result = await BoundedParallel.WithinAsync(_ => Task.FromResult("lu"), TimeSpan.FromSeconds(5), "repli", CancellationToken.None);

            Assert.That(result, Is.EqualTo("lu"));
        }
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        do
            seen = target;
        while (value > seen && Interlocked.CompareExchange(ref target, value, seen) != seen);
    }
}
