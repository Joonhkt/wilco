using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     HealthService without database or Proxmox: isolation of blocks and checks (an unexpected exception gives "check
///     not possible"), read without a call, rerun of a single block, reporting of new critical items.
/// </summary>
[TestFixture]
public sealed class HealthServiceTests
{
    private static readonly AppUser _User = new("user:amartin", "amartin@example.com", [], null, null);

    private IDatacenterRepository _Datacenters = null!;
    private IPbsServerRepository _PbsServers = null!;
    private IInventoryService _Inventory = null!;
    private IToolsService _Tools = null!;
    private INodeTuningService _Tuning = null!;
    private ISettingsService _Settings = null!;
    private IHealthRunRepository _Runs = null!;
    private IHealthDecisionRepository _Decisions = null!;
    private IAuditService _Audit = null!;
    private IHubNotifier _Hub = null!;
    private INotificationService _Notifications = null!;
    private ManualTimeProvider _Time = null!;
    private UsagePeakCache _Peaks = null!;
    private readonly Dictionary<string, string> _Overrides = new(StringComparer.Ordinal);

    [SetUp]
    public void SetUp()
    {
        _Datacenters = Substitute.For<IDatacenterRepository>();
        _PbsServers = Substitute.For<IPbsServerRepository>();
        _PbsServers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);
        _Inventory = Substitute.For<IInventoryService>();
        _Tools = Substitute.For<IToolsService>();
        // Without a maintenance SSH key: the "CPU governor" check reads nothing and reports nothing.
        _Tuning = Substitute.For<INodeTuningService>();
        _Tuning.GovernorDeviationsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<IReadOnlyList<NodeSummary>>(), Arg.Any<CancellationToken>())
            .Returns(((IReadOnlyList<GovernorDeviation>)[], (IReadOnlyList<LocalText>)[]));
        _Runs = Substitute.For<IHealthRunRepository>();
        _Runs.LoadLatestAsync(Arg.Any<CancellationToken>()).Returns([]);
        _Decisions = Substitute.For<IHealthDecisionRepository>();
        _Decisions.GetOpenAsync(Arg.Any<CancellationToken>()).Returns([]);
        _Audit = Substitute.For<IAuditService>();
        _Hub = Substitute.For<IHubNotifier>();
        _Notifications = Substitute.For<INotificationService>();
        _Time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 3, 14, 20, 0, TimeSpan.Zero));
        _Overrides.Clear();
        _Settings = CatalogSettings.With(_Overrides);
        _Peaks = new UsagePeakCache(_Settings, _Time);
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            TearDown,
            ("GetLastAsync_WhenANodeLossIsNotAbsorbedAndReadInEnglish_ShouldWriteItsDetailInEnglish", GetLastAsync_WhenANodeLossIsNotAbsorbedAndReadInEnglish_ShouldWriteItsDetailInEnglish),
            ("IgnoreAsync_WhenTheSameAlertIsIgnoredTwiceAtOnce_ShouldRecordOneDecisionAndRefuseTheOther", IgnoreAsync_WhenTheSameAlertIsIgnoredTwiceAtOnce_ShouldRecordOneDecisionAndRefuseTheOther),
            ("RefreshAsync_WhenNodesComeWithoutStats_ShouldSayWhyAndHowToFixItInsteadOfANodeLossVerdict", RefreshAsync_WhenNodesComeWithoutStats_ShouldSayWhyAndHowToFixItInsteadOfANodeLossVerdict),
            ("RefreshAsync_WhenAPbsStorageWritesToADeclaredPbs_ShouldLeaveItsFillToThePbs", RefreshAsync_WhenAPbsStorageWritesToADeclaredPbs_ShouldLeaveItsFillToThePbs),
            ("GetLastAsync_ShouldNotCallProxmoxAndRefreshOfOneBlockShouldKeepTheOthers", GetLastAsync_ShouldNotCallProxmoxAndRefreshOfOneBlockShouldKeepTheOthers),
            ("RefreshAsync_WhenANodePeakedAboveTheThresholdDuringThePeriod_ShouldReportNodeMeasurePeakAndTime", RefreshAsync_WhenANodePeakedAboveTheThresholdDuringThePeriod_ShouldReportNodeMeasurePeakAndTime),
            ("InitializeAsync_ShouldRestoreTheLastResultFromTheDatabase", InitializeAsync_ShouldRestoreTheLastResultFromTheDatabase),
            ("RefreshAsync_WhenADatacenterThrowsUnexpectedly_ShouldMarkItImpossibleAndCheckTheOthers", RefreshAsync_WhenADatacenterThrowsUnexpectedly_ShouldMarkItImpossibleAndCheckTheOthers),
            ("RefreshAsync_WhenPublicUrlIsEmptyAndASystemIsSet_ShouldWarnOnceAndSayHowToSetIt", RefreshAsync_WhenPublicUrlIsEmptyAndASystemIsSet_ShouldWarnOnceAndSayHowToSetIt),
            ("RefreshAsync_WhenAProxyApiIsOpenAndPublicUrlIsEmpty_ShouldGiveBothPointsOnceWithTheFirstBlock", RefreshAsync_WhenAProxyApiIsOpenAndPublicUrlIsEmpty_ShouldGiveBothPointsOnceWithTheFirstBlock),
            ("RefreshAsync_WhenANodeIsOfflineOrLoaded_ShouldLeadToTheNodePageAndKeepItsInventoryAsSecondaryLink", RefreshAsync_WhenANodeIsOfflineOrLoaded_ShouldLeadToTheNodePageAndKeepItsInventoryAsSecondaryLink),
            ("RefreshAsync_WhenThePbsGcFails_ShouldRaiseOnePointNotASecondOneForItsGcJob", RefreshAsync_WhenThePbsGcFails_ShouldRaiseOnePointNotASecondOneForItsGcJob),
            ("RunAutomaticAsync_WhenTheNewCriticalPointIsIgnored_ShouldNotNotify", RunAutomaticAsync_WhenTheNewCriticalPointIsIgnored_ShouldNotNotify),
            ("RefreshAsync_WhenOneCheckThrows_ShouldRunTheFollowingChecks", RefreshAsync_WhenOneCheckThrows_ShouldRunTheFollowingChecks),
            ("RunAutomaticAsync_WhenTheDatacenterBecomesUnreachable_ShouldShowOneCriticalAndKeepTheLastPointsMarkedStale", RunAutomaticAsync_WhenTheDatacenterBecomesUnreachable_ShouldShowOneCriticalAndKeepTheLastPointsMarkedStale),
            ("RefreshAsync_ShouldGiveEachAlertAStableKeyIndependentOfItsFigures", RefreshAsync_ShouldGiveEachAlertAStableKeyIndependentOfItsFigures),
            ("RunAutomaticAsync_WhenANewCriticalPointAppears_ShouldNotifyOnceWhenTheSettingIsOn", RunAutomaticAsync_WhenANewCriticalPointAppears_ShouldNotifyOnceWhenTheSettingIsOn),
            ("IgnoreAsync_ShouldRecordTheSeverityAndItemsOfTheMomentAndAudit", IgnoreAsync_ShouldRecordTheSeverityAndItemsOfTheMomentAndAudit),
            ("UnexplainedLocks_WhenATaskStillRunsOnTheVm_ShouldOnlyKeepTheOtherLocks", () => { UnexplainedLocks_WhenATaskStillRunsOnTheVm_ShouldOnlyKeepTheOtherLocks(); return Task.CompletedTask; }),
            ("GetLastAsync_WhenReadInEnglish_ShouldKeepTheIgnoredAlertOutOfTheCounts", GetLastAsync_WhenReadInEnglish_ShouldKeepTheIgnoredAlertOutOfTheCounts),
            ("GetLastAsync_WhenTheIgnoredAlertWorsens_ShouldEndTheDecisionOnceAndAuditWhy", GetLastAsync_WhenTheIgnoredAlertWorsens_ShouldEndTheDecisionOnceAndAuditWhy),
            ("RunAutomaticAsync_WhenTheSettingIsOff_ShouldNotNotify", RunAutomaticAsync_WhenTheSettingIsOff_ShouldNotNotify),
            ("RefreshAsync_WhenAnAlertIsIgnored_ShouldLeaveItOutOfTheHistoryCounts", RefreshAsync_WhenAnAlertIsIgnored_ShouldLeaveItOutOfTheHistoryCounts),
            ("GetLastAsync_WhenAnAlertIsIgnored_ShouldTakeItOutOfTheCountsAndListItApart", GetLastAsync_WhenAnAlertIsIgnored_ShouldTakeItOutOfTheCountsAndListItApart),
            ("GetLastAsync_WhenTheDurationIsOver_ShouldEndTheDecisionAtItsDueDateAndAudit", GetLastAsync_WhenTheDurationIsOver_ShouldEndTheDecisionAtItsDueDateAndAudit),
            ("RefreshAsync_WhenTargetIsUnknown_ShouldAnswerNotFound", RefreshAsync_WhenTargetIsUnknown_ShouldAnswerNotFound),
            ("RefreshAsync_WhenNodePeaksAreDisabled_ShouldNeitherReportNorSkip", RefreshAsync_WhenNodePeaksAreDisabled_ShouldNeitherReportNorSkip),
            ("UnexplainedLocks_WhenABackupJobOfSeveralVmsRunsOnTheNode_ShouldNotReportItsBackupLocks", () => { UnexplainedLocks_WhenABackupJobOfSeveralVmsRunsOnTheNode_ShouldNotReportItsBackupLocks(); return Task.CompletedTask; }),
            ("RefreshAsync_WhenPeakHistoriesAreNotReadYet_ShouldSaySoInsteadOfReportingNothing", RefreshAsync_WhenPeakHistoriesAreNotReadYet_ShouldSaySoInsteadOfReportingNothing),
            ("UnexplainedLocks_WhenTheVmIsHibernated_ShouldNotReportItsSuspendedLock", () => { UnexplainedLocks_WhenTheVmIsHibernated_ShouldNotReportItsSuspendedLock(); return Task.CompletedTask; }),
            ("IgnoreAsync_WhenScopeIsEverywhereWithoutBeingAdmin_ShouldRefuse", IgnoreAsync_WhenScopeIsEverywhereWithoutBeingAdmin_ShouldRefuse),
            ("UnexplainedLocks_WhenTheOriginalOfARelocationIsKept_ShouldNotReportItsMigrateLock", () => { UnexplainedLocks_WhenTheOriginalOfARelocationIsKept_ShouldNotReportItsMigrateLock(); return Task.CompletedTask; }));

        async Task GetLastAsync_WhenANodeLossIsNotAbsorbedAndReadInEnglish_ShouldWriteItsDetailInEnglish()
        {
            var dc = TestData.Datacenter("dc-a");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
            _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(dc, reachable: true,
            [
                new NodeSummary { DatacenterId = dc.Id, DatacenterName = dc.Name, Name = "pve2", Status = "online", MemUsed = 40, MemTotal = 100, CpuUsage = 0.1 },
                new NodeSummary { DatacenterId = dc.Id, DatacenterName = dc.Name, Name = "pve3", Status = "online", MemUsed = 40, MemTotal = 100, CpuUsage = 0.1 }
            ]));
            // Capacity report computed in French (its ready-made sentences): Health must rewrite them in each language.
            _Tools.CapacityAsync("dc-a", Arg.Any<CancellationToken>()).Returns(new CapacityReportDto
            {
                Datacenter = dc.ToRef(), ReservePercent = 20, Basis = CapacityBasis.Used,
                Nodes =
                [
                    new NodeCapacityDto
                    {
                        Node = "pve2", Online = true, MemTotal = 100, MemUsed = 40, RamFits = false, RamFitsUsed = false, RamFitsConfigured = false,
                        LossUsedMem = 10L << 30, LossToAbsorb = 12L << 30, Receivers = [new CapacityReceiverDto("pve3", 1L << 30)],
                        Placements = [new CapacityPlacementDto { VmId = 100, Name = "vm100", Mem = 10L << 30 }], LossSummary = "pve2 : 10 Go utilisés par ses VM"
                    }
                ]
            });
            _Service = Service();
            await _Service.RefreshAsync(_User, null, CancellationToken.None);

            HealthReportDto report;
            using (new LanguageScope(Languages.English))
                report = await _Service.GetLastAsync(_User, CancellationToken.None);

            var loss = report.Findings.Single(f => f.Check == HealthCheckIds.CapacityNodeLoss);
            Assert.Multiple(() =>
            {
                Assert.That(loss.Detail, Does.Contain("used by its VMs").And.Not.Contain("utilisés"), "détail du N+1 dans la langue de qui lit");
                Assert.That(loss.Items.Single().Note, Does.Contain("used by its VMs"));
            });
        }

        async Task IgnoreAsync_WhenTheSameAlertIsIgnoredTwiceAtOnce_ShouldRecordOneDecisionAndRefuseTheOther()
        {
            await IgnoredRamAsync(null);
            var stored = new List<HealthDecisionDto>();
            _Decisions.GetOpenAsync(Arg.Any<CancellationToken>()).Returns(_ => { lock (stored) return stored.ToList(); });
            _Decisions.AddAsync(Arg.Any<HealthDecisionDto>(), Arg.Any<CancellationToken>()).Returns(async c =>
            {
                await Task.Delay(100);
                lock (stored)
                {
                    var decision = c.Arg<HealthDecisionDto>() with { Id = stored.Count + 1 };
                    stored.Add(decision);
                    return decision;
                }
            });
            var request = new HealthIgnoreRequest { Key = "dc-a/node-ram/pve2", Reason = HealthIgnoreReason.Planned, Days = 7 };

            async Task<int?> IgnoreAsync()
            {
                try
                {
                    await _Service!.IgnoreAsync(_User, request, false, CancellationToken.None);
                    return null;
                }
                catch (Exceptions.ApiException ex)
                {
                    return ex.StatusCode;
                }
            }

            var results = await Task.WhenAll(Task.Run(IgnoreAsync), Task.Run(IgnoreAsync));

            Assert.Multiple(() =>
            {
                Assert.That(stored, Has.Count.EqualTo(1), "double clic ou deux onglets : une seule décision");
                Assert.That(results, Is.EquivalentTo(new int?[] { null, 409 }));
            });
        }

        async Task RefreshAsync_WhenNodesComeWithoutStats_ShouldSayWhyAndHowToFixItInsteadOfANodeLossVerdict()
        {
            // An ACL left on /nodes deprives the token of Sys.Audit on the nodes, which come back without CPU or RAM.
            var dc = TestData.Datacenter("metz");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
            _Inventory.GetOverviewAsync("metz", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(dc, reachable: true,
            [
                new NodeSummary { DatacenterId = dc.Id, DatacenterName = dc.Name, Name = "metzh9", Status = "online", StatsUnavailable = true },
                new NodeSummary { DatacenterId = dc.Id, DatacenterName = dc.Name, Name = "metzh8", Status = "online", StatsUnavailable = true }
            ]));
            _Tools.CapacityAsync("metz", Arg.Any<CancellationToken>()).Returns(new CapacityReportDto
            {
                Datacenter = dc.ToRef(), ReservePercent = 10, Basis = CapacityBasis.Used,
                Nodes = [new NodeCapacityDto { Node = "metzh8", Online = true, RamFits = false, LossSummary = "metzh8 : … → non absorbé" }]
            });

            var report = await Service().RefreshAsync(_User, null, CancellationToken.None);

            var stats = report.Findings.Single(f => f.Title.StartsWith("Statistiques des nœuds illisibles", StringComparison.Ordinal));
            Assert.Multiple(() =>
            {
                Assert.That(stats.Severity, Is.EqualTo(HealthSeverity.Warning));
                Assert.That(stats.Category, Is.EqualTo("Nœud"));
                Assert.That(stats.Title, Is.EqualTo("Statistiques des nœuds illisibles (2 sur 2 en ligne)"));
                Assert.That(stats.Items.Select(i => i.Label), Is.EqualTo(new[] { "metzh8", "metzh9" }));
                Assert.That(stats.Items[0].Link, Is.EqualTo("/datacenters/metz/nodes/metzh8"));
                Assert.That(stats.Link, Is.EqualTo("/infrastructure?tab=token&pve=manager%40pve%21test"), "mène au guide des jetons d'API");
                Assert.That(stats.Detail, Does.Contain("pveum user token permissions manager@pve test --path /nodes/metzh8"));
                Assert.That(report.Findings.Where(f => f.Category == "Capacité"), Is.Empty, "pas de verdict N+1 sur une RAM inconnue");
                Assert.That(report.Findings.Count(f => f.Category == "Nœud"), Is.EqualTo(1), "ni « RAM à 0 % » ni autre point par nœud");
            });
        }

        async Task RefreshAsync_WhenAPbsStorageWritesToADeclaredPbs_ShouldLeaveItsFillToThePbs()
        {
            var dc = TestData.Datacenter("dc-a");
            var pbs = TestData.Datacenter("pbs-1") with { Kind = EndpointKind.Pbs, ApiUrl = "https://10.0.0.50:8007" };
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
            _PbsServers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([pbs]);
            StorageSummary Full(string storage, string type, bool shared) => new()
            {
                DatacenterId = dc.Id, Storage = storage, Node = "pve2", Type = type, Shared = shared, Active = true, Used = 95, Total = 100
            };
            _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(dc, reachable: true,
                [new NodeSummary { DatacenterId = dc.Id, DatacenterName = dc.Name, Name = "pve2", Status = "online", MemUsed = 40, MemTotal = 100, CpuUsage = 0.1, CpuCores = 8 }])
                with { Storages = [Full("pbs-main", "pbs", true), Full("pbs-other", "pbs", true), Full("local-zfs", "zfspool", false)] });
            var writers = Substitute.For<IPbsWriterService>();
            writers.GetWritersAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new PbsWriterSet(
            [
                new PbsWriterSource(new PbsWriterDto { DatacenterId = dc.Id, DatacenterName = dc.Name, Storage = "pbs-main", Datastore = "backups", Server = "10.0.0.50" },
                    8007, null),
                new PbsWriterSource(new PbsWriterDto { DatacenterId = dc.Id, DatacenterName = dc.Name, Storage = "pbs-other", Datastore = "backups", Server = "10.9.9.9" },
                    8007, null)
            ], []));

            var report = await Service(writers).RefreshAsync(_User, null, CancellationToken.None);

            var full = report.Findings.Where(f => f.Check == HealthCheckIds.StorageFull).Select(f => f.Subject).ToList();
            Assert.Multiple(() =>
            {
                Assert.That(full, Does.Not.Contain("pbs-main"), "son PBS déclaré porte le point");
                Assert.That(full, Does.Contain("pbs-other"), "PBS non déclaré : le stockage garde son point");
                Assert.That(full, Does.Contain("pve2/local-zfs"));
            });
        }

        async Task GetLastAsync_ShouldNotCallProxmoxAndRefreshOfOneBlockShouldKeepTheOthers()
        {
            var a = TestData.Datacenter("dc-a");
            var b = TestData.Datacenter("dc-b");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([a, b]);
            _Inventory.GetOverviewAsync(Arg.Any<string>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>())
                .Returns(c => Overview(c.Arg<string>() == "dc-a" ? a : b, reachable: false));
            var service = Service();
            var full = await service.RefreshAsync(_User, null, CancellationToken.None);
            _Inventory.ClearReceivedCalls();

            _Time.Advance(TimeSpan.FromMinutes(5));
            var read = await service.GetLastAsync(_User, CancellationToken.None);
            await _Inventory.DidNotReceiveWithAnyArgs().GetOverviewAsync(default!, default!, default);

            _Time.Advance(TimeSpan.FromMinutes(5));
            var one = await service.RefreshAsync(_User, "dc-b", CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(read.Sections.Select(s => s.FinishedAt), Is.EqualTo(full.Sections.Select(s => s.FinishedAt)), "lecture : rien de recalculé");
                Assert.That(one.Sections.Single(s => s.Id == "dc-a").FinishedAt, Is.EqualTo(full.Sections.Single(s => s.Id == "dc-a").FinishedAt));
                Assert.That(one.Sections.Single(s => s.Id == "dc-b").FinishedAt, Is.EqualTo(full.Sections.Single(s => s.Id == "dc-b").FinishedAt.AddMinutes(10)));
                Assert.That(one.Status.LastFull!.StartedAt, Is.EqualTo(full.Status.LastFull!.StartedAt), "un seul bloc ne décale pas l'échéance");
                Assert.That(one.Status.NextRunAt, Is.EqualTo(full.Status.LastFull.StartedAt.AddHours(24)));
            });
            await _Inventory.Received(1).GetOverviewAsync("dc-b", Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
            await _Inventory.DidNotReceive().GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        }

        async Task RefreshAsync_WhenANodePeakedAboveTheThresholdDuringThePeriod_ShouldReportNodeMeasurePeakAndTime()
        {
            var dc = TestData.Datacenter("dc-a");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
            _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(dc, reachable: true,
                [new NodeSummary { DatacenterId = dc.Id, DatacenterName = dc.Name, Name = "pve2", Status = "online", MemUsed = 40, MemTotal = 100, CpuUsage = 0.1, CpuCores = 8 }]));
            var now = _Time.GetUtcNow();
            long At(int hoursAgo) => now.AddHours(-hoursAgo).ToUnixTimeSeconds();
            // CPU rose to 96% 5 h ago then came down again; RAM at 95% 30 h ago (outside the 24 h); system disk still at 50%.
            UsageSample[] cpu = [new(At(6), 2, 8), new(At(5), 7.68, 8), new(At(1), 0.8, 8)];
            UsageSample[] mem = [new(At(30), 95, 100), new(At(1), 40, 100)];
            UsageSample[] root = [new(At(1), 50, 100)];
            _Peaks.Set("dc-a", new DatacenterHistory(now, new Dictionary<string, NodeHistory> { ["pve2"] = new(cpu, mem, root) },
                new Dictionary<string, IReadOnlyList<UsageSample>>(), new Dictionary<int, GuestHistory>()));

            var report = await Service().RefreshAsync(_User, null, CancellationToken.None);

            var peak = report.Findings.Single(f => f.Check == HealthCheckIds.NodePeakCpu);
            Assert.Multiple(() =>
            {
                Assert.That(peak.Subject, Is.EqualTo("pve2"));
                Assert.That(peak.Severity, Is.EqualTo(HealthSeverity.Warning));
                Assert.That(peak.Title, Does.StartWith("pve2 : pic de CPU à 96 % le "));
                Assert.That(peak.Link, Is.EqualTo("/datacenters/dc-a/nodes/pve2"));
                Assert.That(report.Findings.Where(f => f.Check is HealthCheckIds.NodePeakRam or HealthCheckIds.NodePeakDisk), Is.Empty);
            });
        }

        async Task InitializeAsync_ShouldRestoreTheLastResultFromTheDatabase()
        {
            var dc = TestData.Datacenter("dc-a");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
            var started = new DateTimeOffset(2026, 10, 3, 2, 0, 0, TimeSpan.Zero);
            var section = new HealthSectionDto
            {
                Id = "dc-a", Name = dc.Name, StartedAt = started, FinishedAt = started.AddSeconds(42), Trigger = HealthTrigger.Scheduled,
                Findings = [new HealthFindingDto { Severity = HealthSeverity.Warning, Category = "Nœud", Title = "pve1 : RAM à 85,0 %" }]
            };
            _Runs.LoadLatestAsync(Arg.Any<CancellationToken>()).Returns([
                (new HealthRunDto { Id = 7, StartedAt = started, FinishedAt = started.AddSeconds(42), Trigger = HealthTrigger.Scheduled, Total = 1 },
                    (IReadOnlyList<HealthSectionDto>)[section])
            ]);

            var report = await Service().GetLastAsync(_User, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(report.Findings.Single().Title, Is.EqualTo("pve1 : RAM à 85,0 %"));
                Assert.That(report.CheckedAt, Is.EqualTo(started.AddSeconds(42)));
                Assert.That(report.Status.LastFull!.DurationSeconds, Is.EqualTo(42));
                Assert.That(report.Status.NextRunAt, Is.EqualTo(started.AddHours(24)));
                Assert.That(report.Status.Running, Is.False);
            });
            await _Inventory.DidNotReceiveWithAnyArgs().GetOverviewAsync(default!, default!, default);
        }

        async Task RefreshAsync_WhenADatacenterThrowsUnexpectedly_ShouldMarkItImpossibleAndCheckTheOthers()
        {
            var broken = TestData.Datacenter("dc-a");
            var down = TestData.Datacenter("dc-b");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([broken, down]);
            _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>())
                .Returns<DatacenterOverviewDto>(_ => throw new InvalidOperationException("réponse inattendue"));
            _Inventory.GetOverviewAsync("dc-b", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(down, reachable: false));

            var report = await Service().RefreshAsync(_User, null, CancellationToken.None);

            var a = report.Sections.Single(s => s.Id == "dc-a");
            var b = report.Sections.Single(s => s.Id == "dc-b");
            Assert.Multiple(() =>
            {
                Assert.That(a.Error, Is.EqualTo("réponse inattendue"));
                Assert.That(report.Skipped, Has.Some.EqualTo("Paris dc-a : vérification impossible : réponse inattendue"));
                Assert.That(b.Error, Is.Null);
                Assert.That(b.Findings.Single().Title, Does.StartWith("Paris dc-b injoignable depuis "), "l'autre datacenter est vérifié quand même");
                Assert.That(report.Status.LastFull!.Trigger, Is.EqualTo(HealthTrigger.Manual));
                Assert.That(report.Status.LastFull.RequestedBy, Is.EqualTo("amartin@example.com"));
                Assert.That(report.Status.LastFull.Errors, Is.EqualTo(1));
            });
        }

        async Task RefreshAsync_WhenPublicUrlIsEmptyAndASystemIsSet_ShouldWarnOnceAndSayHowToSetIt()
        {
            var dc = TestData.Datacenter("dc a");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
            _Inventory.GetOverviewAsync("dc a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(dc, reachable: true, []));
            var rules = DefaultRules();
            rules.ConfiguredAsync(Arg.Any<CancellationToken>()).Returns([IntegrationType.Teams]);

            var empty = PublicAddressFixture.FromEnvironment(null);
            var set = PublicAddressFixture.FromEnvironment("https://wilco.example");
            var warned = (await Service(rules: rules, options: empty).RefreshAsync(_User, null, CancellationToken.None)).Findings.Where(f => f.Check == "public-url-missing").ToList();
            var fine = (await Service(rules: rules, options: set).RefreshAsync(_User, null, CancellationToken.None)).Findings.Where(f => f.Check == "public-url-missing");

            Assert.Multiple(() =>
            {
                Assert.That(warned, Has.Count.EqualTo(1));
                Assert.That(warned[0].Severity, Is.EqualTo(HealthSeverity.Warning));
                Assert.That(warned[0].Detail, Does.Contain("Adresse de l'application"), "la fenêtre où la régler, plus le .env");
                Assert.That(warned[0].Link, Is.EqualTo(global::Entities.Services.PublicAddressRules.SettingsLink), "l'alerte porte le bouton qui la règle");
                Assert.That(fine, Is.Empty);
            });
        }

        async Task RefreshAsync_WhenAProxyApiIsOpenAndPublicUrlIsEmpty_ShouldGiveBothPointsOnceWithTheFirstBlock()
        {
            var first = TestData.Datacenter("dc a");
            var second = TestData.Datacenter("dc b");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([first, second]);
            _Inventory.GetOverviewAsync("dc a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(first, reachable: true, []));
            _Inventory.GetOverviewAsync("dc b", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(second, reachable: true, []));
            var rules = DefaultRules();
            rules.ConfiguredAsync(Arg.Any<CancellationToken>()).Returns([IntegrationType.Teams]);
            var proxies = Substitute.For<IReverseProxyService>();
            proxies.GetSystemReadingsAsync(Arg.Any<CancellationToken>()).Returns(
            [
                new ReverseProxyReadingDto { Proxy = new ReverseProxyDto { Id = "p1", Name = "traefik-prod", Address = "http://10.0.0.5:8080" }, ApiOpen = true },
                new ReverseProxyReadingDto { Proxy = new ReverseProxyDto { Id = "p2", Name = "traefik-ferme", Address = "http://10.0.0.6:8080" }, ApiOpen = false }
            ]);
            var empty = PublicAddressFixture.FromEnvironment(null);

            var report = await Service(rules: rules, options: empty, reverseProxies: proxies).RefreshAsync(_User, null, CancellationToken.None);

            var open = report.Findings.Where(f => f.Check == HealthCheckIds.ReverseProxyApiOpen).ToList();
            Assert.Multiple(() =>
            {
                Assert.That(open, Has.Count.EqualTo(1), "un point par proxy ouvert, pas par datacenter");
                Assert.That(open[0].Subject, Is.EqualTo("p1"));
                Assert.That(open[0].Title, Does.Contain("traefik-prod"));
                Assert.That(report.Findings.Count(f => f.Check == HealthCheckIds.PublicUrlMissing), Is.EqualTo(1), "l'adresse publique reste signalée à côté");
            });
        }

        async Task RefreshAsync_WhenANodeIsOfflineOrLoaded_ShouldLeadToTheNodePageAndKeepItsInventoryAsSecondaryLink()
        {
            var dc = TestData.Datacenter("dc a");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
            _Inventory.GetOverviewAsync("dc a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(dc, reachable: true,
            [
                new NodeSummary { DatacenterId = dc.Id, DatacenterName = dc.Name, Name = "pve 1", Status = "offline" },
                new NodeSummary { DatacenterId = dc.Id, DatacenterName = dc.Name, Name = "pve2", Status = "online", MemUsed = 90, MemTotal = 100, CpuUsage = 0.1 }
            ]));

            var report = await Service().RefreshAsync(_User, null, CancellationToken.None);

            var offline = report.Findings.Single(f => f.Category == "Nœud" && f.Severity == HealthSeverity.Critical);
            var ram = report.Findings.Single(f => f.Category == "Nœud" && f.Severity == HealthSeverity.Warning);
            Assert.Multiple(() =>
            {
                Assert.That(offline.Link, Is.EqualTo("/datacenters/dc%20a/nodes/pve%201"), "fiche du nœud, même hors ligne");
                Assert.That(offline.Items.Single().Link, Is.EqualTo("/inventory?dc=dc%20a&node=pve%201"));
                Assert.That(ram.Link, Is.EqualTo("/datacenters/dc%20a/nodes/pve2"));
                Assert.That(ram.Items.Single().Label, Is.EqualTo("VM de pve2"));
                Assert.That(ram.Items.Single().Link, Is.EqualTo("/inventory?dc=dc%20a&node=pve2"), "inventaire limité au nœud en lien secondaire");
                Assert.That(ram.InventoryLink, Is.Null, "« Sélectionner ces VM » reste réservé aux points qui citent des VM");
            });
        }

        async Task RefreshAsync_WhenThePbsGcFails_ShouldRaiseOnePointNotASecondOneForItsGcJob()
        {
            var server = TestData.Datacenter("pbs-1") with { Kind = EndpointKind.Pbs, Name = "PBS Paris" };
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);
            _PbsServers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([server]);
            var pbs = Substitute.For<IPbsService>();
            pbs.GetOverviewAsync("pbs-1", Arg.Any<AppUser>(), true, Arg.Any<CancellationToken>()).Returns(new PbsOverviewDto
            {
                Server = new DatacenterDto { Id = server.Id, Name = server.Name, ApiUrl = server.ApiUrl, TokenId = server.TokenId },
                Reachable = true,
                Datastores = [new PbsDatastoreDto { Name = "archive", Total = 100, Used = 10, LastGcStatus = "TASK ERROR: no space left on device" }],
                Jobs =
                [
                    new PbsJobDto { Id = "archive", Type = "gc", Store = "archive", LastRunState = "TASK ERROR: no space left on device" },
                    new PbsJobDto { Id = "v-archive", Type = "verify", Store = "archive", LastRunState = "TASK ERROR: verification failed" }
                ]
            });
            pbs.GetOwnerAlertsAsync(Arg.Any<IReadOnlyList<PbsOverviewDto>>(), Arg.Any<CancellationToken>()).Returns([]);

            var report = await Service(pbs: pbs).RefreshAsync(_User, null, CancellationToken.None);

            Assert.That(report.Findings.Select(f => f.Key), Is.EquivalentTo(new[] { "pbs-1/pbs-gc/archive", "pbs-1/pbs-job/verify/v-archive" }),
                "un GC en échec : un seul point (son job de GC n'en fait pas un second)");
        }

        async Task RunAutomaticAsync_WhenTheNewCriticalPointIsIgnored_ShouldNotNotify()
        {
            _Overrides[HealthSettings.NotifyNewCritical.Key] = "true";
            var dc = TestData.Datacenter("dc-a");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
            var reachable = true;
            _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(_ => Overview(dc, reachable));
            _Inventory.GetGuestsAsync(dc, Arg.Any<CancellationToken>()).Returns([]);
            _Decisions.GetOpenAsync(Arg.Any<CancellationToken>()).Returns([
                new HealthDecisionDto
                {
                    Id = 7, Scope = HealthIgnoreScope.Alert, Check = "dc-unreachable", Key = "dc-a/dc-unreachable", SectionId = "dc-a", Category = "Datacenter",
                    Title = "Paris dc-a injoignable", Severity = HealthSeverity.Critical, Reason = HealthIgnoreReason.Planned, CreatedBy = "amartin",
                    CreatedAt = _Time.GetUtcNow().AddDays(-1)
                }
            ]);
            var service = Service();

            await service.RunAutomaticAsync(HealthTrigger.Startup, CancellationToken.None);
            reachable = false;
            await service.RunAutomaticAsync(HealthTrigger.Scheduled, CancellationToken.None);

            await _Notifications.DidNotReceiveWithAnyArgs().NotifyItAsync(default(Func<NotificationText>)!, default, default, default, default!);
        }

        async Task RunAutomaticAsync_WhenTheDatacenterBecomesUnreachable_ShouldShowOneCriticalAndKeepTheLastPointsMarkedStale()
        {
            // Datacenter down: Health stayed at "0 critical", actions offered on old data.
            var dc = TestData.Datacenter("dc-a");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
            var reachable = true;
            _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(_ => reachable
                ? Overview(dc, true) with { Health = Overview(dc, true).Health with { Quorate = false } }
                : Overview(dc, false));
            _Inventory.GetGuestsAsync(dc, Arg.Any<CancellationToken>()).Returns([]);
            var service = Service();

            await service.RunAutomaticAsync(HealthTrigger.Startup, CancellationToken.None);
            reachable = false;
            await service.RunAutomaticAsync(HealthTrigger.Scheduled, CancellationToken.None);
            var section = (await service.GetLastAsync(_User, CancellationToken.None)).Sections.Single(s => s.Id == "dc-a");

            var down = section.Findings.Single(f => f.Check == HealthCheckIds.DatacenterUnreachable);
            var quorum = section.Findings.Single(f => f.Check == HealthCheckIds.QuorumLost);
            Assert.Multiple(() =>
            {
                Assert.That(down.Title, Does.Contain("injoignable depuis"));
                Assert.That(down.DataAt, Is.Null, "le critique injoignable garde ses gestes (Allumer)");
                Assert.That(quorum.DataAt, Is.Not.Null, "point d'avant marqué « données du »");
                Assert.That(section.Critical, Is.EqualTo(2), "injoignable compté avec les critiques d'avant");
            });
        }

        async Task RefreshAsync_WhenOneCheckThrows_ShouldRunTheFollowingChecks()
        {
            var dc = TestData.Datacenter("dc-a");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
            _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(dc, reachable: true));
            _Inventory.GetGuestsAsync(dc, Arg.Any<CancellationToken>()).Returns<IReadOnlyList<GuestSummary>>(_ => throw new InvalidOperationException("bogue"));
            _Tools.CapacityAsync("dc-a", Arg.Any<CancellationToken>()).Returns(new CapacityReportDto
            {
                Datacenter = dc.ToRef(), ReservePercent = 10, Basis = CapacityBasis.Used,
                Nodes = [new NodeCapacityDto { Node = "pve3", Online = true, RamFits = false, LossUsedMem = 332L << 30, LossSummary = "pve3 : 332 Go utilisés par ses VM ; … → non absorbé" }]
            });

            var report = await Service().RefreshAsync(_User, null, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(report.Skipped, Has.Some.EqualTo("Paris dc-a — verrous des VM : vérification impossible : bogue"));
                var capacity = report.Findings.Single(f => f.Category == "Capacité");
                Assert.That(capacity.Title, Is.EqualTo("Pas assez de place si un nœud tombait (RAM utilisée, réserve de 10 %)"), "la vérification suivante a tourné");
                Assert.That(capacity.Items.Single().Note, Does.StartWith("pve3 : 332 Go utilisés"));
                Assert.That(report.Sections.Single().Error, Is.Null, "le bloc reste vérifié, seule une vérification manque");
            });
        }

        async Task RefreshAsync_ShouldGiveEachAlertAStableKeyIndependentOfItsFigures()
        {
            var dc = TestData.Datacenter("dc-a");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
            var ram = 95L;
            _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(_ => Overview(dc, reachable: true,
                [new NodeSummary { DatacenterId = dc.Id, DatacenterName = dc.Name, Name = "pve2", Status = "online", MemUsed = ram, MemTotal = 100, CpuUsage = 0.1 }]));
            var service = Service();

            var first = (await service.RefreshAsync(_User, null, CancellationToken.None)).Findings.Single(f => f.Check == "node-ram");
            ram = 85;
            var second = (await service.RefreshAsync(_User, null, CancellationToken.None)).Findings.Single(f => f.Check == "node-ram");

            Assert.Multiple(() =>
            {
                Assert.That(first.Key, Is.EqualTo("dc-a/node-ram/pve2"));
                Assert.That(second.Title, Is.Not.EqualTo(first.Title), "le titre suit le chiffre");
                Assert.That(second.Key, Is.EqualTo(first.Key), "la clé, non");
            });
        }

        async Task RunAutomaticAsync_WhenANewCriticalPointAppears_ShouldNotifyOnceWhenTheSettingIsOn()
        {
            _Overrides[HealthSettings.NotifyNewCritical.Key] = "true";
            var dc = TestData.Datacenter("dc-a");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
            var reachable = true;
            _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(_ => Overview(dc, reachable));
            _Inventory.GetGuestsAsync(dc, Arg.Any<CancellationToken>()).Returns([]);
            var service = Service();

            await service.RunAutomaticAsync(HealthTrigger.Startup, CancellationToken.None);
            reachable = false;
            await service.RunAutomaticAsync(HealthTrigger.Scheduled, CancellationToken.None);
            await service.RunAutomaticAsync(HealthTrigger.Scheduled, CancellationToken.None);
            await service.RefreshAsync(_User, null, CancellationToken.None);

            await _Notifications.Received(1).NotifyItAsync(Arg.Is<Func<NotificationText>>(compose => compose().Subject == "Santé : nouveaux points critiques (1)" &&
                    compose().Body.Contains("Paris dc-a — Paris dc-a injoignable", StringComparison.Ordinal) && compose().Body.Contains("planifiée", StringComparison.Ordinal)),
                null, false, Arg.Any<NotificationLink>(), AppUser.System);
        }

        async Task IgnoreAsync_ShouldRecordTheSeverityAndItemsOfTheMomentAndAudit()
        {
            await IgnoredRamAsync(null);
            _Decisions.AddAsync(Arg.Any<HealthDecisionDto>(), Arg.Any<CancellationToken>()).Returns(c => c.Arg<HealthDecisionDto>() with { Id = 9 });
            var request = new HealthIgnoreRequest { Key = "dc-a/node-ram/pve2", Reason = HealthIgnoreReason.AcceptedRisk, Comment = "RAM de réserve", Days = 30 };

            var decision = await _Service!.IgnoreAsync(_User, request, false, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(decision.Severity, Is.EqualTo(HealthSeverity.Warning));
                Assert.That(decision.SectionId, Is.EqualTo("dc-a"));
                Assert.That(decision.Items, Is.EqualTo(new[] { "VM de pve2" }));
                Assert.That(decision.ExpiresAt, Is.EqualTo(_Time.GetUtcNow().AddDays(30)).Within(TimeSpan.FromSeconds(1)));
                Assert.That(decision.CreatedBy, Is.EqualTo(_User.Email));
            });
            await _Audit.Received(1).LogAsync(_User, AuditActions.HealthIgnore, AuditEntityTypes.HealthAlert, "dc-a/node-ram/pve2",
                Arg.Is<AuditContext>(c => c.CurrentDetail!.ToString().Contains("Risque accepté") && c.CurrentDetail.ToString().Contains("RAM de réserve")));
        }

        void UnexplainedLocks_WhenATaskStillRunsOnTheVm_ShouldOnlyKeepTheOtherLocks()
        {
            static GuestSummary Guest(int vmId, string? locked) => new() { DatacenterId = "dc-a", DatacenterName = "DC A", VmId = vmId, Name = $"vm{vmId}", Lock = locked };
            PveTaskListItem[] tasks =
            [
                new() { Type = "vzdump", Id = "100" },
                new() { Type = "qmclone", Id = "9000", EndTime = 1, Status = "OK" }
            ];
            GuestSummary[] guests = [Guest(100, "backup"), Guest(101, "clone"), Guest(102, null)];

            var locks = HealthService.UnexplainedLocks(guests, tasks);
            var cloning = HealthService.UnexplainedLocks(guests, [.. tasks, new() { Type = "qmclone", Id = "9000" }]);

            Assert.Multiple(() =>
            {
                Assert.That(locks.Select(g => g.VmId), Is.EqualTo(new[] { 101 }), "sauvegarde en cours : verrou normal ; clonage terminé : verrou resté");
                Assert.That(cloning, Is.Empty, "clonage en cours (numéro de la source) : verrou « clone » normal");
            });
        }

        async Task GetLastAsync_WhenReadInEnglish_ShouldKeepTheIgnoredAlertOutOfTheCounts()
        {
            // Badge "VM de pve2" written "VMs of pve2" in English: the decision (items in French) must not believe it has got worse.
            await IgnoredRamAsync(null);
            _Decisions.GetOpenAsync(Arg.Any<CancellationToken>()).Returns([Decision(HealthSeverity.Warning)]);

            HealthReportDto report;
            using (new LanguageScope(Languages.English))
                report = await _Service!.GetLastAsync(_User, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(report.Findings.Where(f => f.Check == "node-ram"), Is.Empty, "ignorée aussi pour qui lit en anglais");
                Assert.That(report.Sections.Single().Warnings, Is.Zero);
                Assert.That(report.Ignored.Single().Findings.Single().Items.Single().Label, Is.EqualTo("VMs of pve2"), "alerte ignorée dans la langue de qui lit");
            });
        }

        async Task GetLastAsync_WhenTheIgnoredAlertWorsens_ShouldEndTheDecisionOnceAndAuditWhy()
        {
            _Decisions.EndAsync(Arg.Any<long>(), Arg.Any<HealthDecisionEnd>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
                .Returns(true);

            var report = await IgnoredRamAsync(Decision(HealthSeverity.Info));

            Assert.Multiple(() =>
            {
                Assert.That(report.Findings.Where(f => f.Check == "node-ram").ToList(), Has.Count.EqualTo(1), "l'alerte compte de nouveau");
                Assert.That(report.Ignored, Is.Empty);
            });
            await _Decisions.Received(1).EndAsync(1, HealthDecisionEnd.Aggravated, "system", Arg.Is<string>(n => n.Contains("information → avertissement")),
                Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>());
            await _Audit.Received(1).LogAsync(AppUser.System, AuditActions.HealthReactivate, AuditEntityTypes.HealthAlert, "dc-a/node-ram/pve2",
                Arg.Is<AuditContext>(c => c.CurrentDetail!.ToString().Contains("s'aggrave")));
        }

        async Task RunAutomaticAsync_WhenTheSettingIsOff_ShouldNotNotify()
        {
            var dc = TestData.Datacenter("dc-a");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
            var reachable = true;
            _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(_ => Overview(dc, reachable));
            _Inventory.GetGuestsAsync(dc, Arg.Any<CancellationToken>()).Returns([]);
            var service = Service();

            await service.RunAutomaticAsync(HealthTrigger.Startup, CancellationToken.None);
            reachable = false;
            await service.RunAutomaticAsync(HealthTrigger.Scheduled, CancellationToken.None);

            await _Notifications.DidNotReceiveWithAnyArgs().NotifyItAsync(default(Func<NotificationText>)!, default, default, default, default!);
        }

        async Task RefreshAsync_WhenAnAlertIsIgnored_ShouldLeaveItOutOfTheHistoryCounts()
        {
            var dc = TestData.Datacenter("dc-a");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
            _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(dc, reachable: true,
                [new NodeSummary { DatacenterId = dc.Id, DatacenterName = dc.Name, Name = "pve2", Status = "online", MemUsed = 90, MemTotal = 100, CpuUsage = 0.1 }]));
            var service = Service();
            var counted = await service.RefreshAsync(_User, null, CancellationToken.None);
            _Decisions.GetOpenAsync(Arg.Any<CancellationToken>()).Returns([Decision(HealthSeverity.Warning)]);

            var ignored = await service.RefreshAsync(_User, null, CancellationToken.None);

            Assert.That(ignored.Status.LastFull!.Warnings, Is.EqualTo(counted.Status.LastFull!.Warnings - 1), "même compte que la page");
        }

        async Task GetLastAsync_WhenAnAlertIsIgnored_ShouldTakeItOutOfTheCountsAndListItApart()
        {
            var report = await IgnoredRamAsync(Decision(HealthSeverity.Warning));

            Assert.Multiple(() =>
            {
                Assert.That(report.Findings.Where(f => f.Check == "node-ram"), Is.Empty);
                Assert.That(report.Sections.Single().Warnings, Is.Zero, "compteurs du bloc (synthèse, widgets) sans l'alerte ignorée");
                Assert.That(report.Ignored.Single().Findings.Single().Key, Is.EqualTo("dc-a/node-ram/pve2"));
            });
            await _Decisions.DidNotReceiveWithAnyArgs().EndAsync(default, default, default!, default, default, default);
        }

        async Task GetLastAsync_WhenTheDurationIsOver_ShouldEndTheDecisionAtItsDueDateAndAudit()
        {
            _Decisions.EndAsync(Arg.Any<long>(), Arg.Any<HealthDecisionEnd>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
                .Returns(true);
            var due = _Time.GetUtcNow().AddMinutes(-1);

            var report = await IgnoredRamAsync(Decision(HealthSeverity.Warning) with { ExpiresAt = due });

            Assert.That(report.Findings.Where(f => f.Check == "node-ram").ToList(), Has.Count.EqualTo(1));
            await _Decisions.Received(1).EndAsync(1, HealthDecisionEnd.Expired, "system", Arg.Any<string?>(), due, Arg.Any<CancellationToken>());
            await _Audit.Received(1).LogAsync(AppUser.System, AuditActions.HealthReactivate, AuditEntityTypes.HealthAlert, "dc-a/node-ram/pve2",
                Arg.Any<AuditContext>());
        }

        async Task RefreshAsync_WhenTargetIsUnknown_ShouldAnswerNotFound()
        {
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([TestData.Datacenter("dc-a")]);

            var error = await Assert.ThrowsAsync<Exceptions.ApiException>(() => Service().RefreshAsync(_User, "inconnu", CancellationToken.None));

            Assert.Multiple(() =>
            {
                Assert.That(error!.StatusCode, Is.EqualTo(404));
                Assert.That(error.Message, Does.Contain("introuvable"));
            });
        }

        async Task RefreshAsync_WhenNodePeaksAreDisabled_ShouldNeitherReportNorSkip()
        {
            _Overrides[HealthSettings.NodePeakEnabled.Key] = "false";
            var dc = TestData.Datacenter("dc-a");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
            _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(dc, reachable: true,
                [new NodeSummary { DatacenterId = dc.Id, DatacenterName = dc.Name, Name = "pve2", Status = "online", MemUsed = 40, MemTotal = 100, CpuUsage = 0.1, CpuCores = 8 }]));

            var report = await Service().RefreshAsync(_User, null, CancellationToken.None);

            Assert.That(report.Skipped, Has.None.Contains("pics de la période"));
        }

        void UnexplainedLocks_WhenABackupJobOfSeveralVmsRunsOnTheNode_ShouldNotReportItsBackupLocks()
        {
            static GuestSummary Guest(int vmId, string node, string locked) =>
                new() { DatacenterId = "dc-a", DatacenterName = "DC A", VmId = vmId, Name = $"vm{vmId}", Node = node, Lock = locked };
            // Scheduled backup job: one vzdump per node, without a VM number in the UPID ("UPID:pve1:…:vzdump::root@pam: ").
            PveTaskListItem[] tasks = [new() { Type = "vzdump", Id = "", Node = "pve1" }];
            GuestSummary[] guests = [Guest(100, "pve1", "backup"), Guest(101, "pve2", "backup"), Guest(102, "pve1", "migrate")];

            var locks = HealthService.UnexplainedLocks(guests, tasks);

            Assert.That(locks.Select(g => g.VmId), Is.EqualTo(new[] { 101, 102 }), "job en cours sur pve1 : verrou « backup » normal ; ailleurs, ou autre verrou : signalé");
        }

        async Task RefreshAsync_WhenPeakHistoriesAreNotReadYet_ShouldSaySoInsteadOfReportingNothing()
        {
            var dc = TestData.Datacenter("dc-a");
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
            _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(dc, reachable: true,
                [new NodeSummary { DatacenterId = dc.Id, DatacenterName = dc.Name, Name = "pve2", Status = "online", MemUsed = 40, MemTotal = 100, CpuUsage = 0.1, CpuCores = 8 }]));

            var report = await Service().RefreshAsync(_User, null, CancellationToken.None);

            Assert.That(report.Skipped, Has.Some.StartsWith("Paris dc-a : pics de la période"));
        }

        void UnexplainedLocks_WhenTheVmIsHibernated_ShouldNotReportItsSuspendedLock()
        {
            GuestSummary[] guests =
            [
                new() { DatacenterId = "dc-a", DatacenterName = "DC A", VmId = 120, Name = "vm120", Status = "stopped", Lock = "suspended" },
                new() { DatacenterId = "dc-a", DatacenterName = "DC A", VmId = 121, Name = "vm121", Lock = "snapshot" }
            ];

            Assert.That(HealthService.UnexplainedLocks(guests, []).Select(g => g.VmId), Is.EqualTo(new[] { 121 }), "hibernée : arrêtée exprès, pas bloquée");
        }

        async Task IgnoreAsync_WhenScopeIsEverywhereWithoutBeingAdmin_ShouldRefuse()
        {
            await IgnoredRamAsync(null);
            var request = new HealthIgnoreRequest { Key = "dc-a/node-ram/pve2", Scope = HealthIgnoreScope.Check, Reason = HealthIgnoreReason.Planned, Days = 7 };

            var error = await Assert.ThrowsAsync<Exceptions.ApiException>(() => _Service!.IgnoreAsync(_User, request, false, CancellationToken.None));

            Assert.That(error!.StatusCode, Is.EqualTo(403));
            await _Decisions.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        }

        void UnexplainedLocks_WhenTheOriginalOfARelocationIsKept_ShouldNotReportItsMigrateLock()
        {
            static GuestSummary Guest(int vmId, string? locked) => new() { DatacenterId = "dc-a", DatacenterName = "DC A", VmId = vmId, Name = $"vm{vmId}", Lock = locked };
            GuestSummary[] guests = [Guest(112, "migrate"), Guest(113, "migrate"), Guest(114, "backup")];

            var locks = HealthService.UnexplainedLocks(guests, [], new HashSet<int> { 112, 114 });

            Assert.That(locks.Select(g => g.VmId), Is.EqualTo(new[] { 113, 114 }), "seul le verrou « migrate » d'une originale gardée est attendu");
        }
    }

    private HealthService? _Service;

    [TearDown]
    public void TearDown()
    {
        _Service?.Dispose();
        _Service = null;
    }

    /// <summary>A datacenter whose pve2 node is at 90% RAM (warning; critical at 95%), checked, then reread with this decision in progress.</summary>
    private async Task<HealthReportDto> IgnoredRamAsync(HealthDecisionDto? decision)
    {
        var dc = TestData.Datacenter("dc-a");
        _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
        _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(dc, reachable: true,
            [new NodeSummary { DatacenterId = dc.Id, DatacenterName = dc.Name, Name = "pve2", Status = "online", MemUsed = 90, MemTotal = 100, CpuUsage = 0.1 }]));
        _Service = Service();
        await _Service.RefreshAsync(_User, null, CancellationToken.None);
        if (decision is not null)
            _Decisions.GetOpenAsync(Arg.Any<CancellationToken>()).Returns([decision], []);
        return await _Service.GetLastAsync(_User, CancellationToken.None);
    }

    private HealthDecisionDto Decision(HealthSeverity severity) => new()
    {
        Id = 1, Scope = HealthIgnoreScope.Alert, Check = "node-ram", Key = "dc-a/node-ram/pve2", SectionId = "dc-a", Category = "Nœud", Title = "pve2 : RAM",
        Severity = severity, Items = ["VM de pve2"], Reason = HealthIgnoreReason.Planned, CreatedBy = "amartin", CreatedAt = _Time.GetUtcNow().AddDays(-1)
    };

    private HealthService Service(IPbsWriterService? writers = null, IPbsService? pbs = null, INotificationRulesService? rules = null,
        Wilco.Api.Services.PublicAddress.IPublicAddress? options = null, IReverseProxyService? reverseProxies = null, IProxmoxClientFactory? clients = null,
        IAccessContext? access = null) => new(_Datacenters, _PbsServers, _Inventory, clients ?? Substitute.For<IProxmoxClientFactory>(), new BackupInventoryReader(_Settings, Substitute.For<Wilco.Api.Data.IAuditRepository>(), Microsoft.Extensions.Logging.Abstractions.NullLogger<BackupInventoryReader>.Instance), _Tools,
        pbs ?? Substitute.For<IPbsService>(), writers ?? NoPbsWriters(), _Tuning, _Settings, _Runs, _Decisions, _Audit, _Hub, _Notifications,
        rules ?? DefaultRules(), Substitute.For<IHostApplicationLifetime>(), access ?? EverythingAccess(), Substitute.For<Wilco.Api.Connectors.IGatusClient>(), Substitute.For<IWebCertificateStore>(), _Peaks, new NoRelocations(), new NoIpmiCertificates(), new NoCardProbe(), _Time,
        NullLogger<HealthService>.Instance, publicAddress: options, reverseProxies: reverseProxies);

    /// <summary>No management card (the interface is internal: no NSubstitute substitute).</summary>
    private sealed class NoCardProbe : IManagementCardProbe
    {
        public Task<IReadOnlyList<(string Node, string? Error)>> ProbeAsync(DatacenterRecord datacenter, ISet<string> skip, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<(string Node, string? Error)>>([]);
    }

    /// <summary>No move (the store is internal: no NSubstitute substitute).</summary>
    private sealed class NoRelocations : IRelocationStore
    {
        public Task<IReadOnlyList<RelocationRow>> AddAsync(IReadOnlyList<RelocationRow> rows, CancellationToken ct) => Task.FromResult(rows);
        public Task<RelocationRow?> GetAsync(long id, CancellationToken ct) => Task.FromResult<RelocationRow?>(null);
        public Task<IReadOnlyList<RelocationRow>> GetManyAsync(IReadOnlyCollection<long> ids, CancellationToken ct) => Task.FromResult<IReadOnlyList<RelocationRow>>([]);
        public Task<IReadOnlyList<RelocationRow>> ByJobAsync(string jobId, CancellationToken ct) => Task.FromResult<IReadOnlyList<RelocationRow>>([]);
        public Task<IReadOnlyList<RelocationRow>> OpenAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<RelocationRow>>([]);
        public Task<IReadOnlyList<RelocationRow>> KeptAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<RelocationRow>>([]);
        public Task<IReadOnlySet<int>> MovedAwayAsync(string sourceId, CancellationToken ct) => Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());
        public Task<IReadOnlyList<RelocationRow>> UnfinishedAsync(string datacenterId, IReadOnlyCollection<int> vmIds, CancellationToken ct) => Task.FromResult<IReadOnlyList<RelocationRow>>([]);
        public Task<RelocationRow?> UpdateAsync(long id, Action<RelocationRow> change, CancellationToken ct) => Task.FromResult<RelocationRow?>(null);
    }

    /// <summary>Settings › Notifications by default: the whole of Health displayed.</summary>
    private static INotificationRulesService DefaultRules()
    {
        var rules = Substitute.For<INotificationRulesService>();
        rules.RulesAsync(Arg.Any<CancellationToken>()).Returns(NotificationCatalog.Effective([]));
        return rules;
    }

    /// <summary>No "pbs" storage matched to a declared PBS: each storage keeps its fill item.</summary>
    private static IPbsWriterService NoPbsWriters()
    {
        var writers = Substitute.For<IPbsWriterService>();
        writers.GetWritersAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new PbsWriterSet([], []));
        return writers;
    }

    /// <summary>Access context of a background process: no scope (Health filters on read, not on computation).</summary>
    private static IAccessContext EverythingAccess()
    {
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        access.Unrestricted().Returns(Substitute.For<IDisposable>());
        return access;
    }

    private static DatacenterOverviewDto Overview(DatacenterRecord dc, bool reachable, IReadOnlyList<NodeSummary>? nodes = null) => new()
    {
        Datacenter = new DatacenterDto { Id = dc.Id, Name = dc.Name, ApiUrl = dc.ApiUrl, TokenId = dc.TokenId },
        Health = new DatacenterHealth { Datacenter = dc.ToRef(), Reachable = reachable, ClusterName = "pve-test", Quorate = reachable ? true : null },
        Nodes = nodes ?? []
    };

    [Test]
    public async Task Reboot_WhenOnlyKernelError_ShouldStillCheckUpdates()
    {
        // Unreadable kernel on a node (missing right): the kernel check is "not done", but the pending packages of that node are checked.
        var dc = TestData.Datacenter("dc-a");
        _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
        _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(dc, reachable: true,
            [new NodeSummary { DatacenterId = dc.Id, DatacenterName = dc.Name, Name = "pve2", Status = "online", MemUsed = 40, MemTotal = 100, CpuUsage = 0.1 }]));
        _Tools.UpdatesAsync("dc-a", Arg.Any<CancellationToken>()).Returns(
        [
            new NodeUpdatesDto
            {
                Node = "pve2", Online = true, KernelError = "noyaux illisibles", Packages = [new PackageUpdateDto { Package = "pve-manager" }]
            }
        ]);
        _Service = Service();

        var report = await _Service.RefreshAsync(_User, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(report.Findings.Any(f => f.Check == HealthCheckIds.NodeUpdates && f.Subject == "pve2"), Is.True, "les paquets en attente de pve2 sont contrôlés");
            Assert.That(report.Skipped, Has.Some.Contain("noyaux illisibles"), "le noyau est dit « non fait »");
        });
    }

    [Test]
    public async Task Reboot_WhenTheNodeCannotBeRead_ShouldSkipBothChecks()
    {
        var dc = TestData.Datacenter("dc-a");
        _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
        _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(dc, reachable: true,
            [new NodeSummary { DatacenterId = dc.Id, DatacenterName = dc.Name, Name = "pve2", Status = "online", MemUsed = 40, MemTotal = 100, CpuUsage = 0.1 }]));
        _Tools.UpdatesAsync("dc-a", Arg.Any<CancellationToken>()).Returns(
            [new NodeUpdatesDto { Node = "pve2", Online = true, Error = "liste illisible", Packages = [new PackageUpdateDto { Package = "pve-manager" }] }]);
        _Service = Service();

        var report = await _Service.RefreshAsync(_User, null, CancellationToken.None);

        Assert.That(report.Findings.Any(f => f.Check == HealthCheckIds.NodeUpdates), Is.False, "liste des paquets illisible : rien à contrôler");
    }

    [Test]
    public async Task RefreshAsync_WhenOneVmAnswersSomethingUnexpected_ShouldJudgeTheOthersAndSaySo()
    {
        var dc = TestData.Datacenter("dc-a");
        _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
        _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(dc, reachable: true));
        GuestSummary Guest(int id) => new() { DatacenterId = dc.Id, DatacenterName = dc.Name, VmId = id, Name = $"vm{id}", Node = "n1", Status = "running", Type = GuestType.Qemu };
        _Inventory.GetGuestsAsync(dc, Arg.Any<CancellationToken>()).Returns([Guest(101), Guest(102)]);
        var routes = new PveRoutes(new()
        {
            ["nodes/n1/qemu/101/snapshot"] = """[{"name":"odd","snaptime":999999999999999}]""", ["nodes/n1/qemu/101/config"] = "{}",
            ["nodes/n1/qemu/102/snapshot"] = """[{"name":"old","snaptime":1000}]""", ["nodes/n1/qemu/102/config"] = """{"scsi0":"local:vm-102-disk-0,backup=0,size=8G"}"""
        });

        var report = await Service(clients: routes.Factory()).RefreshAsync(_User, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(report.Findings.SingleOrDefault(f => f.Check == HealthCheckIds.SnapshotOld)?.Items.Single().Label, Is.EqualTo("vm102 (102)"));
            Assert.That(report.Findings.SingleOrDefault(f => f.Check == HealthCheckIds.DiskNotBackedUp)?.Items.Single().Label, Is.EqualTo("vm102 (102)"));
            Assert.That(report.Skipped.Count(s => s.Contains("vm101", StringComparison.Ordinal)), Is.EqualTo(1), string.Join(" | ", report.Skipped));
        });
    }

    [Test]
    public async Task GetLastAsync_WhenTheVmsOfARestrictedAccountCannotBeRead_ShouldSayTheDatacenterIsNotChecked()
    {
        var dc = TestData.Datacenter("dc-a");
        _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
        _Inventory.GetOverviewAsync("dc-a", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(Overview(dc, reachable: true));
        _Inventory.GetGuestsAsync(dc, Arg.Any<CancellationToken>()).Returns([]);
        var access = EverythingAccess();
        var service = Service(access: access);
        await service.RefreshAsync(_User, null, CancellationToken.None);

        AccessGrant[] grants = [new(Capabilities.Infrastructure, ScopeType.Pool, AccessRules.PoolScopeId("dc-a", "client-a"), "dc-a")];
        access.Scope(Arg.Any<string>()).Returns(call => AccessScope.Of(grants, call.Arg<string>()));
        _Inventory.GetGuestsAsync(dc, Arg.Any<CancellationToken>()).Returns<IReadOnlyList<GuestSummary>>(_ => throw Exceptions.ApiException.InvalidState("injoignable"));
        var report = await service.GetLastAsync(_User, CancellationToken.None);

        Assert.That(report.Sections, Is.Empty);
        Assert.That(report.NotChecked.Select(t => t.Id), Is.EqualTo(new[] { "dc-a" }));
    }
}

/// <summary>No IPMI with a refused certificate.</summary>
internal sealed class NoIpmiCertificates : IIpmiCertificateStore
{
    public Task PinAsync(string datacenterId, string node, string fingerprint, CancellationToken ct) => Task.CompletedTask;
    public Task RecordChangedAsync(DatacenterRecord datacenter, string node, string presented, CancellationToken ct) => Task.CompletedTask;
    public Task ClearPresentedAsync(string datacenterId, string node, string pinned, CancellationToken ct) => Task.CompletedTask;
    public Task<IReadOnlyList<NodeManagementCardRow>> ChangedAsync(string datacenterId, CancellationToken ct) => Task.FromResult<IReadOnlyList<NodeManagementCardRow>>([]);
    public Task<bool> AcceptAsync(DatacenterRecord datacenter, string node, string presented, AppUser user, CancellationToken ct) => Task.FromResult(false);
}
