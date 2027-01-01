using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Background services: an error, even a timeout (OperationCanceledException outside shutdown), never escapes a pass (it
///     would stop the API); a failed read does not block the next ones.
/// </summary>
[TestFixture]
public sealed class BackgroundServicesTests
{
    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("ClientChecksScheduler_WhenWatchTimesOut_ShouldKeepRunning", ClientChecksScheduler_WhenWatchTimesOut_ShouldKeepRunning),
            ("UsagePeakRefresherRefreshAsync_WhenOneDatacenterFailsUnexpectedly_ShouldStillReadTheNextOnes", UsagePeakRefresherRefreshAsync_WhenOneDatacenterFailsUnexpectedly_ShouldStillReadTheNextOnes),
            ("AsyncTtlCacheGetOrAddAsync_WhenTheOnlyCallerLeftBeforeTheReadFailed_ShouldNotServeTheFailureAgain", AsyncTtlCacheGetOrAddAsync_WhenTheOnlyCallerLeftBeforeTheReadFailed_ShouldNotServeTheFailureAgain),
            ("AsyncTtlCacheGetOrAddAsync_WhenTheSharedReadHangs_ShouldReleaseTheCallerAtItsOwnLimit", AsyncTtlCacheGetOrAddAsync_WhenTheSharedReadHangs_ShouldReleaseTheCallerAtItsOwnLimit),
            ("AsyncTtlCacheGetOrAddAsync_WhenAWarmedEntryExpired_ShouldServeItWhileReadingAgainButNeverAPlainOneNorAfterInvalidation", AsyncTtlCacheGetOrAddAsync_WhenAWarmedEntryExpired_ShouldServeItWhileReadingAgainButNeverAPlainOneNorAfterInvalidation),
            ("AsyncTtlCacheGetOrAddAsync_WhenTheReloadIsSlow_ShouldServeTheLastReadAfterPatience", AsyncTtlCacheGetOrAddAsync_WhenTheReloadIsSlow_ShouldServeTheLastReadAfterPatience),
            ("LaboScheduler_WhenNotesRefreshIsSlow_ShouldStartLoopWithoutWaiting", LaboScheduler_WhenNotesRefreshIsSlow_ShouldStartLoopWithoutWaiting),
            ("LaboScheduler_WhenRecoveryTimesOut_ShouldKeepRunning", LaboScheduler_WhenRecoveryTimesOut_ShouldKeepRunning),
            ("UsagePeakRefresherRefreshAsync_WhenTheListTimesOut_ShouldNotThrow", UsagePeakRefresherRefreshAsync_WhenTheListTimesOut_ShouldNotThrow),
            ("UsageSnapshotServiceRunOnceAsync_WhenTheDatabaseTimesOut_ShouldNotThrow", UsageSnapshotServiceRunOnceAsync_WhenTheDatabaseTimesOut_ShouldNotThrow));

        async Task ClientChecksScheduler_WhenWatchTimesOut_ShouldKeepRunning()
        {
            var checks = Substitute.For<IClientChecksService>();
            var calls = 0;
            checks.WatchLaunchedAsync(Arg.Any<CancellationToken>()).Returns<Task<int>>(_ =>
            {
                calls++;
                throw new TaskCanceledException("délai");
            });
            var store = new ClientChecksStore();
            store.Watch("ACME", 1, 2, 3);
            using var scheduler = new ClientChecksScheduler(checks, store, Substitute.For<ISettingsService>(), TimeProvider.System,
                NullLogger<ClientChecksScheduler>.Instance);

            await scheduler.StartAsync(CancellationToken.None);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (calls == 0 && DateTime.UtcNow < deadline)
                await Task.Delay(50);
            await Task.Delay(100);
            var task = scheduler.ExecuteTask!;
            var running = !task.IsCompleted;
            await scheduler.StopAsync(CancellationToken.None);

            // A deleted record leaves nothing in memory to a record recreated under the same code.
            store.Set(new ClientChecksDto { Code = "ACME" });
            store.Set(new ClientChecksDto { Code = "ACME" }, facts: new ClientEnvironmentFacts("lun 08:00-10:00", "Zoé", "2099.1.0"));
            store.Forget("ACME");

            Assert.Multiple(() =>
            {
                Assert.That(calls, Is.GreaterThan(0));
                Assert.That(running, Is.True, "le planificateur doit survivre au délai dépassé");
                Assert.That(store.Get("ACME"), Is.Null, "contrôles oubliés");
                Assert.That(store.Environment("ACME"), Is.EqualTo(ClientEnvironmentFacts.None), "environnement oublié");
            });
        }

        async Task UsagePeakRefresherRefreshAsync_WhenOneDatacenterFailsUnexpectedly_ShouldStillReadTheNextOnes()
        {
            var (dc1, dc2) = (TestData.Datacenter("dc1"), TestData.Datacenter("dc2"));
            var repository = Substitute.For<IDatacenterRepository>();
            repository.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc1, dc2]);
            var pbs = Substitute.For<IPbsServerRepository>();
            var server = TestData.Datacenter("pbs1");
            pbs.GetAllAsync(Arg.Any<CancellationToken>()).Returns([server]);
            var inventory = Substitute.For<IInventoryService>();
            inventory.GetNodesAsync(dc1, Arg.Any<CancellationToken>()).Returns<Task<IReadOnlyList<NodeSummary>>>(_ => throw new InvalidOperationException("réponse inattendue"));
            inventory.GetNodesAsync(dc2, Arg.Any<CancellationToken>()).Returns([]);
            inventory.GetStoragesAsync(dc2, Arg.Any<CancellationToken>()).Returns([]);
            inventory.GetGuestsAsync(dc2, Arg.Any<CancellationToken>()).Returns([]);
            var clients = Substitute.For<IProxmoxClientFactory>();
            clients.CreateReader(server).Returns(_ => throw new InvalidOperationException("secret illisible"));
            var settings = Substitute.For<ISettingsService>();
            var cache = new UsagePeakCache(settings, TimeProvider.System);
            var refresher = new UsagePeakRefresher(repository, pbs, inventory, clients, cache, settings, TimeProvider.System,
                NullLogger<UsagePeakRefresher>.Instance);

            await refresher.RefreshAsync(force: true, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(cache.Get("dc1"), Is.Null);
                Assert.That(cache.Get("dc2"), Is.Not.Null, "dc1 en échec ne doit pas empêcher la lecture de dc2");
            });
        }

        async Task AsyncTtlCacheGetOrAddAsync_WhenTheOnlyCallerLeftBeforeTheReadFailed_ShouldNotServeTheFailureAgain()
        {
            var cache = new AsyncTtlCache<int>(TimeProvider.System);
            var failing = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var leaving = new CancellationTokenSource();
            var first = cache.GetOrAddAsync("k", TimeSpan.FromMinutes(5), _ => failing.Task, leaving.Token);
            await leaving.CancelAsync();
            var left = false;
            try
            {
                await first;
            }
            catch (OperationCanceledException)
            {
                left = true;
            }

            Assert.That(left, Is.True);
            failing.SetException(new InvalidOperationException("Proxmox injoignable"));

            var second = await cache.GetOrAddAsync("k", TimeSpan.FromMinutes(5), _ => Task.FromResult(42), CancellationToken.None);

            Assert.That(second, Is.EqualTo(42));
        }

        async Task AsyncTtlCacheGetOrAddAsync_WhenTheSharedReadHangs_ShouldReleaseTheCallerAtItsOwnLimit()
        {
            // A storage silent for 120 s froze every page; each one gives up at its timeout, the read continues only once.
            var cache = new AsyncTtlCache<int>(TimeProvider.System);
            var hanging = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = 0;
            var wait = TimeSpan.FromMilliseconds(100);
            Task<int> Read(CancellationToken _) { reads++; return hanging.Task; }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var first = cache.GetOrAddAsync("k", TimeSpan.FromMinutes(5), Read, CancellationToken.None, wait: wait);
            var second = cache.GetOrAddAsync("k", TimeSpan.FromMinutes(5), Read, CancellationToken.None, wait: wait);
            await Assert.ThrowsAsync<TimeoutException>(() => first);
            await Assert.ThrowsAsync<TimeoutException>(() => second);
            var waited = watch.Elapsed;
            var third = cache.GetOrAddAsync("k", TimeSpan.FromMinutes(5), Read, CancellationToken.None, wait: TimeSpan.FromSeconds(5));
            hanging.SetResult(7);

            Assert.That((await third, reads, waited < TimeSpan.FromSeconds(1)), Is.EqualTo((7, 1, true)));
        }

        async Task AsyncTtlCacheGetOrAddAsync_WhenTheReloadIsSlow_ShouldServeTheLastReadAfterPatience()
        {
            // A 12 s cluster/resources froze 23 pages; each one gets the previous read once its patience runs out.
            var cache = new AsyncTtlCache<int>(TimeProvider.System);
            var ttl = TimeSpan.FromMilliseconds(30);
            var stale = TimeSpan.FromSeconds(30);
            var patience = TimeSpan.FromMilliseconds(100);
            await cache.GetOrAddAsync("dc", ttl, _ => Task.FromResult(1), CancellationToken.None, stale);
            await Task.Delay(60);
            var reloading = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = 0;
            Task<int> Reload(CancellationToken _) { reads++; return reloading.Task; }
            var first = cache.GetOrAddAsync("dc", ttl, Reload, CancellationToken.None, stale, patience: patience);
            var second = cache.GetOrAddAsync("dc", ttl, Reload, CancellationToken.None, stale, patience: patience);
            var write = cache.GetOrAddAsync("dc", ttl, Reload, CancellationToken.None, patience: patience);
            var (shown, shownAgain) = (await first, await second);
            var writeWaited = !write.IsCompleted;
            reloading.SetResult(2);

            Assert.That((shown, shownAgain, writeWaited, await write, reads), Is.EqualTo((1, 1, true, 2, 1)));
        }

        async Task AsyncTtlCacheGetOrAddAsync_WhenAWarmedEntryExpired_ShouldServeItWhileReadingAgainButNeverAPlainOneNorAfterInvalidation()
        {
            var time = new SteppedTime();
            var cache = new AsyncTtlCache<int>(time);
            var ttl = TimeSpan.FromSeconds(4);
            var stale = TimeSpan.FromSeconds(30);
            // Expired ordinary read (not made in advance): never served in advance, the page waits for the reread.
            await cache.GetOrAddAsync("plain", ttl, _ => Task.FromResult(10), CancellationToken.None, stale);
            await cache.GetOrAddAsync("dc", ttl, _ => Task.FromResult(1), CancellationToken.None, stale, warm: true);
            time.Advance(TimeSpan.FromSeconds(10));
            var plainReading = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var plain = cache.GetOrAddAsync("plain", ttl, _ => plainReading.Task, CancellationToken.None, stale);
            var plainWaited = !plain.IsCompleted;
            plainReading.SetResult(11);

            // Expired: the page gets 1 right away, the reread (2) goes off in the background; an action (no accepted delay) waits for the reread.
            var reading = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = 0;
            var shown = await cache.GetOrAddAsync("dc", ttl, _ => { reads++; return reading.Task; }, CancellationToken.None, stale, warm: true);
            var strict = cache.GetOrAddAsync("dc", ttl, _ => Task.FromResult(-1), CancellationToken.None);
            var strictWaited = !strict.IsCompleted;
            reading.SetResult(2);
            var afterRead = await cache.GetOrAddAsync("dc", ttl, _ => Task.FromResult(-1), CancellationToken.None, stale);

            // Modification: the last read is forgotten, even a page waits for the reread.
            time.Advance(TimeSpan.FromSeconds(10));
            cache.Invalidate("dc");
            var afterInvalidate = await cache.GetOrAddAsync("dc", ttl, _ => Task.FromResult(3), CancellationToken.None, stale);

            // Too old (beyond the accepted delay): waited for; failed reread: never served in advance afterwards.
            time.Advance(TimeSpan.FromSeconds(60));
            var tooOld = await cache.GetOrAddAsync("dc", ttl, _ => Task.FromResult(4), CancellationToken.None, stale, warm: true);
            time.Advance(TimeSpan.FromSeconds(10));
            var failing = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var servedBeforeFailure = await cache.GetOrAddAsync("dc", ttl, _ => failing.Task, CancellationToken.None, stale);
            failing.SetException(new InvalidOperationException("Proxmox injoignable"));
            await Task.Delay(50);
            var afterFailure = cache.GetOrAddAsync("dc", ttl, _ => Task.FromResult(5), CancellationToken.None, stale);

            var (strictRead, readAfterFailure, plainRead) = (await strict, await afterFailure, await plain);
            Assert.Multiple(() =>
            {
                Assert.That((shown, reads, strictWaited, strictRead, afterRead), Is.EqualTo((1, 1, true, 2, 2)));
                Assert.That((afterInvalidate, tooOld, servedBeforeFailure, readAfterFailure), Is.EqualTo((3, 4, 4, 5)));
                Assert.That((plainWaited, plainRead), Is.EqualTo((true, 11)));
            });
        }

        async Task LaboScheduler_WhenNotesRefreshIsSlow_ShouldStartLoopWithoutWaiting()
        {
            var labo = Substitute.For<ILaboService>();
            labo.RefreshNotesAtStartAsync(Arg.Any<CancellationToken>()).Returns(_ => new TaskCompletionSource().Task);
            var time = new TimerCountingTime();
            using var scheduler = new LaboScheduler(labo, Substitute.For<ISettingsService>(), time, NullLogger<LaboScheduler>.Instance);

            await scheduler.StartAsync(CancellationToken.None);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (time.Timers == 0 && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            await scheduler.StopAsync(CancellationToken.None);

            Assert.That(time.Timers, Is.GreaterThan(0), "la boucle doit démarrer sans attendre la mise à jour des notes");
        }

        async Task LaboScheduler_WhenRecoveryTimesOut_ShouldKeepRunning()
        {
            var labo = Substitute.For<ILaboService>();
            labo.RecoverInterruptedAsync(Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns<Task<int>>(_ => throw new TaskCanceledException("délai"));
            using var scheduler = new LaboScheduler(labo, Substitute.For<ISettingsService>(), TimeProvider.System, NullLogger<LaboScheduler>.Instance);

            await scheduler.StartAsync(CancellationToken.None);
            await Task.Delay(200);
            var running = !scheduler.ExecuteTask!.IsCompleted;
            await scheduler.StopAsync(CancellationToken.None);

            Assert.That(running, Is.True, "le planificateur doit survivre au délai dépassé");
        }

        async Task UsagePeakRefresherRefreshAsync_WhenTheListTimesOut_ShouldNotThrow()
        {
            var repository = Substitute.For<IDatacenterRepository>();
            repository.GetAllAsync(Arg.Any<CancellationToken>()).Returns<Task<IReadOnlyList<DatacenterRecord>>>(_ => throw new TaskCanceledException("délai"));
            var settings = Substitute.For<ISettingsService>();
            var refresher = new UsagePeakRefresher(repository, Substitute.For<IPbsServerRepository>(), Substitute.For<IInventoryService>(),
                Substitute.For<IProxmoxClientFactory>(), new UsagePeakCache(settings, TimeProvider.System), settings, TimeProvider.System,
                NullLogger<UsagePeakRefresher>.Instance);

            await refresher.RefreshAsync(force: false, CancellationToken.None);

            await repository.Received(1).GetAllAsync(Arg.Any<CancellationToken>());
        }

        async Task UsageSnapshotServiceRunOnceAsync_WhenTheDatabaseTimesOut_ShouldNotThrow()
        {
            var contexts = Substitute.For<IDbContextFactory<WilcoDbContext>>();
            contexts.CreateDbContext().Returns(_ => throw new TaskCanceledException("délai"));
            contexts.CreateDbContextAsync(Arg.Any<CancellationToken>()).Returns<Task<WilcoDbContext>>(_ => throw new TaskCanceledException("délai"));
            var service = new UsageSnapshotService(contexts, null!, Substitute.For<ISettingsService>(), TimeProvider.System,
                NullLogger<UsageSnapshotService>.Instance);

            var taken = await service.RunOnceAsync(startup: true, CancellationToken.None);

            Assert.That(taken, Is.False);
        }
    }

    /// <summary>Counts the scheduler's waits (Task.Delay): the loop has started as soon as a wait is set.</summary>
    private sealed class TimerCountingTime : TimeProvider
    {
        private int _Timers;
        public int Timers => _Timers;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Interlocked.Increment(ref _Timers);
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }
}

/// <summary>Manually advanced clock (read cache).</summary>
internal sealed class SteppedTime : TimeProvider
{
    private DateTimeOffset _Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _Now;

    public void Advance(TimeSpan by) => _Now += by;
}
