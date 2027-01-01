using System.Net.Http.Json;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Action scheduler on PostgreSQL (<c>action_schedules</c> table): times written in UTC while the rules return Paris
///     time, rights on the datacenter of the schedule, reservation of a run, agenda.
/// </summary>
[TestFixture]
public sealed class ActionPlannerIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    private static readonly AppUser _Alice = new("alice", "alice@x", [UserRoles.DevOps], null, null);
    private static readonly AppUser _Bob = new("bob", "bob@x", [UserRoles.DevOps], null, null);

    [Test]
    public async Task CreateUpdateResumeRunDue_WhenTheServerIsInParis_ShouldWriteUtcAndReserveThePassage()
    {
        await using var setup = await SetupAsync();
        var planner = setup.Planner;

        var created = await planner.CreateAsync(setup.Request(), _Alice, null, CancellationToken.None);
        var updated = await planner.UpdateAsync(created.Id, setup.Request() with { Name = "Nuit 2" }, _Alice, null, CancellationToken.None);
        await planner.SetActiveAsync(created.Id, false, _Alice, null, CancellationToken.None);
        var resumed = await planner.SetActiveAsync(created.Id, true, _Alice, null, CancellationToken.None);
        await setup.MakeDueAsync(created.Id);
        await planner.RunDueAsync(CancellationToken.None);
        var row = await setup.RowAsync(created.Id);

        Assert.Multiple(() =>
        {
            Assert.That(created.NextRunAt, Is.Not.Null);
            Assert.That(created.NextRunAt!.Value.Offset, Is.EqualTo(TimeSpan.Zero), "écrit en UTC");
            Assert.That(updated.Name, Is.EqualTo("Nuit 2"));
            Assert.That(resumed.Active, Is.True);
            Assert.That(row.LastOutcome, Is.EqualTo(ActionRunOutcome.Started), "passage réservé puis lancé");
            Assert.That(row.NextRunAt, Is.GreaterThan(DateTimeOffset.UtcNow), "prochain passage avancé");
        });
        await setup.Runner.Received(1).LaunchAsync(Arg.Any<ActionPlanRun>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task Mutations_WhenTheDatacenterIsOnlyReadable_ShouldBeForbidden()
    {
        await using var setup = await SetupAsync();
        using var client = setup.Factory.CreateClient();
        var readOnly = (await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test)).Id;
        var other = await setup.InsertAsync(readOnly);

        await Assert.ThatAsync(() => setup.Planner.DeleteAsync(other, _Bob, CancellationToken.None), Forbidden());
        await Assert.ThatAsync(() => setup.Planner.SetActiveAsync(other, false, _Bob, null, CancellationToken.None), Forbidden());
        await Assert.ThatAsync(() => setup.Planner.SetActiveAsync(other, true, _Bob, null, CancellationToken.None), Forbidden());
        await Assert.ThatAsync(() => setup.Planner.UpdateAsync(other, setup.Request(), _Bob, null, CancellationToken.None), Forbidden(), "ni la déplacer vers son datacenter");
        await Assert.ThatAsync(() => setup.Planner.CreateAsync(setup.Request() with { DatacenterId = readOnly }, _Bob, null, CancellationToken.None),
            Forbidden());
        Assert.That((await setup.RowAsync(other)).UserEmail, Is.EqualTo("alice@x"), "rien changé");
    }

    [Test]
    public async Task Create_WhenTheProductionDatacenterIsNotArmed_ShouldRefuseWithDatacenterLockedAndAudit()
    {
        await using var setup = await SetupAsync();
        using var client = setup.Factory.CreateClient();
        var production = (await ApiFactory.CreateDatacenterAsync(client)).Id;

        var response = await client.PostAsJsonAsync("/api/action-planner", setup.Request() with { DatacenterId = production }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<ActionScheduleDto>>(ApiFactory.Json))!;
        var audit = await client.GetStringAsync($"/api/audit?action={AuditActions.AccessDenied}");
        await client.ArmAsync(production);
        var armed = await client.PostAsJsonAsync("/api/action-planner", setup.Request() with { DatacenterId = production }, ApiFactory.Json);

        Assert.Multiple(async () =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.Forbidden));
            Assert.That(body.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(audit, Does.Contain("/api/action-planner"), "refus audité");
            Assert.That(armed.IsSuccessStatusCode, Is.True, await armed.Content.ReadAsStringAsync());
        });
    }

    [Test]
    public async Task Create_WhenThePbsTargetOrItsDatacenterIsNotArmed_ShouldRefuseUntilBothAreArmed()
    {
        // "Arm and schedule arms the DC AND the PBS, the API checks both".
        await using var setup = await SetupAsync();
        using var client = setup.Factory.CreateClient();
        var production = (await ApiFactory.CreateDatacenterAsync(client)).Id;
        var created = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer(protection: DatacenterProtection.Production));
        var server = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
        var request = setup.Request() with
        {
            DatacenterId = production, VmIds = [], TargetKind = PlanTargetKind.Pbs, TargetId = server.Id,
            Steps = [new ActionStepDto { Kind = ActionStepKind.PbsVerify }]
        };

        await client.ArmPbsAsync(server.Id);
        var onlyPbs = await client.PostAsJsonAsync("/api/action-planner", request, ApiFactory.Json);
        await client.DeleteAsync($"/api/pbs/{server.Id}/arming");
        await client.ArmAsync(production);
        var onlyDatacenter = await client.PostAsJsonAsync("/api/action-planner", request, ApiFactory.Json);
        var lockedBody = (await onlyDatacenter.Content.ReadFromJsonAsync<ApiResponse<ActionScheduleDto>>(ApiFactory.Json))!;
        var audit = await client.GetStringAsync($"/api/audit?action={AuditActions.AccessDenied}");
        await client.ArmPbsAsync(server.Id);
        var both = await client.PostAsJsonAsync("/api/action-planner", request, ApiFactory.Json);

        Assert.Multiple(async () =>
        {
            Assert.That(onlyPbs.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.Forbidden), "datacenter non armé");
            Assert.That(onlyDatacenter.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.Forbidden), "PBS non armé");
            Assert.That(lockedBody.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(audit, Does.Contain("/api/action-planner"), "refus audité");
            Assert.That(both.IsSuccessStatusCode, Is.True, await both.Content.ReadAsStringAsync());
        });
    }

    [Test]
    public async Task Create_WhenThePbsIsATestServer_ShouldNotRememberItArmed()
    {
        // A test PBS is armed by default; if it goes to production, the set time must not arm it without anyone.
        await using var setup = await SetupAsync();
        using var client = setup.Factory.CreateClient();
        var production = (await ApiFactory.CreateDatacenterAsync(client)).Id;
        var created = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer(protection: DatacenterProtection.Test));
        var server = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
        var datacenterRecord = await setup.Factory.Services.GetRequiredService<IInventoryService>().GetDatacenterAsync(production, CancellationToken.None);
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        access.Allows(Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<string?>(), Arg.Any<string?>()).Returns(true);
        var planner = ActivatorUtilities.CreateInstance<ActionPlannerService>(setup.Factory.Services, access, (TimeProvider)new ParisTime());
        setup.Factory.Services.GetRequiredService<IArmingService>().Arm("alice", datacenterRecord);

        var schedule = await planner.CreateAsync(setup.Request() with
        {
            DatacenterId = production, VmIds = [], TargetKind = PlanTargetKind.Pbs, TargetId = server.Id,
            Steps = [new ActionStepDto { Kind = ActionStepKind.PbsVerify }]
        }, _Alice, null, CancellationToken.None);

        Assert.That((await setup.RowAsync(schedule.Id)).PbsArmed, Is.False);
    }

    [Test]
    public async Task RunDue_WhenThePbsScheduleWasCreatedArmed_ShouldStartAtTheDueTimeEvenIfThePbsIsNoMoreArmed()
    {
        // PBS arming requested at creation: it holds for the set time, without rearming; the datacenter is checked again.
        await using var setup = await SetupAsync();
        using var client = setup.Factory.CreateClient();
        var production = (await ApiFactory.CreateDatacenterAsync(client)).Id;
        var created = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer(protection: DatacenterProtection.Production));
        var server = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
        var arming = setup.Factory.Services.GetRequiredService<IArmingService>();
        var datacenterRecord = await setup.Factory.Services.GetRequiredService<IInventoryService>().GetDatacenterAsync(production, CancellationToken.None);
        var serverRecord = (await setup.Factory.Services.GetRequiredService<IPbsServerRepository>().GetAsync(server.Id, CancellationToken.None))!;
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        access.Allows(Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<string?>(), Arg.Any<string?>()).Returns(true);
        var planner = ActivatorUtilities.CreateInstance<ActionPlannerService>(setup.Factory.Services, access, (TimeProvider)new ParisTime());
        var request = setup.Request() with
        {
            DatacenterId = production, VmIds = [], TargetKind = PlanTargetKind.Pbs, TargetId = server.Id,
            Steps = [new ActionStepDto { Kind = ActionStepKind.PbsVerify }]
        };

        arming.Arm("alice", datacenterRecord);
        arming.Arm("alice", serverRecord);
        var armed = await planner.CreateAsync(request, _Alice, null, CancellationToken.None);
        var legacy = await planner.CreateAsync(request with { Name = "Avant" }, _Alice, null, CancellationToken.None);
        await using (var db = await setup.Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.ActionSchedules.Where(s => s.Id == legacy.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.PbsArmed, false));

        arming.Disarm("alice", serverRecord);
        await setup.MakeDueAsync(armed.Id);
        await planner.RunDueAsync(CancellationToken.None);
        var row = await setup.RowAsync(armed.Id);
        var legacyRow = await setup.RowAsync(legacy.Id);

        Assert.Multiple(() =>
        {
            Assert.That(row.PbsArmed, Is.True, "mémorisé à la création");
            Assert.That(legacyRow.PbsArmed, Is.False, "programmation d'avant");
            Assert.That(row.LastOutcome, Is.EqualTo(ActionRunOutcome.Started), row.LastMessage);
            Assert.That(arming.IsArmed("alice", serverRecord), Is.False, "armement personnel du PBS non rendu");
        });
    }

    [Test]
    public async Task Resume_ShouldMakeThePersonTheAuthorAndRecheckEachAction()
    {
        await using var setup = await SetupAsync();
        var created = await setup.Planner.CreateAsync(setup.Request(), _Alice, null, CancellationToken.None);
        await setup.Planner.SetActiveAsync(created.Id, false, _Alice, null, CancellationToken.None);

        var resumed = await setup.Planner.SetActiveAsync(created.Id, true, _Bob, null, CancellationToken.None);
        await setup.Planner.SetActiveAsync(created.Id, false, _Bob, null, CancellationToken.None);
        setup.Access.Allows(Capabilities.VmPower, Arg.Any<ScopeType>(), Arg.Any<string?>(), Arg.Any<string?>()).Returns(false);

        var row = await setup.RowAsync(created.Id);

        Assert.Multiple(() =>
        {
            Assert.That(resumed.Author, Is.EqualTo("bob@x"), "qui reprend devient l'auteur");
            Assert.That(row.UserId, Is.EqualTo("bob"));
        });
        await Assert.ThatAsync(() => setup.Planner.SetActiveAsync(created.Id, true, _Bob, null, CancellationToken.None),
            Forbidden(), "redémarrage retiré");
    }

    [Test]
    public async Task Resume_WhenSomebodyEditsItMeanwhile_ShouldRefuseAndLeaveTheirVersion()
    {
        await using var setup = await SetupAsync();
        var created = await setup.Planner.CreateAsync(setup.Request(), _Alice, null, CancellationToken.None);
        await setup.Planner.SetActiveAsync(created.Id, false, _Alice, null, CancellationToken.None);
        var edited = setup.Request() with { Name = "Autre contenu", Steps = [new ActionStepDto { Kind = ActionStepKind.ForceStop }], Active = false };
        var contexts = await BeforeWriteContexts.CreateAsync(setup.Contexts, "action_schedules",
            () => setup.Planner.UpdateAsync(created.Id, edited, _Alice, null, CancellationToken.None));

        await Assert.ThatAsync(() => setup.PlannerWith(contexts).SetActiveAsync(created.Id, true, _Bob, null, CancellationToken.None),
            Throws.InstanceOf<ApiException>().With.Property(nameof(ApiException.StatusCode)).EqualTo(StatusCodes.Status409Conflict));
        var row = await setup.RowAsync(created.Id);

        Assert.Multiple(() =>
        {
            Assert.That(contexts.Acted, Is.True);
            Assert.That(row.Name, Is.EqualTo("Autre contenu"));
            Assert.That(row.Active, Is.False);
            Assert.That(row.UserId, Is.EqualTo("alice"));
        });
    }

    [Test]
    public async Task Pause_WhenSomebodyEditsItMeanwhile_ShouldPauseWithoutGivingBackTheFormerAuthor()
    {
        await using var setup = await SetupAsync();
        var created = await setup.Planner.CreateAsync(setup.Request(), _Alice, null, CancellationToken.None);
        var contexts = await BeforeWriteContexts.CreateAsync(setup.Contexts, "action_schedules",
            () => setup.Planner.UpdateAsync(created.Id, setup.Request(), _Bob, null, CancellationToken.None));

        await setup.PlannerWith(contexts).SetActiveAsync(created.Id, false, _Alice, null, CancellationToken.None);
        var row = await setup.RowAsync(created.Id);

        Assert.Multiple(() =>
        {
            Assert.That(contexts.Acted, Is.True);
            Assert.That(row.Active, Is.False);
            Assert.That(row.UserId, Is.EqualTo("bob"));
        });
    }

    [Test]
    public async Task ForgetGuests_WhenSomebodyChoosesOtherVmsMeanwhile_ShouldKeepTheirChoice()
    {
        await using var setup = await SetupAsync();
        var id = await setup.InsertAsync(setup.DatacenterId);
        var contexts = await BeforeWriteContexts.CreateAsync(setup.Contexts, "action_schedules", async () =>
        {
            await using var db = await setup.Contexts.CreateDbContextAsync();
            await db.ActionSchedules.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.VmIdsJson, "[4242]")
                .SetProperty(x => x.TargetsSetAt, DateTimeOffset.UtcNow).SetProperty(x => x.UpdatedAt, DateTimeOffset.UtcNow));
        });

        await ActivatorUtilities.CreateInstance<ActionScheduleGuests>(setup.Factory.Services, contexts)
            .ForgetGuestsAsync(setup.DatacenterId, [setup.VmId], DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None);
        var row = await setup.RowAsync(id);

        Assert.Multiple(() =>
        {
            Assert.That(contexts.Acted, Is.True);
            Assert.That(row.VmIdsJson, Is.EqualTo("[4242]"));
            Assert.That(row.Active, Is.True);
        });
    }

    [Test]
    public async Task RunDue_WhenModifiedSinceRead_ShouldNotLaunchTheOldContent()
    {
        await using var setup = await SetupAsync();
        var first = await setup.InsertAsync(setup.DatacenterId, DateTimeOffset.UtcNow.AddMinutes(-2));
        var second = await setup.InsertAsync(setup.DatacenterId, DateTimeOffset.UtcNow.AddMinutes(-1));
        // During the launch of the first run, someone modifies the second without changing its time.
        setup.Runner.LaunchAsync(Arg.Is<ActionPlanRun>(r => r.ScheduleId == first), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await setup.TouchAsync(second);
            return new ActionPlanLaunch(null, "refus");
        });

        await setup.Planner.RunDueAsync(CancellationToken.None);
        var row = await setup.RowAsync(second);

        await setup.Runner.DidNotReceive().LaunchAsync(Arg.Is<ActionPlanRun>(r => r.ScheduleId == second), Arg.Any<CancellationToken>());
        Assert.That(row.LastRunAt, Is.Null, "réservation refusée : le contenu a changé depuis la lecture");
    }

    [Test]
    public async Task Agenda_WhenNothingRanYet_ShouldShowNoPastPassage()
    {
        await using var setup = await SetupAsync();
        var created = await setup.Planner.CreateAsync(setup.Request(), _Alice, null, CancellationToken.None);
        var now = DateTimeOffset.UtcNow;

        var agenda = await setup.Planner.AgendaAsync(now.AddDays(-7), now.AddDays(2), null, null, CancellationToken.None);
        var mine = agenda.Where(i => i.ScheduleId == created.Id).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(mine, Is.Not.Empty);
            Assert.That(mine.Select(i => i.At), Is.All.GreaterThanOrEqualTo(now.AddSeconds(-5)), "le passé ne vient que des passages réellement traités");
            Assert.That(mine.Select(i => i.Outcome), Is.All.Null);
        });
    }

    [Test]
    public async Task Agenda_PausedScheduleWithPastRun_HasNoFutureSlots()
    {
        await using var setup = await SetupAsync();
        var created = await setup.Planner.CreateAsync(setup.Request(), _Alice, null, CancellationToken.None);
        await setup.AddRunAsync(created.Id, DateTimeOffset.UtcNow.AddHours(-3));
        await setup.Planner.SetActiveAsync(created.Id, false, _Alice, null, CancellationToken.None);
        var now = DateTimeOffset.UtcNow;

        var agenda = await setup.Planner.AgendaAsync(now.AddDays(-1), now.AddDays(3), null, null, CancellationToken.None);
        var mine = agenda.Where(i => i.ScheduleId == created.Id).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(mine.Count(i => i.Outcome is not null), Is.EqualTo(1), "le passage déjà traité reste affiché");
            Assert.That(mine.Where(i => i.Outcome is null), Is.Empty, "en pause : aucun créneau à venir");
        });
    }

    /// <summary>"Started" is not an outcome: the list gives the state of the last job, as it is now; nothing once this job is purged.</summary>
    [TestCase(JobState.Ok, false)]
    [TestCase(JobState.Ok, true)]
    [TestCase(JobState.Error, false)]
    [TestCase(JobState.Warning, false)]
    [TestCase(JobState.Running, false)]
    [TestCase(null, false)]
    public async Task List_WhenAScheduleRan_ShouldGiveTheStateOfItsJob(JobState? state, bool passed)
    {
        await using var setup = await SetupAsync();
        var id = await setup.InsertAsync(setup.DatacenterId, DateTimeOffset.UtcNow.AddMinutes(-2));
        var never = await setup.InsertAsync(setup.DatacenterId);
        var job = new JobDto
        {
            Id = Guid.NewGuid().ToString("N"), Title = "t", Tool = ToolIds.ActionPlanner, DatacenterId = setup.DatacenterId, DatacenterName = "DC", RequestedBy = "alice@x",
            State = state ?? JobState.Ok, StartedAt = DateTimeOffset.UtcNow, EndedAt = state is JobState.Running ? null : DateTimeOffset.UtcNow,
            Steps = [new JobStepDto { Index = 0, Label = "web-01", State = passed ? JobState.Skipped : state ?? JobState.Ok, Passed = passed }]
        };
        if (state is not null)
            await setup.Factory.Services.GetRequiredService<IJobRepository>().SaveAsync(job, CancellationToken.None);
        setup.Runner.LaunchAsync(Arg.Any<ActionPlanRun>(), Arg.Any<CancellationToken>()).Returns(new ActionPlanLaunch(job, null));
        await setup.Planner.RunDueAsync(CancellationToken.None);

        var list = await setup.Planner.ListAsync(setup.DatacenterId, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(list.Single(s => s.Id == id).LastJobId, Is.EqualTo(job.Id));
            Assert.That(list.Single(s => s.Id == id).LastJobState, Is.EqualTo(state));
            Assert.That(list.Single(s => s.Id == id).LastJobOnlyPassed, Is.EqualTo(passed));
            Assert.That(list.Single(s => s.Id == never).LastJobState, Is.Null);
        });
    }

    [Test]
    public async Task Agenda_WhenBoundsHaveALocalOffset_ShouldNotFail()
    {
        await using var setup = await SetupAsync();
        await setup.Planner.CreateAsync(setup.Request(), _Alice, null, CancellationToken.None);
        var now = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(1));

        Assert.That(async () => await setup.Planner.AgendaAsync(now.AddDays(-7), now.AddDays(2), null, null, CancellationToken.None), Throws.Nothing);
    }

    [Test]
    public async Task RunDue_WhenAPassageIsRefused_ShouldRecordItAndShowItInTheAgendaWithItsReason()
    {
        await using var setup = await SetupAsync();
        var id = await setup.InsertAsync(setup.DatacenterId, DateTimeOffset.UtcNow.AddMinutes(-2));
        setup.Runner.LaunchAsync(Arg.Any<ActionPlanRun>(), Arg.Any<CancellationToken>()).Returns(new ActionPlanLaunch(null, "pas armé"));

        await setup.Planner.RunDueAsync(CancellationToken.None);
        var runs = await setup.RunsAsync(id);
        var now = DateTimeOffset.UtcNow;
        var agenda = await setup.Planner.AgendaAsync(now.AddDays(-1), now.AddDays(1), null, null, CancellationToken.None);
        var past = agenda.Where(i => i.ScheduleId == id && i.Outcome is not null).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(runs.Select(r => (r.Outcome, r.Message)), Is.EqualTo(new[] { (ActionRunOutcome.Refused, (string?)"pas armé") }));
            Assert.That(past, Has.Count.EqualTo(1));
            Assert.That(past[0].Outcome, Is.EqualTo(ActionRunOutcome.Refused));
            Assert.That(past[0].Message, Is.EqualTo("pas armé"));
            Assert.That(past[0].At, Is.EqualTo(runs[0].DueAt));
        });
    }

    [Test]
    public async Task RunDue_WhenARunStartedByHandAlreadyPassedTheSetTime_ShouldRefuseThisOne()
    {
        await using var setup = await SetupAsync();
        var due = DateTimeOffset.UtcNow.AddMinutes(-2);
        var done = await setup.InsertAsync(setup.DatacenterId, due);
        await setup.AddRunAsync(done, due.AddSeconds(30), "job-by-hand");
        var earlier = await setup.InsertAsync(setup.DatacenterId, due);
        await setup.AddRunAsync(earlier, due.AddHours(-1), "job-before");
        var refusedOnly = await setup.InsertAsync(setup.DatacenterId, due);
        await setup.AddRunAsync(refusedOnly, due.AddSeconds(30));

        await setup.Planner.RunDueAsync(CancellationToken.None);
        var runs = await setup.RunsAsync(done);

        await setup.Runner.DidNotReceive().LaunchAsync(Arg.Is<ActionPlanRun>(r => r.ScheduleId == done), Arg.Any<CancellationToken>());
        await setup.Runner.Received(1).LaunchAsync(Arg.Is<ActionPlanRun>(r => r.ScheduleId == earlier), Arg.Any<CancellationToken>());
        await setup.Runner.Received(1).LaunchAsync(Arg.Is<ActionPlanRun>(r => r.ScheduleId == refusedOnly), Arg.Any<CancellationToken>());
        Assert.That(runs.Single(r => r.JobId is null).Message, Is.EqualTo(global::Entities.Resources.Messages.ActionPlanner_Refused_JustRan));
    }

    [Test]
    public async Task RunDue_WhenOldPassagesExceedTheRetention_ShouldPurgeThemAndKeepTheRecentOnes()
    {
        await using var setup = await SetupAsync();
        var id = await setup.InsertAsync(setup.DatacenterId);
        await setup.AddRunAsync(id, DateTimeOffset.UtcNow.AddDays(-200));
        await setup.AddRunAsync(id, DateTimeOffset.UtcNow.AddDays(-2));

        await setup.Planner.RunDueAsync(CancellationToken.None);

        Assert.That((await setup.RunsAsync(id)).Count, Is.EqualTo(1), "90 jours gardés par défaut");
    }

    /// <summary>New constraint at each use (a resolved NUnit constraint cannot be reused).</summary>
    [Test]
    public async Task CreateAndResume_WhenThePbsFunctionIsOnlyOnTheDatacenter_ShouldBeForbiddenButAllowedOnEverything()
    {
        // S10: a PBS server belongs to no datacenter; the PBS API requires the function on "all", and so does the schedule.
        await using var setup = await SetupAsync();
        using var client = setup.Factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer());
        var server = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
        var request = setup.Request() with
        {
            VmIds = [], TargetKind = PlanTargetKind.Pbs, TargetId = server.Id, Steps = [new ActionStepDto { Kind = ActionStepKind.PbsVerify }]
        };
        var onDatacenter = AccessScope.Of([new AccessGrant(Capabilities.PbsOperate, ScopeType.Datacenter, setup.DatacenterId, null)], Capabilities.PbsOperate);

        var allowed = await setup.Planner.CreateAsync(request, _Alice, null, CancellationToken.None);
        await setup.Planner.SetActiveAsync(allowed.Id, false, _Alice, null, CancellationToken.None);
        setup.Access.Scope(Capabilities.PbsOperate).Returns(onDatacenter);

        await Assert.ThatAsync(() => setup.Planner.CreateAsync(request, _Alice, null, CancellationToken.None), Forbidden(), "création");
        await Assert.ThatAsync(() => setup.Planner.SetActiveAsync(allowed.Id, true, _Alice, null, CancellationToken.None), Forbidden(), "reprise");
    }

    [Test]
    public async Task SetActive_ShouldAuditThePauseAndTheResumeUnderTheirOwnCodes()
    {
        // Resume has its code (21-86), pause keeps its own (21-84).
        await using var setup = await SetupAsync();
        using var client = setup.Factory.CreateClient();
        var created = await setup.Planner.CreateAsync(setup.Request(), _Alice, null, CancellationToken.None);

        await setup.Planner.SetActiveAsync(created.Id, false, _Alice, null, CancellationToken.None);
        await setup.Planner.SetActiveAsync(created.Id, true, _Alice, null, CancellationToken.None);
        var paused = await client.GetStringAsync($"/api/audit?action={AuditActions.ActionSchedulePause}");
        var resumed = await client.GetStringAsync($"/api/audit?action={AuditActions.ActionScheduleResume}");

        Assert.Multiple(() =>
        {
            Assert.That(OperationCodes.ForAudit(AuditActions.ActionScheduleResume, AuditEntityTypes.Datacenter)?.ToString(), Is.EqualTo("2186"));
            Assert.That(paused, Does.Contain(AuditActions.ActionSchedulePause).And.Not.Contain(AuditActions.ActionScheduleResume));
            Assert.That(resumed, Does.Contain(AuditActions.ActionScheduleResume));
        });
    }

    [Test]
    public async Task RunNow_ShouldLaunchUnderThePersonWithoutMovingTheNextRun()
    {
        // "Run now" = the same launcher (arming, rights reread, audit) under the identity of whoever clicks; the schedule keeps its time.
        await using var setup = await SetupAsync();
        var created = await setup.Planner.CreateAsync(setup.Request(), _Alice, null, CancellationToken.None);
        var before = await setup.RowAsync(created.Id);
        var bob = new AppUser("bob", "bob@x", [UserRoles.DevOps], null, null);

        var job = await setup.Planner.RunNowAsync(created.Id, bob, new AccessInputs("bob", "bob@x", [], []), CancellationToken.None);

        var after = await setup.RowAsync(created.Id);
        Assert.Multiple(() =>
        {
            Assert.That(job.Id, Is.EqualTo("job1"));
            Assert.That(after.NextRunAt, Is.EqualTo(before.NextRunAt), "prochaine exécution intacte");
            Assert.That(after.UserId, Is.EqualTo("alice"), "l'auteur ne change pas");
            setup.Runner.Received(1).LaunchAsync(Arg.Is<ActionPlanRun>(r => r.User.Id == "bob" && !r.User.Automated && r.ScheduleId == created.Id), Arg.Any<CancellationToken>());
        });
    }

    [Test]
    public async Task RunNow_WhenTheRunnerRefuses_ShouldThrowTheReason()
    {
        await using var setup = await SetupAsync();
        var created = await setup.Planner.CreateAsync(setup.Request(), _Alice, null, CancellationToken.None);
        setup.Runner.LaunchAsync(Arg.Any<ActionPlanRun>(), Arg.Any<CancellationToken>()).Returns(new ActionPlanLaunch(null, "DC n'était pas armé"));

        var thrown = await Assert.ThrowsAsync<ApiException>(() => setup.Planner.RunNowAsync(created.Id, _Alice, null, CancellationToken.None));

        Assert.That(thrown!.Message, Does.Contain("pas armé"));
    }

    [Test]
    public async Task RunNow_WhenThePersonLacksTheMaintenanceFunction_ShouldBeForbidden()
    {
        await using var setup = await SetupAsync();
        var created = await setup.Planner.CreateAsync(setup.Request(), _Alice, null, CancellationToken.None);
        setup.Access.Allows(Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<string?>(), Arg.Any<string?>()).Returns(false);

        var thrown = await Assert.ThrowsAsync<ApiException>(() => setup.Planner.RunNowAsync(created.Id, _Alice, null, CancellationToken.None));

        Assert.That(thrown!.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
    }

    [Test]
    public async Task UpdateAsync_WhenAnotherPersonTakesOverAScheduleStoppedByADeparture_ShouldClearTheDepartureMark()
    {
        await using var setup = await SetupAsync();
        var created = await setup.Planner.CreateAsync(setup.Request(), _Alice, null, CancellationToken.None);
        await setup.Factory.Services.GetRequiredService<Wilco.Api.Services.Connexion.IDepartedTasks>().StopAsync(_Alice.Id, setup.DatacenterId, CancellationToken.None);

        await setup.Planner.UpdateAsync(created.Id, setup.Request(), _Bob, null, CancellationToken.None);
        await setup.Planner.UpdateAsync(created.Id, setup.Request() with { Active = false }, _Bob, null, CancellationToken.None);
        var row = await setup.RowAsync(created.Id);

        Assert.Multiple(() =>
        {
            Assert.That(row.UserEmail, Is.EqualTo(_Bob.Email));
            Assert.That(row.StoppedByDeparture, Is.Null, "reprise par une autre personne : plus un départ à signaler");
        });
    }

    /// <summary>A stop between the two writes must never leave the new sequence with the signature of the old one.</summary>
    [Test]
    public async Task UpdateAsync_WhenTheScheduleWasSigned_ShouldForgetTheOldProofBeforeSavingTheNewSequence()
    {
        await using var setup = await SetupAsync();
        var id = await setup.InsertAsync(setup.DatacenterId);
        string? nameWhenForgotten = null;
        var passkeys = Substitute.For<IPasskeyService>();
        passkeys.ForgetJobAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(async _ => nameWhenForgotten ??= (await setup.RowAsync(id)).Name);
        var planner = ActivatorUtilities.CreateInstance<ActionPlannerService>(setup.Factory.Services, setup.Access, setup.Runner, passkeys);

        await planner.UpdateAsync(id, setup.Request() with { Name = "Autre séquence", Steps = [new ActionStepDto { Kind = ActionStepKind.ForceStop }] }, _Alice, null, CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(nameWhenForgotten, Is.EqualTo("Autre"));
            Assert.That((await setup.RowAsync(id)).Name, Is.EqualTo("Autre séquence"));
        });
    }

    [Test]
    public async Task CreateAndUpdate_WhenAnotherScheduleHitsTheSameVmAtTheSameMinute_ShouldWarnWithoutRefusing()
    {
        await using var setup = await SetupAsync();
        var first = await setup.Planner.CreateAsync(setup.Request(), _Alice, null, CancellationToken.None);
        var elsewhere = await setup.Planner.CreateAsync(setup.Request(new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(4, 0) }) with { Name = "Ailleurs" },
            _Alice, null, CancellationToken.None);
        var second = await setup.Planner.CreateAsync(setup.Request() with { Name = "Deux", Steps = [new ActionStepDto { Kind = ActionStepKind.ForceStop }] }, _Alice, null, CancellationToken.None);
        var edited = await setup.Planner.UpdateAsync(first.Id, setup.Request(), _Alice, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first.Warnings, Is.Empty, "première sur ce créneau : rien à signaler");
            Assert.That(elsewhere.Warnings, Is.Empty, "autre minute : rien à signaler");
            Assert.That(second.Warnings, Has.Count.EqualTo(1));
            Assert.That(second.Warnings[0], Does.Contain("Nuit").And.Contain("à la même minute"));
            Assert.That(edited.Warnings, Has.Count.EqualTo(1), "modifier signale aussi");
            Assert.That(edited.Warnings[0], Does.Contain("Deux"));
        });
    }

    [Test]
    public async Task AgendaAsync_WhenTheRangeIsEmptyOrReversed_ShouldSayTheEndMustFollowTheStart()
    {
        await using var setup = await SetupAsync();
        var now = DateTimeOffset.UtcNow;

        foreach (var (from, to) in new[] { (now, now), (now, now.AddDays(-1)) })
            await Assert.ThatAsync(() => setup.Planner.AgendaAsync(from, to, null, null, CancellationToken.None),
                Throws.InstanceOf<ApiException>().With.Message.EqualTo(global::Entities.Resources.Messages.ActionPlanner_Validation_RangeOrder));
        await Assert.ThatAsync(() => setup.Planner.AgendaAsync(now, now.AddDays(63), null, null, CancellationToken.None),
            Throws.InstanceOf<ApiException>().With.Message.EqualTo(global::Entities.Resources.Messages.ActionPlanner_Validation_Range));
    }

    [Test]
    public async Task ForgetGuests_WhenARefusedScheduleLosesItsLastVm_ShouldKeepTheFirstReasonAndAddTheNewOne()
    {
        await using var setup = await SetupAsync();
        var id = await setup.InsertAsync(setup.DatacenterId);
        await using (var db = await setup.Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.ActionSchedules.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastOutcome, ActionRunOutcome.Refused)
                .SetProperty(x => x.LastMessage, "Heure dépassée de plus de 1 min : rien n'a été lancé.").SetProperty(x => x.Active, false));

        await setup.Factory.Services.GetServices<IGuestStateKeeper>().OfType<ActionScheduleGuests>().Single()
            .ForgetGuestsAsync(setup.DatacenterId, [setup.VmId], DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None);
        var row = await setup.RowAsync(id);

        Assert.Multiple(() =>
        {
            Assert.That(row.LastMessage, Does.Contain("Heure dépassée de plus de 1 min"), "la raison du refus tardif reste");
            Assert.That(row.LastMessage, Does.Contain("plus aucune VM"));
            Assert.That(row.LastOutcome, Is.EqualTo(ActionRunOutcome.Refused));
        });
    }

    private static NUnit.Framework.Constraints.IResolveConstraint Forbidden() =>
        Throws.InstanceOf<ApiException>().With.Property(nameof(ApiException.StatusCode)).EqualTo(StatusCodes.Status403Forbidden);

    private async Task<Setup> SetupAsync()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var inventory = factory.Services.GetRequiredService<IInventoryService>();
        var vm = (await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(dc.Id, CancellationToken.None), CancellationToken.None))[0].VmId;
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        access.Allows(Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<string?>(), dc.Id).Returns(true);
        var runner = Substitute.For<IActionPlanRunner>();
        runner.LaunchAsync(Arg.Any<ActionPlanRun>(), Arg.Any<CancellationToken>())
            .Returns(new ActionPlanLaunch(new JobDto { Id = "job1", Title = "t", Tool = ToolIds.ActionPlanner, DatacenterId = dc.Id, DatacenterName = "DC", RequestedBy = "alice@x" }, null));
        var planner = ActivatorUtilities.CreateInstance<ActionPlannerService>(factory.Services, access, runner, (TimeProvider)new ParisTime());
        return new Setup(factory, planner, runner, access, dc.Id, vm);
    }

    /// <summary>Server time in Paris, as in the Dockerfiles (TZ=Europe/Paris): the rules return a +01:00/+02:00 offset.</summary>
    private sealed class ParisTime : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");
    }

    private sealed record Setup(ApiFactory Factory, ActionPlannerService Planner, IActionPlanRunner Runner, IAccessContext Access, string DatacenterId, int VmId)
        : IAsyncDisposable
    {
        public IDbContextFactory<WilcoDbContext> Contexts => Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();

        /// <summary>Same service on contexts where somebody else acts in between.</summary>
        public ActionPlannerService PlannerWith(IDbContextFactory<WilcoDbContext> contexts) =>
            ActivatorUtilities.CreateInstance<ActionPlannerService>(Factory.Services, contexts, Access, Runner);

        public ActionScheduleRequest Request(ActionScheduleWhen? when = null) => new()
        {
            DatacenterId = DatacenterId, Name = "Nuit", VmIds = [VmId], Steps = [new ActionStepDto { Kind = ActionStepKind.Reboot }],
            When = when ?? new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(3, 0) }
        };

        public async Task MakeDueAsync(int id)
        {
            await using var db = await Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
            var due = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.ActionSchedules.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.NextRunAt, due));
        }

        /// <summary>Schedule placed in the database (any datacenter, next run at <paramref name="next" />).</summary>
        public async Task<int> InsertAsync(string datacenterId, DateTimeOffset? next = null, DateTimeOffset? created = null)
        {
            await using var db = await Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
            var at = created ?? DateTimeOffset.UtcNow;
            var row = new ActionScheduleRow
            {
                DatacenterId = datacenterId, Name = "Autre", VmIdsJson = $"[{VmId}]", StepsJson = Json(Request().Steps), WhenJson = Json(Request().When), Active = true, NextRunAt = next ?? at.AddHours(6), CreatedAt = at, UpdatedAt = at,
                Protection = DatacenterProtection.Test, UserId = "alice", UserEmail = "alice@x", UserRolesJson = "[]",
                AccessJson = Json(new AccessInputs("alice", "alice@x", [], []))
            };
            db.ActionSchedules.Add(row);
            await db.SaveChangesAsync();
            return row.Id;
        }

        public async Task AddRunAsync(int id, DateTimeOffset at, string? jobId = null)
        {
            await using var db = await Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
            db.ActionScheduleRuns.Add(new ActionScheduleRunRow
            {
                ScheduleId = id, DueAt = at, RanAt = at, JobId = jobId, Outcome = jobId is null ? ActionRunOutcome.Refused : ActionRunOutcome.Started, Message = "ancien"
            });
            await db.SaveChangesAsync();
        }

        public async Task<List<ActionScheduleRunRow>> RunsAsync(int id)
        {
            await using var db = await Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
            return await db.ActionScheduleRuns.AsNoTracking().Where(r => r.ScheduleId == id).OrderBy(r => r.DueAt).ToListAsync();
        }

        public async Task TouchAsync(int id)
        {
            await using var db = await Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
            var now = DateTimeOffset.UtcNow;
            await db.ActionSchedules.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, "Modifiée").SetProperty(x => x.UpdatedAt, now));
        }

        public async Task<ActionScheduleRow> RowAsync(int id)
        {
            await using var db = await Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
            return await db.ActionSchedules.AsNoTracking().SingleAsync(s => s.Id == id);
        }

        private static string Json<T>(T value) => JsonSerializer.Serialize(value, ApiFactory.Json);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
