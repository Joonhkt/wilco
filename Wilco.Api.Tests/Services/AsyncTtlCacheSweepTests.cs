using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>A cache with changing keys (list of a node's VMs, date of a PBS server) kept every old key forever.</summary>
[TestFixture]
public sealed class AsyncTtlCacheSweepTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 13, 8, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Test]
    public async Task Sweep_WhenEntriesExpired_ShouldForgetThemAndKeepTheFreshOnes()
    {
        var clock = new Clock();
        var cache = new AsyncTtlCache<int>(clock);
        await cache.GetOrAddAsync("old", TimeSpan.FromSeconds(10), _ => Task.FromResult(1), CancellationToken.None);
        clock.Now = clock.Now.AddSeconds(30);
        await cache.GetOrAddAsync("new", TimeSpan.FromSeconds(10), _ => Task.FromResult(2), CancellationToken.None);

        cache.Sweep();

        Assert.That(cache.Count, Is.EqualTo(1));
    }
}
