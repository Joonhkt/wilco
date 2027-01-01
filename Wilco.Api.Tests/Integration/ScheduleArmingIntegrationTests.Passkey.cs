using System.Net.Http.Json;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tunnel;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Integration;

/// <summary>The same promise when productions are armed by passkey: signed once, or approved before.</summary>
public sealed partial class ScheduleArmingIntegrationTests
{
    private const string AliceKey = "passkey-alice";
    private static readonly AppUser _Admin = new("oid-admin", "admin@x", [UserRoles.DevOps], null, null);

    /// <summary>Remote connector: the signature has an end; its author is told 7 days or 10 runs before, never for one without an end.</summary>
    [TestCase(8, 89, false)]
    [TestCase(8, 90, true)]
    [TestCase(6, 0, true)]
    [TestCase(null, 5000, false)]
    public async Task Bell_WhenTheSignatureOfAScheduleEndsSoon_ShouldTellItsAuthor(int? days, int runs, bool told)
    {
        await using var setup = await SetupAsync();
        var id = await setup.InsertAsync("Signée", _ => { });
        var end = days is { } left ? DateTimeOffset.UtcNow.AddDays(left) : PorteePasskey.SansFin;
        await setup.Proofs.SaveAsync($"plan:{id}", new PreuvePortee(new PorteePasskey("cle", setup.Production.Id, "alice", ["24"], [], 100, end, "plan:x"), "", "", ""),
            CancellationToken.None);
        await using (var db = await setup.Contexts.CreateDbContextAsync())
            await db.PasskeyJobScopes.Where(p => p.Reference == $"plan:{id}").ExecuteUpdateAsync(s => s.SetProperty(p => p.Runs, runs));

        var bell = await setup.Factory.Services.GetRequiredService<IBellService>().GetAsync(new BellViewer("alice", "alice@x", new HashSet<BellFamily> { BellFamily.Tasks }, false,
            new ConnectivityViewer(false, new HashSet<string>(), false), new EffectiveAccessDto { PrincipalId = "alice" }, _Alice), CancellationToken.None);

        Assert.That(bell.Items.Count(i => i.Title.Contains("Signée", StringComparison.Ordinal)), Is.EqualTo(told ? 1 : 0));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Preview_WhenPasskeysAreAboutToBeAsked_ShouldNameTheSchedulesARemoteConnectorWantsSigned(bool judgedHere)
    {
        await using var setup = await SetupAsync();
        await setup.CreateArmedAsync(setup.Request());
        await setup.CreateArmedAsync(setup.Request() with { Name = "Test", DatacenterId = setup.Test.Id });
        await setup.InsertAsync("En attente", _ => { });
        var passkeys = Substitute.For<IPasskeyService>();
        passkeys.IsJudgedHere(Arg.Any<DatacenterRecord>()).Returns(judgedHere);

        var preview = await PreviewAsync();

        Assert.That((preview.Continuing, string.Join(",", preview.ToSign)), Is.EqualTo(judgedHere ? (1, "") : (0, "Nuit")));
        Assert.That(preview.ByModule, Is.False);

        await GiveAsync("traefik");
        Assert.That((await PreviewAsync()).ByModule, Is.False);
        await GiveAsync("pbs");
        Assert.That((await PreviewAsync()).ByModule, Is.True, "an action of several signatures is refused there");

        Task<PasskeySchedulesDto> PreviewAsync() => ActivatorUtilities.CreateInstance<SchedulePasskeys>(setup.Factory.Services, passkeys).PreviewAsync(CancellationToken.None);

        async Task GiveAsync(string product)
        {
            await using var db = await setup.Contexts.CreateDbContextAsync();
            db.ModulePlaces.Add(new ModulePlaceRow { Kind = product, Record = "r1", Module = "m1", Place = product });
            await db.SaveChangesAsync();
        }
    }

    [Test]
    public async Task RunDue_WhenApprovedByCodeBeforePasskeys_ShouldStillLeaveWithoutOpeningItsAuthor()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request() with { Steps = [new ActionStepDto { Kind = ActionStepKind.PackagesUpdate }, new ActionStepDto { Kind = ActionStepKind.Reboot }] });
        setup.Grants = [.. setup.Grants, new AccessGrant(Capabilities.VmConfig, ScopeType.All, null, null)];
        setup.Arming.Disarm("alice", setup.Production);
        await using var passkeys = await PasskeysAsync(setup);
        var bindings = Bindings(setup, setup.Production);

        await setup.RunAtNextAsync(id);
        setup.Clock.Advance(TimeSpan.FromDays(33));
        await setup.RunAtNextAsync(id, skipped: true);
        await setup.RunAtNextAsync(id);

        var row = await setup.RowAsync(id);
        Assert.Multiple(() =>
        {
            Assert.That(setup.Launches, Has.Count.EqualTo(2), row.LastMessage);
            Assert.That(bindings, Is.All.EqualTo(new Binding(null, null, CodesVeto.NonArme, CodesVeto.NonArme)));
            Assert.That(setup.Launches.Select(l => (l.Outside, l.Status)), Is.All.EqualTo((false, false)));
            Assert.That(row.Active, Is.True);
        });
    }

    /// <summary>
    ///     A connector outside the stack does not take what the core approved before the passkey: one refusal, then every schedule of the author that this
    ///     connector would refuse waits, whatever its time, and the author's bell says it once.
    /// </summary>
    [Test]
    public async Task RunDue_WhenApprovedByCodeBehindARemoteConnector_ShouldWaitToBeSavedInsteadOfFailingEachTime()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request() with { Name = "Distante nuit" });
        var later = await setup.CreateArmedAsync(setup.Request(new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(5, 0) }) with { Name = "Distante aube" });
        var onTest = (await setup.Planner.CreateAsync(setup.Request(new ActionScheduleWhen { Repeat = ActionRepeat.Monthly, Time = new TimeOnly(5, 0), DayOfMonth = 1 }) with
        {
            Name = "Distante essai", DatacenterId = setup.Test.Id
        }, _Alice, null, CancellationToken.None)).Id;
        setup.Arming.Disarm("alice", setup.Production);
        await using var passkeys = await PasskeysAsync(setup);
        using var remote = await RemotePlanner.CreateAsync(setup);

        await setup.RunAtNextAsync(id, remote.Planner);
        setup.Clock.Advance(TimeSpan.FromDays(3));
        await remote.Planner.RunDueAsync(CancellationToken.None);

        var (row, other, test) = (await setup.RowAsync(id), await setup.RowAsync(later), await setup.RowAsync(onTest));
        var bell = await BellAsync(setup, "alice", BellFamily.Tasks, "Distante");
        var admins = await BellAsync(setup, "admin", BellFamily.Admin, "Distante");
        await using var db = await setup.Contexts.CreateDbContextAsync();
        var runs = await db.ActionScheduleRuns.CountAsync(r => r.ScheduleId == id);
        Assert.Multiple(() =>
        {
            Assert.That(setup.Launches, Is.Empty);
            foreach (var waiting in new[] { row, other })
                Assert.That((waiting.Active, waiting.LastMessage), Is.EqualTo((false, Messages.ActionPlanner_Refused_ToSave)), waiting.Name);
            Assert.That(test.Active, Is.True, "datacenter de test : rien à approuver");
            Assert.That(runs, Is.EqualTo(1), "un seul refus");
            Assert.That(bell, Has.Count.EqualTo(1), "une seule ligne dans la cloche : " + string.Join(" | ", bell));
            Assert.That(string.Concat(bell), Does.Contain("Distante nuit").And.Contain("Distante aube").And.Not.Contain("Distante essai"));
            Assert.That(admins, Is.Empty, "l'auteur est là");
        });
    }

    /// <summary>Approved while its server was a test one: one refusal, then it waits with the others of its author, and nothing starts if the server goes back.</summary>
    [TestCase("datacenter")]
    [TestCase("pbs")]
    [TestCase("key")]
    public async Task RunDue_WhenItsServerBecameAProduction_ShouldWaitAndTellItsAuthorOnce(string what)
    {
        await using var setup = await SetupAsync();
        var (changed, name) = (setup.Test.Id, "Devenue " + what);
        var request = setup.Request() with { DatacenterId = setup.Test.Id, Name = name + " nuit" };
        if (what == "pbs")
        {
            using var client = setup.Factory.CreateClient();
            var created = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer());
            changed = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!.Id;
            setup.Grants = [new(Capabilities.PbsOperate, ScopeType.All, null, null)];
            request = request with { VmIds = [], TargetKind = PlanTargetKind.Pbs, TargetId = changed, Steps = [new ActionStepDto { Kind = ActionStepKind.PbsVerify }] };
        }

        var (user, inputs) = what == "key" ? (_Alice with { TokenId = 7 }, new AccessInputs("alice", "alice@x", [], [], null, 7)) : (_Alice, null);
        setup.Arming.Arm(user.ArmingId, setup.Test);
        var id = (await setup.Planner.CreateAsync(request, user, inputs, CancellationToken.None)).Id;
        var later = (await setup.Planner.CreateAsync(request with { Name = name + " aube", When = request.When with { Time = new TimeOnly(5, 0) } }, user, inputs, CancellationToken.None)).Id;
        async Task ProtectAsync(DatacenterProtection protection)
        {
            await using var db = await setup.Contexts.CreateDbContextAsync();
            await db.Endpoints.Where(e => e.Id == changed).ExecuteUpdateAsync(s => s.SetProperty(e => e.Protection, protection));
        }

        await ProtectAsync(DatacenterProtection.Production);
        await setup.RunAtNextAsync(id);
        await ProtectAsync(DatacenterProtection.Test);
        for (var i = 0; i < 3; i++)
        {
            setup.Clock.Advance(TimeSpan.FromHours(2));
            await setup.Planner.RunDueAsync(CancellationToken.None);
        }

        var (row, other) = (await setup.RowAsync(id), await setup.RowAsync(later));
        var bell = await BellAsync(setup, "alice", BellFamily.Tasks, name);
        Assert.Multiple(() =>
        {
            Assert.That(setup.Launches, Is.Empty, "rien ne repart seul");
            Assert.That((row.Active, row.NextRunAt, other.Active, other.NextRunAt), Is.EqualTo((false, (DateTimeOffset?)null, false, (DateTimeOffset?)null)), "en pause");
            Assert.That(row.LastMessage, Does.Contain("passé en production").And.Contain("enregistrez-la"));
            Assert.That(other.LastMessage, Is.EqualTo(Messages.ActionPlanner_Refused_ToSave));
            Assert.That(bell, Has.Count.EqualTo(1), "une seule ligne dans la cloche : " + string.Join(" | ", bell));
            Assert.That(string.Concat(bell), Does.Contain(name + " nuit").And.Contain(name + " aube"));
        });
    }

    /// <summary>An author without an account has no rights left: their schedules wait instead of being refused at each time, and the administrators are told once.</summary>
    [TestCase(true, false)]
    [TestCase(false, false)]
    [TestCase(false, true)]
    public async Task RunDue_WhenTheAuthorIsGone_ShouldWaitAndTellTheAdministratorsOnce(bool behindARemoteConnector, bool onTest)
    {
        await using var setup = await SetupAsync();
        var absent = new AppUser(AccountRules.LocalPrefix + "parti", "parti@x", [UserRoles.DevOps], null, null);
        var name = "Orpheline " + (behindARemoteConnector ? "distante" : onTest ? "essai" : "locale");
        var datacenter = onTest ? setup.Test : setup.Production;
        setup.Arming.Arm(absent.ArmingId, datacenter);
        var id = (await setup.Planner.CreateAsync(setup.Request() with { Name = name + " nuit", DatacenterId = datacenter.Id }, absent, null, CancellationToken.None)).Id;
        await setup.Planner.CreateAsync(setup.Request(new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(5, 0) }) with
        {
            Name = name + " aube", DatacenterId = datacenter.Id
        }, absent, null, CancellationToken.None);
        setup.Arming.Disarm(absent.ArmingId, datacenter);
        // What the rights of a deleted or disabled account amount to.
        setup.Grants = [];
        await using var passkeys = behindARemoteConnector ? await PasskeysAsync(setup) : null;
        using var remote = behindARemoteConnector ? await RemotePlanner.CreateAsync(setup) : null;
        var planner = remote?.Planner ?? setup.Planner;

        await setup.RunAtNextAsync(id, planner);
        setup.Clock.Advance(TimeSpan.FromDays(3));
        await planner.RunDueAsync(CancellationToken.None);

        var row = await setup.RowAsync(id);
        var admins = await BellAsync(setup, "admin", BellFamily.Admin, name);
        Assert.Multiple(() =>
        {
            Assert.That(setup.Launches, Is.Empty);
            Assert.That((row.Active, row.LastMessage), Is.EqualTo((false, Messages.ActionPlanner_Refused_ToSave)));
            Assert.That(admins, Has.Count.EqualTo(1), "une seule ligne pour les administrateurs : " + string.Join(" | ", admins));
            Assert.That(string.Concat(admins), Does.Contain(name + " nuit").And.Contain(name + " aube"));
        });
    }

    [Test]
    public async Task Waiting_WhenTheAuthorLeftTheDirectory_ShouldTellTheAdministrators()
    {
        await using var setup = await SetupAsync();
        var resolver = Substitute.For<IAccessResolver>();
        resolver.GoneAsync("oidc:partie", Arg.Any<CancellationToken>()).Returns(true);

        await ActivatorUtilities.CreateInstance<ScheduleNotices>(setup.Factory.Services, resolver)
            .WaitingAsync("oidc:partie", "partie@x", [("Annuaire nuit", setup.Production.Id)], false, CancellationToken.None);

        Assert.That(await BellAsync(setup, "admin", BellFamily.Admin, "Annuaire nuit"), Has.Count.EqualTo(1));
    }

    /// <summary>Lines of a person's bell, of one family, that name <paramref name="about" />.</summary>
    private static async Task<IReadOnlyList<string>> BellAsync(Setup setup, string person, BellFamily family, string about)
    {
        var bell = await setup.Factory.Services.GetRequiredService<IBellService>().GetAsync(new BellViewer(person, person + "@x", new HashSet<BellFamily> { family }, false,
            new ConnectivityViewer(false, new HashSet<string>(), false), new EffectiveAccessDto { PrincipalId = person }, new AppUser(person, person + "@x", [UserRoles.DevOps], null, null)),
            CancellationToken.None);
        return [.. bell.Items.Select(i => i.Title).Where(t => t.Contains(about, StringComparison.Ordinal))];
    }

    /// <summary>The scheduler of a production whose connector is outside the stack.</summary>
    private sealed class RemotePlanner(ActionPlannerService planner, string folder) : IDisposable
    {
        public ActionPlannerService Planner { get; } = planner;

        public static async Task<RemotePlanner> CreateAsync(Setup setup)
        {
            var folder = Directory.CreateTempSubdirectory("wilco-programmations-").FullName;
            var (file, now) = (Path.Combine(folder, "connecteurs.json"), DateTimeOffset.UtcNow);
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(
                new[] { new EnrolementConnecteur("c1", "Prod", [setup.Production.Id], EtatEnrolement.Lie, now, now.AddHours(1), "admin") }, JsonSerializerOptions.Web));
            return new RemotePlanner(setup.PlannerWith(ActivatorUtilities.CreateInstance<PasskeyService>(setup.Factory.Services,
                new ServiceEnrolement(AcInterne.Creer(now), file, TimeProvider.System, NullLogger<ServiceEnrolement>.Instance))), folder);
        }

        public void Dispose() => Directory.Delete(folder, true);
    }

    [Test]
    public async Task RunDue_WhenSignedOnce_ShouldLeaveAtEachTimeUntilThePasskeyIsRemoved()
    {
        await using var setup = await SetupAsync();
        await using var passkeys = await PasskeysAsync(setup);
        var id = (await setup.Planner.CreateAsync(await SignedAsync(setup, setup.Request()), _Alice, null, CancellationToken.None)).Id;
        var bindings = Bindings(setup, setup.Production);

        await setup.RunAtNextAsync(id);
        setup.Clock.Advance(TimeSpan.FromDays(400));
        await setup.RunAtNextAsync(id, skipped: true);
        setup.Arming.Disarm("alice", setup.Production);
        for (var i = 0; i < 101; i++)
            await setup.RunAtNextAsync(id);
        var signed = setup.Launches.Count;
        // Removed while the setting is off: under it, another administrator would have to sign the removal.
        await ProductionPasskeyTestSetup.SetAsync(setup.Factory.Services, false);
        await setup.Factory.Services.GetRequiredService<IPasskeyService>().RemoveForAsync(_Admin, "alice", AliceKey, CancellationToken.None);
        await ProductionPasskeyTestSetup.SetAsync(setup.Factory.Services, true);
        await setup.RunAtNextAsync(id);

        var row = await setup.RowAsync(id);
        Assert.Multiple(() =>
        {
            Assert.That(signed, Is.EqualTo(102), row.LastMessage);
            Assert.That(bindings.Select(b => (b.Plan, b.Outside)), Is.All.EqualTo(((string?)null, CodesVeto.NonArme)));
            Assert.That(setup.Launches, Has.Count.EqualTo(signed), "la passkey est retirée");
            Assert.That((row.Active, row.LastMessage), Is.EqualTo((false, Messages.ActionPlanner_Refused_ToSave)));
        });
    }

    /// <summary>The signature covers what was scheduled: fewer actions, or another schedule's backup server, is not it.</summary>
    [Test]
    public async Task Create_WhenTheSignatureLeavesOutAnAction_ShouldRefuse()
    {
        await using var setup = await SetupAsync();
        await using var passkeys = await PasskeysAsync(setup);
        var signed = await SignedAsync(setup, setup.Request());

        Assert.That(() => setup.Planner.CreateAsync(signed with { Steps = [new ActionStepDto { Kind = ActionStepKind.PackagesUpdate }] }, _Alice, null, CancellationToken.None),
            Throws.InstanceOf<ApiException>().With.Message.EqualTo(Messages.Error_Passkey_NoSchedule));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task RunDue_WhenItActsOnAProductionPbs_ShouldOpenItUnderTheSameSignature(bool inProduction)
    {
        await using var setup = await SetupAsync();
        await using var passkeys = await PasskeysAsync(setup);
        using var client = setup.Factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer(protection: DatacenterProtection.Production));
        var server = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
        var pbs = (await setup.Factory.Services.GetRequiredService<IPbsServerRepository>().GetAsync(server.Id, CancellationToken.None))!;
        setup.Grants = [new(Capabilities.PbsOperate, ScopeType.All, null, null)];
        var request = setup.Request() with
        {
            DatacenterId = inProduction ? setup.Production.Id : setup.Test.Id, VmIds = [], TargetKind = PlanTargetKind.Pbs, TargetId = server.Id,
            Steps = [new ActionStepDto { Kind = ActionStepKind.PbsVerify }]
        };
        var withoutPbs = await SignedAsync(setup, request);
        Assert.That(() => setup.Planner.CreateAsync(withoutPbs, _Alice, null, CancellationToken.None), Throws.InstanceOf<ApiException>(), "le PBS n'est pas nommé");

        var id = (await setup.Planner.CreateAsync(await SignedAsync(setup, request, server.Id), _Alice, null, CancellationToken.None)).Id;
        var bindings = Bindings(setup, pbs);
        await setup.RunAtNextAsync(id);
        await setup.RunAtNextAsync(id);

        var row = await setup.RowAsync(id);
        Assert.Multiple(() =>
        {
            Assert.That(setup.Launches, Has.Count.EqualTo(2), row.LastMessage);
            Assert.That(bindings.Select(b => (b.Plan, b.Outside)), Is.All.EqualTo(((string?)null, CodesVeto.NonArme)));
        });
    }

    /// <summary>The backup of a node is free of arming like that of a VM; the update of its script is a job of its own, that the signature has to cover.</summary>
    [Test]
    public async Task RunDue_WhenItBacksUpANodeAndUpdatesItsScript_ShouldBeSignedAndOpenBoth()
    {
        await using var setup = await SetupAsync();
        await using var passkeys = await PasskeysAsync(setup);
        setup.Grants = [new(Capabilities.NodesMaintenance, ScopeType.All, null, null), new(Capabilities.IntegrationsManage, ScopeType.All, null, null)];
        var node = (await setup.Factory.Services.GetRequiredService<IInventoryService>().GetNodesAsync(setup.Production, CancellationToken.None))[0].Name;
        var request = setup.Request() with
        {
            VmIds = [], TargetKind = PlanTargetKind.Node, NodeNames = [node],
            Steps = [new ActionStepDto { Kind = ActionStepKind.NodeHostBackup }, new ActionStepDto { Kind = ActionStepKind.NodeSshScript }]
        };
        var scripts = new List<string?>();
        setup.DuringLaunch = () => scripts.Add(setup.Arming.BindJobScope(Guid.NewGuid().ToString("N"), "alice", setup.Production,
            OperationCodes.ForTool(ToolIds.ClusterNodeScripts) + "1.26A-1", setup.Clock.GetUtcNow().AddHours(1)));

        var id = (await setup.Planner.CreateAsync(await SignedAsync(setup, request), _Alice, null, CancellationToken.None)).Id;
        await setup.RunAtNextAsync(id);

        var row = await setup.RowAsync(id);
        Assert.Multiple(() =>
        {
            Assert.That(setup.Launches, Has.Count.EqualTo(1), row.LastMessage);
            Assert.That(scripts, Is.EqualTo(new string?[] { null }), "la mise à jour du script est signée");
            Assert.That(ArmingExemptions.Match(NodeSshCommand.HostBackup), Is.Not.Null, "la sauvegarde du nœud n'attend aucun armement");
        });
    }

    /// <summary>What a run may start on a server: its own job, a package update, a VM deletion, and the same job from another task of the person.</summary>
    private sealed record Binding(string? Plan, string? Update, string? Delete, string? Outside);

    private static List<Binding> Bindings(Setup setup, DatacenterRecord server)
    {
        var seen = new List<Binding>();
        setup.DuringLaunch = () =>
        {
            string? Bind(string code) => setup.Arming.BindJobScope(Guid.NewGuid().ToString("N"), "alice", server, code + "1.26A-1", setup.Clock.GetUtcNow().AddHours(1));
            var plan = OperationCodes.ForTool(ToolIds.ActionPlanner).ToString();
            // A thread of its own: a waited task could run on this one, inside the run.
            string? outside = null;
            var other = new Thread(() => outside = Bind(plan));
            other.UnsafeStart();
            other.Join();
            seen.Add(new Binding(Bind(plan), Bind("1181"), Bind("1173"), outside));
        };
        return seen;
    }

    private static async Task<ActionScheduleRequest> SignedAsync(Setup setup, ActionScheduleRequest request, string? pbs = null)
    {
        var challenge = await setup.Factory.Services.GetRequiredService<IPasskeyService>().JobChallengeAsync(_Alice, request.DatacenterId, "plan",
            PasskeyPlan.ForActionPlanRuns(request.Steps.Select(s => s.Kind)).ToRequest(), null, CancellationToken.None, pbs);
        Assert.That(challenge.Until, Is.Null, "aucune date de fin");
        return request with { Passkey = ProductionPasskeyTestSetup.Answer(challenge, AliceKey) };
    }

    private static async Task<IAsyncDisposable> PasskeysAsync(Setup setup)
    {
        await ProductionPasskeyTestSetup.SetAsync(setup.Factory.Services, true);
        await ProductionPasskeyTestSetup.AddAsync(setup.Factory.Services, "alice", AliceKey);
        return new PasskeysOff(setup.Factory.Services);
    }

    private sealed class PasskeysOff(IServiceProvider services) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await services.GetRequiredService<IStockPasskeys>().RetirerAsync(AliceKey, CancellationToken.None);
            await ProductionPasskeyTestSetup.SetAsync(services, false);
        }
    }
}
