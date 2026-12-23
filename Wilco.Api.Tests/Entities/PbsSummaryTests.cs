using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Figures of the PBS pages: cumulated usage, closest saturation, failures (jobs and GC), snapshots, token state.</summary>
[TestFixture]
public sealed class PbsSummaryTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 4, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("MissingPrivilegesAndTokenState_WhenDiagnosed_ShouldNameWhatIsMissing", MissingPrivilegesAndTokenState_WhenDiagnosed_ShouldNameWhatIsMissing),
            ("Failures_WhenJobsAndGcFail_ShouldListEachFailureOnceServerByServer", Failures_WhenJobsAndGcFail_ShouldListEachFailureOnceServerByServer),
            ("""Warned_WhenPbsWritesWarnings_ShouldBeOrangeNotAFailure ("WARNINGS: 2", false, true)""", () => Warned_WhenPbsWritesWarnings_ShouldBeOrangeNotAFailure("WARNINGS: 2", false, true)),
            ("""Warned_WhenPbsWritesWarnings_ShouldBeOrangeNotAFailure ("OK", false, false)""", () => Warned_WhenPbsWritesWarnings_ShouldBeOrangeNotAFailure("OK", false, false)),
            ("""Warned_WhenPbsWritesWarnings_ShouldBeOrangeNotAFailure ("TASK ERROR: no space left on device", true, false)""", () => Warned_WhenPbsWritesWarnings_ShouldBeOrangeNotAFailure("TASK ERROR: no space left on device", true, false)),
            ("Warned_WhenPbsWritesWarnings_ShouldBeOrangeNotAFailure (null, false, false)", () => Warned_WhenPbsWritesWarnings_ShouldBeOrangeNotAFailure(null, false, false)),
            ("JobLabel_WhenJobTargetsADatacenterNamespace_ShouldNameTheDatacenter", JobLabel_WhenJobTargetsADatacenterNamespace_ShouldNameTheDatacenter),
            ("DaysToFull_WhenEstimatedDateIsAhead_ShouldMatchTheListCountAndIgnoreHistory", DaysToFull_WhenEstimatedDateIsAhead_ShouldMatchTheListCountAndIgnoreHistory),
            ("NeedsAttention_WhenGcFailsOrSaturationIsNearOrReadFails_ShouldBeTrue", NeedsAttention_WhenGcFailsOrSaturationIsNearOrReadFails_ShouldBeTrue),
            ("NightsLeft_WhenUsageShrinksOrHistoryTooShort_ShouldBeNull", NightsLeft_WhenUsageShrinksOrHistoryTooShort_ShouldBeNull),
            ("DaysToFull_WhenNoDateAheadOrNoHistory_ShouldFallBackToNightsOrBeNull", DaysToFull_WhenNoDateAheadOrNoHistory_ShouldFallBackToNightsOrBeNull),
            ("FailedTasks_WhenRecentTasksRead_ShouldKeepOnlyTasksInErrorForTileAndLink", FailedTasks_WhenRecentTasksRead_ShouldKeepOnlyTasksInErrorForTileAndLink),
            ("DaysUntil_WhenDateIsAheadOrPast_ShouldCountWholeDaysAndNeverGoNegative", DaysUntil_WhenDateIsAheadOrPast_ShouldCountWholeDaysAndNeverGoNegative),
            ("Snapshots_WhenCountersAreRead_ShouldSumThemAndIgnoreUnreadStores", Snapshots_WhenCountersAreRead_ShouldSumThemAndIgnoreUnreadStores),
            ("NightsLeft_WhenMinimumHistoryIsRaised_ShouldWaitForLongerHistory", NightsLeft_WhenMinimumHistoryIsRaised_ShouldWaitForLongerHistory),
            ("NextSaturation_WhenSeveralServers_ShouldGiveTheEarliestOfTheReachableOnes", NextSaturation_WhenSeveralServers_ShouldGiveTheEarliestOfTheReachableOnes),
            ("Capacity_WhenSomeStoresAreUnreadable_ShouldSumOnlyTheReadableOnes", Capacity_WhenSomeStoresAreUnreadable_ShouldSumOnlyTheReadableOnes),
            ("Failures_WhenJobsAreUnreadableOrServerIsDown_ShouldCountNoJob", Failures_WhenJobsAreUnreadableOrServerIsDown_ShouldCountNoJob),
            ("NightsLeft_WhenUsageGrowsSteadily_ShouldDivideFreeSpaceByDailyGrowth", NightsLeft_WhenUsageGrowsSteadily_ShouldDivideFreeSpaceByDailyGrowth),
            ("Capacity_WhenNoStoreIsReadable_ShouldBeNullRatherThanZero", Capacity_WhenNoStoreIsReadable_ShouldBeNullRatherThanZero),
            ("""GcFailed_WhenLastGcStatus_ShouldTellAFailure ("OK", false)""", () => GcFailed_WhenLastGcStatus_ShouldTellAFailure("OK", false)),
            ("""GcFailed_WhenLastGcStatus_ShouldTellAFailure ("ok", false)""", () => GcFailed_WhenLastGcStatus_ShouldTellAFailure("ok", false)),
            ("""GcFailed_WhenLastGcStatus_ShouldTellAFailure ("running", false)""", () => GcFailed_WhenLastGcStatus_ShouldTellAFailure("running", false)),
            ("""GcFailed_WhenLastGcStatus_ShouldTellAFailure ("TASK ERROR: no space left on device", true)""", () => GcFailed_WhenLastGcStatus_ShouldTellAFailure("TASK ERROR: no space left on device", true)),
            ("GcFailed_WhenLastGcStatus_ShouldTellAFailure (null, false)", () => GcFailed_WhenLastGcStatus_ShouldTellAFailure(null, false)),
            ("""GcFailed_WhenLastGcStatus_ShouldTellAFailure ("", false)""", () => GcFailed_WhenLastGcStatus_ShouldTellAFailure("", false)),
            ("SaturatesSoon_WhenEstimateIsBeforeTheThreshold_ShouldBeTrue (10, 30, true)", () => SaturatesSoon_WhenEstimateIsBeforeTheThreshold_ShouldBeTrue(10, 30, true)),
            ("SaturatesSoon_WhenEstimateIsBeforeTheThreshold_ShouldBeTrue (29, 30, true)", () => SaturatesSoon_WhenEstimateIsBeforeTheThreshold_ShouldBeTrue(29, 30, true)),
            ("SaturatesSoon_WhenEstimateIsBeforeTheThreshold_ShouldBeTrue (31, 30, false)", () => SaturatesSoon_WhenEstimateIsBeforeTheThreshold_ShouldBeTrue(31, 30, false)),
            ("SaturatesSoon_WhenEstimateIsBeforeTheThreshold_ShouldBeTrue (-2, 30, false)", () => SaturatesSoon_WhenEstimateIsBeforeTheThreshold_ShouldBeTrue(-2, 30, false)),
            ("FullSoonDays_WhenEstimateFallsUnderTheThreshold_ShouldGiveTheDaysLeftAndNothingWhenPast (10, 14, 10)", () => FullSoonDays_WhenEstimateFallsUnderTheThreshold_ShouldGiveTheDaysLeftAndNothingWhenPast(10, 14, 10)),
            ("FullSoonDays_WhenEstimateFallsUnderTheThreshold_ShouldGiveTheDaysLeftAndNothingWhenPast (13, 14, 13)", () => FullSoonDays_WhenEstimateFallsUnderTheThreshold_ShouldGiveTheDaysLeftAndNothingWhenPast(13, 14, 13)),
            ("FullSoonDays_WhenEstimateFallsUnderTheThreshold_ShouldGiveTheDaysLeftAndNothingWhenPast (15, 14, null)", () => FullSoonDays_WhenEstimateFallsUnderTheThreshold_ShouldGiveTheDaysLeftAndNothingWhenPast(15, 14, null)),
            ("FullSoonDays_WhenEstimateFallsUnderTheThreshold_ShouldGiveTheDaysLeftAndNothingWhenPast (-2, 14, null)", () => FullSoonDays_WhenEstimateFallsUnderTheThreshold_ShouldGiveTheDaysLeftAndNothingWhenPast(-2, 14, null)),
            ("NextSaturation_WhenEstimateIsPast_ShouldBeIgnored", NextSaturation_WhenEstimateIsPast_ShouldBeIgnored),
            ("NeedsAttention_WhenEstimateIsPast_ShouldBeFalse", NeedsAttention_WhenEstimateIsPast_ShouldBeFalse),
            ("UptimeDays_WhenSeconds_ShouldGiveWholeDaysFromOneDay (3_456_000, 40)", () => UptimeDays_WhenSeconds_ShouldGiveWholeDaysFromOneDay(3_456_000, 40)),
            ("UptimeDays_WhenSeconds_ShouldGiveWholeDaysFromOneDay (86_400, 1)", () => UptimeDays_WhenSeconds_ShouldGiveWholeDaysFromOneDay(86_400, 1)),
            ("UptimeDays_WhenSeconds_ShouldGiveWholeDaysFromOneDay (86_399, null)", () => UptimeDays_WhenSeconds_ShouldGiveWholeDaysFromOneDay(86_399, null)),
            ("UptimeDays_WhenSeconds_ShouldGiveWholeDaysFromOneDay (0, null)", () => UptimeDays_WhenSeconds_ShouldGiveWholeDaysFromOneDay(0, null)),
            ("FullSoonDays_WhenNoEstimate_ShouldBeNull", FullSoonDays_WhenNoEstimate_ShouldBeNull),
            ("SaturatesSoon_WhenNoEstimate_ShouldBeFalse", SaturatesSoon_WhenNoEstimate_ShouldBeFalse),
            ("NextSaturation_WhenNoEstimate_ShouldBeNull", NextSaturation_WhenNoEstimate_ShouldBeNull));

        void MissingPrivilegesAndTokenState_WhenDiagnosed_ShouldNameWhatIsMissing()
        {
            var missing = Access(true, Check("Datastore.Audit", false, false), Check("Datastore.Audit", false, false), Check("Sys.Audit", true, false),
                Check("Datastore.Modify", false, true));
            var complete = Access(true, Check("Datastore.Audit", true, false), Check("Datastore.Modify", false, true));
            var unverified = Access(false, Check("Datastore.Audit", false, false));

            Assert.Multiple(() =>
            {
                Assert.That(PbsSummary.MissingPrivileges(missing), Is.EqualTo(new[] { "Datastore.Audit" }));
                Assert.That(PbsSummary.MissingPrivileges(complete), Is.Empty);
                Assert.That(PbsSummary.MissingPrivileges(null), Is.Empty);
                Assert.That(PbsSummary.TokenState(missing), Is.EqualTo(PbsTokenState.Missing));
                Assert.That(PbsSummary.TokenState(complete), Is.EqualTo(PbsTokenState.Complete));
                Assert.That(PbsSummary.TokenState(unverified), Is.EqualTo(PbsTokenState.Unverified));
                Assert.That(PbsSummary.TokenState(null), Is.EqualTo(PbsTokenState.Unknown));
            });
        }

        void Failures_WhenJobsAndGcFail_ShouldListEachFailureOnceServerByServer()
        {
            var paris = Server("pbs-paris",
                [Store("archive") with { LastGcStatus = "TASK ERROR: no space left on device" }, Store("backup") with { LastGcStatus = "OK" }],
                [
                    Job("s-offsite", "sync", "TASK ERROR: remote 'offsite' unreachable"), Job("v-weekly", "verify", "OK"),
                    Job("archive", "gc", "TASK ERROR: no space left on device") with { Store = "archive" }
                ]);
            var lyon = Server("pbs-lyon", [Store("labo")], [Job("labo", "gc", "TASK ERROR: lock") with { Store = "labo" }]);

            var failures = PbsSummary.Failures([paris, lyon]);

            Assert.That(failures, Is.EqualTo(new[]
            {
                new PbsFailure("pbs-paris", PbsFailureKind.Job, "s-offsite", "sync", "TASK ERROR: remote 'offsite' unreachable"),
                new PbsFailure("pbs-paris", PbsFailureKind.GarbageCollection, "archive", null, "TASK ERROR: no space left on device"),
                new PbsFailure("pbs-lyon", PbsFailureKind.GarbageCollection, "labo", "gc", "TASK ERROR: lock")
            }));
        }

        void Warned_WhenPbsWritesWarnings_ShouldBeOrangeNotAFailure(string? state, bool failed, bool warned)
        {
            // "WARNINGS: n": run succeeded with warnings (jobs, GC, Backups report, Health), it used to count as a failure.
            var job = new PbsJobDto { Id = "v1", Type = "verify", LastRunState = state };
            var store = Store("archive") with { LastGcStatus = state };
            var run = new BackupPbsJobRunDto("pbs1", "pbs1", "verify", "v1", _Now, PbsJobDto.IsFailure(state), PbsJobDto.IsWarning(state));
            var cell = BackupsReportRules.PbsRows([run], [DateOnly.FromDateTime(_Now.UtcDateTime)], TimeZoneInfo.Utc).Single().Cells.Single();

            Assert.Multiple(() =>
            {
                Assert.That((job.Failed, job.Warned), Is.EqualTo((failed, warned)));
                Assert.That((PbsSummary.GcFailed(store), PbsSummary.GcWarned(store)), Is.EqualTo((failed, warned)));
                Assert.That(cell.State, Is.EqualTo(failed ? BackupDayState.Failed : warned ? BackupDayState.Warning : BackupDayState.Ok));
                Assert.That(PbsSummary.Failures([Server("pbs1", [], [job])]), failed ? Is.Not.Empty : Is.Empty);
            });
        }

        void JobLabel_WhenJobTargetsADatacenterNamespace_ShouldNameTheDatacenter()
        {
            var writers = new[] { new PbsWriterDto { DatacenterId = "p", DatacenterName = "Paris DC1", Storage = "pbs", Datastore = "backups", Namespace = "pve-paris" } };

            Assert.Multiple(() =>
            {
                Assert.That(PbsSummary.JobLabel(new PbsJobDto { Id = "p-pve-paris", Type = "prune", Store = "backups", Namespace = "pve-paris" }, writers),
                    Is.EqualTo("Purge · Paris DC1"));
                Assert.That(PbsSummary.JobLabel(new PbsJobDto { Id = "p-pve-lyon", Type = "prune", Store = "backups", Namespace = "pve-lyon" }, writers),
                    Is.EqualTo("Purge · pve-lyon"));
                Assert.That(PbsSummary.JobLabel(new PbsJobDto { Id = "v-archive", Type = "verify", Store = "archive" }, writers), Is.EqualTo("Vérification · archive"));
                Assert.That(PbsSummary.JobLabel(new PbsJobDto { Id = "p-root", Type = "prune", Store = "backups", Namespace = "" }, writers),
                    Is.EqualTo("Purge · backups (racine)"));
            });
        }

        void DaysToFull_WhenEstimatedDateIsAhead_ShouldMatchTheListCountAndIgnoreHistory()
        {
            // Same date as the list (DaysUntil): 139 d, never the 74 nights of the history (10 bytes per day, 740 bytes free).
            var full = _Now.AddDays(139).AddHours(3);
            var points = Usage((0, 100), (15, 250), (30, 400));

            Assert.Multiple(() =>
            {
                Assert.That(PbsSummary.DaysToFull(full, points, 740, 2, _Now), Is.EqualTo(139));
                Assert.That(PbsSummary.DaysToFull(full, points, 740, 2, _Now), Is.EqualTo(PbsSummary.DaysUntil(full, _Now)));
            });
        }

        void NeedsAttention_WhenGcFailsOrSaturationIsNearOrReadFails_ShouldBeTrue()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsSummary.NeedsAttention(Store("a") with { LastGcStatus = "TASK ERROR" }, _Now, 30), Is.True);
                Assert.That(PbsSummary.NeedsAttention(Store("a") with { EstimatedFull = _Now.AddDays(10) }, _Now, 30), Is.True);
                Assert.That(PbsSummary.NeedsAttention(Store("a") with { Error = "timeout" }, _Now, 30), Is.True);
                Assert.That(PbsSummary.NeedsAttention(Store("a") with { LastGcStatus = "OK", EstimatedFull = _Now.AddDays(200) }, _Now, 30), Is.False);
            });
        }

        void NightsLeft_WhenUsageShrinksOrHistoryTooShort_ShouldBeNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsSummary.NightsLeft(Usage((0, 400), (30, 100)), 250, 2), Is.Null);
                Assert.That(PbsSummary.NightsLeft(Usage((0, 100), (1, 150)), 250, 2), Is.Null);
                Assert.That(PbsSummary.NightsLeft(Usage((0, 100)), 250, 2), Is.Null);
                Assert.That(PbsSummary.NightsLeft([], 250, 2), Is.Null);
            });
        }

        void DaysToFull_WhenNoDateAheadOrNoHistory_ShouldFallBackToNightsOrBeNull()
        {
            var points = Usage((0, 100), (15, 250), (30, 400));

            Assert.Multiple(() =>
            {
                Assert.That(PbsSummary.DaysToFull(null, points, 250, 2, _Now), Is.EqualTo(25));
                Assert.That(PbsSummary.DaysToFull(_Now.AddDays(-3), points, 250, 2, _Now), Is.EqualTo(25));
                Assert.That(PbsSummary.DaysToFull(null, [], 250, 2, _Now), Is.Null);
            });
        }

        void FailedTasks_WhenRecentTasksRead_ShouldKeepOnlyTasksInErrorForTileAndLink()
        {
            // "0 failed tasks" tile (jobs) under "Recent tasks · 1 in error" (tasks): a single source.
            TaskDto Task(string upid, TaskState state) => new()
            {
                Upid = upid, DatacenterId = "pbs1", DatacenterName = "pbs1", Node = "localhost", Type = "garbage_collection", State = state, StartedAt = _Now
            };

            var failed = PbsSummary.FailedTasks([Task("UPID:1", TaskState.Error), Task("UPID:2", TaskState.Warning), Task("UPID:3", TaskState.Ok), Task("UPID:4", TaskState.Running)]);

            Assert.That(failed.Select(t => t.Upid), Is.EqualTo(new[] { "UPID:1" }));
        }

        void DaysUntil_WhenDateIsAheadOrPast_ShouldCountWholeDaysAndNeverGoNegative()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsSummary.DaysUntil(_Now.AddDays(19).AddHours(5), _Now), Is.EqualTo(19));
                Assert.That(PbsSummary.DaysUntil(_Now.AddHours(5), _Now), Is.Zero);
                Assert.That(PbsSummary.DaysUntil(_Now.AddDays(-3), _Now), Is.Zero);
            });
        }

        void Snapshots_WhenCountersAreRead_ShouldSumThemAndIgnoreUnreadStores()
        {
            var stores = new[] { Store("archive") with { SnapshotCount = 96, GroupCount = 4 }, Store("backup") with { SnapshotCount = 512, GroupCount = 38 }, Store("ns") };

            Assert.Multiple(() =>
            {
                Assert.That(PbsSummary.Snapshots(stores), Is.EqualTo((608, 42)));
                Assert.That(PbsSummary.Snapshots([Store("ns")]), Is.Null);
            });
        }

        void NightsLeft_WhenMinimumHistoryIsRaised_ShouldWaitForLongerHistory()
        {
            var points = Usage((0, 100), (3, 130));

            Assert.Multiple(() =>
            {
                Assert.That(PbsSummary.NightsLeft(points, 250, 2), Is.EqualTo(25));
                Assert.That(PbsSummary.NightsLeft(points, 250, 7), Is.Null);
            });
        }

        void NextSaturation_WhenSeveralServers_ShouldGiveTheEarliestOfTheReachableOnes()
        {
            var paris = Server("pbs-paris", [Store("backup") with { EstimatedFull = _Now.AddDays(240) }, Store("archive") with { EstimatedFull = _Now.AddDays(19) }]);
            var lyon = Server("pbs-lyon", [Store("labo") with { EstimatedFull = _Now.AddDays(800) }]);
            var down = Server("pbs-metz", [Store("old") with { EstimatedFull = _Now.AddDays(1) }]) with { Reachable = false };

            Assert.That(PbsSummary.NextSaturation([lyon, down, paris], _Now), Is.EqualTo(new PbsSaturation("pbs-paris", "archive", _Now.AddDays(19))));
        }

        void Capacity_WhenSomeStoresAreUnreadable_ShouldSumOnlyTheReadableOnes()
        {
            var capacity = PbsSummary.Capacity([Store("backup", used: 9, total: 16), Store("archive", used: 29, total: 32), Store("ns", used: 0, total: 0, readable: false)]);

            Assert.That(capacity, Is.EqualTo(new PbsCapacity(38, 48)));
            Assert.That(capacity!.Fraction, Is.EqualTo(38d / 48).Within(1e-9));
        }

        void Failures_WhenJobsAreUnreadableOrServerIsDown_ShouldCountNoJob()
        {
            var hidden = Server("pbs-metz", [], [Job("s-offsite", "sync", "TASK ERROR")]) with { JobsReadable = false };
            var down = Server("pbs-old", [Store("x") with { LastGcStatus = "TASK ERROR" }], [Job("p", "prune", "TASK ERROR")]) with { Reachable = false };

            Assert.That(PbsSummary.Failures([hidden, down]), Is.Empty);
        }

        void NightsLeft_WhenUsageGrowsSteadily_ShouldDivideFreeSpaceByDailyGrowth()
        {
            // 10 bytes per day for 30 days, 250 bytes free: 25 nights.
            Assert.That(PbsSummary.NightsLeft(Usage((0, 100), (15, 250), (30, 400)), 250, 2), Is.EqualTo(25));
        }

        void Capacity_WhenNoStoreIsReadable_ShouldBeNullRatherThanZero() =>
            Assert.That(PbsSummary.Capacity([Store("ns", used: 0, total: 0, readable: false)]), Is.Null);

        void GcFailed_WhenLastGcStatus_ShouldTellAFailure(string? status, bool failed) =>
            Assert.That(PbsSummary.GcFailed(Store("archive") with { LastGcStatus = status }), Is.EqualTo(failed));

        void SaturatesSoon_WhenEstimateIsBeforeTheThreshold_ShouldBeTrue(int inDays, long threshold, bool expected) =>
            Assert.That(PbsSummary.SaturatesSoon(_Now.AddDays(inDays), _Now, threshold), Is.EqualTo(expected));

        void FullSoonDays_WhenEstimateFallsUnderTheThreshold_ShouldGiveTheDaysLeftAndNothingWhenPast(int inDays, long threshold, int? expected) =>
            Assert.That(PbsSummary.FullSoonDays(_Now.AddDays(inDays), _Now, threshold), Is.EqualTo(expected));

        void NextSaturation_WhenEstimateIsPast_ShouldBeIgnored() =>
            Assert.That(PbsSummary.NextSaturation([Server("pbs-lyon", [Store("labo") with { EstimatedFull = _Now.AddDays(-5) }])], _Now), Is.Null);

        void NeedsAttention_WhenEstimateIsPast_ShouldBeFalse() =>
            Assert.That(PbsSummary.NeedsAttention(Store("labo") with { EstimatedFull = _Now.AddDays(-5) }, _Now, 30), Is.False);

        void UptimeDays_WhenSeconds_ShouldGiveWholeDaysFromOneDay(long seconds, int? expected) =>
            Assert.That(PbsSummary.UptimeDays(seconds), Is.EqualTo(expected));

        void FullSoonDays_WhenNoEstimate_ShouldBeNull() => Assert.That(PbsSummary.FullSoonDays(null, _Now, 14), Is.Null);

        void SaturatesSoon_WhenNoEstimate_ShouldBeFalse() => Assert.That(PbsSummary.SaturatesSoon(null, _Now, 30), Is.False);

        void NextSaturation_WhenNoEstimate_ShouldBeNull() => Assert.That(PbsSummary.NextSaturation([Server("pbs-lyon", [Store("labo")])], _Now), Is.Null);
    }

    private static PbsDatastoreDto Store(string name, long used = 1, long total = 2, bool readable = true) =>
        new() { Name = name, Used = used, Total = total, UsageReadable = readable };

    private static PbsJobDto Job(string id, string type, string? state) => new() { Id = id, Type = type, LastRunState = state };

    private static PbsOverviewDto Server(string name, IReadOnlyList<PbsDatastoreDto> stores, IReadOnlyList<PbsJobDto>? jobs = null) => new()
    {
        Server = new DatacenterDto { Id = name, Name = name, ApiUrl = $"https://{name}:8007", TokenId = "wilco@pbs!wilco" },
        Reachable = true,
        Datastores = stores,
        Jobs = jobs ?? []
    };

    private static PbsPrivilegeCheckDto Check(string privilege, bool granted, bool optional) =>
        new() { Function = privilege, Path = "/", Privilege = privilege, Granted = granted, Optional = optional };

    private static PbsAccessDto Access(bool read, params PbsPrivilegeCheckDto[] checks) =>
        new() { TokenId = "wilco@pbs!wilco", PermissionsRead = read, Checks = checks };

    private static List<PbsUsagePointDto> Usage(params (int Day, double Used)[] points) =>
        [.. points.Select(p => new PbsUsagePointDto(_Now.AddDays(p.Day), p.Used, 1000))];
}
