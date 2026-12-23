using System.Text.Json;
using Entities.Models;
using Wilco.Api.Data;
using Wilco.Api.Mcp;
using Wilco.Api.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Services;

/// <summary>Data of the capacity Load report: power supply (Redfish), Ceph p95 latencies, CPU pressure of the VMs.</summary>
[TestFixture]
public sealed class LoadCapacityDataTests
{
    private static readonly LoadCapacityThresholds _T = new();
    private static readonly DateTimeOffset _Now = new(2026, 10, 27, 8, 0, 0, TimeSpan.Zero);

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static RrdRow Row(long time, params (string Key, double Value)[] values) => new(time, values.ToDictionary(v => v.Key, v => v.Value));

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("Build_WhenGuestsHavePsi_ShouldGiveP95PerRunningVmAndNodeSeries", () => { Build_WhenGuestsHavePsi_ShouldGiveP95PerRunningVmAndNodeSeries(); return Task.CompletedTask; }),
            ("SampleAsync_WhenOneDatacenterFails_ShouldStillSampleTheNext", SampleAsync_WhenOneDatacenterFails_ShouldStillSampleTheNext),
            ("SampleAsync_WhenADatacenterWasDeleted_ShouldPurgeItsSamples", SampleAsync_WhenADatacenterWasDeleted_ShouldPurgeItsSamples),
            ("Window_WhenRecorded_ShouldIgnoreSamplesBeforeSince", () => { Window_WhenRecorded_ShouldIgnoreSamplesBeforeSince(); return Task.CompletedTask; }),
            ("WithSteadyLatency_WhenRecentReadingsAreLow_ShouldGiveTheMedianOfRecentReadingsOnly",
                () => { WithSteadyLatency_WhenRecentReadingsAreLow_ShouldGiveTheMedianOfRecentReadingsOnly(); return Task.CompletedTask; }),
            ("Limits_WhenCommitP95AboveTwentyMs_ShouldGiveCephLineWithSampleRange", () => { Limits_WhenCommitP95AboveTwentyMs_ShouldGiveCephLineWithSampleRange(); return Task.CompletedTask; }),
            ("Build_WhenCardGivesNoPeak_ShouldUseInstantaneousValueAndSayIt", () => { Build_WhenCardGivesNoPeak_ShouldUseInstantaneousValueAndSayIt(); return Task.CompletedTask; }),
            ("Stats_WhenSeveralSamples_ShouldGiveP95PerOsdAndSampleCount", () => { Stats_WhenSeveralSamples_ShouldGiveP95PerOsdAndSampleCount(); return Task.CompletedTask; }),
            ("Limits_WhenPeakAboveEightyFivePercentOfCapacity_ShouldGivePurchaseLineAndRedLight", () => { Limits_WhenPeakAboveEightyFivePercentOfCapacity_ShouldGivePurchaseLineAndRedLight(); return Task.CompletedTask; }),
            ("Power_WhenCardGivesMetricsAndSupplies_ShouldKeepCapacityAveragePeak", () => { Power_WhenCardGivesMetricsAndSupplies_ShouldKeepCapacityAveragePeak(); return Task.CompletedTask; }),
            ("SampleAsync_WhenSampling_ShouldAskForALiveReadNotTheKeptView", SampleAsync_WhenSampling_ShouldAskForALiveReadNotTheKeptView),
            ("Build_WhenCardGivesWindow_ShouldTraceTheWindow", () => { Build_WhenCardGivesWindow_ShouldTraceTheWindow(); return Task.CompletedTask; }),
            ("Health_WhenRamP95Rises_ShouldTurnRedHalfwayBetweenThresholdAndFull (98d, LoadLight.Bad)", () => { Health_WhenRamP95Rises_ShouldTurnRedHalfwayBetweenThresholdAndFull(98d, LoadLight.Bad); return Task.CompletedTask; }),
            ("Health_WhenRamP95Rises_ShouldTurnRedHalfwayBetweenThresholdAndFull (80d, LoadLight.Warning)", () => { Health_WhenRamP95Rises_ShouldTurnRedHalfwayBetweenThresholdAndFull(80d, LoadLight.Warning); return Task.CompletedTask; }),
            ("Health_WhenRamP95Rises_ShouldTurnRedHalfwayBetweenThresholdAndFull (60d, LoadLight.Ok)", () => { Health_WhenRamP95Rises_ShouldTurnRedHalfwayBetweenThresholdAndFull(60d, LoadLight.Ok); return Task.CompletedTask; }),
            ("Limits_WhenOnlyInstantaneousLatency_ShouldKeepItWithSingleInstantTrace", () => { Limits_WhenOnlyInstantaneousLatency_ShouldKeepItWithSingleInstantTrace(); return Task.CompletedTask; }),
            ("Limits_WhenNodePsiP95AboveTen_ShouldGiveContentionLine", () => { Limits_WhenNodePsiP95AboveTen_ShouldGiveContentionLine(); return Task.CompletedTask; }),
            ("Power_WhenTwoRedundantSupplies_ShouldTakeSmallest", () => { Power_WhenTwoRedundantSupplies_ShouldTakeSmallest(); return Task.CompletedTask; }),
            ("Power_WhenNoSupplyCapacity_ShouldFallBackOnPowerControlCapacity", () => { Power_WhenNoSupplyCapacity_ShouldFallBackOnPowerControlCapacity(); return Task.CompletedTask; }),
            ("Build_WhenNoPsiField_ShouldBeNull", () => { Build_WhenNoPsiField_ShouldBeNull(); return Task.CompletedTask; }),
            ("Power_WhenNothingReadable_ShouldBeNull", () => { Power_WhenNothingReadable_ShouldBeNull(); return Task.CompletedTask; }));

        // --- Pression CPU (PSI) ---
        void Build_WhenGuestsHavePsi_ShouldGiveP95PerRunningVmAndNodeSeries()
        {
            var node = new PeakNode("pve1", [Row(1, ("pressurecpusome", 4)), Row(2, ("pressurecpusome", 12))]);
            var busy = new PeakGuest(100, "dev-1", "pve1", 4, 1, [.. Enumerable.Range(1, 20).Select(i => Row(i, ("pressurecpusome", i)))], "running");
            var calm = new PeakGuest(101, "web", "pve1", 2, 1, [Row(1, ("pressurecpusome", 0)), Row(2, ("pressurecpusome", 0))], "running");
            var stopped = new PeakGuest(102, "old", "pve1", 2, 1, [Row(1, ("pressurecpusome", 50))], "stopped");

            var result = LoadContentionRules.Build([node], [busy, calm, stopped], _T, new LoadTraceDto())!;

            Assert.That(result.Nodes.Single().Points, Is.EqualTo(new[] { 4d, 12d }));
            Assert.That(result.Vms.Select(v => v.VmId), Is.EqualTo(new[] { 100 }));
            Assert.That(result.Vms[0].P95, Is.EqualTo(19));
            Assert.That(result.Vms[0].Max, Is.EqualTo(20));
        }

        async Task SampleAsync_WhenOneDatacenterFails_ShouldStillSampleTheNext()
        {
            var (sampler, cache, ceph) = Sampler("a", "b");
            ceph.GetOverviewAsync("a", true, Arg.Any<CancellationToken>()).Returns<Task<CephOverviewDto>>(_ => throw new InvalidOperationException("délai"));
            ceph.GetOverviewAsync("b", true, Arg.Any<CancellationToken>()).Returns(Overview("b"));

            await sampler.SampleAsync(CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(cache.Window("b", DateTimeOffset.MinValue).Samples, Is.EqualTo(1));
                Assert.That(cache.Window("a", DateTimeOffset.MinValue).Samples, Is.Zero);
            });
        }

        async Task SampleAsync_WhenADatacenterWasDeleted_ShouldPurgeItsSamples()
        {
            var (sampler, cache, ceph) = Sampler("b");
            cache.Record("gone", DateTimeOffset.UtcNow, [new CephOsdDto { Name = "osd.0", CommitLatencyMs = 90 }]);
            ceph.GetOverviewAsync("b", true, Arg.Any<CancellationToken>()).Returns(Overview("b"));

            await sampler.SampleAsync(CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(cache.Window("gone", DateTimeOffset.MinValue).Samples, Is.Zero);
                Assert.That(cache.Window("b", DateTimeOffset.MinValue).Samples, Is.EqualTo(1));
            });
        }

        void WithSteadyLatency_WhenRecentReadingsAreLow_ShouldGiveTheMedianOfRecentReadingsOnly()
        {
            var settings = Substitute.For<ISettingsService>();
            settings.GetInteger(ChargeSettings.CephSampleHours).Returns(168);
            settings.GetInteger(ChargeSettings.CephSampleMinutes).Returns(10);
            var cache = new CephLatencyCache(settings);
            cache.Record("a", _Now.AddMinutes(-45), [new CephOsdDto { Name = "osd.0", CommitLatencyMs = 400 }]);
            cache.Record("a", _Now.AddMinutes(-20), [new CephOsdDto { Name = "osd.0", CommitLatencyMs = 20 }]);
            cache.Record("a", _Now.AddMinutes(-10), [new CephOsdDto { Name = "osd.0", ApplyLatencyMs = 30, CommitLatencyMs = 25 }]);
            var overview = new CephOverviewDto
            {
                Datacenter = new DatacenterRef("a", "Labo", default),
                Hosts = [new CephOsdHostDto { Name = "pve1", Osds = [new CephOsdDto { Name = "osd.0", CommitLatencyMs = 58 }, new CephOsdDto { Name = "osd.9" }] }]
            };
            var osds = cache.WithSteadyLatency(overview, _Now).Hosts[0].Osds;
            Assert.Multiple(() =>
            {
                Assert.That(osds[0].SteadyLatencyMs, Is.EqualTo(30), "median of 20, 30 and 58; the reading 45 min ago is out of the 3 intervals");
                Assert.That(osds[0].CommitLatencyMs, Is.EqualTo(58), "the reading itself is kept");
                Assert.That(osds[1].SteadyLatencyMs, Is.Null);
            });
        }

        void Window_WhenRecorded_ShouldIgnoreSamplesBeforeSince()
        {
            var settings = Substitute.For<ISettingsService>();
            settings.GetInteger(ChargeSettings.CephSampleHours).Returns(168);
            var cache = new CephLatencyCache(settings);
            cache.Record("a", _Now.AddHours(-30), [new CephOsdDto { Name = "osd.0", CommitLatencyMs = 90 }]);
            cache.Record("a", _Now.AddHours(-1), [new CephOsdDto { Name = "osd.0", CommitLatencyMs = 5 }]);

            var window = cache.Window("a", _Now.AddHours(-24));

            Assert.That((window.Samples, window.Osds["osd.0"].CommitP95), Is.EqualTo((1, (double?)5)));
        }

        void Limits_WhenCommitP95AboveTwentyMs_ShouldGiveCephLineWithSampleRange()
        {
            var ceph = new LoadCephDto
            {
                Installed = true, ReadAt = _Now, LatencyFrom = _Now.AddHours(-20), LatencySamples = 50,
                Osds = [new LoadCephOsdDto { Name = "osd.3", Host = "pve1", CommitLatencyMs = 4, CommitP95Ms = 35 }, new LoadCephOsdDto { Name = "osd.4", Host = "pve2", CommitP95Ms = 8 }]
            };

            var limit = LoadLimitRules.Limits([], [], null, _T, new LoadTraceDto(), ceph).Single();

            Assert.That((limit.Kind, limit.Measure, limit.Concerned, limit.Trace.From), Is.EqualTo((LoadLimitKind.Ceph, 35d, new[] { "osd.3" }, (DateTimeOffset?)_Now.AddHours(-20))));
        }

        void Build_WhenCardGivesNoPeak_ShouldUseInstantaneousValueAndSayIt()
        {
            var specs = new Dictionary<string, NodeHardwareSpecs?> { ["a"] = new() { Power = new NodePowerSpecs { CurrentWatts = 300, CapacityWatts = 500 } }, ["b"] = null };

            var power = LoadPowerRules.Build(["a", "b"], specs, _Now)!;

            var node = power.Nodes.Single();
            Assert.That((node.Node, node.PeakWatts, node.AverageWatts, node.Instantaneous, node.ProjectedPeakWatts), Is.EqualTo(("a", 300d, (double?)null, true, (double?)null)));
            Assert.That(node.Trace.Sources, Is.EqualTo(new[] { LoadSource.Redfish }));
            Assert.That(node.Trace.From, Is.EqualTo(node.Trace.To));
        }

        // --- Ceph ---
        void Stats_WhenSeveralSamples_ShouldGiveP95PerOsdAndSampleCount()
        {
            var samples = Enumerable.Range(1, 20).Select(i => (_Now.AddMinutes(i), "osd.1", (double?)i, (double?)i * 2)).ToList();

            var window = CephLatencyCache.Stats(samples);

            Assert.That(window.Samples, Is.EqualTo(20));
            Assert.That(window.Osds["osd.1"].CommitP95, Is.EqualTo(19));
            Assert.That(window.Osds["osd.1"].ApplyP95, Is.EqualTo(38));
        }

        void Limits_WhenPeakAboveEightyFivePercentOfCapacity_ShouldGivePurchaseLineAndRedLight()
        {
            var facts = new[] { new LoadNodeFacts("a", null, null, null, null, null, null, 90, new LoadTraceDto()) };

            var limit = LoadLimitRules.Limits(facts, [], null, _T, new LoadTraceDto()).Single();
            var health = LoadLimitRules.Health(facts, null, new Dictionary<string, NodeHardwareSpecs?>(), _T).Single();

            Assert.That((limit.Kind, limit.When, limit.Measure, limit.Threshold), Is.EqualTo((LoadLimitKind.Power, LoadWhen.Purchase, 90d, 85d)));
            Assert.That(health.Power, Is.EqualTo(LoadLight.Bad));
        }

        // --- Alimentation ---
        void Power_WhenCardGivesMetricsAndSupplies_ShouldKeepCapacityAveragePeak()
        {
            var power = RedfishInventory.Power(Parse("""
                { "PowerControl": [ { "PowerConsumedWatts": 310, "PowerMetrics": { "IntervalInMin": 60, "AverageConsumedWatts": 285, "MaxConsumedWatts": 395 } } ],
                  "PowerSupplies": [ { "PowerCapacityWatts": 800 }, { "PowerCapacityWatts": 800 } ] }
                """));

            Assert.That((power!.CurrentWatts, power.AverageWatts, power.PeakWatts, power.CapacityWatts, power.IntervalMinutes), Is.EqualTo((310d, 285d, 395d, 800d, 60)));
        }

        async Task SampleAsync_WhenSampling_ShouldAskForALiveReadNotTheKeptView()
        {
            var (sampler, _, ceph) = Sampler("b");
            ceph.GetOverviewAsync("b", true, Arg.Any<CancellationToken>()).Returns(Overview("b"));

            await sampler.SampleAsync(CancellationToken.None);

            await ceph.Received(1).GetOverviewAsync("b", true, Arg.Any<CancellationToken>());
            await ceph.DidNotReceive().GetOverviewAsync("b", false, Arg.Any<CancellationToken>());
        }

        void Build_WhenCardGivesWindow_ShouldTraceTheWindow()
        {
            var specs = new Dictionary<string, NodeHardwareSpecs?> { ["a"] = new() { Power = new NodePowerSpecs { PeakWatts = 400, AverageWatts = 300, IntervalMinutes = 60 } } };

            var node = LoadPowerRules.Build(["a"], specs, _Now)!.Nodes.Single();

            Assert.That((node.Instantaneous, node.Trace.From), Is.EqualTo((false, (DateTimeOffset?)_Now.AddMinutes(-60))));
        }

        void Health_WhenRamP95Rises_ShouldTurnRedHalfwayBetweenThresholdAndFull(double ramP95, LoadLight expected)
        {
            var facts = new[] { new LoadNodeFacts("a", null, null, null, ramP95, null, null) };

            var health = LoadLimitRules.Health(facts, null, new Dictionary<string, NodeHardwareSpecs?>(), _T).Single();

            Assert.That(health.Ram, Is.EqualTo(expected));
        }

        void Limits_WhenOnlyInstantaneousLatency_ShouldKeepItWithSingleInstantTrace()
        {
            var ceph = new LoadCephDto { Installed = true, ReadAt = _Now, Osds = [new LoadCephOsdDto { Name = "osd.3", Host = "pve1", CommitLatencyMs = 40 }] };

            var limit = LoadLimitRules.Limits([], [], null, _T, new LoadTraceDto(), ceph).Single();

            Assert.That((limit.Measure, limit.Trace.From, limit.Trace.To), Is.EqualTo((40d, (DateTimeOffset?)_Now, (DateTimeOffset?)_Now)));
        }

        void Limits_WhenNodePsiP95AboveTen_ShouldGiveContentionLine()
        {
            var limit = LoadLimitRules.Limits([new LoadNodeFacts("a", null, 14, null, null, null, null)], [], null, _T, new LoadTraceDto()).Single();

            Assert.That((limit.Kind, limit.Measure, limit.Threshold), Is.EqualTo((LoadLimitKind.Contention, 14d, 10d)));
        }

        void Power_WhenTwoRedundantSupplies_ShouldTakeSmallest() =>
            Assert.That(RedfishInventory.Power(Parse("""{ "PowerControl": [ { "PowerConsumedWatts": 200 } ], "PowerSupplies": [ { "PowerCapacityWatts": 1100 }, { "PowerCapacityWatts": 800 } ] }"""))!.CapacityWatts, Is.EqualTo(800));

        void Power_WhenNoSupplyCapacity_ShouldFallBackOnPowerControlCapacity() =>
            Assert.That(RedfishInventory.Power(Parse("""{ "PowerControl": [ { "PowerConsumedWatts": 200, "PowerCapacityWatts": 500 } ], "PowerSupplies": [ {} ] }"""))!.CapacityWatts, Is.EqualTo(500));

        void Build_WhenNoPsiField_ShouldBeNull() =>
            Assert.That(LoadContentionRules.Build([new PeakNode("a", [Row(1, ("cpu", 0.2))])], [new PeakGuest(1, "x", "a", 1, 1, [Row(1, ("cpu", 0.2))], "running")], _T, new LoadTraceDto()), Is.Null);

        void Power_WhenNothingReadable_ShouldBeNull() => Assert.That(RedfishInventory.Power(Parse("""{ "PowerControl": [], "PowerSupplies": [] }""")), Is.Null);
    }

    private static (CephLatencySampler Sampler, CephLatencyCache Cache, ICephService Ceph) Sampler(params string[] datacenterIds)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(ChargeSettings.CephSampleHours).Returns(168);
        var cache = new CephLatencyCache(settings);
        var repository = Substitute.For<IDatacenterRepository>();
        repository.GetAllAsync(Arg.Any<CancellationToken>()).Returns(datacenterIds.Select(id => new DatacenterRecord
        {
            Id = id, Name = id, ApiUrl = "https://" + id + ":8006", TokenId = "t@pve!x", TokenSecret = "S"
        }).ToList());
        var ceph = Substitute.For<ICephService>();
        return (new CephLatencySampler(repository, ceph, cache, settings, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<CephLatencySampler>.Instance), cache, ceph);
    }

    private static CephOverviewDto Overview(string id) => new()
    {
        Datacenter = new DatacenterRef(id, id, DatacenterProtection.Test), Installed = true,
        Hosts = [new CephOsdHostDto { Name = "pve1", Osds = [new CephOsdDto { Name = "osd.0", CommitLatencyMs = 7 }] }]
    };
}
