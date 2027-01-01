using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Cores of the Health scheduling: next due date, only one run at a time, last result, new critical items.</summary>
[TestFixture]
public sealed class HealthScheduleTests
{
    private static readonly DateTimeOffset _ApiStart = new(2026, 10, 3, 8, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NextRun_WhenACheckTimeIsSet_ShouldRunAtThatTimeIfItComesBeforeTheInterval", NextRun_WhenACheckTimeIsSet_ShouldRunAtThatTimeIfItComesBeforeTheInterval),
            ("NextRun_WhenIntervalChanged_ShouldMoveTheDeadlineAtOnce", NextRun_WhenIntervalChanged_ShouldMoveTheDeadlineAtOnce),
            ("Delay_WhenDeadlinePassed_ShouldBeZero", Delay_WhenDeadlinePassed_ShouldBeZero),
            ("NextRun_ShouldCountFromTheStartOfTheLastFullRun", NextRun_ShouldCountFromTheStartOfTheLastFullRun),
            ("NextRun_WhenNoFullRunYet_ShouldCountFromTheApiStart", NextRun_WhenNoFullRunYet_ShouldCountFromTheApiStart));

        // <summary>"Check time"; empty, nothing changes (every N h since the last run).</summary>
        void NextRun_WhenACheckTimeIsSet_ShouldRunAtThatTimeIfItComesBeforeTheInterval()
        {
            var zone = TimeZoneInfo.Utc;
            var last = new DateTimeOffset(2026, 10, 3, 14, 20, 0, TimeSpan.Zero);
            var at = new TimeOnly(6, 30);

            Assert.Multiple(() =>
            {
                Assert.That(HealthSchedule.NextRun(last, _ApiStart, 24, null, zone), Is.EqualTo(last.AddHours(24)), "sans heure : l'intervalle seul");
                Assert.That(HealthSchedule.NextRun(last, _ApiStart, 24, at, zone), Is.EqualTo(new DateTimeOffset(2026, 10, 4, 6, 30, 0, TimeSpan.Zero)),
                    "lancée à 14:20 (redémarrage) : le lendemain à 06:30, pas à 14:20");
                Assert.That(HealthSchedule.NextRun(last, _ApiStart, 6, at, zone), Is.EqualTo(last.AddHours(6)), "intervalle plus court : il passe d'abord");
                Assert.That(HealthSchedule.NextRun(null, new DateTimeOffset(2026, 10, 3, 5, 0, 0, TimeSpan.Zero), 24, at, zone),
                    Is.EqualTo(new DateTimeOffset(2026, 10, 3, 6, 30, 0, TimeSpan.Zero)), "API démarrée à 05:00 : le jour même à 06:30");
                Assert.That(HealthSchedule.NextRun(new DateTimeOffset(2026, 10, 4, 6, 30, 0, TimeSpan.Zero), _ApiStart, 24, at, zone),
                    Is.EqualTo(new DateTimeOffset(2026, 10, 5, 6, 30, 0, TimeSpan.Zero)), "lancée à 06:30 : le lendemain");
            });
        }

        void NextRun_WhenIntervalChanged_ShouldMoveTheDeadlineAtOnce()
        {
            var last = new DateTimeOffset(2026, 10, 3, 14, 20, 0, TimeSpan.Zero);

            Assert.Multiple(() =>
            {
                Assert.That(HealthSchedule.NextRun(last, _ApiStart, 6), Is.EqualTo(last.AddHours(6)), "6 h au lieu de 24 h : échéance avancée");
                Assert.That(HealthSchedule.NextRun(last, _ApiStart, 168), Is.EqualTo(last.AddDays(7)));
            });
        }

        void Delay_WhenDeadlinePassed_ShouldBeZero()
        {
            var now = new DateTimeOffset(2026, 10, 5, 0, 0, 0, TimeSpan.Zero);

            Assert.Multiple(() =>
            {
                Assert.That(HealthSchedule.Delay(now, now.AddHours(-3)), Is.EqualTo(TimeSpan.Zero), "intervalle raccourci sous le temps écoulé : tout de suite");
                Assert.That(HealthSchedule.Delay(now, now.AddMinutes(90)), Is.EqualTo(TimeSpan.FromMinutes(90)));
            });
        }

        void NextRun_ShouldCountFromTheStartOfTheLastFullRun()
        {
            var last = new DateTimeOffset(2026, 10, 3, 14, 20, 0, TimeSpan.Zero);

            Assert.That(HealthSchedule.NextRun(last, _ApiStart, 24), Is.EqualTo(new DateTimeOffset(2026, 10, 4, 14, 20, 0, TimeSpan.Zero)));
        }

        void NextRun_WhenNoFullRunYet_ShouldCountFromTheApiStart() =>
            Assert.That(HealthSchedule.NextRun(null, _ApiStart, 24), Is.EqualTo(_ApiStart.AddHours(24)));
    }
}

[TestFixture]
public sealed class HealthRunQueueTests
{
    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("RunAsync_WhenRequestIsNotCovered_ShouldRunAfterTheCurrentOneAndMergeWaitingRequests", RunAsync_WhenRequestIsNotCovered_ShouldRunAfterTheCurrentOneAndMergeWaitingRequests),
            ("AfterJob_ShouldRefreshHealthOnlyAfterGesturesThatChangeTheCheckedState", () => { AfterJob_ShouldRefreshHealthOnlyAfterGesturesThatChangeTheCheckedState(); return Task.CompletedTask; }),
            ("RunAsync_WhenAFullRequestWaits_ShouldAbsorbTheTargetedOnes", RunAsync_WhenAFullRequestWaits_ShouldAbsorbTheTargetedOnes),
            ("RunAsync_WhenFreshAfterAChange_ShouldNotJoinTheRunningOneButRunNextWithOnlyItsDatacenter", RunAsync_WhenFreshAfterAChange_ShouldNotJoinTheRunningOneButRunNextWithOnlyItsDatacenter),
            ("RunAsync_WhenAFullRunIsInProgress_ShouldJoinItInsteadOfStartingAnother", RunAsync_WhenAFullRunIsInProgress_ShouldJoinItInsteadOfStartingAnother),
            ("AfterJob_WhenAMaintenanceEnds_ShouldRecheckItsDatacenterOnce", () => { AfterJob_WhenAMaintenanceEnds_ShouldRecheckItsDatacenterOnce(); return Task.CompletedTask; }),
            ("AfterAdd_ShouldCheckTheNewDatacenterAtOnceUnlessAutomaticChecksAreOff (true, 1)", () => { AfterAdd_ShouldCheckTheNewDatacenterAtOnceUnlessAutomaticChecksAreOff(true, 1); return Task.CompletedTask; }),
            ("AfterAdd_ShouldCheckTheNewDatacenterAtOnceUnlessAutomaticChecksAreOff (false, 0)", () => { AfterAdd_ShouldCheckTheNewDatacenterAtOnceUnlessAutomaticChecksAreOff(false, 0); return Task.CompletedTask; }),
            ("RunAsync_WhenTheRunFails_ShouldReleaseTheQueueAndStartTheNextOne", RunAsync_WhenTheRunFails_ShouldReleaseTheQueueAndStartTheNextOne),
            ("AfterGuestAction_ShouldRefreshHealthAfterRenameBalloonAndUnlock (AuditActions.UpdateConfig, true)", () => { AfterGuestAction_ShouldRefreshHealthAfterRenameBalloonAndUnlock(AuditActions.UpdateConfig, true); return Task.CompletedTask; }),
            ("AfterGuestAction_ShouldRefreshHealthAfterRenameBalloonAndUnlock (AuditActions.SetBalloon, true)", () => { AfterGuestAction_ShouldRefreshHealthAfterRenameBalloonAndUnlock(AuditActions.SetBalloon, true); return Task.CompletedTask; }),
            ("AfterGuestAction_ShouldRefreshHealthAfterRenameBalloonAndUnlock (AuditActions.GuestUnlock, true)", () => { AfterGuestAction_ShouldRefreshHealthAfterRenameBalloonAndUnlock(AuditActions.GuestUnlock, true); return Task.CompletedTask; }),
            ("AfterGuestAction_ShouldRefreshHealthAfterRenameBalloonAndUnlock (AuditActions.Console, false)", () => { AfterGuestAction_ShouldRefreshHealthAfterRenameBalloonAndUnlock(AuditActions.Console, false); return Task.CompletedTask; }));

        async Task RunAsync_WhenRequestIsNotCovered_ShouldRunAfterTheCurrentOneAndMergeWaitingRequests()
        {
            var first = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var executed = new List<HealthRunRequest>();
            var queue = new HealthRunQueue<string>(request =>
            {
                lock (executed)
                    executed.Add(request);
                return executed.Count == 1 ? first.Task : Task.FromResult(request.Targets is null ? "tout" : string.Join(",", request.Targets.Order()));
            });

            var running = queue.RunAsync(Targeted("dc-1"));
            await WaitUntilAsync(() => queue.Running is not null);
            var second = queue.RunAsync(Targeted("dc-2"));
            var third = queue.RunAsync(Targeted("pbs-1"));
            var same = queue.RunAsync(Targeted("dc-1"));
            Assert.That(second.IsCompleted, Is.False, "attend la fin de l'exécution en cours");

            first.SetResult("dc-1");

            await Assert.MultipleAsync(async () =>
            {
                Assert.That(await running, Is.EqualTo("dc-1"));
                Assert.That(await same, Is.EqualTo("dc-1"), "même bloc : rejoint l'exécution en cours");
                Assert.That(await second, Is.EqualTo("dc-2,pbs-1"), "les demandes en attente partent ensemble");
                Assert.That(await third, Is.EqualTo("dc-2,pbs-1"));
                Assert.That(executed, Has.Count.EqualTo(2));
            });
        }

        void AfterJob_ShouldRefreshHealthOnlyAfterGesturesThatChangeTheCheckedState()
        {
            (string tool, bool refresh)[] cases =
            [
                (ToolIds.Maintenance, true),
                (ToolIds.NodeAdd, true),
                (ToolIds.NodeRemove, true),
                (ToolIds.GuestDelete, true),
                (ToolIds.ClusterNodeScripts, true),
                (ToolIds.ClusterCertificates, true),
                (ToolIds.Evacuate, true),
                (ToolIds.ReturnGuests, true),
                (ToolIds.Rebalance, true),
                (ToolIds.CephOsd, true),
                (ToolIds.Onboot, false),
                (ToolIds.Migration, false),
            ];
            var fautes = new List<string>();
            foreach (var (tool, refresh) in cases)
            {
                var obtenu = HealthRefreshRules.AfterJob(tool);
                if (!Equals(obtenu, refresh))
                    fautes.Add($"({tool}) : attendu {refresh}, obtenu {obtenu}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        async Task RunAsync_WhenAFullRequestWaits_ShouldAbsorbTheTargetedOnes()
        {
            var first = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var executed = new List<HealthRunRequest>();
            var queue = new HealthRunQueue<bool>(request =>
            {
                lock (executed)
                    executed.Add(request);
                return executed.Count == 1 ? first.Task : Task.FromResult(true);
            });

            _ = queue.RunAsync(Targeted("dc-1"));
            await WaitUntilAsync(() => queue.Running is not null);
            var targeted = queue.RunAsync(Targeted("dc-2"));
            var full = queue.RunAsync(HealthRunRequest.All(HealthTrigger.Scheduled));
            first.SetResult(true);
            await Task.WhenAll(targeted, full);

            Assert.Multiple(() =>
            {
                Assert.That(executed, Has.Count.EqualTo(2));
                Assert.That(executed[1].Targets, Is.Null, "l'exécution suivante couvre tout");
                Assert.That(executed[1].Trigger, Is.EqualTo(HealthTrigger.Manual), "déclencheur de la première demande en attente");
            });
        }

        async Task RunAsync_WhenFreshAfterAChange_ShouldNotJoinTheRunningOneButRunNextWithOnlyItsDatacenter()
        {
            var first = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var executed = new List<HealthRunRequest>();
            var queue = new HealthRunQueue<string>(request =>
            {
                lock (executed)
                    executed.Add(request);
                return executed.Count == 1 ? first.Task : Task.FromResult(string.Join(",", request.Targets!.Order()));
            });

            var full = queue.RunAsync(HealthRunRequest.All(HealthTrigger.Scheduled));
            await WaitUntilAsync(() => queue.Running is not null);
            var afterChange = queue.RunAsync(new HealthRunRequest(HealthTrigger.AfterChange, null, new HashSet<string>(["dc-1"])), fresh: true);
            Assert.That(afterChange.IsCompleted, Is.False, "l'exécution en cours a lu l'état d'avant le geste : la suivante relit");
            first.SetResult("tout");

            await Assert.MultipleAsync(async () =>
            {
                Assert.That(await full, Is.EqualTo("tout"));
                Assert.That(await afterChange, Is.EqualTo("dc-1"), "le seul datacenter touché");
                Assert.That(executed, Has.Count.EqualTo(2), "une exécution à la fois");
            });
        }

        async Task RunAsync_WhenAFullRunIsInProgress_ShouldJoinItInsteadOfStartingAnother()
        {
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            var queue = new HealthRunQueue<int>(_ =>
            {
                Interlocked.Increment(ref calls);
                return gate.Task;
            });

            var scheduled = queue.RunAsync(HealthRunRequest.All(HealthTrigger.Scheduled));
            var manual = queue.RunAsync(HealthRunRequest.All(HealthTrigger.Manual, "amartin@example.com"));
            var oneBlock = queue.RunAsync(Targeted("dc-1"));
            gate.SetResult(42);

            await Assert.MultipleAsync(async () =>
            {
                Assert.That(await manual, Is.EqualTo(42));
                Assert.That(await oneBlock, Is.EqualTo(42), "un bloc est couvert par l'exécution complète");
                Assert.That(await scheduled, Is.EqualTo(42));
                Assert.That(calls, Is.EqualTo(1), "une seule exécution");
            });
        }

        void AfterJob_WhenAMaintenanceEnds_ShouldRecheckItsDatacenterOnce()
        {
            // The scheduler also reran Health at the end of a maintenance: two runs, two lines in the history.
            var health = Substitute.For<IHealthService>();
            var services = Substitute.For<IServiceProvider>();
            services.GetService(typeof(IHealthService)).Returns(health);
            var job = new JobDto { Id = "j1", Tool = ToolIds.Maintenance, Title = "Maintenance", DatacenterId = "dc-1", DatacenterName = "DC 1", RequestedBy = "amartin" };

            new HealthAfterChange(services).AfterJob(job);

            Assert.Multiple(() =>
            {
                health.Received(1).RefreshAfterChange("dc-1");
                Assert.That(typeof(HealthScheduler).GetConstructors().Single().GetParameters().Select(p => p.ParameterType), Does.Not.Contain(typeof(IJobRunner)),
                    "le planificateur ne suit plus les jobs : une seule relance");
            });
        }

        void AfterAdd_ShouldCheckTheNewDatacenterAtOnceUnlessAutomaticChecksAreOff(bool automatic, int runs)
        {
            // New installation: the first datacenter stayed "Not checked yet" until the scheduled run (24 h).
            var health = Substitute.For<IHealthService>();
            var settings = Substitute.For<ISettingsService>();
            settings.GetBoolean(HealthSettings.RunOnStartup).Returns(automatic);
            var services = Substitute.For<IServiceProvider>();
            services.GetService(typeof(IHealthService)).Returns(health);
            services.GetService(typeof(ISettingsService)).Returns(settings);

            new HealthAfterChange(services).AfterAdd("dc-neuf");

            health.Received(runs).RefreshAfterChange("dc-neuf");
        }

        async Task RunAsync_WhenTheRunFails_ShouldReleaseTheQueueAndStartTheNextOne()
        {
            var calls = 0;
            var queue = new HealthRunQueue<int>(_ => Interlocked.Increment(ref calls) == 1
                ? Task.FromException<int>(new InvalidOperationException("base indisponible"))
                : Task.FromResult(7));

            await Assert.ThrowsAsync<InvalidOperationException>(() => queue.RunAsync(HealthRunRequest.All(HealthTrigger.Startup)));
            await WaitUntilAsync(() => queue.Running is null);

            Assert.That(await queue.RunAsync(HealthRunRequest.All(HealthTrigger.Manual)), Is.EqualTo(7));
        }

        void AfterGuestAction_ShouldRefreshHealthAfterRenameBalloonAndUnlock(string action, bool refresh) =>
            Assert.That(HealthRefreshRules.AfterGuestAction(action), Is.EqualTo(refresh));
    }

    [TestCase("Up", "pve2", "", true, TestName = "AfterConnectivity_WhenAnOfflineNodeIsBack_ShouldRefreshHealth")]
    [TestCase("Degraded", "pve2,pve3", "pve3", true, TestName = "AfterConnectivity_WhenOneOfTwoOfflineNodesIsBack_ShouldRefreshHealth")]
    [TestCase("Degraded", "pve2", "pve2", false, TestName = "AfterConnectivity_WhenTheNodeIsStillOffline_ShouldNotRefresh")]
    [TestCase("Degraded", "", "pve2", false, TestName = "AfterConnectivity_WhenANodeGoesOffline_ShouldNotRefresh")]
    // Datacenter down: Health stayed at "0 critical" until the scheduled run; the outage reruns Health.
    [TestCase("Down", "pve2", "", true, TestName = "AfterConnectivity_WhenTheDatacenterGoesDown_ShouldRefreshHealth")]
    public void AfterConnectivity_WhenNodesChange_ShouldRefreshOnlyWhenOneIsBack(string state, string before, string after, bool refresh)
    {
        // A host had disappeared, been dealt with, but the "node offline" alert stayed until the scheduled check (24 h).
        static string[] Names(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var previous = new InfraStatusDto { Id = "dc-1", Name = "DC", Kind = EndpointKind.Pve, State = InfraState.Degraded, NodesOffline = Names(before) };
        var current = previous with { State = Enum.Parse<InfraState>(state), NodesOffline = Names(after) };

        Assert.That(HealthRefreshRules.AfterConnectivity(previous, current), Is.EqualTo(refresh));
    }

    [Test]
    public void AfterConnectivity_WhenReachableOrQuorateAgain_ShouldRefresh()
    {
        var down = new InfraStatusDto { Id = "dc-1", Name = "DC", Kind = EndpointKind.Pve, State = InfraState.Down };
        var noQuorum = down with { State = InfraState.Degraded, Quorate = false };
        var up = down with { State = InfraState.Up, Quorate = true };
        var failedOnce = up with { State = InfraState.Degraded, Issues = [new ConnectivityIssueDto { Kind = ConnectivityIssueKind.FailedOnce, Text = "no answer" }] };

        Assert.Multiple(() =>
        {
            Assert.That(HealthRefreshRules.AfterConnectivity(down, up), Is.True, "joignable de nouveau");
            Assert.That(HealthRefreshRules.AfterConnectivity(noQuorum, up), Is.True, "quorum retrouvé");
            Assert.That(HealthRefreshRules.AfterConnectivity(failedOnce, up), Is.True, "one failed check, then back");
            Assert.That(HealthRefreshRules.AfterConnectivity(up, failedOnce), Is.False, "one failed check is not down yet");
            Assert.That(HealthRefreshRules.AfterConnectivity(up, up), Is.False, "rien ne change");
            Assert.That(HealthRefreshRules.AfterConnectivity(null, up), Is.False, "première vérification");
            Assert.That(HealthRefreshRules.AfterConnectivity(down, up with { Kind = EndpointKind.Pbs }), Is.True, "serveur PBS revenu");
            Assert.That(HealthRefreshRules.AfterConnectivity(up with { Kind = EndpointKind.Pbs }, down with { Kind = EndpointKind.Pbs }), Is.True, "serveur PBS tombé");
            Assert.That(HealthRefreshRules.AfterConnectivity(down, down), Is.False, "toujours injoignable");
            Assert.That(HealthRefreshRules.AfterConnectivity(null, down), Is.False, "première vérification, déjà injoignable");
        });
    }

    [Test]
    public void ReturnedUnseen_WhenOnlyHealthSawTheOutage_ShouldRefreshOnceTheConnectionAnswersAfterIt()
    {
        var up = new InfraStatusDto { Id = "dc-1", Name = "DC", Kind = EndpointKind.Pve, State = InfraState.Up, Quorate = true };
        var said = new DateTimeOffset(2026, 12, 28, 8, 35, 28, TimeSpan.Zero);

        Assert.Multiple(() =>
        {
            Assert.That(HealthRefreshRules.ReturnedUnseen(up, said, said.AddSeconds(20)), Is.True);
            Assert.That(HealthRefreshRules.ReturnedUnseen(up, said, said.AddSeconds(-5)), Is.False, "answer from before the outage");
            Assert.That(HealthRefreshRules.ReturnedUnseen(up, null, said), Is.False, "Health says nothing");
            Assert.That(HealthRefreshRules.ReturnedUnseen(up with { State = InfraState.Down }, said, said.AddSeconds(20)), Is.False, "still down");
        });
    }

    [Test]
    public void LostDuring_WhenTheChecksSayUnreachableButNotTheOverview_ShouldAskForAnotherReading()
    {
        var unreachable = new HealthFindingDto { Severity = HealthSeverity.Critical, Category = "Datacenter", Title = "Labo", Check = HealthCheckIds.DatacenterUnreachable };
        string[] skipped = [$"Labo : {string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Error_Proxmox_Unreachable, "Labo")}"];

        Assert.Multiple(() =>
        {
            Assert.That(HealthUnreachableRules.LostDuring([], skipped, "Labo"), Is.True);
            Assert.That(HealthUnreachableRules.LostDuring([unreachable], skipped, "Labo"), Is.False, "already said");
            Assert.That(HealthUnreachableRules.LostDuring([], skipped, "Prod"), Is.False, "another datacenter");
            Assert.That(HealthUnreachableRules.LostDuring([], ["Labo : 403"], "Labo"), Is.False, "another reason");
        });
    }

    [Test]
    public void Carry_WhenTheTargetIsUnreachable_ShouldKeepTheLastFindingsMarkedWithTheirDataTime()
    {
        // Unreachable datacenter: a single critical "unreachable since", the previous items kept and marked "data from".
        var firstDown = new DateTimeOffset(2026, 11, 18, 10, 0, 0, TimeSpan.Zero);
        var unreachable = new HealthFindingDto { Severity = HealthSeverity.Critical, Category = "Datacenter", Title = "Labo injoignable", Check = HealthCheckIds.DatacenterUnreachable };
        var ram = new HealthFindingDto { Severity = HealthSeverity.Warning, Category = "Nœud", Title = "RAM de pve1", Check = "node-ram" };
        var good = new HealthSectionDto { Kind = HealthSectionKind.Datacenter, Id = "labo", Name = "Labo", StartedAt = firstDown.AddHours(-2), FinishedAt = firstDown.AddHours(-2), Findings = [ram] };

        var down = HealthUnreachableRules.Carry([unreachable], good, HealthUnreachableRules.Since(good, firstDown));
        var downSection = good with { StartedAt = firstDown, FinishedAt = firstDown, Findings = down };
        var still = HealthUnreachableRules.Carry([unreachable], downSection, HealthUnreachableRules.Since(downSection, firstDown.AddHours(1)));
        var back = HealthUnreachableRules.Carry([ram], downSection, HealthUnreachableRules.Since(downSection, firstDown.AddHours(2)));

        Assert.Multiple(() =>
        {
            Assert.That(down.Single(f => f.Check == HealthCheckIds.DatacenterUnreachable).Since, Is.EqualTo(firstDown), "injoignable depuis la 1re panne");
            Assert.That(down.Single(f => f.Check == "node-ram").DataAt, Is.EqualTo(good.FinishedAt), "point d'avant marqué de l'heure de ses données");
            Assert.That(still.Count(f => f.Check == HealthCheckIds.DatacenterUnreachable), Is.EqualTo(1), "un seul critique");
            Assert.That(still.Single(f => f.Check == HealthCheckIds.DatacenterUnreachable).Since, Is.EqualTo(firstDown), "heure de la panne gardée");
            Assert.That(still.Single(f => f.Check == "node-ram").DataAt, Is.EqualTo(good.FinishedAt), "heure des données gardée, pas celle de la panne");
            Assert.That(back.Single().DataAt, Is.Null, "joignable : rien de gardé, points frais");
            Assert.That(HealthUnreachableRules.StaleReason(ram with { DataAt = firstDown }), Is.Not.Null, "gestes suspendus avec leur raison");
            Assert.That(HealthUnreachableRules.StaleReason(ram), Is.Null);
        });
    }

    private static HealthRunRequest Targeted(string id) => new(HealthTrigger.Manual, "amartin@example.com", new HashSet<string>([id], StringComparer.Ordinal));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        Assert.That(condition(), Is.True, "condition jamais atteinte");
    }
}

[TestFixture]
public sealed class HealthResultsTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 3, 14, 20, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Summary_ShouldCountBySeverityAndLinkToTheFilteredPage", Summary_ShouldCountBySeverityAndLinkToTheFilteredPage),
            ("Latest_ShouldTakeTheLastFullRunThenTheBlocksRecheckedAlone", Latest_ShouldTakeTheLastFullRunThenTheBlocksRecheckedAlone),
            ("WithoutAppWideOutsideFirst_WhenTheFirstBlockChanged_ShouldKeepTheApplicationPointsOnTheFirstBlockOnly", WithoutAppWideOutsideFirst_WhenTheFirstBlockChanged_ShouldKeepTheApplicationPointsOnTheFirstBlockOnly),
            ("WithoutAppWideOutsideFirst_WhenTheFirstBlockWasNotReadAfterTheOther_ShouldKeepTheApplicationPointsWhereTheyAre", WithoutAppWideOutsideFirst_WhenTheFirstBlockWasNotReadAfterTheOther_ShouldKeepTheApplicationPointsWhereTheyAre),
            ("NewCritical_ShouldIgnorePercentChangesAndKnownPoints", NewCritical_ShouldIgnorePercentChangesAndKnownPoints),
            ("Targets_ShouldPutProductionFirstThenLabThenPbsByName", Targets_ShouldPutProductionFirstThenLabThenPbsByName),
            ("NewCritical_WhenTheTitleChangesButNotTheStableKey_ShouldNotReportItAgain", NewCritical_WhenTheTitleChangesButNotTheStableKey_ShouldNotReportItAgain),
            ("Flatten_WhenProductionIsKnown_ShouldPutItsPointsBeforeTheLabAtEqualSeverity", Flatten_WhenProductionIsKnown_ShouldPutItsPointsBeforeTheLabAtEqualSeverity),
            ("Flatten_ShouldSortBySeverityThenDatacenterThenCategory", Flatten_ShouldSortBySeverityThenDatacenterThenCategory),
            ("NewCritical_ShouldOnlyConsiderCriticalPoints", NewCritical_ShouldOnlyConsiderCriticalPoints));

        void Summary_ShouldCountBySeverityAndLinkToTheFilteredPage()
        {
            var section = Section("dc 1", "x") with
            {
                Findings = [Finding("a", HealthSeverity.Critical), Finding("b", HealthSeverity.Warning), Finding("c", HealthSeverity.Warning)],
                Error = null
            };

            var summary = HealthResults.Summary(section);

            Assert.Multiple(() =>
            {
                Assert.That((summary.Critical, summary.Warnings, summary.Infos), Is.EqualTo((1, 2, 0)));
                Assert.That(summary.CheckedAt, Is.EqualTo(_Now));
                Assert.That(summary.Link, Is.EqualTo("/health?dc=dc%201"));
                Assert.That(summary.Failed, Is.False);
            });
        }

        void Latest_ShouldTakeTheLastFullRunThenTheBlocksRecheckedAlone()
        {
            var latest = HealthResults.Latest(
            [
                (true, [Section("dc-1", "ancien"), Section("dc-2", "ancien"), Section("dc-old", "supprimé depuis")]),
                (true, [Section("dc-1", "complet"), Section("dc-2", "complet")]),
                (false, [Section("dc-2", "relancé seul")])
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(latest.Keys, Is.EquivalentTo(new[] { "dc-1", "dc-2" }), "une exécution complète remplace tout");
                Assert.That(latest["dc-1"].Findings.Single().Title, Is.EqualTo("complet"));
                Assert.That(latest["dc-2"].Findings.Single().Title, Is.EqualTo("relancé seul"));
            });
        }

        void WithoutAppWideOutsideFirst_WhenTheFirstBlockChanged_ShouldKeepTheApplicationPointsOnTheFirstBlockOnly()
        {
            var gatus = new HealthFindingDto { Severity = HealthSeverity.Warning, Category = "Gatus", Title = "Gatus arrêté", Check = HealthCheckIds.GatusDown };
            var ram = new HealthFindingDto { Severity = HealthSeverity.Warning, Category = "Nœud", Title = "RAM de pve1", Check = "node-ram", Subject = "pve1" };
            var sections = new Dictionary<string, HealthSectionDto>(StringComparer.Ordinal)
            {
                ["old-first"] = Section("old-first") with { Findings = [gatus, ram] },
                ["new-first"] = Section("new-first") with { Findings = [gatus] },
                ["pbs-1"] = Section("pbs-1") with { Kind = HealthSectionKind.Pbs, Findings = [ram] }
            };

            var kept = HealthResults.WithoutAppWideOutsideFirst(sections, "new-first", HealthCheckIds.AppWide);

            Assert.Multiple(() =>
            {
                Assert.That(kept["new-first"].Findings, Is.EqualTo(sections["new-first"].Findings), "le premier bloc garde ses points d'application");
                Assert.That(kept["old-first"].Findings.Select(f => f.Check), Is.EqualTo(new[] { "node-ram" }), "l'ancien premier bloc les perd, pas ses propres points");
                Assert.That(kept["old-first"].Warnings, Is.EqualTo(1), "les compteurs suivent");
                Assert.That(kept["pbs-1"].Findings, Is.EqualTo(sections["pbs-1"].Findings), "un serveur PBS n'est pas touché");
                Assert.That(HealthResults.WithoutAppWideOutsideFirst(sections, null, HealthCheckIds.AppWide), Is.SameAs(sections), "sans premier bloc connu, rien ne change");
            });
        }

        void WithoutAppWideOutsideFirst_WhenTheFirstBlockWasNotReadAfterTheOther_ShouldKeepTheApplicationPointsWhereTheyAre()
        {
            var gatus = new HealthFindingDto { Severity = HealthSeverity.Warning, Category = "Gatus", Title = "Gatus arrêté", Check = HealthCheckIds.GatusDown };
            // The new first block dates from before the old one (partial pass on another datacenter): it does not carry the items yet.
            var sections = new Dictionary<string, HealthSectionDto>(StringComparer.Ordinal)
            {
                ["old-first"] = Section("old-first") with { Findings = [gatus], StartedAt = _Now.AddSeconds(-10) },
                ["new-first"] = Section("new-first") with { StartedAt = _Now.AddSeconds(-600) },
                ["other"] = Section("other") with { StartedAt = _Now }
            };

            var kept = HealthResults.WithoutAppWideOutsideFirst(sections, "new-first", HealthCheckIds.AppWide);
            var missing = HealthResults.WithoutAppWideOutsideFirst(sections, "absent", HealthCheckIds.AppWide);

            Assert.Multiple(() =>
            {
                Assert.That(kept["old-first"].Findings, Is.EqualTo(sections["old-first"].Findings), "points gardés tant que le premier bloc n'a pas été relu après");
                Assert.That(missing["old-first"].Findings, Is.EqualTo(sections["old-first"].Findings), "premier bloc absent des derniers résultats : rien ne change");
            });
        }

        void NewCritical_ShouldIgnorePercentChangesAndKnownPoints()
        {
            var previous = HealthResults.Latest([(true, [Section("dc-1", "Stockage local-zfs (pve1) rempli à 96,2 %"), Section("dc-2", "Nœud pve4 hors ligne")])]);
            var current = new[]
            {
                Section("dc-1", "Stockage local-zfs (pve1) rempli à 97,5 %", "Nœud pve2 hors ligne"),
                Section("dc-2", "Nœud pve4 hors ligne"),
                Section("dc-3", "Datacenter Lyon injoignable")
            };

            var fresh = HealthResults.NewCritical(previous, current);

            Assert.That(fresh.Select(f => (f.Section.Id, f.Finding.Title)), Is.EqualTo(new[]
            {
                ("dc-1", "Nœud pve2 hors ligne"), ("dc-3", "Datacenter Lyon injoignable")
            }), "le stockage passé de 96 à 97 % reste le même point ; un bloc nouveau apporte ses points critiques");
        }

        // <summary>"Lyon Lab" came before "Paris DC1"; production is read first, like the items.</summary>
        void Targets_ShouldPutProductionFirstThenLabThenPbsByName()
        {
            var targets = HealthResults.Targets(
                [Dc("lyon", "Lyon Lab", DatacenterProtection.Test), Dc("paris", "Paris DC1", DatacenterProtection.Production),
                    Dc("bxl", "Bruxelles", DatacenterProtection.Production), Dc("anvers", "Anvers Lab", DatacenterProtection.Test)],
                [Dc("pbs-2", "PBS Nord", DatacenterProtection.Production), Dc("pbs-1", "Archive", DatacenterProtection.Production)]);

            Assert.Multiple(() =>
            {
                Assert.That(targets.Select(t => t.Target.Id), Is.EqualTo(new[] { "bxl", "paris", "anvers", "lyon", "pbs-1", "pbs-2" }));
                Assert.That(targets.Select(t => t.Target.Kind).Distinct(), Is.EqualTo(new[] { HealthSectionKind.Datacenter, HealthSectionKind.Pbs }));
            });

            static Wilco.Api.Data.DatacenterRecord Dc(string id, string name, DatacenterProtection protection) =>
                new() { Id = id, Name = name, ApiUrl = "https://pve:8006", TokenId = "t@pve!t", TokenSecret = "s", Protection = protection };
        }

        void NewCritical_WhenTheTitleChangesButNotTheStableKey_ShouldNotReportItAgain()
        {
            // Ceph alert: its title ("120/3000 objects degraded") changes at each check, its stable key does not.
            HealthSectionDto Ceph(string title) => Section("dc-1") with
            {
                Findings = [Finding(title, HealthSeverity.Critical, "dc-1") with { Check = "ceph.pg_degraded", Key = "dc-1/ceph.pg_degraded" }]
            };
            var previous = HealthResults.Latest([(true, [Ceph("Degraded data redundancy: 120/3000 objects degraded")])]);

            var fresh = HealthResults.NewCritical(previous, [Ceph("Degraded data redundancy: 95/3000 objects degraded")]);

            Assert.That(fresh, Is.Empty);
        }

        void Flatten_WhenProductionIsKnown_ShouldPutItsPointsBeforeTheLabAtEqualSeverity()
        {
            // "Lyon Lab" comes before "Paris DC1" by name: production first, at equal severity only.
            var sections = new[]
            {
                Section("lab", "x") with { Findings = [Finding("labo critique", HealthSeverity.Critical, "Lyon Lab"), Finding("labo", HealthSeverity.Warning, "Lyon Lab")] },
                Section("prod", "x") with { Findings = [Finding("prod", HealthSeverity.Warning, "Paris DC1")] }
            };

            Assert.That(HealthResults.Flatten(sections, new HashSet<string> { "prod" }).Select(f => f.Title), Is.EqualTo(new[] { "labo critique", "prod", "labo" }));
        }

        void Flatten_ShouldSortBySeverityThenDatacenterThenCategory()
        {
            var sections = new[]
            {
                Section("dc-b", "B critique") with { Findings = [Finding("B info", HealthSeverity.Info, "B"), Finding("B critique", HealthSeverity.Critical, "B")] },
                Section("dc-a", "A critique") with { Findings = [Finding("A critique", HealthSeverity.Critical, "A")] }
            };

            Assert.That(HealthResults.Flatten(sections).Select(f => f.Title), Is.EqualTo(new[] { "A critique", "B critique", "B info" }));
        }

        void NewCritical_ShouldOnlyConsiderCriticalPoints()
        {
            var current = new[] { Section("dc-1", "Critique") with { Findings = [Finding("Avertissement", HealthSeverity.Warning)] } };

            Assert.That(HealthResults.NewCritical(new Dictionary<string, HealthSectionDto>(), current), Is.Empty);
        }
    }

    private static HealthSectionDto Section(string id, params string[] criticalTitles) => new()
    {
        Id = id, Name = id, StartedAt = _Now.AddSeconds(-30), FinishedAt = _Now,
        Findings = criticalTitles.Select(t => Finding(t, HealthSeverity.Critical, id)).ToList()
    };

    private static HealthFindingDto Finding(string title, HealthSeverity severity, string? datacenter = null) =>
        new() { Severity = severity, Category = "Nœud", Title = title, DatacenterName = datacenter };
}
