using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     A schedule approved once by whoever saves it runs for as long as it exists: its own arming, sealed with what was approved, opens each of its runs and
///     nothing else (PostgreSQL, real runner and arming, jobs observed).
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed partial class ScheduleArmingIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    private static readonly AppUser _Alice = new("alice", "alice@x", [UserRoles.DevOps], null, null);
    private static readonly AppUser _Bob = new("bob", "bob@x", [UserRoles.DevOps], null, null);

    [Test]
    public async Task RunDue_WhenApprovedOnceAndDisarmedSince_ShouldLeaveAtEachTimeWithoutArmingItsAuthor()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request(new ActionScheduleWhen { Repeat = ActionRepeat.Monthly, Time = new TimeOnly(3, 0), DayOfMonth = 12 }));
        setup.Arming.Disarm("alice", setup.Production);

        await setup.RunAtNextAsync(id);
        setup.Clock.Advance(TimeSpan.FromDays(33));
        await setup.RunAtNextAsync(id, skipped: true);
        await setup.RunAtNextAsync(id);

        var row = await setup.RowAsync(id);
        Assert.Multiple(() =>
        {
            Assert.That(row.LastOutcome, Is.EqualTo(ActionRunOutcome.Started), row.LastMessage);
            Assert.That(setup.Launches, Has.Count.EqualTo(2));
            Assert.That((setup.Launches[1].At - setup.Launches[0].At).TotalDays, Is.GreaterThan(30));
            Assert.That(setup.Launches.Select(l => l.Inside), Is.All.True, "le passage est ouvert");
            Assert.That(setup.Launches.Select(l => l.Outside), Is.All.False, "aucune autre tâche de la personne");
            Assert.That(setup.Launches.Select(l => l.Status), Is.All.False, "ni la personne");
            Assert.That(setup.Launches.Select(l => l.Scheduled), Is.All.True);
            Assert.That(setup.Arming.IsArmed("alice", setup.Production), Is.False, "ni après");
        });
    }

    [Test]
    public async Task RunDue_WhenItsAuthorDisarmsDuringTheRun_ShouldKeepTheRunOpen()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());
        setup.DuringLaunch = () => setup.Arming.Disarm("alice", setup.Production);

        await setup.RunAtNextAsync(id);

        Assert.That(setup.Launches.Single().Inside, Is.True);
    }

    [Test]
    public async Task RunDue_WhenItRanMoreThanAHundredTimes_ShouldStillLeave()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());
        setup.Arming.Disarm("alice", setup.Production);

        for (var i = 0; i < 103; i++)
            await setup.RunAtNextAsync(id);

        Assert.That(setup.Launches, Has.Count.EqualTo(103));
    }

    [TestCase(nameof(ActionScheduleRow.VmIdsJson), "[4242]")]
    [TestCase(nameof(ActionScheduleRow.StepsJson), "[]")]
    [TestCase(nameof(ActionScheduleRow.UserId), "bob")]
    [TestCase(nameof(ActionScheduleRow.AccessJson), "{\"principalId\":\"bob\",\"displayName\":\"bob@x\",\"tokenRoles\":[],\"groups\":[]}")]
    [TestCase(nameof(ActionScheduleRow.WhenJson), "{\"repeat\":1,\"time\":\"04:00:00\"}")]
    [TestCase(nameof(ActionScheduleRow.Arming), null)]
    [TestCase(nameof(ActionScheduleRow.Arming), "ENC:AAAA")]
    [TestCase(nameof(ActionScheduleRow.Arming), "Code:0000")]
    public async Task RunDue_WhenItsRowWasChangedInTheDatabase_ShouldRefusePauseAndTellItsAuthor(string column, string? value)
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());
        await using (var db = await setup.Contexts.CreateDbContextAsync())
        {
            var changed = await db.ActionSchedules.SingleAsync(s => s.Id == id);
            db.Entry(changed).Property(column).CurrentValue = value;
            await db.SaveChangesAsync();
        }

        await setup.RunAtNextAsync(id);

        var row = await setup.RowAsync(id);
        var lines = await setup.WaitingLinesAsync(row.UserId);
        Assert.Multiple(() =>
        {
            Assert.That(setup.Launches, Is.Empty);
            Assert.That((row.Active, row.NextRunAt), Is.EqualTo((false, (DateTimeOffset?)null)), "en pause");
            Assert.That(row.LastMessage, Is.EqualTo(Messages.ActionPlanner_Refused_ToSave));
            Assert.That(lines, Has.Count.EqualTo(1), "une ligne pour la cloche");
            Assert.That(lines[0].Detail, Does.Contain("Nuit"));
        });
    }

    [Test]
    public async Task RunDue_WhenTheMasterKeyChanged_ShouldWaitWithoutFailing()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());

        await setup.RunAtNextAsync(id, planner: setup.PlannerWith(OtherKey()));
        var waiting = await setup.RowAsync(id);
        // Saved again on this machine: it leaves.
        setup.Arming.Arm("alice", setup.Production);
        var planner = setup.PlannerWith(OtherKey(1));
        await planner.UpdateAsync(id, setup.Request(), _Alice, null, CancellationToken.None);
        await setup.RunAtNextAsync(id, planner: planner);

        Assert.Multiple(() =>
        {
            Assert.That(waiting.LastMessage, Is.EqualTo(Messages.ActionPlanner_Refused_ToSave));
            Assert.That(waiting.Active, Is.False);
            Assert.That(setup.Launches, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task RunDue_WhenItsAuthorLostTheRight_ShouldStop()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());
        setup.Grants = [];

        await setup.RunAtNextAsync(id);

        var row = await setup.RowAsync(id);
        Assert.Multiple(() =>
        {
            Assert.That(setup.Launches, Is.Empty);
            Assert.That(row.LastMessage, Does.Contain("alice@x"));
        });
    }

    [Test]
    public async Task Update_WhenOnlyTheNameChanges_ShouldKeepItsApprovalWithoutArmingAndAuditBothNames()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());
        setup.Arming.Disarm("alice", setup.Production);

        await setup.Planner.UpdateAsync(id, setup.Request() with { Name = "Nuit 2" }, _Bob, null, CancellationToken.None);
        await setup.RunAtNextAsync(id);

        var row = await setup.RowAsync(id);
        var updates = await setup.AuditAsync(AuditActions.ActionScheduleUpdate, "bob");
        Assert.Multiple(() =>
        {
            Assert.That((row.Name, row.UserId), Is.EqualTo(("Nuit 2", "alice")), "l'auteur reste");
            Assert.That(setup.Launches, Has.Count.EqualTo(1));
            Assert.That(updates.Single().Detail, Does.Contain("« Nuit »").And.Contain("« Nuit 2 »"));
        });
    }

    [Test]
    public async Task Update_WhenTheContentChangesWithoutArming_ShouldRefuseAndLeaveTheFormerOneRunning()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());
        setup.Arming.Disarm("alice", setup.Production);

        await Assert.ThatAsync(() => setup.Planner.UpdateAsync(id, setup.Request() with { Name = "Nuit 2", Steps = [new ActionStepDto { Kind = ActionStepKind.ForceStop }] },
            _Alice, null, CancellationToken.None), Locked());
        await setup.RunAtNextAsync(id);

        Assert.That((await setup.RowAsync(id)).Name, Is.EqualTo("Nuit"));
        Assert.That(setup.Launches, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Update_WhenItWaitsForAnApproval_ShouldAskForItEvenForItsNameAlone()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());
        setup.Arming.Disarm("alice", setup.Production);
        await setup.SetAsync(id, row => row.Arming = null);

        await Assert.ThatAsync(() => setup.Planner.UpdateAsync(id, setup.Request() with { Name = "Nuit 2" }, _Alice, null, CancellationToken.None), Locked());
    }

    /// <summary>What was approved on a test server says nothing of a production: the name or the pause no longer pass without the arming.</summary>
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task UpdateOrResume_WhenItsServerBecameAProduction_ShouldAskForTheArmingThenRun(bool pbs, bool resume)
    {
        await using var setup = await SetupAsync();
        var request = setup.Request() with { DatacenterId = setup.Test.Id };
        var changed = setup.Test.Id;
        if (pbs)
        {
            using var client = setup.Factory.CreateClient();
            var created = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer());
            changed = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!.Id;
            setup.Grants = [new(Capabilities.PbsOperate, ScopeType.All, null, null)];
            request = request with { VmIds = [], TargetKind = PlanTargetKind.Pbs, TargetId = changed, Steps = [new ActionStepDto { Kind = ActionStepKind.PbsVerify }] };
        }

        var id = (await setup.Planner.CreateAsync(request, _Alice, null, CancellationToken.None)).Id;
        var before = await setup.Planner.GetAsync(id, CancellationToken.None);
        if (resume)
            await setup.Planner.SetActiveAsync(id, false, _Alice, null, CancellationToken.None);
        await using (var db = await setup.Contexts.CreateDbContextAsync())
            await db.Endpoints.Where(e => e.Id == changed).ExecuteUpdateAsync(s => s.SetProperty(e => e.Protection, DatacenterProtection.Production));
        var server = pbs ? await setup.Factory.Services.GetRequiredService<IPbsServerRepository>().GetAsync(changed, CancellationToken.None)
            : await setup.Factory.Services.GetRequiredService<IInventoryService>().GetDatacenterAsync(changed, CancellationToken.None);
        Task SaveAsync() => resume ? setup.Planner.SetActiveAsync(id, true, _Alice, null, CancellationToken.None)
            : setup.Planner.UpdateAsync(id, request with { Name = "Nuit 2" }, _Alice, null, CancellationToken.None);

        var after = await setup.Planner.GetAsync(id, CancellationToken.None);
        await Assert.ThatAsync(SaveAsync, Locked());
        setup.Arming.Arm("alice", server!);
        await SaveAsync();
        setup.Arming.Disarm("alice", server!);
        await setup.RunAtNextAsync(id);

        var row = await setup.RowAsync(id);
        Assert.Multiple(() =>
        {
            Assert.That((before.IsToSave, after.IsToSave), Is.EqualTo((false, true)), "la page demande l'armement");
            Assert.That(setup.Launches, Has.Count.EqualTo(1), row.LastMessage);
        });
    }

    [Test]
    public async Task Resume_WhenApproved_ShouldBeFreeForItsAuthorAndAskAnybodyElse()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());
        setup.Arming.Disarm("alice", setup.Production);
        await setup.Planner.SetActiveAsync(id, false, _Alice, null, CancellationToken.None);

        await setup.Planner.SetActiveAsync(id, true, _Alice, null, CancellationToken.None);
        await setup.RunAtNextAsync(id);
        await setup.Planner.SetActiveAsync(id, false, _Bob, null, CancellationToken.None);
        await Assert.ThatAsync(() => setup.Planner.SetActiveAsync(id, true, _Bob, null, CancellationToken.None), Locked());
        var refused = await setup.RowAsync(id);
        setup.Arming.Arm("bob", setup.Production);
        await setup.Planner.SetActiveAsync(id, true, _Bob, null, CancellationToken.None);
        setup.Arming.Disarm("bob", setup.Production);
        await setup.RunAtNextAsync(id);

        Assert.Multiple(() =>
        {
            Assert.That((refused.UserId, refused.Active), Is.EqualTo(("alice", false)));
            Assert.That(setup.Launches.Select(l => l.User), Is.EqualTo(new[] { "alice", "bob" }));
        });
    }

    [Test]
    public async Task RunNow_WhenThePersonIsNotArmed_ShouldStillRefuse()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());
        setup.Arming.Disarm("alice", setup.Production);

        await Assert.ThatAsync(() => setup.Planner.RunNowAsync(id, _Alice, null, CancellationToken.None), Throws.InstanceOf<ApiException>());

        Assert.That(setup.Launches, Is.Empty);
        Assert.That((await setup.RowAsync(id)).Active, Is.True);
    }

    [Test]
    public async Task RunDue_WhenMadeByAKey_ShouldStillNeedTheArmingOfTheKey()
    {
        await using var setup = await SetupAsync();
        var key = _Alice with { TokenId = 7 };
        setup.Arming.Arm(key.ArmingId, setup.Production);
        var id = (await setup.Planner.CreateAsync(setup.Request(), key, new AccessInputs("alice", "alice@x", [], [], null, 7), CancellationToken.None)).Id;
        setup.Arming.Disarm(key.ArmingId, setup.Production);

        await setup.RunAtNextAsync(id);

        var row = await setup.RowAsync(id);
        Assert.That(setup.Launches, Is.Empty);
        Assert.That((row.Active, row.LastOutcome), Is.EqualTo((true, ActionRunOutcome.Refused)), "règle d'avant : refus, sans pause");
    }

    [Test]
    public async Task ForgetGuests_WhenAVmIsGone_ShouldKeepAValidApprovalOnly()
    {
        await using var setup = await SetupAsync();
        var approved = await setup.CreateArmedAsync(setup.Request() with { Name = "Approuvée", VmIds = [setup.VmIds[0], setup.VmIds[1]] });
        var changed = await setup.CreateArmedAsync(setup.Request() with { Name = "Changée", VmIds = [setup.VmIds[0], setup.VmIds[1]] });
        await setup.SetAsync(changed, row => row.StepsJson = "[]");

        await ActivatorUtilities.CreateInstance<ActionScheduleGuests>(setup.Factory.Services)
            .ForgetGuestsAsync(setup.Production.Id, [setup.VmIds[0]], DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None);
        await setup.RunAtNextAsync(approved);

        Assert.That((await setup.RowAsync(approved)).VmIdsJson, Is.EqualTo($"[{setup.VmIds[1]}]"));
        Assert.That(setup.Launches.Select(l => l.Name), Is.EqualTo(new[] { "Approuvée" }));
        Assert.That((await setup.RowAsync(changed)).LastMessage, Is.EqualTo(Messages.ActionPlanner_Refused_ToSave));
    }

    [Test]
    public async Task Upgrade_WhenSchedulesComeFromAnEarlierVersion_ShouldKeepTheProvenOnesAndMakeTheOthersWaitWithOneNotice()
    {
        await using var setup = await SetupAsync();
        var past = setup.Clock.GetUtcNow().AddMinutes(-1);
        var started = await setup.InsertAsync("Partie", r => (r.LastOutcome, r.NextRunAt) = (ActionRunOutcome.Started, past));
        var refused = await setup.InsertAsync("Refusée", r => r.LastOutcome = ActionRunOutcome.Refused);
        var never = await setup.InsertAsync("Jamais", _ => { });
        // Nothing but a backup: the planner asks for the arming of a production for every action.
        var backup = await setup.InsertAsync("Copie", r => (r.LastOutcome, r.StepsJson) = (ActionRunOutcome.Refused,
            JsonSerializer.Serialize<ActionStepDto[]>([new ActionStepDto { Kind = ActionStepKind.Backup, Storage = "pbs" }], ApiFactory.Json)));
        var once = await setup.InsertAsync("Une fois", r => (r.LastOutcome, r.NextRunAt, r.WhenJson) =
            (ActionRunOutcome.Started, past, JsonSerializer.Serialize(new ActionScheduleWhen { Repeat = ActionRepeat.Once, RunAt = past }, ApiFactory.Json)));
        var off = await setup.InsertAsync("Coupée", r => (r.Active, r.NextRunAt) = (false, null));
        var test = await setup.InsertAsync("Essai", r => (r.DatacenterId, r.Protection, r.LastOutcome, r.NextRunAt) =
            (setup.Test.Id, DatacenterProtection.Test, ActionRunOutcome.Refused, past));
        var byKey = await setup.InsertAsync("Clé", r => r.AccessJson = JsonSerializer.Serialize(new AccessInputs("alice", "alice@x", [], [], null, 7), ApiFactory.Json));
        var gone = await setup.InsertAsync("Partante", r => (r.UserId, r.UserEmail) = (AccountRules.LocalPrefix + "absent", "parti@x"));

        await setup.UpgradeAsync();

        var rows = new Dictionary<int, ActionScheduleRow>();
        foreach (var id in new[] { started, refused, never, backup, once, off, test, byKey, gone })
            rows[id] = await setup.RowAsync(id);
        var notices = await setup.WaitingLinesAsync("alice");
        var forAdmins = await setup.WaitingLinesAsync(AccountRules.LocalPrefix + "absent");
        Assert.Multiple(() =>
        {
            Assert.That(rows[started].Active, Is.True);
            Assert.That(rows[started].NextRunAt, Is.GreaterThan(setup.Clock.GetUtcNow()), "rien ne part au démarrage");
            foreach (var waiting in new[] { refused, never, backup, once, gone })
                Assert.That((rows[waiting].Active, rows[waiting].Arming, rows[waiting].LastMessage), Is.EqualTo((false, (string?)null, Messages.ActionPlanner_Refused_ToSave)), rows[waiting].Name);
            Assert.That((rows[off].Active, rows[off].LastMessage), Is.EqualTo((false, (string?)null)));
            Assert.That((rows[test].Active, rows[test].LastOutcome), Is.EqualTo((true, ActionRunOutcome.Refused)), "datacenter de test : comme avant");
            Assert.That(rows[byKey].Active, Is.True, "clé : sa règle d'avant");
            Assert.That(notices, Has.Count.EqualTo(1), "un seul avis");
            Assert.That(notices[0].Detail, Does.Contain("Refusée").And.Contain("Jamais").And.Contain("Copie").And.Contain("Une fois").And.Not.Contain("Partie").And.Not.Contain("Coupée"));
            Assert.That(notices[0].Detail, Does.Contain("ne sait pas si elles étaient voulues").And.Not.Contain("armement"));
            Assert.That(forAdmins.Single().Parts, Does.Contain(BellRules.ScheduleAuthorGoneKey));
        });

        await setup.Planner.RunDueAsync(CancellationToken.None);
        Assert.That(setup.Launches.Select(l => l.Name), Is.EqualTo(new[] { "Essai" }), "la production attend sa prochaine heure");
        await setup.RunAtNextAsync(started);
        Assert.That(setup.Launches.Select(l => l.Name), Does.Contain("Partie"));
    }

    [Test]
    public async Task Upgrade_WhenAPasskeySignatureIsKept_ShouldGoOnOnlyWhileItIsGood()
    {
        await using var setup = await SetupAsync();
        var good = await setup.InsertAsync("Signée", _ => { });
        var ended = await setup.InsertAsync("Finie", _ => { });
        var revoked = await setup.InsertAsync("Révoquée", r => r.LastOutcome = ActionRunOutcome.Started);
        PreuvePortee Proof(int id, TimeSpan left) => new(new PorteePasskey("cle", setup.Production.Id, "alice", ["24"], [], 10, setup.Clock.GetUtcNow() + left, $"plan:{id}"), "", "", "");
        await setup.Proofs.SaveAsync($"plan:{good}", Proof(good, TimeSpan.FromDays(3)), CancellationToken.None);
        await setup.Proofs.SaveAsync($"plan:{ended}", Proof(ended, TimeSpan.FromDays(-3)), CancellationToken.None);
        await setup.Proofs.SaveAsync($"plan:{revoked}", Proof(revoked, TimeSpan.FromDays(3)), CancellationToken.None);
        await using (var db = await setup.Contexts.CreateDbContextAsync())
            await db.PasskeyJobScopes.Where(p => p.Reference == $"plan:{revoked}").ExecuteUpdateAsync(s => s.SetProperty(p => p.RevokedAt, DateTimeOffset.UtcNow));

        await setup.UpgradeAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(setup.Seals.Read(await setup.RowAsync(good)), Is.EqualTo(ScheduleArmedBy.Passkey));
            Assert.That((await setup.RowAsync(ended)).Active, Is.False);
            Assert.That((await setup.RowAsync(revoked)).Active, Is.False);
        });
    }

    /// <summary>A snapshot to delete was approved when it was taken: it goes on, unless its time passed while wilco was stopped.</summary>
    [Test]
    public async Task Upgrade_WhenSnapshotsAreToBeDeleted_ShouldApproveOnlyThoseStillToCome()
    {
        await using var setup = await SetupAsync();
        var now = setup.Clock.GetUtcNow();
        SnapshotExpiryRow Row(string name, DateTimeOffset due) => new()
        {
            DatacenterId = setup.Production.Id, VmId = setup.VmIds[0], VmName = "vm", JobId = "snap-" + name, Snapshot = name, Mode = SnapshotAutoDelete.Hour, DueAt = due,
            State = SnapshotAutoState.Planned, CreatedAt = now.AddHours(-1), Protection = DatacenterProtection.Production, UserId = "alice", UserEmail = "alice@x",
            UserRolesJson = "[]", AccessJson = JsonSerializer.Serialize(new AccessInputs("alice", "alice@x", [], []), ApiFactory.Json)
        };
        await using (var db = await setup.Contexts.CreateDbContextAsync())
        {
            db.SnapshotExpiries.AddRange(Row("a-venir", now.AddHours(1)), Row("en-retard", now.AddMinutes(-1)));
            await db.SaveChangesAsync();
        }

        await setup.UpgradeAsync();

        await using var read = await setup.Contexts.CreateDbContextAsync();
        var rows = await read.SnapshotExpiries.Where(s => s.DatacenterId == setup.Production.Id).ToListAsync();
        Assert.That(rows.Where(r => setup.Seals.Read(r) is not null).Select(r => r.Snapshot), Is.EqualTo(new[] { "a-venir" }));
        await read.SnapshotExpiries.Where(s => s.DatacenterId == setup.Production.Id).ExecuteDeleteAsync();
    }

    [Test]
    public async Task HoldPlanned_WhenTheDatabaseIsReplaced_ShouldLeaveNoApproval()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());

        await using (var db = await setup.Contexts.CreateDbContextAsync())
            await DatabaseReplacement.HoldPlannedAsync(db, DateTimeOffset.UtcNow, CancellationToken.None);

        var row = await setup.RowAsync(id);
        Assert.That((row.Active, row.Arming), Is.EqualTo((false, (string?)null)));
    }

    private static NUnit.Framework.Constraints.IResolveConstraint Locked() =>
        Throws.InstanceOf<ApiException>().With.Property(nameof(ApiException.StatusCode)).EqualTo(StatusCodes.Status403Forbidden);

    private static ScheduleSeals OtherKey(byte seed = 1) => new(new EncryptionService(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Encryption:MasterKey"] = Convert.ToBase64String(SHA256.HashData([seed])) }).Build()));

    private async Task<Setup> SetupAsync()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var production = await ApiFactory.CreateDatacenterAsync(client);
        var test = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var inventory = factory.Services.GetRequiredService<IInventoryService>();
        var record = await inventory.GetDatacenterAsync(production.Id, CancellationToken.None);
        var vms = (await inventory.GetGuestsAsync(record, CancellationToken.None)).Select(g => g.VmId).Distinct().Take(2).ToList();
        return new Setup(factory, record, await inventory.GetDatacenterAsync(test.Id, CancellationToken.None), vms);
    }

    internal sealed class Clock : TimeProvider
    {
        private DateTimeOffset _Now = DateTimeOffset.UtcNow;
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");
        public override DateTimeOffset GetUtcNow() => _Now;
        public void Advance(TimeSpan by) => _Now += by;
        public void MoveTo(DateTimeOffset at) => _Now = at;
    }

    private sealed record Launch(string Name, string User, DateTimeOffset At, bool Inside, bool Outside, bool Status, bool Scheduled);

    private sealed record Line(string? Detail, string? Parts);

    private sealed class Setup : IAsyncDisposable
    {
        private readonly IAccessContext _Access = Substitute.For<IAccessContext>();
        private readonly ActionPlanRunner _Runner;
        private readonly Func<IPasskeyService, ActionPlanRunner> _RunnerWith;

        public Setup(ApiFactory factory, DatacenterRecord production, DatacenterRecord test, IReadOnlyList<int> vmIds)
        {
            (Factory, Production, Test, VmIds) = (factory, production, test, vmIds);
            Arming = new ArmingService(Clock, factory.Services.GetRequiredService<ISettingsService>(), factory.Services.GetRequiredService<RegistrePortees>());
            _Access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
            _Access.Allows(Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<string?>(), Arg.Any<string?>()).Returns(true);
            var resolver = Substitute.For<IAccessResolver>();
            resolver.ResolveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
                .Returns(_ => new EffectiveAccessDto { PrincipalId = "x", Grants = Grants });
            resolver.KeyNowAsync(7, Arg.Any<CancellationToken>()).Returns(new KeyNow(true, null, "plan"));
            var jobs = Substitute.For<IJobRunner>();
            jobs.StartAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), Arg.Any<IReadOnlyList<JobStep>>(), Arg.Any<int>(),
                Arg.Any<string?>(), Arg.Any<OperationCode?>()).Returns(async call =>
            {
                var (title, datacenter, user) = (call.ArgAt<string>(1), call.ArgAt<DatacenterRecord>(2), call.ArgAt<AppUser>(3));
                DuringLaunch?.Invoke();
                var inside = Arming.IsArmed(user.ArmingId, datacenter);
                var scheduled = ((IArmingService)Arming).IsScheduledRun;
                Task<bool> outside;
                // Another task of the same person, at the same moment.
                using (ExecutionContext.SuppressFlow())
                    outside = Task.Run(() => Arming.IsArmed(user.ArmingId, datacenter));
                Launches.Add(new Launch(title.Split(" : ")[0], user.Id, Clock.GetUtcNow(), inside, await outside, Arming.Status(user.ArmingId, datacenter).IsArmed, scheduled));
                return new JobDto { Id = "job" + Launches.Count, Title = title, Tool = ToolIds.ActionPlanner, DatacenterId = datacenter.Id, DatacenterName = "DC", RequestedBy = user.Email };
            });
            _RunnerWith = passkeys => ActivatorUtilities.CreateInstance<ActionPlanRunner>(factory.Services, jobs, Arming, resolver, (TimeProvider)Clock, passkeys);
            _Runner = _RunnerWith(factory.Services.GetRequiredService<IPasskeyService>());
            Planner = PlannerWith(Seals);
        }

        public ApiFactory Factory { get; }
        public DatacenterRecord Production { get; }
        public DatacenterRecord Test { get; }
        public IReadOnlyList<int> VmIds { get; }
        public Clock Clock { get; } = new();
        public ArmingService Arming { get; }
        public ActionPlannerService Planner { get; }
        public List<Launch> Launches { get; } = [];
        public Action? DuringLaunch { get; set; }

        /// <summary>Whether the person in front of the screen has the rights of the planner.</summary>
        public void Allow(bool allowed) => _Access.Allows(Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<string?>(), Arg.Any<string?>()).Returns(allowed);

        public IReadOnlyList<AccessGrant> Grants { get; set; } = [new(Capabilities.VmPower, ScopeType.All, null, null), new(Capabilities.VmBackups, ScopeType.All, null, null)];
        public ScheduleSeals Seals => Factory.Services.GetRequiredService<ScheduleSeals>();
        public IPasskeyJobScopeStore Proofs => Factory.Services.GetRequiredService<IPasskeyJobScopeStore>();
        public IDbContextFactory<WilcoDbContext> Contexts => Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();

        public ActionPlannerService PlannerWith(ScheduleSeals seals) =>
            ActivatorUtilities.CreateInstance<ActionPlannerService>(Factory.Services, _Access, (IActionPlanRunner)_Runner, Arming, seals, (TimeProvider)Clock);

        /// <summary>The scheduler, its passkeys judged as <paramref name="passkeys" /> says.</summary>
        public ActionPlannerService PlannerWith(IPasskeyService passkeys) =>
            ActivatorUtilities.CreateInstance<ActionPlannerService>(Factory.Services, _Access, (IActionPlanRunner)_RunnerWith(passkeys), Arming, Seals, (TimeProvider)Clock, passkeys);

        public ActionScheduleRequest Request(ActionScheduleWhen? when = null) => new()
        {
            DatacenterId = Production.Id, Name = "Nuit", VmIds = [VmIds[0]], Steps = [new ActionStepDto { Kind = ActionStepKind.Reboot }],
            When = when ?? new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(3, 0) }
        };

        public async Task<int> CreateArmedAsync(ActionScheduleRequest request)
        {
            Arming.Arm("alice", Production);
            return (await Planner.CreateAsync(request, _Alice, null, CancellationToken.None)).Id;
        }

        /// <summary>The clock goes to the next time of the schedule, then the scheduler passes; <paramref name="skipped" />: the time is only caught up, too late.</summary>
        public async Task RunAtNextAsync(int id, ActionPlannerService? planner = null, bool skipped = false)
        {
            var next = (await RowAsync(id)).NextRunAt!.Value;
            if (!skipped)
                Clock.MoveTo(next.AddSeconds(5));
            await (planner ?? Planner).RunDueAsync(CancellationToken.None);
        }

        public async Task<ActionScheduleRow> RowAsync(int id)
        {
            await using var db = await Contexts.CreateDbContextAsync();
            return await db.ActionSchedules.AsNoTracking().SingleAsync(s => s.Id == id);
        }

        public async Task SetAsync(int id, Action<ActionScheduleRow> change)
        {
            await using var db = await Contexts.CreateDbContextAsync();
            change(await db.ActionSchedules.SingleAsync(s => s.Id == id));
            await db.SaveChangesAsync();
        }

        /// <summary>Row as an earlier version left it: no arming of its own.</summary>
        public async Task<int> InsertAsync(string name, Action<ActionScheduleRow> change)
        {
            var now = Clock.GetUtcNow();
            var row = new ActionScheduleRow
            {
                DatacenterId = Production.Id, Name = name, VmIdsJson = $"[{VmIds[0]}]", StepsJson = JsonSerializer.Serialize(Request().Steps, ApiFactory.Json),
                WhenJson = JsonSerializer.Serialize(Request().When, ApiFactory.Json), Active = true, NextRunAt = now.AddHours(6), CreatedAt = now.AddDays(-9), UpdatedAt = now.AddDays(-9),
                Protection = DatacenterProtection.Production, UserId = "alice", UserEmail = "alice@x", UserRolesJson = "[]",
                AccessJson = JsonSerializer.Serialize(new AccessInputs("alice", "alice@x", [], []), ApiFactory.Json)
            };
            change(row);
            await using var db = await Contexts.CreateDbContextAsync();
            db.ActionSchedules.Add(row);
            await db.SaveChangesAsync();
            return row.Id;
        }

        public Task UpgradeAsync() => ActivatorUtilities.CreateInstance<ScheduleUpgrade>(Factory.Services, (TimeProvider)Clock).RunAsync(CancellationToken.None);

        public async Task<IReadOnlyList<Line>> AuditAsync(string action, string userId)
        {
            await using var db = await Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
            return [.. (await db.AuditLog.AsNoTracking().Where(a => a.Action == action && a.UserId == userId).ToListAsync()).Select(a => new Line(a.Details, a.DetailParts))];
        }

        /// <summary>Lines written by wilco for the bell: schedules that wait.</summary>
        public async Task<IReadOnlyList<Line>> WaitingLinesAsync(string userId) =>
            [.. (await AuditAsync(AuditActions.ActionSchedulePause, userId)).Where(l => l.Parts?.Contains("ActionPlanner_Audit_ToSave", StringComparison.Ordinal) == true
                                                                                         || l.Parts?.Contains(BellRules.ScheduleAuthorGoneKey, StringComparison.Ordinal) == true)];

        // The rows of a test never wait for the next one.
        public async ValueTask DisposeAsync()
        {
            await using var db = await Contexts.CreateDbContextAsync();
            await db.ActionSchedules.ExecuteUpdateAsync(s => s.SetProperty(x => x.Active, false));
        }
    }
}
