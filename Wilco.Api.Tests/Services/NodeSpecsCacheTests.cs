using Entities.Models;
using Entities.Settings;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Node hardware kept for the Load report and list_nodes: the duration is the setting, an error is never kept.</summary>
[TestFixture]
public sealed class NodeSpecsCacheTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Complete read: processor and disks read (status and disk list answered).</summary>
    private static NodeHardwareSpecs Read() => new() { Cpu = new NodeCpuSpecs(), Disks = [] };

    private static (NodeSpecsCache Cache, INodeSpecsService Inner, Clock Clock) Create(long minutes)
    {
        var inner = Substitute.For<INodeSpecsService>();
        inner.GetAsync("a", "pve1", Arg.Any<CancellationToken>()).Returns(_ => Read());
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(MaterielCacheSettings.CacheMinutes).Returns(minutes);
        var clock = new Clock();
        return (new NodeSpecsCache(inner, settings, clock), inner, clock);
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("Forget_WhenCalled_ShouldReadAgain", Forget_WhenCalled_ShouldReadAgain),
            ("GetKsmAsync_WhenReadTwiceWithinTheSetting_ShouldReadOnce", GetKsmAsync_WhenReadTwiceWithinTheSetting_ShouldReadOnce),
            ("GetAsync_WhenReadTwiceWithinTheSetting_ShouldReadTheNodeOnce", GetAsync_WhenReadTwiceWithinTheSetting_ShouldReadTheNodeOnce),
            ("GetAsync_WhenTheReadFails_ShouldNotKeepTheFailure", GetAsync_WhenTheReadFails_ShouldNotKeepTheFailure),
            ("GetKsmAsync_WhenTheFirstReadGaveNothing_ShouldReadAgain", GetKsmAsync_WhenTheFirstReadGaveNothing_ShouldReadAgain),
            ("GetAsync_WhenWithinCacheMinutes_ShouldNotReadAgain", GetAsync_WhenWithinCacheMinutes_ShouldNotReadAgain),
            ("GetAsync_WhenTheSettingDurationIsOver_ShouldReadAgain", GetAsync_WhenTheSettingDurationIsOver_ShouldReadAgain),
            ("GetAsync_WhenConfiguredCardWasUnreachable_ShouldReadAgainOnNextCall", GetAsync_WhenConfiguredCardWasUnreachable_ShouldReadAgainOnNextCall),
            ("GetAsync_WhenTheSettingIsZero_ShouldAlwaysRead", GetAsync_WhenTheSettingIsZero_ShouldAlwaysRead),
            ("GetAsync_WhenNoCardIsConfigured_ShouldKeepTheReading", GetAsync_WhenNoCardIsConfigured_ShouldKeepTheReading),
            ("Get_WhenStatusReadFailed_ShouldNotCache", Get_WhenStatusReadFailed_ShouldNotCache),
            ("Get_WhenDiskListReadFailed_ShouldNotCache", Get_WhenDiskListReadFailed_ShouldNotCache));

        async Task Forget_WhenCalled_ShouldReadAgain()
        {
            var (cache, inner, _) = Create(60);
            inner.GetAsync("b", "pve9", Arg.Any<CancellationToken>()).Returns(_ => Read());
            var ksmReads = 0;
            Task<double?> ReadKsm() => Task.FromResult<double?>(++ksmReads);

            await cache.GetAsync("a", "pve1", CancellationToken.None);
            await cache.GetAsync("b", "pve9", CancellationToken.None);
            await cache.GetKsmAsync("a", "pve1", ReadKsm);
            cache.Forget("a");
            await cache.GetAsync("a", "pve1", CancellationToken.None);
            await cache.GetAsync("b", "pve9", CancellationToken.None);
            await cache.GetKsmAsync("a", "pve1", ReadKsm);

            Assert.Multiple(() =>
            {
                _ = inner.Received(2).GetAsync("a", "pve1", Arg.Any<CancellationToken>());
                _ = inner.Received(1).GetAsync("b", "pve9", Arg.Any<CancellationToken>());
                Assert.That(ksmReads, Is.EqualTo(2));
            });
        }

        async Task GetKsmAsync_WhenReadTwiceWithinTheSetting_ShouldReadOnce()
        {
            var (cache, _, _) = Create(15);
            var reads = 0;

            var first = await cache.GetKsmAsync("a", "pve1", () => Task.FromResult<double?>(++reads));
            var second = await cache.GetKsmAsync("a", "pve1", () => Task.FromResult<double?>(++reads));

            Assert.Multiple(() =>
            {
                Assert.That(first, Is.EqualTo(1));
                Assert.That(second, Is.EqualTo(1));
            });
        }

        async Task GetAsync_WhenReadTwiceWithinTheSetting_ShouldReadTheNodeOnce()
        {
            var (cache, inner, clock) = Create(15);

            var first = await cache.GetAsync("a", "pve1", CancellationToken.None);
            clock.Now += TimeSpan.FromMinutes(14);
            var second = await cache.GetAsync("a", "pve1", CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(second, Is.SameAs(first));
                _ = inner.Received(1).GetAsync("a", "pve1", Arg.Any<CancellationToken>());
            });
        }

        async Task GetAsync_WhenTheReadFails_ShouldNotKeepTheFailure()
        {
            var (cache, inner, _) = Create(15);
            var calls = 0;
            inner.GetAsync("a", "pve2", Arg.Any<CancellationToken>()).Returns(_ => ++calls == 1 ? throw new InvalidOperationException("carte injoignable") : Task.FromResult(Read()));

            _ = Assert.ThrowsAsync<InvalidOperationException>(async () => await cache.GetAsync("a", "pve2", CancellationToken.None));
            var second = await cache.GetAsync("a", "pve2", CancellationToken.None);

            Assert.That(second, Is.Not.Null);
        }

        async Task GetKsmAsync_WhenTheFirstReadGaveNothing_ShouldReadAgain()
        {
            var (cache, _, _) = Create(15);
            var reads = 0;

            await cache.GetKsmAsync("a", "pve1", () => Task.FromResult<double?>(++reads == 1 ? null : 5));
            var second = await cache.GetKsmAsync("a", "pve1", () => Task.FromResult<double?>(++reads == 1 ? null : 5));

            Assert.That(second, Is.EqualTo(5), "une valeur illisible n'est pas gardée");
        }

        async Task GetAsync_WhenWithinCacheMinutes_ShouldNotReadAgain()
        {
            var (cache, inner, clock) = Create(60);

            await cache.GetAsync("a", "pve1", CancellationToken.None);
            clock.Now += TimeSpan.FromMinutes(59);
            await cache.GetAsync("a", "pve1", CancellationToken.None);

            _ = inner.Received(1).GetAsync("a", "pve1", Arg.Any<CancellationToken>());
        }

        async Task GetAsync_WhenTheSettingDurationIsOver_ShouldReadAgain()
        {
            var (cache, inner, clock) = Create(15);

            await cache.GetAsync("a", "pve1", CancellationToken.None);
            clock.Now += TimeSpan.FromMinutes(16);
            await cache.GetAsync("a", "pve1", CancellationToken.None);

            _ = inner.Received(2).GetAsync("a", "pve1", Arg.Any<CancellationToken>());
        }

        async Task GetAsync_WhenConfiguredCardWasUnreachable_ShouldReadAgainOnNextCall()
        {
            var (cache, inner, _) = Create(60);
            inner.GetAsync("a", "pve1", Arg.Any<CancellationToken>()).Returns(_ => new NodeHardwareSpecs { Cpu = new NodeCpuSpecs(), Disks = [], CardUnread = true });

            await cache.GetAsync("a", "pve1", CancellationToken.None);
            await cache.GetAsync("a", "pve1", CancellationToken.None);

            _ = inner.Received(2).GetAsync("a", "pve1", Arg.Any<CancellationToken>());
        }

        async Task GetAsync_WhenTheSettingIsZero_ShouldAlwaysRead()
        {
            var (cache, inner, _) = Create(0);

            await cache.GetAsync("a", "pve1", CancellationToken.None);
            await cache.GetAsync("a", "pve1", CancellationToken.None);

            _ = inner.Received(2).GetAsync("a", "pve1", Arg.Any<CancellationToken>());
        }

        async Task GetAsync_WhenNoCardIsConfigured_ShouldKeepTheReading()
        {
            var (cache, inner, _) = Create(60);

            await cache.GetAsync("a", "pve1", CancellationToken.None);
            await cache.GetAsync("a", "pve1", CancellationToken.None);

            _ = inner.Received(1).GetAsync("a", "pve1", Arg.Any<CancellationToken>());
        }

        async Task Get_WhenStatusReadFailed_ShouldNotCache()
        {
            // Unreadable status: neither processor nor memory (Cpu null), but the disk list answered.
            var (cache, inner, _) = Create(60);
            inner.GetAsync("a", "pve1", Arg.Any<CancellationToken>()).Returns(_ => new NodeHardwareSpecs { Disks = [] });

            await cache.GetAsync("a", "pve1", CancellationToken.None);
            await cache.GetAsync("a", "pve1", CancellationToken.None);

            _ = inner.Received(2).GetAsync("a", "pve1", Arg.Any<CancellationToken>());
        }

        async Task Get_WhenDiskListReadFailed_ShouldNotCache()
        {
            var (cache, inner, _) = Create(60);
            inner.GetAsync("a", "pve1", Arg.Any<CancellationToken>()).Returns(_ => new NodeHardwareSpecs { Cpu = new NodeCpuSpecs() });

            await cache.GetAsync("a", "pve1", CancellationToken.None);
            await cache.GetAsync("a", "pve1", CancellationToken.None);

            _ = inner.Received(2).GetAsync("a", "pve1", Arg.Any<CancellationToken>());
        }
    }
}
