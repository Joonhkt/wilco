using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Last read of the Network report: served without rereading, reread in the background only once, kept if the reread fails.</summary>
[TestFixture]
public sealed class LatestReadCacheTests
{
    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("RefreshAfterRunningAsync_WhenAReadRuns_ShouldReadAgainAfterItOnlyOnce", RefreshAfterRunningAsync_WhenAReadRuns_ShouldReadAgainAfterItOnlyOnce),
            ("RefreshAsync_WhenTwoAskTogether_ShouldReadOnceAndKeepTheNewValue", RefreshAsync_WhenTwoAskTogether_ShouldReadOnceAndKeepTheNewValue),
            ("GetAsync_WhenAlreadyRead_ShouldServeTheLastReadWithoutReadingAgain", GetAsync_WhenAlreadyRead_ShouldServeTheLastReadWithoutReadingAgain),
            ("RefreshAfterRunningAsync_WhenNothingRuns_ShouldReadAtOnce", RefreshAfterRunningAsync_WhenNothingRuns_ShouldReadAtOnce),
            ("RefreshAfterRunningAsync_WhenTheRunningReadFails_ShouldStillReadAgain", RefreshAfterRunningAsync_WhenTheRunningReadFails_ShouldStillReadAgain),
            ("RefreshAsync_WhenTheReadFails_ShouldKeepThePreviousValue", RefreshAsync_WhenTheReadFails_ShouldKeepThePreviousValue),
            ("RefreshAfterRunningAsync_WhenAskedAgainAfterItStarted_ShouldReadOnceMore", RefreshAfterRunningAsync_WhenAskedAgainAfterItStarted_ShouldReadOnceMore),
            ("Keep_ShouldForgetRemovedKeys", Keep_ShouldForgetRemovedKeys));

        async Task RefreshAfterRunningAsync_WhenAReadRuns_ShouldReadAgainAfterItOnlyOnce()
        {
            var cache = new LatestReadCache<int>();
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var running = cache.RefreshAsync("dc", _ => gate.Task, CancellationToken.None);
            var reads = 0;
            Task<int> After(CancellationToken _)
            {
                reads++;
                return Task.FromResult(2);
            }

            // Writes during a reread started before them: a single additional reread, after the one in progress.
            var a = cache.RefreshAfterRunningAsync("dc", After);
            var b = cache.RefreshAfterRunningAsync("dc", After);
            var readBeforeTheRunningEnds = reads;
            gate.SetResult(1);
            var (first, left, right) = (await running, await a, await b);

            Assert.Multiple(() =>
            {
                Assert.That(readBeforeTheRunningEnds, Is.Zero, "pas deux relectures en même temps");
                Assert.That((first, left, right), Is.EqualTo((1, 2, 2)));
                Assert.That(reads, Is.EqualTo(1));
                Assert.That(cache.Latest("dc"), Is.EqualTo(2));
            });
        }

        async Task RefreshAsync_WhenTwoAskTogether_ShouldReadOnceAndKeepTheNewValue()
        {
            var cache = new LatestReadCache<int>();
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = 0;
            Task<int> Read(CancellationToken _)
            {
                reads++;
                return gate.Task;
            }

            var a = cache.RefreshAsync("dc", Read, CancellationToken.None);
            var b = cache.RefreshAsync("dc", Read, CancellationToken.None);
            gate.SetResult(42);
            var (left, right) = (await a, await b);
            var kept = await cache.GetAsync("dc", _ => Task.FromResult(0), CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That((left, right), Is.EqualTo((42, 42)));
                Assert.That(reads, Is.EqualTo(1));
                Assert.That(kept, Is.EqualTo(42));
            });
        }

        async Task GetAsync_WhenAlreadyRead_ShouldServeTheLastReadWithoutReadingAgain()
        {
            var cache = new LatestReadCache<int>();
            var reads = 0;

            var first = await cache.GetAsync("dc", _ => Task.FromResult(++reads), CancellationToken.None);
            var second = await cache.GetAsync("dc", _ => Task.FromResult(++reads), CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That((first, second), Is.EqualTo((1, 1)));
                Assert.That(reads, Is.EqualTo(1));
            });
        }

        async Task RefreshAfterRunningAsync_WhenNothingRuns_ShouldReadAtOnce()
        {
            var cache = new LatestReadCache<int>();

            var value = await cache.RefreshAfterRunningAsync("dc", _ => Task.FromResult(5));

            Assert.Multiple(() =>
            {
                Assert.That(value, Is.EqualTo(5));
                Assert.That(cache.Latest("dc"), Is.EqualTo(5));
            });
        }

        async Task RefreshAfterRunningAsync_WhenTheRunningReadFails_ShouldStillReadAgain()
        {
            var cache = new LatestReadCache<int>();
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var running = cache.RefreshAsync("dc", _ => gate.Task, CancellationToken.None);

            var after = cache.RefreshAfterRunningAsync("dc", _ => Task.FromResult(3));
            gate.SetException(new InvalidOperationException());

            await Assert.ThrowsAsync<InvalidOperationException>(() => running);
            Assert.That(await after, Is.EqualTo(3));
        }

        async Task RefreshAsync_WhenTheReadFails_ShouldKeepThePreviousValue()
        {
            var cache = new LatestReadCache<int>();
            await cache.RefreshAsync("dc", _ => Task.FromResult(7), CancellationToken.None);

            await Assert.ThrowsAsync<InvalidOperationException>(() => cache.RefreshAsync("dc", _ => throw new InvalidOperationException(), CancellationToken.None));
            cache.Keep(["dc"]);

            Assert.That(await cache.GetAsync("dc", _ => Task.FromResult(0), CancellationToken.None), Is.EqualTo(7));
        }

        async Task RefreshAfterRunningAsync_WhenAskedAgainAfterItStarted_ShouldReadOnceMore()
        {
            var cache = new LatestReadCache<int>();
            var reads = 0;

            await cache.RefreshAfterRunningAsync("dc", _ => Task.FromResult(++reads));
            await cache.RefreshAfterRunningAsync("dc", _ => Task.FromResult(++reads));

            Assert.That(reads, Is.EqualTo(2));
        }

        async Task Keep_ShouldForgetRemovedKeys()
        {
            var cache = new LatestReadCache<int>();
            await cache.RefreshAsync("supprime", _ => Task.FromResult(7), CancellationToken.None);

            cache.Keep(["autre"]);

            Assert.That(await cache.GetAsync("supprime", _ => Task.FromResult(9), CancellationToken.None), Is.EqualTo(9), "relu : plus rien de gardé");
        }
    }
}
