using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>PBS actions of Health (job, owner, GC): pure core, then diagnosis and application of each action.</summary>
[TestFixture]
public sealed class HealthFixesPbsTests
{
    private static HealthFixContext Context(string check, string? subject, bool auto = false) =>
        new(AppUser.System, "pbs1", new HealthFindingDto { Category = "c", Title = "t", Detail = "d", Check = check, Subject = subject }, auto);

    private static PbsOverviewDto Overview(IReadOnlyList<PbsJobDto>? jobs = null, params PbsDatastoreDto[] stores) => new()
    {
        Server = new DatacenterDto { Id = "pbs1", Name = "pbs", ApiUrl = "https://pbs:8007", TokenId = "t" }, Reachable = true, Jobs = jobs ?? [], Datastores = stores
    };

    private static PbsDatastoreDto Store(string name, double used, string? gc = "OK") => new() { Name = name, Total = 1000, Used = (long)(used * 1000), LastGcStatus = gc };

    private static (IPbsService Pbs, ISettingsService Settings) Services(PbsOverviewDto overview)
    {
        var pbs = Substitute.For<IPbsService>();
        pbs.GetOverviewAsync("pbs1", Arg.Any<AppUser>(), true, Arg.Any<CancellationToken>()).Returns(overview);
        pbs.RunJobAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(new OperationResult { Upid = "UPID:x" });
        pbs.GarbageCollectAsync(default!, default!, default!, default).ReturnsForAnyArgs(new OperationResult { Upid = "UPID:gc" });
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(HealthSettings.StorageCriticalPercent).Returns(95);
        return (pbs, settings);
    }

    [Test]
    public async Task Fixes_WhenThePbsDoesNotAnswer_ShouldSayItInsteadOfNothingLeftToFix()
    {
        var (pbs, settings) = Services(Overview() with { Reachable = false, Error = new ErrorDetail { Code = ApiErrorCodes.ProxmoxUnreachable, Message = "délai dépassé" } });

        var job = await Assert.ThrowsAsync<ApiException>(() => new PbsJobFix(pbs, settings).DiagnoseAsync(Context(HealthCheckIds.PbsJob, "verify/v1"), CancellationToken.None));
        var gc = await Assert.ThrowsAsync<ApiException>(() => new PbsGcFix(pbs, settings).DiagnoseAsync(Context(HealthCheckIds.PbsGc, "backups"), CancellationToken.None));

        Assert.That(new[] { job!.Message, gc!.Message }, Is.All.Contain("délai dépassé"));
        await pbs.DidNotReceiveWithAnyArgs().RunJobAsync(default!, default!, default!, default!, default);
    }

    [TestCase(true, true, true)]
    [TestCase(true, false, false)]
    [TestCase(false, false, true)]
    public async Task Job_WhenSyncAndAuto_ShouldRunOnlyWhenItRemovesNothing(bool listed, bool removes, bool refused)
    {
        var job = new PbsJobDto { Id = "s1", Type = "sync", Store = "archive", LastRunState = "TASK ERROR: connection refused" };
        var (pbs, settings) = Services(Overview([job], Store("archive", 0.5)));
        pbs.GetConfigAsync("pbs1", Arg.Any<CancellationToken>()).Returns(new PbsConfigDto
        {
            Jobs = listed ? [new PbsJobConfigDto { Id = "s1", Kind = PbsJobKind.Sync, Store = "archive", RemoveVanished = removes }] : []
        });

        await AssertSyncAsync(pbs, settings, refused);
    }

    [Test]
    public async Task Job_WhenSyncAndAutoButTheOptionIsUnread_ShouldNotRun()
    {
        var job = new PbsJobDto { Id = "s1", Type = "sync", Store = "archive", LastRunState = "TASK ERROR: connection refused" };
        var (unread, settings) = Services(Overview([job], Store("archive", 0.5)));
        unread.GetConfigAsync("pbs1", Arg.Any<CancellationToken>()).Returns(new PbsConfigDto { JobsError = "403" });
        var (silent, _) = Services(Overview([job], Store("archive", 0.5)));
        silent.GetConfigAsync("pbs1", Arg.Any<CancellationToken>()).Returns<PbsConfigDto>(_ => throw ApiException.InvalidState("délai dépassé"));

        await AssertSyncAsync(unread, settings, true);
        await AssertSyncAsync(silent, settings, true);
    }

    /// <summary>On its own: refused or run once; asked by a person, the sync always runs.</summary>
    private static async Task AssertSyncAsync(IPbsService pbs, ISettingsService settings, bool refused)
    {
        var fix = new PbsJobFix(pbs, settings);
        var alone = Context(HealthCheckIds.PbsJob, "sync/s1", auto: true);

        var diagnosis = await fix.DiagnoseAsync(alone, CancellationToken.None);
        if (refused)
            await Assert.ThrowsAsync<ApiException>(() => fix.ApplyAsync(alone, CancellationToken.None));
        else
            await fix.ApplyAsync(alone, CancellationToken.None);

        Assert.That(diagnosis.Blocker, refused ? Is.Not.Null : Is.Null);
        await pbs.Received(refused ? 0 : 1).RunJobAsync("pbs1", "sync", "s1", AppUser.System, Arg.Any<CancellationToken>());
        pbs.ClearReceivedCalls();
        await fix.ApplyAsync(Context(HealthCheckIds.PbsJob, "sync/s1"), CancellationToken.None);
        await pbs.Received(1).RunJobAsync("pbs1", "sync", "s1", AppUser.System, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("Owner_WhenGroupsHaveAnotherOwner_ShouldChangeOnlyThoseToTheExpectedOwner", Owner_WhenGroupsHaveAnotherOwner_ShouldChangeOnlyThoseToTheExpectedOwner),
            ("Job_WhenVerifyFailed_ShouldDiagnoseAndRunTheJobAgain", Job_WhenVerifyFailed_ShouldDiagnoseAndRunTheJobAgain),
            ("Job_WhenTheCauseIsDurable_ShouldNotRunItAgain", Job_WhenTheCauseIsDurable_ShouldNotRunItAgain),
            ("RunPathAndAudit_WhenEachType_ShouldUseThePbsRunCallAndItsCode", () => { RunPathAndAudit_WhenEachType_ShouldUseThePbsRunCallAndItsCode(); return Task.CompletedTask; }),
            ("Registry_WhenPbsChecks_ShouldPickTheseGesturesAndKeepPurgeExisting", () => { Registry_WhenPbsChecks_ShouldPickTheseGesturesAndKeepPurgeExisting(); return Task.CompletedTask; }),
            ("IsFull_WhenNoSpaceOrAboveCritical_ShouldBeTrue", () => { IsFull_WhenNoSpaceOrAboveCritical_ShouldBeTrue(); return Task.CompletedTask; }),
            ("Job_WhenTheDatastoreIsFull_ShouldBlockAndNotRun", Job_WhenTheDatastoreIsFull_ShouldBlockAndNotRun),
            ("Gc_WhenFailedBecauseFull_ShouldAskToPruneFirst", Gc_WhenFailedBecauseFull_ShouldAskToPruneFirst),
            ("Gc_WhenFailedWithRoom_ShouldRunTheGc", Gc_WhenFailedWithRoom_ShouldRunTheGc),
            ("Job_WhenPruneAndAuto_ShouldNeverRunOnItsOwn", Job_WhenPruneAndAuto_ShouldNeverRunOnItsOwn),
            ("Job_WhenTheJobPassedSince_ShouldSayFixedWithoutGesture", Job_WhenTheJobPassedSince_ShouldSayFixedWithoutGesture),
            ("""ParseJob_WhenTypeAndId_ShouldSplitOnTheFirstSlash ("verify/v-archive", "verify", "v-archive")""", () => { ParseJob_WhenTypeAndId_ShouldSplitOnTheFirstSlash("verify/v-archive", "verify", "v-archive"); return Task.CompletedTask; }),
            ("""ParseJob_WhenTypeAndId_ShouldSplitOnTheFirstSlash ("sync/s-offsite", "sync", "s-offsite")""", () => { ParseJob_WhenTypeAndId_ShouldSplitOnTheFirstSlash("sync/s-offsite", "sync", "s-offsite"); return Task.CompletedTask; }),
            ("""ParseJob_WhenTypeAndId_ShouldSplitOnTheFirstSlash ("prune/p-a/b", "prune", "p-a/b")""", () => { ParseJob_WhenTypeAndId_ShouldSplitOnTheFirstSlash("prune/p-a/b", "prune", "p-a/b"); return Task.CompletedTask; }),
            ("ParseJob_WhenUnreadable_ShouldBeNull (null)", () => { ParseJob_WhenUnreadable_ShouldBeNull(null); return Task.CompletedTask; }),
            ("""ParseJob_WhenUnreadable_ShouldBeNull ("verify")""", () => { ParseJob_WhenUnreadable_ShouldBeNull("verify"); return Task.CompletedTask; }),
            ("""ParseJob_WhenUnreadable_ShouldBeNull ("verify/")""", () => { ParseJob_WhenUnreadable_ShouldBeNull("verify/"); return Task.CompletedTask; }),
            ("""ParseJob_WhenUnreadable_ShouldBeNull ("other/x")""", () => { ParseJob_WhenUnreadable_ShouldBeNull("other/x"); return Task.CompletedTask; }));

        async Task Owner_WhenGroupsHaveAnotherOwner_ShouldChangeOnlyThoseToTheExpectedOwner()
        {
            var (pbs, settings) = Services(Overview());
            PbsOwnerAlertDto Alert() => new() { Owner = "root@pam", ExpectedOwner = "wilco@pbs!backup", ChangeOwnerCommand = "x" };
            pbs.GetContentAsync("pbs1", "backups", true, Arg.Any<CancellationToken>()).Returns(new PbsDatastoreContentDto
            {
                Store = "backups",
                Groups =
                [
                    new PbsGroupDto { BackupType = "vm", BackupId = "100", Namespace = "ns", OwnerAlert = Alert() },
                    new PbsGroupDto { BackupType = "vm", BackupId = "101" },
                    new PbsGroupDto { BackupType = "ct", BackupId = "200", OwnerAlert = Alert() }
                ]
            });
            pbs.RunGroupsAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(new JobDto { Id = "j", Tool = "t", Title = "t", DatacenterId = "pbs1", DatacenterName = "pbs", RequestedBy = "x" });
            var fix = new PbsOwnerFix(pbs, settings);

            var diagnosis = await fix.DiagnoseAsync(Context(HealthCheckIds.PbsOwner, "backups"), CancellationToken.None);
            var result = await fix.ApplyShownAsync(Context(HealthCheckIds.PbsOwner, "backups"));

            Assert.Multiple(() =>
            {
                Assert.That(diagnosis.Gesture, Is.EqualTo(Messages.PbsFix_Gesture_Owner));
                Assert.That(diagnosis.Cause, Does.Contain("wilco@pbs!backup"));
                Assert.That(fix.IsSafeAuto, Is.False);
                Assert.That(result.Job, Is.Not.Null);
            });
            await pbs.Received(1).RunGroupsAsync("pbs1", "backups", Arg.Is<PbsGroupsRequest>(r => r.Action == PbsGroupAction.ChangeOwner
                && r.Groups.Select(g => $"{g.Namespace}|{g.BackupType}/{g.BackupId}").SequenceEqual(new[] { "ns|vm/100", "|ct/200" })), AppUser.System, Arg.Any<CancellationToken>());
        }

        async Task Job_WhenTheCauseIsDurable_ShouldNotRunItAgain()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsHealthFixRules.Classify("TASK ERROR: connection refused"), Is.EqualTo(PbsJobCause.Network));
                Assert.That(PbsHealthFixRules.Classify("TASK ERROR: 401 Unauthorized"), Is.EqualTo(PbsJobCause.Token));
                Assert.That(PbsHealthFixRules.Classify("permission check failed"), Is.EqualTo(PbsJobCause.Rights));
                Assert.That(PbsHealthFixRules.Classify("missing chunk 0a1b"), Is.EqualTo(PbsJobCause.Chunk));
            });
            var job = new PbsJobDto { Id = "s1", Type = "sync", Store = "archive", LastRunState = "TASK ERROR: 401 Unauthorized" };
            var (pbs, settings) = Services(Overview([job], Store("archive", 0.5)));
            var fix = new PbsJobFix(pbs, settings);

            var diagnosis = await fix.DiagnoseAsync(Context(HealthCheckIds.PbsJob, "sync/s1"), CancellationToken.None);
            await Assert.ThrowsAsync<ApiException>(() => fix.ApplyAsync(Context(HealthCheckIds.PbsJob, "sync/s1"), CancellationToken.None));

            Assert.That(diagnosis.Blocker, Is.EqualTo(Messages.PbsFix_Blocker_Token));
            await pbs.DidNotReceiveWithAnyArgs().RunJobAsync(default!, default!, default!, default!, default);
        }

        async Task Job_WhenVerifyFailed_ShouldDiagnoseAndRunTheJobAgain()
        {
            var job = new PbsJobDto { Id = "v-archive", Type = "verify", Store = "archive", LastRunState = "TASK ERROR: verification failed" };
            var (pbs, settings) = Services(Overview([job], Store("archive", 0.5)));
            var fix = new PbsJobFix(pbs, settings);

            var diagnosis = await fix.DiagnoseAsync(Context(HealthCheckIds.PbsJob, "verify/v-archive"), CancellationToken.None);
            await fix.ApplyAsync(Context(HealthCheckIds.PbsJob, "verify/v-archive"), CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(diagnosis.Gesture, Is.EqualTo(Messages.PbsFix_Gesture_RunJob));
                Assert.That(diagnosis.Cause, Does.Contain("verification failed"));
                Assert.That(diagnosis.Blocker, Is.Null);
                Assert.That(fix.IsSafeAuto, Is.True);
                Assert.That(fix.Right!.Function, Is.EqualTo(Capabilities.PbsOperate));
                // The PBS right alone opens the "Set up" POST (node maintenance too, for the datacenter items).
                Assert.That(UserRoles.FixHealthPoints.Split(','), Does.Contain(UserRoles.FunctionPrefix + Capabilities.PbsOperate).And.Contain(UserRoles.FunctionPrefix + Capabilities.NodesMaintenance));
            });
            await pbs.Received(1).RunJobAsync("pbs1", "verify", "v-archive", AppUser.System, Arg.Any<CancellationToken>());
        }

        void RunPathAndAudit_WhenEachType_ShouldUseThePbsRunCallAndItsCode()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsHealthFixRules.RunPath("verify", "v 1"), Is.EqualTo("admin/verify/v%201/run"));
                Assert.That(PbsHealthFixRules.RunPath("sync", "s"), Is.EqualTo("admin/sync/s/run"));
                Assert.That(PbsHealthFixRules.RunPath("gc", "store"), Is.Null);
                Assert.That(PbsHealthFixRules.Audit("verify").Action, Is.EqualTo(AuditActions.PbsVerify));
                Assert.That(PbsHealthFixRules.Audit("prune").Action, Is.EqualTo(AuditActions.PbsPrune));
                Assert.That(PbsHealthFixRules.Audit("sync").Action, Is.EqualTo(AuditActions.PbsSyncRun));
                Assert.That(OperationCodes.ForAudit(AuditActions.PbsSyncRun, AuditEntityTypes.PbsServer)?.ToString(), Is.EqualTo("3189"));
            });
        }

        void Registry_WhenPbsChecks_ShouldPickTheseGesturesAndKeepPurgeExisting()
        {
            var (pbs, settings) = Services(Overview());
            var registry = new HealthFixRegistry([new ExistingHealthGestures(), new PbsJobFix(pbs, settings), new PbsGcFix(pbs, settings), new PbsOwnerFix(pbs, settings)]);

            Assert.Multiple(() =>
            {
                Assert.That(registry.Find(HealthCheckIds.PbsGc), Is.TypeOf<PbsGcFix>());
                Assert.That(registry.Find(HealthCheckIds.PbsJob), Is.TypeOf<PbsJobFix>());
                Assert.That(registry.Find(HealthCheckIds.PbsOwner), Is.TypeOf<PbsOwnerFix>());
                Assert.That(registry.Find(HealthCheckIds.PbsDatastoreFull)!.IsExisting, Is.True);
                Assert.That(registry.Find(HealthCheckIds.PbsAccess), Is.Null, "PO : pas de Permissions.Modify, « Vérifier les droits » reste");
            });
        }

        void IsFull_WhenNoSpaceOrAboveCritical_ShouldBeTrue()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsHealthFixRules.IsFull(Store("a", 0.5, "TASK ERROR: no space left on device"), null, 0.95), Is.True);
                Assert.That(PbsHealthFixRules.IsFull(Store("a", 0.96), null, 0.95), Is.True);
                Assert.That(PbsHealthFixRules.IsFull(Store("a", 0.5), "TASK ERROR: ENOSPC", 0.95), Is.True);
                Assert.That(PbsHealthFixRules.IsFull(Store("a", 0.5), "TASK ERROR: connection refused", 0.95), Is.False);
            });
        }

        async Task Job_WhenTheDatastoreIsFull_ShouldBlockAndNotRun()
        {
            var job = new PbsJobDto { Id = "s-offsite", Type = "sync", Store = "archive", LastRunState = "TASK ERROR: No space left on device" };
            var (pbs, settings) = Services(Overview([job], Store("archive", 0.5)));
            var fix = new PbsJobFix(pbs, settings);

            var diagnosis = await fix.DiagnoseAsync(Context(HealthCheckIds.PbsJob, "sync/s-offsite"), CancellationToken.None);

            Assert.That(diagnosis.Blocker, Does.Contain("archive"));
            await Assert.ThrowsAsync<ApiException>(() => fix.ApplyAsync(Context(HealthCheckIds.PbsJob, "sync/s-offsite"), CancellationToken.None));
            await pbs.DidNotReceiveWithAnyArgs().RunJobAsync(default!, default!, default!, default!, default);
        }

        async Task Gc_WhenFailedBecauseFull_ShouldAskToPruneFirst()
        {
            var (pbs, settings) = Services(Overview(null, Store("archive", 0.7, "TASK ERROR: no space left on device")));
            var fix = new PbsGcFix(pbs, settings);

            var diagnosis = await fix.DiagnoseAsync(Context(HealthCheckIds.PbsGc, "archive"), CancellationToken.None);

            Assert.That(diagnosis.Blocker, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.PbsFix_Blocker_Full, "archive")));
            await Assert.ThrowsAsync<ApiException>(() => fix.ApplyAsync(Context(HealthCheckIds.PbsGc, "archive", auto: true), CancellationToken.None));
            await pbs.DidNotReceiveWithAnyArgs().GarbageCollectAsync(default!, default!, default!, default);
        }

        async Task Gc_WhenFailedWithRoom_ShouldRunTheGc()
        {
            var (pbs, settings) = Services(Overview(null, Store("backups", 0.5, "TASK ERROR: interrupted")));
            var fix = new PbsGcFix(pbs, settings);

            var diagnosis = await fix.DiagnoseAsync(Context(HealthCheckIds.PbsGc, "backups"), CancellationToken.None);
            await fix.ApplyAsync(Context(HealthCheckIds.PbsGc, "backups", auto: true), CancellationToken.None);

            Assert.That((diagnosis.Gesture, diagnosis.Blocker, fix.IsSafeAuto, ((IHealthFix)fix).IsExisting), Is.EqualTo((Messages.PbsFix_Gesture_Gc, (string?)null, true, false)));
            await pbs.Received(1).GarbageCollectAsync("pbs1", "backups", AppUser.System, Arg.Any<CancellationToken>());
        }

        async Task Job_WhenPruneAndAuto_ShouldNeverRunOnItsOwn()
        {
            var job = new PbsJobDto { Id = "p-root", Type = "prune", Store = "backups", LastRunState = "TASK ERROR: x" };
            var (pbs, settings) = Services(Overview([job], Store("backups", 0.5)));
            var fix = new PbsJobFix(pbs, settings);

            await Assert.ThrowsAsync<ApiException>(() => fix.ApplyAsync(Context(HealthCheckIds.PbsJob, "prune/p-root", auto: true), CancellationToken.None));
            await fix.ApplyAsync(Context(HealthCheckIds.PbsJob, "prune/p-root"), CancellationToken.None);

            await pbs.Received(1).RunJobAsync("pbs1", "prune", "p-root", AppUser.System, Arg.Any<CancellationToken>());
        }

        async Task Job_WhenTheJobPassedSince_ShouldSayFixedWithoutGesture()
        {
            var job = new PbsJobDto { Id = "v-archive", Type = "verify", Store = "archive", LastRunState = "OK" };
            var (pbs, settings) = Services(Overview([job]));

            var diagnosis = await new PbsJobFix(pbs, settings).DiagnoseAsync(Context(HealthCheckIds.PbsJob, "verify/v-archive"), CancellationToken.None);

            Assert.That((diagnosis.Cause, diagnosis.Gesture), Is.EqualTo((Messages.PbsFix_Cause_Fixed, (string?)null)));
        }

        void ParseJob_WhenTypeAndId_ShouldSplitOnTheFirstSlash(string subject, string type, string id) =>
            Assert.That(PbsHealthFixRules.ParseJob(subject), Is.EqualTo((type, id)));

        void ParseJob_WhenUnreadable_ShouldBeNull(string? subject) => Assert.That(PbsHealthFixRules.ParseJob(subject), Is.Null);
    }
}
