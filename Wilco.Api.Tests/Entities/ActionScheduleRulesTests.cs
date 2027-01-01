using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ActionScheduleRulesTests
{
    private static readonly TimeZoneInfo _Paris = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");
    private static readonly DateTimeOffset _Now = new(2026, 10, 25, 10, 0, 0, TimeSpan.FromHours(1));

    private static ActionScheduleRequest Valid() => new()
    {
        DatacenterId = "dc1", Name = "Patch du mardi", VmIds = [101, 102],
        Steps = [new ActionStepDto { Kind = ActionStepKind.Snapshot }, new ActionStepDto { Kind = ActionStepKind.PackagesUpdate },
            new ActionStepDto { Kind = ActionStepKind.DeleteSnapshot }],
        When = new ActionScheduleWhen { Repeat = ActionRepeat.Weekly, Time = new TimeOnly(22, 0), Days = [DayOfWeek.Tuesday] }
    };

    /// <summary>Nothing chosen yet: says what is missing, not "the data sent is invalid".</summary>
    [Test]
    public void Validate_WhenNoDatacenterIsChosen_ShouldAskForIt() =>
        Assert.That(ActionScheduleRules.Validate(Valid() with { DatacenterId = "" }, _Now), Is.EqualTo("Choisissez un datacenter."));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Scope_WhenTheCallerHoldsOnlyAPool_ShouldSeeAndPlanOnlyHisVms", () =>
            {
                // Actions are also bounded to the pool: VM 101 in its pool "acme", 102 elsewhere, 103 deleted.
                const string dc = "dc1";
                AccessGrant Pool(string function) => new(function, ScopeType.Pool, AccessRules.PoolScopeId(dc, "acme"), null);
                var grants = new[] { Pool(Capabilities.Infrastructure), Pool(Capabilities.VmPower), Pool(Capabilities.VmSnapshots) };
                AccessScope ScopeOf(string f) => AccessScope.Of(grants, f);
                var pools = new Dictionary<int, string?> { [101] = "acme", [102] = "boreal" };
                ActionStepDto[] reboot = [new() { Kind = ActionStepKind.Reboot }];
                var read = ScopeOf(Capabilities.Infrastructure);
                var whole = AccessScope.Of([new AccessGrant(Capabilities.Infrastructure, ScopeType.Datacenter, dc, null)], Capabilities.Infrastructure);

                Assert.That(ActionPlannerScope.IsPartial(read, dc) && !ActionPlannerScope.IsPartial(whole, dc) && !ActionPlannerScope.IsPartial(read, "dc2"), Is.True);
                Assert.That(ActionPlannerScope.MayPlanOnPart(ScopeOf, dc), Is.True);
                Assert.That(ActionPlannerScope.MayPlanOnPart(f => AccessScope.Of(grants[..1], f), dc), Is.False, "sans fonction d'action : rien à programmer");
                Assert.That(ActionPlannerScope.Sees(read, dc, PlanTargetKind.Vm, [101], reboot, pools), Is.True);
                Assert.That(ActionPlannerScope.Sees(read, dc, PlanTargetKind.Vm, [101, 102], reboot, pools), Is.False, "une VM d'ailleurs");
                Assert.That(ActionPlannerScope.Sees(read, dc, PlanTargetKind.Vm, [103], reboot, pools), Is.False, "VM absente");
                Assert.That(ActionPlannerScope.Sees(read, dc, PlanTargetKind.Vm, [], reboot, pools), Is.False);
                Assert.That(ActionPlannerScope.Sees(read, dc, PlanTargetKind.Node, [101], reboot, pools), Is.False, "jamais un nœud");
                Assert.That(ActionPlannerScope.Sees(read, dc, PlanTargetKind.Vm, [101], [new ActionStepDto { Kind = ActionStepKind.Migrate, TargetNode = "pve2" }], pools),
                    Is.False, "nœud d'ailleurs nommé");
                Assert.That(ActionPlannerScope.Sees(whole, dc, PlanTargetKind.Node, [], reboot, pools), Is.True, "datacenter entier : comme avant");
                Assert.That(ActionPlannerScope.MissingFunction(ScopeOf, dc, [101], [.. reboot, new ActionStepDto { Kind = ActionStepKind.Snapshot }], pools), Is.Null);
                Assert.That(ActionPlannerScope.MissingFunction(ScopeOf, dc, [101], [new ActionStepDto { Kind = ActionStepKind.Backup }], pools),
                    Is.EqualTo(Capabilities.VmBackups));
                Assert.That(ActionPlannerScope.MissingFunction(ScopeOf, dc, [102], reboot, pools), Is.EqualTo(Capabilities.VmPower));
                Assert.That(ActionPlannerScope.TargetsWithin(ScopeOf, dc, [new ActionStepDto { Kind = ActionStepKind.Snapshot, Storage = "local" }]), Is.False);
                Assert.That(ActionPlannerScope.TargetsWithin(ScopeOf, dc, reboot), Is.True);
            }),
            ("Genre_WhenNodeTargetFromThePlanner_ShouldBeAMaintenance", () =>
            {
                Assert.That(ActionScheduleRules.Genre(ActionScheduleSource.Planner, PlanTargetKind.Node), Is.EqualTo(ActionScheduleSource.Maintenance));
                Assert.That(ActionScheduleRules.Genre(ActionScheduleSource.Planner, PlanTargetKind.Vm), Is.EqualTo(ActionScheduleSource.Planner));
                Assert.That(ActionScheduleRules.Genre(ActionScheduleSource.Maintenance, PlanTargetKind.Vm), Is.EqualTo(ActionScheduleSource.Maintenance));
            }),
            ("State_WhenPausedOrRefusedOrActive_ShouldSaySo", State_WhenPausedOrRefusedOrActive_ShouldSaySo),
            ("TargetsVm_WhenOnlyVmTargetsListingTheVm_ShouldBeTrue", TargetsVm_WhenOnlyVmTargetsListingTheVm_ShouldBeTrue),
            ("RunsVmChains_WhenVmOrDatacenterWithoutDatacenterGesture_ShouldBeTrueElseFalse", RunsVmChains_WhenVmOrDatacenterWithoutDatacenterGesture_ShouldBeTrueElseFalse),
            ("Validate_WhenDatacenterBackupMixedWithADatacenterGesture_ShouldRefuseTheBackup", Validate_WhenDatacenterBackupMixedWithADatacenterGesture_ShouldRefuseTheBackup),
            ("DatedSnapshot_WhenRepeatedWithoutDelete_ShouldBeTrueOnlyThen", DatedSnapshot_WhenRepeatedWithoutDelete_ShouldBeTrueOnlyThen),
            ("CanToggleActive_WhenDone_ShouldBeFalseButTrueWhenPaused", CanToggleActive_WhenDone_ShouldBeFalseButTrueWhenPaused),
            ("Occurrences_WhenDailyOverAWeek_ShouldReturnSeven", Occurrences_WhenDailyOverAWeek_ShouldReturnSeven),
            ("Next_WhenMonthlyOnDay31InShortMonth_ShouldReturnLastDayOfMonth", Next_WhenMonthlyOnDay31InShortMonth_ShouldReturnLastDayOfMonth),
            ("Next_WhenMonthlyInFebruary_ShouldReturnFebruary28", Next_WhenMonthlyInFebruary_ShouldReturnFebruary28),
            ("Next_WhenHourSkippedBySummerTime_ShouldReturnOneHourLater", Next_WhenHourSkippedBySummerTime_ShouldReturnOneHourLater),
            ("Next_WhenHourRepeatedByWinterTime_ShouldFireOnceAtTheSecondPassage", Next_WhenHourRepeatedByWinterTime_ShouldFireOnceAtTheSecondPassage),
            ("Next_WhenMonthlyOn29InALeapFebruary_ShouldReturnFebruary29", Next_WhenMonthlyOn29InALeapFebruary_ShouldReturnFebruary29),
            ("""Validate_WhenNodeShutdown_ShouldAllowOnlyOneNodeAsLastAction (new[] { "pve1" }, true, true)""", () => Validate_WhenNodeShutdown_ShouldAllowOnlyOneNodeAsLastAction(new[] { "pve1" }, true, true)),
            ("""Validate_WhenNodeShutdown_ShouldAllowOnlyOneNodeAsLastAction (new[] { "pve1", "pve2" }, true, false)""", () => Validate_WhenNodeShutdown_ShouldAllowOnlyOneNodeAsLastAction(new[] { "pve1", "pve2" }, true, false)),
            ("""Validate_WhenNodeShutdown_ShouldAllowOnlyOneNodeAsLastAction (new[] { "pve1" }, false, false)""", () => Validate_WhenNodeShutdown_ShouldAllowOnlyOneNodeAsLastAction(new[] { "pve1" }, false, false)),
            ("Validate_WhenMonthlyDayOutOfRange_ShouldRefuse", Validate_WhenMonthlyDayOutOfRange_ShouldRefuse),
            ("State_WhenOnceStartedWithSuccess_ShouldBeDone", State_WhenOnceStartedWithSuccess_ShouldBeDone),
            ("State_WhenRepeatedPausedAfterAPass_ShouldBePausedNotDone", State_WhenRepeatedPausedAfterAPass_ShouldBePausedNotDone),
            ("State_WhenRepeatedPausedAfterARefusal_ShouldBePausedNotRefused", State_WhenRepeatedPausedAfterARefusal_ShouldBePausedNotRefused),
            ("Next_WhenOnceInFuture_ShouldReturnIt", Next_WhenOnceInFuture_ShouldReturnIt),
            ("Next_WhenDailyHourPassedToday_ShouldReturnTomorrow", Next_WhenDailyHourPassedToday_ShouldReturnTomorrow),
            ("Next_WhenDailyHourLaterToday_ShouldReturnToday", Next_WhenDailyHourLaterToday_ShouldReturnToday),
            ("Next_WhenWeekly_ShouldReturnNextChosenDay", Next_WhenWeekly_ShouldReturnNextChosenDay),
            ("AfterRun_WhenDaily_ShouldReturnNextDay", AfterRun_WhenDaily_ShouldReturnNextDay),
            ("AfterRun_WhenLateSeveralDays_ShouldSkipMissedOccurrences", AfterRun_WhenLateSeveralDays_ShouldSkipMissedOccurrences),
            ("Occurrences_WhenMaxReached_ShouldStop", Occurrences_WhenMaxReached_ShouldStop),
            ("Validate_WhenDeleteSnapshotBeforeSnapshot_ShouldRefuse", Validate_WhenDeleteSnapshotBeforeSnapshot_ShouldRefuse),
            ("Validate_WhenTheNameHoldsHiddenControls_ShouldRefuseThemButKeepJoiners", Validate_WhenTheNameHoldsHiddenControls_ShouldRefuseThemButKeepJoiners),
            ("Validate_WhenMigrateWithoutNode_ShouldRefuse", Validate_WhenMigrateWithoutNode_ShouldRefuse),
            ("Validate_WhenBackupWithoutStorage_ShouldRefuse", Validate_WhenBackupWithoutStorage_ShouldRefuse),
            ("Validate_WhenOnceInPast_ShouldRefuse", Validate_WhenOnceInPast_ShouldRefuse),
            ("Validate_WhenWeeklyWithoutDays_ShouldRefuse", Validate_WhenWeeklyWithoutDays_ShouldRefuse),
            ("Validate_WhenRepeatWithoutTime_ShouldRefuse", Validate_WhenRepeatWithoutTime_ShouldRefuse),
            ("Validate_WhenFixedSnapshotNameRepeatedWithoutDelete_ShouldAccept", Validate_WhenFixedSnapshotNameRepeatedWithoutDelete_ShouldAccept),
            ("Validate_WhenTooManySteps_ShouldRefuseWithTheLimit", Validate_WhenTooManySteps_ShouldRefuseWithTheLimit),
            ("Validate_WhenTooManyVms_ShouldRefuseWithTheLimit", Validate_WhenTooManyVms_ShouldRefuseWithTheLimit),
            ("Next_WhenOncePassed_ShouldReturnNull", Next_WhenOncePassed_ShouldReturnNull),
            ("Next_WhenWeeklyWithoutDays_ShouldReturnNull", Next_WhenWeeklyWithoutDays_ShouldReturnNull),
            ("AfterRun_WhenOnce_ShouldReturnNull", AfterRun_WhenOnce_ShouldReturnNull),
            ("Validate_WhenNoVm_ShouldRefuse", Validate_WhenNoVm_ShouldRefuse),
            ("Validate_WhenNoStep_ShouldRefuse", Validate_WhenNoStep_ShouldRefuse),
            ("Validate_WhenNoName_ShouldRefuse", Validate_WhenNoName_ShouldRefuse),
            ("SnapshotName_WhenDated_ShouldSuffixTheScheduledTime", SnapshotName_WhenDated_ShouldSuffixTheScheduledTime),
            ("SnapshotName_WhenEmpty_ShouldUseScheduledTime", SnapshotName_WhenEmpty_ShouldUseScheduledTime),
            ("Validate_WhenBackupUncoveredWithoutStorage_ShouldAskForIt", Validate_WhenBackupUncoveredWithoutStorage_ShouldAskForIt),
            ("FutureFrom_WhenRangeStartsInThePast_ShouldStartNow", FutureFrom_WhenRangeStartsInThePast_ShouldStartNow),
            ("FutureFrom_WhenRangeStartsInTheFuture_ShouldKeepTheRange", FutureFrom_WhenRangeStartsInTheFuture_ShouldKeepTheRange),
            ("RunRetentionLimit_WhenDaysGiven_ShouldGoBackThatManyDays", RunRetentionLimit_WhenDaysGiven_ShouldGoBackThatManyDays),
            ("RunRetentionLimit_WhenZeroDays_ShouldKeepAtLeastOneDay", RunRetentionLimit_WhenZeroDays_ShouldKeepAtLeastOneDay),
            ("Validate_WhenValid_ShouldReturnNull", Validate_WhenValid_ShouldReturnNull));

        void TargetsVm_WhenOnlyVmTargetsListingTheVm_ShouldBeTrue()
        {
            Assert.That(ActionScheduleRules.TargetsVm(PlanTargetKind.Vm, [101, 105], 105), Is.True);
            Assert.That(ActionScheduleRules.TargetsVm(PlanTargetKind.Vm, [101], 105), Is.False, "une autre VM");
            Assert.That(ActionScheduleRules.TargetsVm(PlanTargetKind.Node, [105], 105), Is.False, "une cible nœud ne vise pas la VM");
        }

        void RunsVmChains_WhenVmOrDatacenterWithoutDatacenterGesture_ShouldBeTrueElseFalse() =>
            Assert.Multiple(() =>
            {
                Assert.That(ActionScheduleRules.RunsVmChains(PlanTargetKind.Vm, [ActionStepKind.Reboot]), Is.True);
                Assert.That(ActionScheduleRules.RunsVmChains(PlanTargetKind.Datacenter, [ActionStepKind.Backup]), Is.True);
                Assert.That(ActionScheduleRules.RunsVmChains(PlanTargetKind.Datacenter, [ActionStepKind.BackupJobsCleanup]), Is.False);
                Assert.That(ActionScheduleRules.RunsVmChains(PlanTargetKind.Node, [ActionStepKind.NodeReboot]), Is.False);
                Assert.That(ActionScheduleRules.RunsVmChains(PlanTargetKind.Cluster, [ActionStepKind.ClusterRebalance]), Is.False);
                Assert.That(ActionScheduleRules.RunsVmChains(PlanTargetKind.Pbs, [ActionStepKind.PbsSshScript]), Is.False);
                Assert.That(ActionScheduleRules.RunsVmChains(PlanTargetKind.Docker, [ActionStepKind.DockerUpdate]), Is.False);
            });

        void State_WhenPausedOrRefusedOrActive_ShouldSaySo() =>
            Assert.Multiple(() =>
            {
                Assert.That(ActionScheduleRules.State(new ActionScheduleDto { Active = false, NextRunAt = _Now }), Is.EqualTo(ActionScheduleState.Paused));
                Assert.That(ActionScheduleRules.State(new ActionScheduleDto { Active = false, LastOutcome = ActionRunOutcome.Refused }), Is.EqualTo(ActionScheduleState.Refused));
                Assert.That(ActionScheduleRules.State(new ActionScheduleDto { Active = false, LastOutcome = ActionRunOutcome.Started, NextRunAt = _Now }),
                    Is.EqualTo(ActionScheduleState.Paused), "répétée mise en pause après un passage");
                Assert.That(ActionScheduleRules.State(new ActionScheduleDto { Active = true, When = new ActionScheduleWhen { Repeat = ActionRepeat.Daily } }),
                    Is.EqualTo(ActionScheduleState.Active));
            });

        void Validate_WhenDatacenterBackupMixedWithADatacenterGesture_ShouldRefuseTheBackup()
        {
            var request = new ActionScheduleRequest
            {
                DatacenterId = "dc1", Name = "Mix", TargetKind = PlanTargetKind.Datacenter, TargetId = "dc1",
                Steps = [new ActionStepDto { Kind = ActionStepKind.ConnectionTest }, new ActionStepDto { Kind = ActionStepKind.Backup, Storage = "local" }],
                When = new ActionScheduleWhen { RunAt = _Now.AddHours(2) }
            };
            Assert.That(ActionScheduleRules.Validate(request, _Now), Is.Not.Null);
            Assert.That(ActionScheduleRules.Validate(request with { Steps = [request.Steps[1]] }, _Now), Is.Null);
        }

        void DatedSnapshot_WhenRepeatedWithoutDelete_ShouldBeTrueOnlyThen()
        {
            var snapshotOnly = new[] { new ActionStepDto { Kind = ActionStepKind.Snapshot, SnapshotName = "avant-patch" } };
            Assert.Multiple(() =>
            {
                Assert.That(ActionScheduleRules.DatedSnapshot(Valid().When, snapshotOnly), Is.True);
                Assert.That(ActionScheduleRules.DatedSnapshot(Valid().When, Valid().Steps), Is.False, "supprimé dans la suite : nom fixe gardé");
                Assert.That(ActionScheduleRules.DatedSnapshot(new ActionScheduleWhen { Repeat = ActionRepeat.Once, RunAt = _Now.AddDays(1) }, snapshotOnly), Is.False);
            });
        }

        void CanToggleActive_WhenDone_ShouldBeFalseButTrueWhenPaused() =>
            Assert.Multiple(() =>
            {
                var once = new ActionScheduleWhen { Repeat = ActionRepeat.Once };
                Assert.That(ActionScheduleRules.CanToggleActive(new ActionScheduleDto { Active = false, LastOutcome = ActionRunOutcome.Started, When = once }), Is.False);
                Assert.That(ActionScheduleRules.CanToggleActive(new ActionScheduleDto { Active = false, When = once }), Is.True);
                // Ran, given a later time, then paused: it still has a time to come.
                var later = new ActionScheduleDto { Active = false, LastOutcome = ActionRunOutcome.Started, LastRunAt = _Now, When = once with { RunAt = _Now.AddDays(1) } };
                Assert.That((ActionScheduleRules.State(later), ActionScheduleRules.CanToggleActive(later)), Is.EqualTo((ActionScheduleState.Paused, true)));
                var done = later with { When = once with { RunAt = _Now.AddSeconds(-5) } };
                Assert.That(ActionScheduleRules.State(done), Is.EqualTo(ActionScheduleState.Done));
            });

        void Occurrences_WhenDailyOverAWeek_ShouldReturnSeven()
        {
            var when = new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(10, 0) };
            var list = ActionScheduleRules.Occurrences(when, _Now, _Now.AddDays(7), _Paris);
            Assert.That(list, Has.Count.EqualTo(7));
            Assert.That(list[0], Is.EqualTo(_Now));
        }

        void Next_WhenMonthlyOnDay31InShortMonth_ShouldReturnLastDayOfMonth()
        {
            var when = new ActionScheduleWhen { Repeat = ActionRepeat.Monthly, Time = new TimeOnly(3, 0), DayOfMonth = 31 };
            var next = ActionScheduleRules.Next(when, new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.FromHours(1)), _Paris);
            Assert.That(next, Is.EqualTo(new DateTimeOffset(2026, 11, 30, 3, 0, 0, TimeSpan.FromHours(1))));
        }

        void Next_WhenMonthlyInFebruary_ShouldReturnFebruary28()
        {
            var when = new ActionScheduleWhen { Repeat = ActionRepeat.Monthly, Time = new TimeOnly(3, 0), DayOfMonth = 30 };
            var next = ActionScheduleRules.Next(when, new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.FromHours(1)), _Paris);
            Assert.That(next, Is.EqualTo(new DateTimeOffset(2027, 2, 28, 3, 0, 0, TimeSpan.FromHours(1))));
        }

        void Next_WhenHourRepeatedByWinterTime_ShouldFireOnceAtTheSecondPassage()
        {
            // Last Sunday of October 2027: 02:30 exists twice; a single run, never two one hour apart.
            var when = new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(2, 30) };
            var first = ActionScheduleRules.Next(when, new DateTimeOffset(2027, 10, 30, 12, 0, 0, TimeSpan.FromHours(2)), _Paris)!.Value;
            var second = ActionScheduleRules.AfterRun(when, first, first.AddSeconds(5), _Paris)!.Value;
            Assert.That(first.UtcDateTime, Is.EqualTo(new DateTime(2027, 10, 31, 1, 30, 0, DateTimeKind.Utc)));
            Assert.That(second.UtcDateTime, Is.EqualTo(new DateTime(2027, 11, 1, 1, 30, 0, DateTimeKind.Utc)));
        }

        void Next_WhenMonthlyOn29InALeapFebruary_ShouldReturnFebruary29()
        {
            var when = new ActionScheduleWhen { Repeat = ActionRepeat.Monthly, Time = new TimeOnly(3, 0), DayOfMonth = 29 };
            var next = ActionScheduleRules.Next(when, new DateTimeOffset(2028, 2, 1, 0, 0, 0, TimeSpan.FromHours(1)), _Paris);
            Assert.That(next, Is.EqualTo(new DateTimeOffset(2028, 2, 29, 3, 0, 0, TimeSpan.FromHours(1))));
        }

        void Next_WhenHourSkippedBySummerTime_ShouldReturnOneHourLater()
        {
            var when = new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(2, 30) };
            var next = ActionScheduleRules.Next(when, new DateTimeOffset(2027, 3, 28, 0, 0, 0, TimeSpan.FromHours(1)), _Paris);
            Assert.That(next, Is.EqualTo(new DateTimeOffset(2027, 3, 28, 3, 30, 0, TimeSpan.FromHours(2))));
        }

        void Validate_WhenNodeShutdown_ShouldAllowOnlyOneNodeAsLastAction(string[] nodes, bool last, bool allowed)
        {
            ActionStepDto shutdown = new() { Kind = ActionStepKind.NodeShutdown }, refresh = new() { Kind = ActionStepKind.NodeRefreshPackages };
            var request = Valid() with { TargetKind = PlanTargetKind.Node, VmIds = [], NodeNames = nodes, Steps = last ? [refresh, shutdown] : [shutdown, refresh] };
            Assert.That(ActionScheduleRules.Validate(request, _Now), allowed ? Is.Null : Is.EqualTo(Messages.ActionPlanner_Validation_ShutdownAlone));
        }

        void Validate_WhenMonthlyDayOutOfRange_ShouldRefuse() =>
            Assert.That(ActionScheduleRules.Validate(Valid() with
            {
                When = new ActionScheduleWhen { Repeat = ActionRepeat.Monthly, Time = new TimeOnly(1, 0), DayOfMonth = 32 }
            }, _Now), Is.EqualTo(Messages.ActionPlanner_Validation_DayOfMonth));

        void State_WhenOnceStartedWithSuccess_ShouldBeDone() =>
            Assert.That(ActionScheduleRules.State(new ActionScheduleDto
            {
                Active = false, LastOutcome = ActionRunOutcome.Started, When = new ActionScheduleWhen { Repeat = ActionRepeat.Once }
            }), Is.EqualTo(ActionScheduleState.Done));

        void State_WhenRepeatedPausedAfterAPass_ShouldBePausedNotDone() =>
            Assert.That(ActionScheduleRules.State(new ActionScheduleDto
            {
                Active = false, NextRunAt = null, LastOutcome = ActionRunOutcome.Started, When = new ActionScheduleWhen { Repeat = ActionRepeat.Daily }
            }), Is.EqualTo(ActionScheduleState.Paused));

        void State_WhenRepeatedPausedAfterARefusal_ShouldBePausedNotRefused() =>
            Assert.That(ActionScheduleRules.State(new ActionScheduleDto
            {
                Active = false, LastOutcome = ActionRunOutcome.Refused, When = new ActionScheduleWhen { Repeat = ActionRepeat.Weekly }
            }), Is.EqualTo(ActionScheduleState.Paused));

        void Next_WhenOnceInFuture_ShouldReturnIt()
        {
            var at = _Now.AddHours(2);
            Assert.That(ActionScheduleRules.Next(new ActionScheduleWhen { RunAt = at }, _Now, _Paris), Is.EqualTo(at));
        }

        void Next_WhenDailyHourPassedToday_ShouldReturnTomorrow()
        {
            var next = ActionScheduleRules.Next(new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(9, 0) }, _Now, _Paris);
            Assert.That(next, Is.EqualTo(new DateTimeOffset(2026, 10, 26, 9, 0, 0, TimeSpan.FromHours(1))));
        }

        void Next_WhenDailyHourLaterToday_ShouldReturnToday()
        {
            var next = ActionScheduleRules.Next(new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(23, 30) }, _Now, _Paris);
            Assert.That(next, Is.EqualTo(new DateTimeOffset(2026, 10, 25, 23, 30, 0, TimeSpan.FromHours(1))));
        }

        void Next_WhenWeekly_ShouldReturnNextChosenDay()
        {
            var when = new ActionScheduleWhen { Repeat = ActionRepeat.Weekly, Time = new TimeOnly(22, 0), Days = [DayOfWeek.Tuesday, DayOfWeek.Thursday] };
            Assert.That(ActionScheduleRules.Next(when, _Now, _Paris), Is.EqualTo(new DateTimeOffset(2026, 10, 27, 22, 0, 0, TimeSpan.FromHours(1))));
        }

        void AfterRun_WhenDaily_ShouldReturnNextDay()
        {
            var when = new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(10, 0) };
            Assert.That(ActionScheduleRules.AfterRun(when, _Now, _Now.AddMinutes(1), _Paris), Is.EqualTo(_Now.AddDays(1)));
        }

        void AfterRun_WhenLateSeveralDays_ShouldSkipMissedOccurrences()
        {
            var when = new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(10, 0) };
            Assert.That(ActionScheduleRules.AfterRun(when, _Now, _Now.AddDays(3).AddMinutes(5), _Paris), Is.EqualTo(_Now.AddDays(4)));
        }

        void Occurrences_WhenMaxReached_ShouldStop()
        {
            var when = new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(10, 0) };
            Assert.That(ActionScheduleRules.Occurrences(when, _Now, _Now.AddDays(30), _Paris, 5), Has.Count.EqualTo(5));
        }

        void Validate_WhenDeleteSnapshotBeforeSnapshot_ShouldRefuse()
        {
            var request = Valid() with { Steps = [new ActionStepDto { Kind = ActionStepKind.DeleteSnapshot }, new ActionStepDto { Kind = ActionStepKind.Snapshot }] };
            Assert.That(ActionScheduleRules.Validate(request, _Now), Is.EqualTo(Messages.ActionPlanner_Validation_DeleteWithoutSnapshot));
        }

        void Validate_WhenTheNameHoldsHiddenControls_ShouldRefuseThemButKeepJoiners()
        {
            foreach (var hidden in new[] { "Nuit \u202Elrt", "Nuit \u200Bx", "Nuit \u2066x", "Nuit \tx", "Nuit \u200Ex" })
                Assert.That(ActionScheduleRules.Validate(Valid() with { Name = hidden }, _Now), Is.EqualTo(Messages.ActionPlanner_Validation_Name), hidden);
            foreach (var fine in new[] { "日本語 🚀", "👨\u200D👩\u200D👧 famille", "می\u200Cخواهم" })
                Assert.That(ActionScheduleRules.Validate(Valid() with { Name = fine }, _Now), Is.Null, fine);
        }

        void Validate_WhenMigrateWithoutNode_ShouldRefuse() =>
            Assert.That(ActionScheduleRules.Validate(Valid() with { Steps = [new ActionStepDto { Kind = ActionStepKind.Migrate }] }, _Now),
                Is.EqualTo(Messages.ActionPlanner_Validation_MigrateNode));

        void Validate_WhenBackupWithoutStorage_ShouldRefuse() =>
            Assert.That(ActionScheduleRules.Validate(Valid() with { Steps = [new ActionStepDto { Kind = ActionStepKind.Backup }] }, _Now),
                Is.EqualTo(Messages.ActionPlanner_Validation_BackupStorage));

        void Validate_WhenOnceInPast_ShouldRefuse() =>
            Assert.That(ActionScheduleRules.Validate(Valid() with { When = new ActionScheduleWhen { RunAt = _Now.AddMinutes(-5) } }, _Now),
                Is.EqualTo(Messages.ActionPlanner_Validation_PastDate));

        void Validate_WhenWeeklyWithoutDays_ShouldRefuse() =>
            Assert.That(ActionScheduleRules.Validate(Valid() with { When = new ActionScheduleWhen { Repeat = ActionRepeat.Weekly, Time = new TimeOnly(1, 0) } }, _Now),
                Is.EqualTo(Messages.ActionPlanner_Validation_Days));

        void Validate_WhenRepeatWithoutTime_ShouldRefuse() =>
            Assert.That(ActionScheduleRules.Validate(Valid() with { When = new ActionScheduleWhen { Repeat = ActionRepeat.Daily } }, _Now),
                Is.EqualTo(Messages.ActionPlanner_Validation_Time));

        void Validate_WhenFixedSnapshotNameRepeatedWithoutDelete_ShouldAccept() =>
            Assert.That(ActionScheduleRules.Validate(Valid() with { Steps = [new ActionStepDto { Kind = ActionStepKind.Snapshot, SnapshotName = "avant-patch" }] }, _Now),
                Is.Null, "le nom sera daté à chaque passage");

        void Validate_WhenTooManySteps_ShouldRefuseWithTheLimit() =>
            Assert.That(ActionScheduleRules.Validate(Valid(), _Now, maxSteps: 2), Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture,
                Messages.ActionPlanner_Validation_TooManySteps, 2)));

        void Validate_WhenTooManyVms_ShouldRefuseWithTheLimit() =>
            Assert.That(ActionScheduleRules.Validate(Valid() with { VmIds = [101, 102, 103] }, _Now, maxVms: 2),
                Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.ActionPlanner_Validation_TooManyVms, 2)));

        void Next_WhenOncePassed_ShouldReturnNull() =>
            Assert.That(ActionScheduleRules.Next(new ActionScheduleWhen { RunAt = _Now.AddMinutes(-1) }, _Now, _Paris), Is.Null);

        void Next_WhenWeeklyWithoutDays_ShouldReturnNull() =>
            Assert.That(ActionScheduleRules.Next(new ActionScheduleWhen { Repeat = ActionRepeat.Weekly, Time = new TimeOnly(1, 0) }, _Now, _Paris), Is.Null);

        void AfterRun_WhenOnce_ShouldReturnNull() =>
            Assert.That(ActionScheduleRules.AfterRun(new ActionScheduleWhen { RunAt = _Now }, _Now, _Now, _Paris), Is.Null);

        void Validate_WhenNoVm_ShouldRefuse() =>
            Assert.That(ActionScheduleRules.Validate(Valid() with { VmIds = [] }, _Now), Is.EqualTo(Messages.ActionPlanner_Validation_NoVm));

        void Validate_WhenNoStep_ShouldRefuse() =>
            Assert.That(ActionScheduleRules.Validate(Valid() with { Steps = [] }, _Now), Is.EqualTo(Messages.ActionPlanner_Validation_NoStep));

        void Validate_WhenNoName_ShouldRefuse() =>
            Assert.That(ActionScheduleRules.Validate(Valid() with { Name = " " }, _Now), Is.EqualTo(Messages.ActionPlanner_Validation_Name));

        void SnapshotName_WhenDated_ShouldSuffixTheScheduledTime() =>
            Assert.That(ActionScheduleRules.SnapshotName(" avant-patch ", _Now, _Paris, dated: true), Is.EqualTo("avant-patch-20261025-1000"));

        void SnapshotName_WhenEmpty_ShouldUseScheduledTime() =>
            Assert.That(ActionScheduleRules.SnapshotName(null, _Now, _Paris), Is.EqualTo("planif_20261025_1000"));

        void Validate_WhenBackupUncoveredWithoutStorage_ShouldAskForIt() =>
            Assert.That(ActionScheduleRules.Validate(Valid() with { TargetKind = PlanTargetKind.Datacenter, TargetId = "dc1", VmIds = [], Steps = [new ActionStepDto { Kind = ActionStepKind.BackupUncovered }] }, _Now),
                Is.EqualTo(Messages.ActionPlanner_Validation_BackupStorage));

        void FutureFrom_WhenRangeStartsInThePast_ShouldStartNow() =>
            Assert.That(ActionScheduleRules.FutureFrom(_Now.AddDays(-7), _Now), Is.EqualTo(_Now));

        void FutureFrom_WhenRangeStartsInTheFuture_ShouldKeepTheRange() =>
            Assert.That(ActionScheduleRules.FutureFrom(_Now.AddDays(1), _Now), Is.EqualTo(_Now.AddDays(1)));

        void RunRetentionLimit_WhenDaysGiven_ShouldGoBackThatManyDays() =>
            Assert.That(ActionScheduleRules.RunRetentionLimit(_Now, 90), Is.EqualTo(_Now.AddDays(-90)));

        void RunRetentionLimit_WhenZeroDays_ShouldKeepAtLeastOneDay() =>
            Assert.That(ActionScheduleRules.RunRetentionLimit(_Now, 0), Is.EqualTo(_Now.AddDays(-1)));

        void Validate_WhenValid_ShouldReturnNull() => Assert.That(ActionScheduleRules.Validate(Valid(), _Now), Is.Null);
    }
}

/// <summary>A run whose job is "Partial failures" (Warning) is never presented as a failure.</summary>
[TestFixture]
public sealed class ActionPassageStateTests
{
    [TestCase(JobState.Warning, ActionPassageState.Warning)]
    [TestCase(JobState.Error, ActionPassageState.Failed)]
    [TestCase(JobState.Ok, ActionPassageState.Succeeded)]
    [TestCase(JobState.Running, ActionPassageState.Running)]
    [TestCase(JobState.Interrupted, ActionPassageState.Interrupted)]
    [TestCase(JobState.Cancelled, ActionPassageState.Interrupted)]
    [TestCase(JobState.Skipped, ActionPassageState.Interrupted)]
    [TestCase(JobState.Waiting, ActionPassageState.Waiting)]
    public void PassageState_WhenAJobStateIsKnown_ShouldNotConfuseWarningWithFailure(JobState job, ActionPassageState expected) =>
        Assert.That(ActionScheduleRules.PassageState(new ActionAgendaItemDto { Outcome = ActionRunOutcome.Started, JobState = job }), Is.EqualTo(expected));

    [Test]
    public void PassageState_WhenRefusedOrNotRunYet_ShouldBeRefusedOrPlanned()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ActionScheduleRules.PassageState(new ActionAgendaItemDto { Outcome = ActionRunOutcome.Refused }), Is.EqualTo(ActionPassageState.Refused));
            Assert.That(ActionScheduleRules.PassageState(new ActionAgendaItemDto()), Is.EqualTo(ActionPassageState.Planned));
        });
    }
}
