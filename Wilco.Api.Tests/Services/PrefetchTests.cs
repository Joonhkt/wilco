using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Logging;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Diagnostics;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Services.Prefetch;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Read-ahead of the next click and log of durations (performance).</summary>
[TestFixture]
public sealed class PrefetchTests
{
    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("PrefetchStore_WhenWarmedTwiceThenTaken_ShouldReadOnceServeOnceAndOnlyToAPageRequest", PrefetchStore_WhenWarmedTwiceThenTaken_ShouldReadOnceServeOnceAndOnlyToAPageRequest),
            ("PrefetchStore_WhenTheDatacenterIsChanged_ShouldForgetItsReadsEvenThoseInFlight", PrefetchStore_WhenTheDatacenterIsChanged_ShouldForgetItsReadsEvenThoseInFlight),
            ("PrefetchServiceRunAsync_WhenTooManyTargetsOrThePageIsLeft_ShouldStayBoundedAndStop", PrefetchServiceRunAsync_WhenTooManyTargetsOrThePageIsLeft_ShouldStayBoundedAndStop),
            ("PrefetchLinksParse_WhenGivenPageLinks_ShouldKeepOnlySheetsOfVmsDatacentersAndNodes", PrefetchLinksParse_WhenGivenPageLinks_ShouldKeepOnlySheetsOfVmsDatacentersAndNodes),
            ("RequestTimingMiddleware_WhenARequestNamesAVm_ShouldLogTheRouteTemplateOnlyAndSummarize", RequestTimingMiddleware_WhenARequestNamesAVm_ShouldLogTheRouteTemplateOnlyAndSummarize),
            ("AnalysisSnapshotGet_WhenTheReadOrTheBasesChange_ShouldServeAtOnceRecomputeOnlyTheRereadVmAndStayBounded",
                AnalysisSnapshotGet_WhenTheReadOrTheBasesChange_ShouldServeAtOnceRecomputeOnlyTheRereadVmAndStayBounded),
            ("AnalysisSnapshotWarm_WhenAskedTwiceForOneDatacenter_ShouldRunOnceThenAgainAfter", AnalysisSnapshotWarm_WhenAskedTwiceForOneDatacenter_ShouldRunOnceThenAgainAfter),
            ("ViewSnapshotGet_WhenKeptOrOld_ShouldServeAtOnceAndRereadOldOnesInTheBackgroundOnce", ViewSnapshotGet_WhenKeptOrOld_ShouldServeAtOnceAndRereadOldOnesInTheBackgroundOnce),
            ("ViewSnapshotGet_WhenRefreshingOrFailed_ShouldReadAgain", ViewSnapshotGet_WhenRefreshingOrFailed_ShouldReadAgain),
            ("ViewSnapshotWarm_WhenAViewIsNotOpenedForLong_ShouldForgetItAndRereadTheOthers", ViewSnapshotWarm_WhenAViewIsNotOpenedForLong_ShouldForgetItAndRereadTheOthers),
            ("PrefetchServiceRunAsync_When100VmsAreVisible_ShouldNeverHaveMoreReadsInFlightThanTheSettingAndFinishThem",
                PrefetchServiceRunAsync_When100VmsAreVisible_ShouldNeverHaveMoreReadsInFlightThanTheSettingAndFinishThem),
            ("PrefetchServiceRunAsync_WhenARealReadIsSlow_ShouldSuspendTheDatacenterAndDropTheQueuedReads",
                PrefetchServiceRunAsync_WhenARealReadIsSlow_ShouldSuspendTheDatacenterAndDropTheQueuedReads),
            ("PrefetchStoreWarm_WhenReadsExpireUnserved_ShouldEvictThem", PrefetchStoreWarm_WhenReadsExpireUnserved_ShouldEvictThem),
            ("PrefetchRules_WhenAgentOrFirewallIsOff_ShouldNotReadThemAhead", PrefetchRules_WhenAgentOrFirewallIsOff_ShouldNotReadThemAhead),
            ("GetAsync_WhenTheReadAheadOutlastsTheCallerTimeout_ShouldFailAtTheTimeoutWithoutRereading",
                GetAsync_WhenTheReadAheadOutlastsTheCallerTimeout_ShouldFailAtTheTimeoutWithoutRereading),
            ("ViewSnapshotWarm_WhenAMonthViewIsYoungerThanItsRrdStep_ShouldNotRereadIt", ViewSnapshotWarm_WhenAMonthViewIsYoungerThanItsRrdStep_ShouldNotRereadIt),
            ("LoadWarm_WhenAReadLastsSeconds_ShouldRereadAnHourViewAtEveryPassNotEveryOther", LoadWarm_WhenAReadLastsSeconds_ShouldRereadAnHourViewAtEveryPassNotEveryOther));

        // A "month" view reread at most every 30 min (RRD steps), even at the 5 min interval.
        async Task ViewSnapshotWarm_WhenAMonthViewIsYoungerThanItsRrdStep_ShouldNotRereadIt()
        {
            var time = new ManualTimeProvider(new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero));
            var snapshot = new ViewSnapshot<string>(time);
            var reads = 0;
            var interval = TimeSpan.FromMinutes(5);
            var month = LoadSnapshotRules.View(null, "month", "MAX", 300, 0.95, "Europe/Paris");
            Func<string, TimeSpan> age = view => LoadSnapshotRules.MaxAge(LoadSnapshotRules.TimeframeOf(view), interval);
            await snapshot.GetAsync("dc1", month, _ => Task.FromResult((++reads).ToString(System.Globalization.CultureInfo.InvariantCulture)), age(month), false,
                CancellationToken.None);
            var schedule = new List<int>();
            for (var minute = 5; minute <= 35; minute += 5)
            {
                time.Advance(interval);
                await snapshot.WarmAsync(time.GetUtcNow() - interval * 12, age, CancellationToken.None);
                schedule.Add(reads);
            }

            Assert.Multiple(() =>
            {
                Assert.That(schedule, Is.EqualTo(new[] { 1, 1, 1, 1, 1, 2, 2 }), "relue à 30 min, pas toutes les 5 min");
                Assert.That((LoadSnapshotRules.MaxAge("hour", interval), LoadSnapshotRules.MaxAge("year", interval)),
                    Is.EqualTo((interval, TimeSpan.FromHours(3))));
            });
        }

        // A view read second in a pass (20 s after its start) does not skip the next pass (otherwise 10 min
        // of age for a pace of 5).
        async Task LoadWarm_WhenAReadLastsSeconds_ShouldRereadAnHourViewAtEveryPassNotEveryOther()
        {
            var start = new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
            var time = new ManualTimeProvider(start);
            var snapshot = new ViewSnapshot<string>(time);
            var interval = TimeSpan.FromMinutes(5);
            var reads = new Dictionary<string, int>();
            var hour = LoadSnapshotRules.View(null, "hour", "MAX", 300, 0.95, "Europe/Paris");
            var day = LoadSnapshotRules.View(null, "day", "MAX", 300, 0.95, "Europe/Paris");
            Func<CancellationToken, Task<string>> SlowRead(string view) => _ =>
            {
                time.Advance(TimeSpan.FromSeconds(20));
                reads[view] = reads.GetValueOrDefault(view) + 1;
                return Task.FromResult(view);
            };

            foreach (var view in new[] { hour, day })
                await snapshot.GetAsync("dc1", view, SlowRead(view), LoadRefreshRules.Rhythm(LoadSnapshotRules.TimeframeOf(view), interval), false, CancellationToken.None);
            for (var pass = 1; pass <= 4; pass++)
            {
                time.Advance(start + interval * pass - time.GetUtcNow());
                await snapshot.WarmAsync(time.GetUtcNow() - interval * 12, view => LoadRefreshRules.WarmSkipAge(LoadSnapshotRules.TimeframeOf(view), interval),
                    CancellationToken.None);
            }

            Assert.Multiple(() =>
            {
                Assert.That((reads[hour], reads[day]), Is.EqualTo((5, 5)), "relues à chaque passage");
                Assert.That(LoadRefreshRules.Rhythm("month", interval), Is.EqualTo(TimeSpan.FromMinutes(30)));
            });
        }

        async Task PrefetchServiceRunAsync_When100VmsAreVisible_ShouldNeverHaveMoreReadsInFlightThanTheSettingAndFinishThem()
        {
            var settings = CatalogSettings.With((PerformanceSettings.PrefetchMaxItems, 100), (PerformanceSettings.PrefetchPerDatacenter, 2));
            var (store, _, _) = Store(settings);
            var proxmox = new CountingHandler(TimeSpan.FromMilliseconds(1));
            using var factory = Factory(store, settings, proxmox);
            var service = GuestPrefetch(store, settings, factory, "stopped");
            var counter = ProxmoxCallMeter.Begin();

            var warmed = await service.RunAsync(new PrefetchRequest([.. Enumerable.Range(1, 100).Select(id => new PrefetchTarget("dc1", id))]), CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(warmed, Is.EqualTo(100));
                Assert.That(proxmox.MaxInFlight, Is.LessThanOrEqualTo(2), "borne par datacenter tenue jusqu'à la réponse");
                Assert.That((proxmox.Sent, proxmox.InFlight), Is.EqualTo((300, 0)), "config, état, options du pare-feu (coupé : pas de règles), toutes finies");
                Assert.That((counter.Calls, counter.PrefetchCalls), Is.EqualTo((0, 300)), "comptées à part au journal des durées");
            });
        }

        async Task PrefetchServiceRunAsync_WhenARealReadIsSlow_ShouldSuspendTheDatacenterAndDropTheQueuedReads()
        {
            var settings = CatalogSettings.With((PerformanceSettings.PrefetchMaxItems, 10), (PerformanceSettings.PrefetchPerDatacenter, 1), (ProxmoxSettings.SlowSeconds, 1));
            var (store, _, _) = Store(settings);
            var proxmox = new CountingHandler(TimeSpan.FromMilliseconds(1100));
            using var factory = Factory(store, settings, proxmox);
            var service = GuestPrefetch(store, settings, factory, "stopped");

            await service.RunAsync(new PrefetchRequest([.. Enumerable.Range(1, 10).Select(id => new PrefetchTarget("dc1", id))]), CancellationToken.None);

            Assert.That((proxmox.Sent, store.Skipped("dc1")), Is.EqualTo((1, true)), "la lecture lente suspend, les suivantes ne partent pas");
        }

        Task PrefetchStoreWarm_WhenReadsExpireUnserved_ShouldEvictThem()
        {
            var (store, _, time) = Store();
            store.Warm("dc1", "nodes/n1/qemu/100/config", () => Task.FromResult(default(JsonElement)));
            store.Warm("dc1", "nodes/n1/qemu/101/config", () => Task.FromResult(default(JsonElement)));
            time.Advance(TimeSpan.FromSeconds(31));
            store.Warm("dc1", "nodes/n1/qemu/102/config", () => Task.FromResult(default(JsonElement)));

            Assert.That(store.Count, Is.EqualTo(1), "lectures sorties de la fenêtre ôtées");
            return Task.CompletedTask;
        }

        Task PrefetchRules_WhenAgentOrFirewallIsOff_ShouldNotReadThemAhead()
        {
            FirewallHints.Note("dc-hint", "nodes/n1/qemu/7", true);
            var parallelWhenOn = FirewallHints.ReadRulesInParallel("dc-hint", "nodes/n1/qemu/7");
            FirewallHints.Note("dc-hint", "nodes/n1/qemu/7", false);

            Assert.Multiple(() =>
            {
                Assert.That((PrefetchRules.ReadsAgent(GuestType.Qemu, true), PrefetchRules.ReadsAgent(GuestType.Qemu, null), PrefetchRules.ReadsAgent(GuestType.Qemu, false)),
                    Is.EqualTo((true, false, false)), "agent QEMU lu d'avance seulement avec agent: 1");
                Assert.That(PrefetchRules.ReadsAgent(GuestType.Lxc, null), Is.True, "interfaces d'un conteneur toujours");
                Assert.That(PrefetchRules.GuestPaths("p", true, false), Does.Not.Contain("p/firewall/rules"), "règles après les options, seulement activé");
                Assert.That((parallelWhenOn, FirewallHints.ReadRulesInParallel("dc-hint", "nodes/n1/qemu/7")), Is.EqualTo((true, false)));
            });
            return Task.CompletedTask;
        }

        async Task GetAsync_WhenTheReadAheadOutlastsTheCallerTimeout_ShouldFailAtTheTimeoutWithoutRereading()
        {
            var (store, http, _) = Store();
            http.HttpContext = Request("GET");
            var proxmox = new CountingHandler(TimeSpan.Zero);
            var settings = CatalogSettings.With();
            using var factory = Factory(store, settings, proxmox);
            var datacenter = TestData.Datacenter();
            var stuck = new TaskCompletionSource<JsonElement>();
            store.Warm(datacenter.Id, "nodes/n1/qemu/100/agent/network-get-interfaces", () => stuck.Task);
            var watch = System.Diagnostics.Stopwatch.StartNew();

            int? status = null;
            try
            {
                await factory.CreateReader(datacenter).GetAsync<JsonElement>("nodes/n1/qemu/100/agent/network-get-interfaces", null, TimeSpan.FromMilliseconds(100),
                    CancellationToken.None);
            }
            catch (Wilco.Api.Exceptions.ApiException ex)
            {
                status = ex.StatusCode;
            }

            Assert.Multiple(() =>
            {
                Assert.That((status, proxmox.Sent), Is.EqualTo(((int?)504, 0)), "erreur de délai, pas de 2e lecture");
                Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)), "au plus le délai de l'appelant");
            });
        }

        // Instant load: view served right away; older than the interval, served then reread in the background, only once.
        async Task ViewSnapshotGet_WhenKeptOrOld_ShouldServeAtOnceAndRereadOldOnesInTheBackgroundOnce()
        {
            var time = new ManualTimeProvider(new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero));
            var snapshot = new ViewSnapshot<string>(time);
            var reads = 0;
            var release = new TaskCompletionSource();
            async Task<string> Read(CancellationToken token)
            {
                Assert.That(token.CanBeCanceled, Is.False, "jamais l'annulation de l'appelant : une page quittée laisse la lecture finir");
                var n = Interlocked.Increment(ref reads);
                if (n > 1)
                    await release.Task;
                return "lecture " + n;
            }

            var age = TimeSpan.FromMinutes(5);
            var cold = await snapshot.GetAsync("dc1", "month", Read, age, false, CancellationToken.None);
            var kept = await snapshot.GetAsync("dc1", "month", Read, age, false, CancellationToken.None);
            time.Advance(TimeSpan.FromMinutes(6));
            var old = await snapshot.GetAsync("dc1", "month", Read, age, false, CancellationToken.None);
            for (var i = 0; i < 100 && reads < 2; i++)
                await Task.Delay(10);
            var again = await snapshot.GetAsync("dc1", "month", Read, age, false, CancellationToken.None);
            await Task.Delay(50);
            var readsWhileRunning = reads;
            release.SetResult();
            for (var i = 0; i < 100 && snapshot.ReadAt("dc1", "month") != time.GetUtcNow(); i++)
                await Task.Delay(10);
            var fresh = await snapshot.GetAsync("dc1", "month", Read, age, false, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That((cold, kept), Is.EqualTo(("lecture 1", "lecture 1")), "première ouverture lue, la suivante servie telle quelle");
                Assert.That((old, again), Is.EqualTo(("lecture 1", "lecture 1")), "trop vieille : servie aussitôt, jamais attendue");
                Assert.That(readsWhileRunning, Is.EqualTo(2), "une seule relecture en fond, même ouverte deux fois");
                Assert.That(fresh, Is.EqualTo("lecture 2"), "la relecture en fond remplace l'instantané");
            });
        }

        async Task ViewSnapshotGet_WhenRefreshingOrFailed_ShouldReadAgain()
        {
            var time = new ManualTimeProvider(new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero));
            var snapshot = new ViewSnapshot<string>(time, value => value.StartsWith("échec", StringComparison.Ordinal));
            var reads = 0;
            Task<string> Read(CancellationToken _) => Task.FromResult(Interlocked.Increment(ref reads) == 2 ? "échec 2" : "lecture " + reads);
            var age = TimeSpan.FromMinutes(5);

            await snapshot.GetAsync("dc1", "month", Read, age, false, CancellationToken.None);
            var refreshed = await snapshot.GetAsync("dc1", "month", Read, age, true, CancellationToken.None);
            var servedFailed = await snapshot.GetAsync("dc1", "month", Read, age, false, CancellationToken.None);
            for (var i = 0; i < 100 && reads < 3; i++)
                await Task.Delay(10);
            await Task.Delay(20);
            var afterRetry = await snapshot.GetAsync("dc1", "month", Read, age, false, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(refreshed, Is.EqualTo("échec 2"), "bouton Rafraîchir : relu et attendu, même si la vue est fraîche");
                Assert.That(servedFailed, Is.EqualTo("échec 2"), "lecture échouée servie telle quelle");
                Assert.That(afterRetry, Is.EqualTo("lecture 3"), "puis relue en fond sans attendre l'intervalle");
            });
        }

        async Task ViewSnapshotWarm_WhenAViewIsNotOpenedForLong_ShouldForgetItAndRereadTheOthers()
        {
            var time = new ManualTimeProvider(new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero));
            var snapshot = new ViewSnapshot<string>(time);
            var reads = new System.Collections.Concurrent.ConcurrentBag<string>();
            Func<CancellationToken, Task<string>> Read(string view) => _ =>
            {
                reads.Add(view);
                return Task.FromResult(view);
            };
            var age = TimeSpan.FromMinutes(5);
            await snapshot.GetAsync("dc1", "week", Read("week"), age, false, CancellationToken.None);
            time.Advance(TimeSpan.FromMinutes(8));
            await snapshot.GetAsync("dc1", "month", Read("month"), age, false, CancellationToken.None);
            time.Advance(TimeSpan.FromMinutes(6));

            await snapshot.WarmAsync(time.GetUtcNow() - age - age, age, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.Count, Is.EqualTo(1), "la semaine, pas rouverte depuis deux intervalles, est oubliée");
                Assert.That(reads.Count(r => r == "month"), Is.EqualTo(2), "le mois, rouvert, est relu");
                Assert.That(reads.Count(r => r == "week"), Is.EqualTo(1), "la vue oubliée n'est pas relue");
            });
        }

        // Instant reports: the page reads the snapshot; only a reread VM (packages updated by Wilco) is recomputed right away.
        Task AnalysisSnapshotGet_WhenTheReadOrTheBasesChange_ShouldServeAtOnceRecomputeOnlyTheRereadVmAndStayBounded()
        {
            var snapshot = new AnalysisSnapshot<object, string>();
            var computed = 0;
            var read100 = new object();
            var read101 = new object();
            string Get(int vmId, object read, string key, string value, out bool stale) =>
                snapshot.Get("dc1", vmId, "fr-FR", read, key, () => { computed++; return value; }, out stale);

            var first = Get(100, read100, "k1", "openssl 3.0.1", out _);
            Get(101, read101, "k1", "sudo 1.9", out _);
            var again = Get(100, read100, "k1", "recalculé", out var fresh);
            var afterOpen = computed;
            var updated = new object();
            var afterUpdate = Get(100, updated, "k1", "openssl 3.0.2", out _);
            var basesRead = Get(101, read101, "k2", "recalculé", out var stale);
            var refreshed = snapshot.Refresh("dc1", 101, "fr-FR", read101, "k2", () => "sudo 1.9 relu");
            var notAgain = snapshot.Refresh("dc1", 101, "fr-FR", read101, "k2", () => "jamais");
            var afterWarm = Get(101, read101, "k2", "jamais", out var staleAfter);
            snapshot.Prune((_, vmId) => vmId == 100);

            Assert.Multiple(() =>
            {
                Assert.That((first, again, fresh, afterOpen), Is.EqualTo(("openssl 3.0.1", "openssl 3.0.1", false, 2)), "page ouverte : rien de recalculé");
                Assert.That(afterUpdate, Is.EqualTo("openssl 3.0.2"), "VM relue après la mise à jour de ses paquets : recalculée aussitôt");
                Assert.That((basesRead, stale), Is.EqualTo(("sudo 1.9", true)), "bases relues : l'ancien calcul servi, relu en fond");
                Assert.That((refreshed, notAgain, afterWarm, staleAfter), Is.EqualTo((true, false, "sudo 1.9 relu", false)));
                Assert.That(snapshot.Count, Is.EqualTo(1), "borné aux lectures gardées");
            });
            return Task.CompletedTask;
        }

        async Task AnalysisSnapshotWarm_WhenAskedTwiceForOneDatacenter_ShouldRunOnceThenAgainAfter()
        {
            var snapshot = new AnalysisSnapshot<object, string>();
            var runs = 0;
            using var gate = new ManualResetEventSlim();
            var first = snapshot.WarmAsync("dc1", () => { Interlocked.Increment(ref runs); gate.Wait(TimeSpan.FromSeconds(5)); });
            var second = snapshot.WarmAsync("dc1", () => Interlocked.Increment(ref runs));
            gate.Set();
            await Task.WhenAll(first, second);
            await Task.Delay(50);
            await snapshot.WarmAsync("dc1", () => Interlocked.Increment(ref runs));

            Assert.Multiple(() =>
            {
                Assert.That(ReferenceEquals(first, second), Is.True, "une seule relecture à la fois par datacenter");
                Assert.That(runs, Is.EqualTo(2), "la suivante repart une fois la première finie");
            });
        }

        async Task PrefetchStore_WhenWarmedTwiceThenTaken_ShouldReadOnceServeOnceAndOnlyToAPageRequest()
        {
            var (store, http, time) = Store();
            var reads = 0;
            var data = JsonDocument.Parse("""{"status":"running"}""").RootElement;
            var first = store.Warm("dc1", "nodes/n1/qemu/100/status/current", () => { reads++; return Task.FromResult(data); });
            var second = store.Warm("dc1", "nodes/n1/qemu/100/status/current", () => { reads++; return Task.FromResult(data); });
            http.HttpContext = Request("POST");
            var forAGesture = store.Take("dc1", "nodes/n1/qemu/100/status/current");
            http.HttpContext = Request("GET");
            var served = store.Take("dc1", "nodes/n1/qemu/100/status/current");
            var servedTwice = store.Take("dc1", "nodes/n1/qemu/100/status/current");
            store.Warm("dc1", "nodes/n1/qemu/100/config", () => Task.FromResult(data));
            time.Advance(TimeSpan.FromSeconds(31));
            var expired = store.Take("dc1", "nodes/n1/qemu/100/config");

            Assert.Multiple(async () =>
            {
                Assert.That((first, second, reads), Is.EqualTo((true, false, 1)), "une seule lecture à la fois par chemin");
                Assert.That(forAGesture, Is.Null, "jamais pour un geste");
                Assert.That((await served!).GetProperty("status").GetString(), Is.EqualTo("running"));
                Assert.That((servedTwice, expired), Is.EqualTo(((Task<JsonElement>?)null, (Task<JsonElement>?)null)), "une fois, dans la fenêtre");
            });
        }

        async Task PrefetchStore_WhenTheDatacenterIsChanged_ShouldForgetItsReadsEvenThoseInFlight()
        {
            var (store, http, _) = Store();
            http.HttpContext = Request("GET");
            var inFlight = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.Warm("dc1", "nodes/n1/status", () => Task.FromResult(default(JsonElement)));
            store.Warm("dc2", "nodes/n9/status", () => Task.FromResult(default(JsonElement)));
            store.Forget("dc1");
            store.Warm("dc1", "nodes/n2/status", () => inFlight.Task);
            var started = store.Warm("dc1", "nodes/n3/status", () => inFlight.Task);
            store.Forget("dc1");
            inFlight.SetResult(JsonDocument.Parse("1").RootElement);
            await Task.Delay(20);

            Assert.Multiple(() =>
            {
                Assert.That(started, Is.True);
                Assert.That(store.Take("dc1", "nodes/n1/status"), Is.Null, "oubliée par la modification");
                Assert.That(store.Take("dc1", "nodes/n3/status"), Is.Null, "lecture partie avant la modification : pas gardée");
                Assert.That(store.Take("dc2", "nodes/n9/status"), Is.Not.Null, "les autres datacenters gardent la leur");
            });
        }

        async Task PrefetchServiceRunAsync_WhenTooManyTargetsOrThePageIsLeft_ShouldStayBoundedAndStop()
        {
            var settings = CatalogSettings.With((PerformanceSettings.PrefetchMaxItems, 2), (PerformanceSettings.PrefetchPerDatacenter, 1));
            var (store, _, _) = Store(settings);
            var inventory = Substitute.For<IInventoryService>();
            inventory.GetDatacenterAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call => TestData.Datacenter(call.Arg<string>()));
            var access = Substitute.For<IAccessContext>();
            access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
            var service = new PrefetchService(inventory, Substitute.For<IProxmoxClientFactory>(), access, store, settings, new PrefetchGates(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<PrefetchService>.Instance);
            PrefetchTarget[] targets = [new("dc1"), new("dc1"), new("dc2"), new("dc3"), new("dc4")];

            var bounded = await service.RunAsync(new PrefetchRequest(targets), CancellationToken.None);
            using var left = new CancellationTokenSource();
            await left.CancelAsync();
            inventory.ClearReceivedCalls();
            var afterLeaving = await service.RunAsync(new PrefetchRequest([new("dc5")]), left.Token);

            Assert.Multiple(async () =>
            {
                Assert.That(bounded, Is.EqualTo(2), "doublon ôté, au plus 2 cibles");
                Assert.That(afterLeaving, Is.Zero);
                await inventory.DidNotReceive().WarmAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>());
            });
        }

        Task PrefetchLinksParse_WhenGivenPageLinks_ShouldKeepOnlySheetsOfVmsDatacentersAndNodes()
        {
            var targets = PrefetchLinks.Parse(["/datacenters/labo/vms/101?tab=disks", "/datacenters/labo", "/datacenters/labo/nodes/pve-demo1", "/inventory",
                "/datacenters/labo/vms/abc", "/datacenters/labo/vms/101", "/datacenters/paris%20dc/ceph"], 10);

            Assert.That(targets, Is.EqualTo(new PrefetchTarget[] { new("labo", 101), new("labo"), new("labo", null, "pve-demo1") }));
            Assert.That(PrefetchRules.SafeSegment("../../access"), Is.False);
            return Task.CompletedTask;
        }

        async Task RequestTimingMiddleware_WhenARequestNamesAVm_ShouldLogTheRouteTemplateOnlyAndSummarize()
        {
            var timings = new RequestTimings();
            var logger = new CapturingLogger();
            var middleware = new RequestTimingMiddleware(_ => Task.CompletedTask, timings, CatalogSettings.With(), logger);
            var context = Request("GET");
            context.Request.Path = "/api/datacenters/dc-a/guests/4242/compta-paie";
            var endpoint = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("api/datacenters/{datacenterId}/guests/{vmId:int}/{name}"), 0,
                EndpointMetadataCollection.Empty, "guest");
            context.SetEndpoint(endpoint);

            await middleware.InvokeAsync(context);
            var summary = timings.Drain();

            Assert.Multiple(() =>
            {
                Assert.That(logger.Lines, Has.Count.EqualTo(1));
                Assert.That(logger.Lines[0], Does.Contain("api/datacenters/{datacenterId}/guests/{vmId:int}/{name}"));
                Assert.That(logger.Lines[0], Does.Not.Contain("compta").And.Not.Contain("dc-a").And.Not.Contain("4242"));
                Assert.That(summary.Select(s => (s.Route, s.Count)), Is.EqualTo(new[] { ("api/datacenters/{datacenterId}/guests/{vmId:int}/{name}", 1) }));
                Assert.That(RequestTimings.Percentile([10, 20, 30, 40, 1000], 0.95), Is.EqualTo(1000));
                Assert.That(RequestTimings.Percentile([10, 20, 30, 40, 1000], 0.50), Is.EqualTo(30));
            });
        }
    }

    [Test]
    public async Task RequestTimingMiddleware_WhenTheHubConnectionLastsTheSession_ShouldNotLogASlowReadNorSummarizeIt()
    {
        // Without this, 864 "Lecture lente /hubs/proxmox" per hour.
        var settings = CatalogSettings.With((PerformanceSettings.SlowReadMilliseconds, "1"), (PerformanceSettings.RequestTimingLog, "false"));
        var lines = new List<string>();
        foreach (var (status, contentType) in new[] { (101, (string?)null), (200, "text/event-stream"), (200, "application/json") })
        {
            var timings = new RequestTimings();
            var logger = new CapturingLogger();
            var middleware = new RequestTimingMiddleware(async c =>
            {
                c.Response.StatusCode = status;
                c.Response.ContentType = contentType;
                await Task.Delay(20);
            }, timings, settings, logger);
            await middleware.InvokeAsync(Request("GET"));
            lines.Add($"{status} {contentType}: {logger.Lines.Count(l => l.Contains("Lecture lente", StringComparison.Ordinal))}");
        }

        Assert.That(lines, Is.EqualTo(new[] { "101 : 0", "200 text/event-stream: 0", "200 application/json: 1" }));
        Assert.That(RequestTimings.IsSession(200, webSocket: true, null), Is.True);
    }

    [Test]
    public async Task CreateWriter_WhenAWriteIsSent_ShouldForgetTheReadAheadAndReadLiveAfter()
    {
        var (store, http, _) = Store();
        http.HttpContext = Request("GET");
        var handlers = Substitute.For<Wilco.Connecteur.Proxmox.IProxmoxHttpHandlerFactory>();
        var sent = 0;
        handlers.Create(Arg.Any<Wilco.Connecteur.Proxmox.ProxmoxConnection>(), Arg.Any<Wilco.Connecteur.Proxmox.CertificateCapture?>())
            .Returns(_ => new StubHandler(() => Interlocked.Increment(ref sent)));
        var settings = CatalogSettings.With();
        var arming = new ArmingService(TimeProvider.System, settings);
        var datacenters = Substitute.For<IDatacenterRepository>();
        var datacenter = TestData.Datacenter(protection: DatacenterProtection.Test);
        datacenters.GetAsync(datacenter.Id, Arg.Any<CancellationToken>()).Returns(datacenter);
        using var factory = new ProxmoxClientFactory(handlers, arming, Substitute.For<ITokenArmingGrants>(), datacenters, Substitute.For<IPbsServerRepository>(),
            settings, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, prefetch: store);
        var warmed = JsonDocument.Parse("\"warm\"").RootElement;

        store.Warm(datacenter.Id, "nodes/n1/status", () => Task.FromResult(warmed));
        var fromAhead = await factory.CreateReader(datacenter).GetAsync<string>("nodes/n1/status");
        var sentBefore = sent;
        store.Warm(datacenter.Id, "nodes/n1/status", () => Task.FromResult(warmed));
        await factory.CreateWriter(datacenter, new AppUser("user:alice", "alice@example.com", [], null, "c1")).PostAsync("nodes/n1/status",
            new Dictionary<string, string?> { ["command"] = "reboot" });
        var afterWrite = await factory.CreateReader(datacenter).GetAsync<string>("nodes/n1/status");

        Assert.Multiple(() =>
        {
            Assert.That((fromAhead, sentBefore), Is.EqualTo(("warm", 0)), "servie d'avance, sans appel");
            Assert.That(afterWrite, Is.EqualTo("live"), "écriture : lecture d'avance oubliée, relue en direct");
        });
    }

    private static (PrefetchStore Store, HttpContextAccessor Http, SteppedTime Time) Store(ISettingsService? settings = null)
    {
        var http = new HttpContextAccessor();
        var time = new SteppedTime();
        return (new PrefetchStore(settings ?? CatalogSettings.With(), time, http), http, time);
    }

    private static DefaultHttpContext Request(string method) => new() { Request = { Method = method } };

    private static ProxmoxClientFactory Factory(PrefetchStore store, ISettingsService settings, CountingHandler proxmox)
    {
        var handlers = Substitute.For<Wilco.Connecteur.Proxmox.IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<Wilco.Connecteur.Proxmox.ProxmoxConnection>(), Arg.Any<Wilco.Connecteur.Proxmox.CertificateCapture?>()).Returns(_ => proxmox.Share());
        return new ProxmoxClientFactory(handlers, new ArmingService(TimeProvider.System, settings), Substitute.For<ITokenArmingGrants>(),
            Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), settings, TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, prefetch: store);
    }

    [Test]
    public async Task RunAsync_WhenTheVmIsNotInTheCachedList_ShouldNeverAskTheInventoryToFindIt()
    {
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call => TestData.Datacenter(call.Arg<string>()));
        inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns((IReadOnlyList<GuestSummary>)[]);
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        var settings = CatalogSettings.With();
        var store = new PrefetchStore(settings, TimeProvider.System);
        var service = new PrefetchService(inventory, Substitute.For<IProxmoxClientFactory>(), access, store, settings, new PrefetchGates(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<PrefetchService>.Instance);

        var warmed = await service.RunAsync(new PrefetchRequest([new PrefetchTarget("dc1", 4242)]), CancellationToken.None);

        Assert.That(warmed, Is.Zero);
        await inventory.DidNotReceive().FindGuestAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    private static PrefetchService GuestPrefetch(PrefetchStore store, ISettingsService settings, ProxmoxClientFactory factory, string status)
    {
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call => TestData.Datacenter(call.Arg<string>()));
        inventory.FindGuestAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(call => new GuestContext(TestData.Datacenter(call.Arg<string>()),
            new GuestSummary { DatacenterId = call.Arg<string>(), DatacenterName = "Paris", VmId = call.Arg<int>(), Node = "n1", Type = GuestType.Qemu, Status = status }));
        inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns(call => (IReadOnlyList<GuestSummary>)
            [.. Enumerable.Range(1, 100).Select(id => new GuestSummary { DatacenterId = call.Arg<DatacenterRecord>().Id, DatacenterName = "Paris", VmId = id, Node = "n1" })]);
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        return new PrefetchService(inventory, factory, access, store, settings, new PrefetchGates(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<PrefetchService>.Instance);
    }

    /// <summary>Fake Proxmox that counts the reads in flight (at the highest); empty "data" (agent and firewall off).</summary>
    private sealed class CountingHandler(TimeSpan delay)
    {
        private int _InFlight;
        private int _Max;
        private int _Sent;

        public int InFlight => Volatile.Read(ref _InFlight);
        public int MaxInFlight => Volatile.Read(ref _Max);
        public int Sent => Volatile.Read(ref _Sent);

        public HttpMessageHandler Share() => new Relay(this);

        private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref _Sent);
            var now = Interlocked.Increment(ref _InFlight);
            int seen;
            while (now > (seen = Volatile.Read(ref _Max)) && Interlocked.CompareExchange(ref _Max, now, seen) != seen)
            {
            }

            try
            {
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, ct);
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{\"data\":{}}"), RequestMessage = request };
            }
            finally
            {
                Interlocked.Decrement(ref _InFlight);
            }
        }

        private sealed class Relay(CountingHandler owner) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                owner.SendAsync(request, cancellationToken);
        }
    }

    private sealed class StubHandler(Action sent) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            sent();
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{\"data\":\"live\"}"), RequestMessage = request });
        }
    }

    private sealed class CapturingLogger : ILogger<RequestTimingMiddleware>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }
}
