using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Api.Services;
using Wilco.Api.Tests.LinkedModules;
using Wilco.Contrats.Modules;

namespace Wilco.Api.Tests.Integration;

/// <summary>The servers of wilco behind the places: which module serves them, what it changes to the arming, and who makes an order.</summary>
public sealed partial class LinkedModulesIntegrationTests
{
    private static readonly AppUser _Person = new(_Tester, "tester@example.com", [], null, null);
    private static readonly AppUser _Key = _Person with { TokenId = 7000 };
    private static readonly AppUser _Scheduled = _Person with { Automated = true };

    private ModulePlaces Places => _Api.Services.GetRequiredService<ModulePlaces>();
    private RecordKeepers Keepers => _Api.Services.GetRequiredService<RecordKeepers>();
    private IArmingService Arming => _Api.Services.GetRequiredService<IArmingService>();

    // --- Which place serves which server ---

    [Test]
    public async Task PlaceOf_WhenARecordIsGiven_ShouldBeThatPlaceUntilItIsTakenBack()
    {
        var (id, _, _) = await LinkedAsync(Protection.Test);
        Assert.That(await Places.OfAsync("dns-example", "7", CancellationToken.None), Is.Null);
        Assert.That(await CodeOfAsync(Places.GiveAsync("dns-example", "7", "dns-9", CancellationToken.None)), Is.EqualTo(ModuleErrorCodes.UnknownPlace));

        await GiveAsync("dns-example", "6");
        await Places.ForgetAsync("dns-example", "6", CancellationToken.None);
        await GiveAsync("dns-example", "7");
        await GiveAsync("dns-example", "7");
        Assert.That(await Places.OfAsync("dns-example", "7", CancellationToken.None), Is.EqualTo("dns-1"));
        Assert.That(await Places.OfAsync("dns-example", "6", CancellationToken.None), Is.Null);

        // Gone: never "no module", which would send the orders to the client of the core.
        await Links.RemoveAsync(id);
        var gone = await Assert.ThrowsAsync<ApiException>(() => Places.OfAsync("dns-example", "7", CancellationToken.None));
        Assert.That((gone!.StatusCode, gone.Code), Is.EqualTo((404, ModuleErrorCodes.UnknownPlace)));
        Assert.That(gone.Message, Does.EndWith("modules take-back dns-example 7"));

        Assert.That(await Places.TakeBackAsync("dns-example", "7", CancellationToken.None), Is.True);
        Assert.That(await Places.OfAsync("dns-example", "7", CancellationToken.None), Is.Null);
        Assert.That(await Places.TakeBackAsync("dns-example", "7", CancellationToken.None), Is.False);
        Assert.That(await AuditAsync(), Does.Contain(nameof(Messages.AuditText_Module_TakenBack)));
    }

    [Test]
    public async Task Accept_WhenItReplacesAModule_ShouldServeTheSameServers()
    {
        var (id, _, _) = await LinkedAsync(Protection.Test);
        await GiveAsync("dns-example", "7");

        var (now, _, _) = await LinkedAsync(Protection.Test, replaces: id);

        Assert.That(now, Is.Not.EqualTo(id));
        Assert.That(await Places.OfAsync("dns-example", "7", CancellationToken.None), Is.EqualTo("dns-1"));
    }

    // --- To link by hand ---

    [Test]
    public async Task Servers_WhenOneIsServedByALinkedModule_ShouldGiveTheOthersOfThisProductOnly()
    {
        var (id, far, _) = await LinkedAsync(Protection.Test, product: "pbs");
        await ServersAsync();
        async Task<List<ModuleFreeServerDto>> FreeAsync() => (await SendAsync<List<ModuleFreeServerDto>>(HttpMethod.Get, $"/api/modules/{id}/servers")).Data!;

        Assert.That(await FreeAsync(), Is.EqualTo(new[]
        {
            new ModuleFreeServerDto("backup-production", "backup-production", "https://192.0.2.1:8006", 0),
            new ModuleFreeServerDto("backup-test", "backup-test", "https://192.0.2.1:8006", 0)
        }));
        await GiveAsync("pbs", "backup-test");
        Assert.That((await FreeAsync()).Select(s => s.Record), Is.EqualTo(new[] { "backup-production" }));

        // Its module is gone: another one may serve it.
        await Links.RemoveAsync(id);
        (id, _, _) = await LinkedAsync(Protection.Test, product: "pbs");
        Assert.That((await FreeAsync()).Select(s => s.Record), Is.EqualTo(new[] { "backup-production", "backup-test" }));
        Assert.That(far.Received, Is.Zero, "the module is asked nothing");
    }

    // SECURITY. The page of the modules opens no server by itself.
    [TestCase("pbs", "", null)]
    [TestCase("pbs", Capabilities.Pbs, null)]
    [TestCase("pbs", Capabilities.Datacenters, "backup-test")]
    [TestCase("haproxy", Capabilities.VmConfig, null)]
    [TestCase("haproxy", Capabilities.IntegrationsManage, "edge-haproxy")]
    [TestCase("traefik", Capabilities.IntegrationsManage, "edge-traefik")]
    [TestCase("docker", "", null)]
    [TestCase("docker", Capabilities.VmConfig, "production/101")]
    public async Task Servers_WhenThePersonMayChangeSomeOnly_ShouldNotGiveTheOthers(string product, string functions, string? expected)
    {
        var (id, _, _) = await LinkedAsync(Protection.Test, product: product);
        await UnreachableAsync();
        await ServersAsync("production", "backup-test");
        await using (var db = await _Api.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            foreach (var number in new[] { 101, 102 })
                db.DockerHosts.Add(new DockerHostRow { DatacenterId = "production", VmId = number, Address = "192.0.2.10", User = "wilco", StacksDir = "/opt/stacks" });
            foreach (var kind in Enum.GetValues<ReverseProxyKind>())
                db.ReverseProxies.Add(new ReverseProxyRow { Id = "edge-" + ProxyModules.ProductOf(kind), Name = "Edge", Kind = kind.ToString(), Address = "192.0.2.20" });
            await db.SaveChangesAsync();
        }

        var grants = functions.Split(',', StringSplitOptions.RemoveEmptyEntries).Append(Capabilities.SettingsManage)
            .Select(f => f == Capabilities.VmConfig ? new AccessGrant(f, ScopeType.Vm, "production/101", null) : new AccessGrant(f, ScopeType.All, null, null));
        using (_Api.Services.GetRequiredService<IAccessContext>().As(new EffectiveAccessDto { PrincipalId = _Tester, Grants = [.. grants] }))
        {
            var seen = await _Api.Services.GetRequiredService<ProductServers>().FreeAsync(id, CancellationToken.None);
            Assert.That(seen.Select(s => s.Record), Is.EqualTo(expected is null ? Array.Empty<string>() : [expected]));
        }
    }

    // The commands themselves are typed for real by ModuleWayBackIntegrationTests.
    [TestCase("pbs", "backup-test", "secret", null)]
    [TestCase("pbs", "backup-test", "", "wilco@pve!t")]
    [TestCase("docker", "production/101", "", "Connecter")]
    [TestCase("haproxy", "edge", null, "Connecter")]
    [TestCase("traefik", "edge", "password", null)]
    [TestCase("traefik", "edge", null, "wilco-user")]
    public async Task WaysBack_WhenTheModuleServesAServer_ShouldGiveTheWholeCommandAndWhatIsLeft(string product, string record, string? secret, string? left)
    {
        var (id, far, _) = await LinkedAsync(Protection.Test, product: product);
        await UnreachableAsync();
        await ServersAsync("production", "backup-test");
        await using (var db = await _Api.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.DockerHosts.Add(new DockerHostRow { DatacenterId = "production", VmId = 101, Address = "192.0.2.10", User = "wilco", StacksDir = "/opt/stacks" });
            db.ReverseProxies.Add(new ReverseProxyRow
            {
                Id = "edge", Name = "Edge", Kind = product == "traefik" ? nameof(ReverseProxyKind.Traefik) : nameof(ReverseProxyKind.HaProxy), Address = "192.0.2.20",
                Username = "wilco-user", Secret = secret
            });
            await db.SaveChangesAsync();
        }

        if (product == "pbs" && secret is "")
            await _Api.Services.GetRequiredService<IPbsServerRepository>().ForgetSecretAsync(record, CancellationToken.None);
        async Task<List<ModuleWayBackDto>> WaysAsync()
        {
            var reply = await SendAsync<List<ModuleWayBackDto>>(HttpMethod.Get, $"/api/modules/{id}/ways-back");
            Assert.That(reply.Error, Is.Null);
            return reply.Data!;
        }

        Assert.That(await WaysAsync(), Is.Empty, "wilco reaches it by itself");
        await GiveAsync(product, record);

        var way = (await WaysAsync()).Single();

        Assert.That(way.Commands, Is.EqualTo($"docker compose stop api\ndocker compose run --rm api modules take-back {product} {record}\ndocker compose up -d"));
        Assert.That(way.Left, left is null ? Is.Null : Does.Contain(left));
        Assert.That(far.Received, Is.Zero, "nothing is started from here");
    }

    // --- Class of a place ---

    // The module says test, and an administrator accepted it. A production datacenter is there each time.
    [TestCase("pbs", "backup-production", true)]
    [TestCase("pbs", "backup-test", false)]
    [TestCase("pbs", "deleted", true)]
    [TestCase("pve", "production", true)]
    [TestCase("pve", "test", false)]
    [TestCase("docker", "production/101", true)]
    [TestCase("docker", "test/101", false)]
    [TestCase("docker", "deleted/101", true)]
    [TestCase("haproxy", "3", true)]
    [TestCase("traefik", "3", true)]
    [TestCase("semaphore", "semaphore", false)]
    [TestCase("pbs", null, true)]
    [TestCase("docker", null, true)]
    [TestCase("dns-example", null, false)]
    public async Task Call_WhenTheModuleSaysTest_ShouldCountTheServerBehindThePlace(string kind, string? record, bool isProduction)
    {
        var (id, far, session) = await LinkedAsync(Protection.Test, product: kind);
        await ServersAsync();
        if (record is not null)
            await GiveAsync(kind, record);

        var shown = (await SendAsync<ModuleDto>(HttpMethod.Get, $"/api/modules/{id}")).Data!.Places.Single();
        Assert.That((shown.DeclaredTest, shown.Protection), Is.EqualTo((true, isProduction ? ModuleProtection.Production : ModuleProtection.Test)));
        if (isProduction)
        {
            foreach (var nobody in new[] { _Person, _Key, _Scheduled })
                Assert.That(await CodeOfAsync(Modules.CallAsync(nobody, Request("record.add", "www"), CancellationToken.None)), Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That((await SendAsync<bool?>(HttpMethod.Delete, $"/api/modules/{id}")).Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(far.Received, Is.Zero);
            return;
        }

        var call = CallAsync("record.add");
        var order = await far.OrderAsync();
        Answer(session, order);
        Assert.That((order.Proof, (await call).Status), Is.EqualTo(((Proof?)null, System.Net.HttpStatusCode.OK)));
    }

    [Test]
    public async Task ClassOf_WhenNoModuleDeclaresThePlace_ShouldBeProduction()
    {
        await LinkedAsync(Protection.Test);
        var classes = _Api.Services.GetRequiredService<PlaceClasses>();

        Assert.That(await classes.OfAsync("dns-1", CancellationToken.None), Is.EqualTo(Protection.Test));
        Assert.That(await classes.OfAsync("nowhere", CancellationToken.None), Is.EqualTo(Protection.Production));
    }

    [Test]
    public async Task Call_WhenAPbsIsBehindThePlace_ShouldWantTheArmingOfThisPbsForWhoAsks()
    {
        var (_, far, session) = await LinkedAsync(Protection.Production, product: "pbs");
        var servers = await ServersAsync();
        await GiveAsync("pbs", "backup-production");

        async Task<Order> SentAsync(AppUser user, int count)
        {
            var call = Modules.CallAsync(user, Request("record.add", "www"), CancellationToken.None);
            var order = await far.OrderAsync(count);
            Answer(session, order);
            Assert.That(await call, Is.TypeOf<Answer.Done>());
            return order;
        }

        async Task RefusedAsync(AppUser user) =>
            Assert.That(await CodeOfAsync(Modules.CallAsync(user, Request("record.add", "www"), CancellationToken.None)), Is.EqualTo(ApiErrorCodes.DatacenterLocked));

        Arming.Arm(_Tester, servers["production"]);
        await RefusedAsync(_Person);
        var until = Arming.Arm(_Tester, servers["backup-production"]).ArmedUntil!.Value.ToUnixTimeSeconds();
        Assert.That(((Proof.Armed)(await SentAsync(_Person, 1)).Proof!).End, Is.EqualTo(until));
        await SentAsync(_Scheduled, 2);

        // The arming of the person is not that of their key, nor is an approval for another server.
        await RefusedAsync(_Key);
        using (Arming.EnterToolGrant(_Key.ArmingId, servers["production"], DateTimeOffset.UtcNow.AddMinutes(10)))
            await RefusedAsync(_Key);
        using (Arming.EnterToolGrant(_Key.ArmingId, servers["backup-production"], DateTimeOffset.UtcNow.AddMinutes(10)))
            Assert.That(((Proof.Armed)(await SentAsync(_Key, 3)).Proof!).Count, Is.EqualTo(1));
        Assert.That(far.Received, Is.EqualTo(3));

        // Judged when it runs, not when it was planned.
        Arming.Disarm(_Tester, servers["backup-production"]);
        await far.OrderAsync(4);
        await RefusedAsync(_Scheduled);
    }

    // Its place is the module itself: a place of the same name, called a test, or its server lowers nothing.
    [Test]
    public async Task Call_WhenItAddsAPlace_ShouldAlwaysBeAProduction()
    {
        var (id, _, _) = await LinkedAsync(Protection.Test, product: "pbs");
        var declared = DeclarationOf(Protection.Test, false, "pbs");
        declared = declared with { Places = [.. declared.Places, new Place(id, "Own", Protection.Test)], Functions = [.. declared.Functions, ModuleHouse.Function("place.add", Kind.Danger)] };
        var far = new ModuleHouse.Far();
        var session = await Links.Hub.OpenedAsync(id, declared, far, CancellationToken.None);
        Links.Hub.ToldHealth(session, new AllHealth(new Dictionary<string, Health>(), ProofBy.Core));
        await Links.Hub.ChangeAsync(registry => registry.Accept(id, ModuleHouse.AllOf(declared)), CancellationToken.None);
        var servers = await ServersAsync("production", "backup-test");
        await GiveAsync("pbs", "backup-test", id);
        var request = Request("place.add", "www") with { Place = id };

        Assert.That(await CodeOfAsync(Modules.CallAsync(_Person, request, CancellationToken.None)), Is.EqualTo(ApiErrorCodes.DatacenterLocked));
        Arming.Arm(_Tester, servers["production"]);
        Assert.That(await CodeOfAsync(Modules.CallAsync(_Key, request, CancellationToken.None)), Is.EqualTo(ModuleErrorCodes.RootByKey));
        Assert.That(far.Received, Is.Zero);

        var call = Modules.CallAsync(_Person, request, CancellationToken.None);
        var order = await far.OrderAsync();
        Answer(session, order);
        Assert.That(await call, Is.TypeOf<Answer.Done>());
        Assert.That((order.Proof as Proof.Armed)?.Place, Is.EqualTo(id));
    }

    // Nobody says which server it is: any production counts, a backup server too.
    [TestCase("pbs", true)]
    [TestCase("haproxy", true)]
    [TestCase("dns-example", false)]
    public async Task Call_WhenTheOnlyProductionIsAPbsAndNoRecordIsGiven_ShouldCountIt(string product, bool isProduction)
    {
        var (id, far, session) = await LinkedAsync(Protection.Test, product: product);
        var servers = await ServersAsync("test", "backup-production");
        if (isProduction)
        {
            Assert.That((await CallAsync("record.add")).Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That((await SendAsync<bool?>(HttpMethod.Delete, $"/api/modules/{id}")).Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(far.Received, Is.Zero);
            Arming.Arm(_Tester, servers["backup-production"]);
        }

        var call = CallAsync("record.add");
        var order = await far.OrderAsync();
        Answer(session, order);
        Assert.That((order.Proof is Proof.Armed, (await call).Status), Is.EqualTo((isProduction, System.Net.HttpStatusCode.OK)));
    }

    // --- By the module, or by the client of the core ---

    [Test]
    public async Task KeeperOf_WhenNoModuleHasTheRecord_ShouldBeTheClientOfTheCoreForEverybody()
    {
        await LinkedAsync(Protection.Production, ProofBy.Passkey, product: "pbs");
        foreach (var user in new[] { _Person, _Key, _Scheduled, AppUser.System })
            foreach (var use in Enum.GetValues<RecordUse>())
                Assert.That(await Keepers.OfAsync(user, "pbs", "backup-production", use, CancellationToken.None), Is.Null);
    }

    [Test]
    public async Task KeeperOf_WhenTheModuleTakesTheWordOfTheCore_ShouldBeTheModuleForEverybody()
    {
        await LinkedAsync(Protection.Production, product: "pbs");
        await GiveAsync("pbs", "backup-production");
        foreach (var user in new[] { _Person, _Key, _Scheduled, AppUser.System })
            foreach (var use in Enum.GetValues<RecordUse>())
                Assert.That(await Keepers.OfAsync(user, "pbs", "backup-production", use, CancellationToken.None), Is.EqualTo("dns-1"));
    }

    [Test]
    public async Task KeeperOf_WhenAPasskeyIsAsked_ShouldNeverSendAPersonBackToTheClientOfTheCore()
    {
        var (_, far, session) = await LinkedAsync(Protection.Production, ProofBy.Passkey, product: "docker");
        await GiveAsync("docker", "production/101");

        Task<string?> OfAsync(AppUser user, RecordUse use) => Keepers.OfAsync(user, "docker", "production/101", use, CancellationToken.None);

        using (Arming.EnterJob("job-1"))
            Assert.That(await OfAsync(_Person, RecordUse.Change), Is.EqualTo("dns-1"), "a job that they started");
        foreach (var use in new[] { RecordUse.Read, RecordUse.Change, RecordUse.Root })
            Assert.That(await OfAsync(_Person, use), Is.EqualTo("dns-1"));
        foreach (var nobody in new[] { _Key, _Scheduled, AppUser.System })
        {
            Assert.That(await OfAsync(nobody, RecordUse.Read), Is.EqualTo("dns-1"));
            Assert.That(await OfAsync(nobody, RecordUse.Change), Is.Null, "it cannot sign");
            Assert.That(await CodeOfAsync(OfAsync(nobody, RecordUse.Schedule)), Is.EqualTo(ApiErrorCodes.InvalidState), "refused whole");
        }

        Assert.That(await OfAsync(_Key, RecordUse.Root), Is.EqualTo("dns-1"), "never direct: refused there");

        // Off, it does not say any more what it asks: still never the other way for a person.
        await Links.Hub.ClosedAsync(session, CancellationToken.None);
        foreach (var user in new[] { _Person, _Key })
        {
            Assert.That(await OfAsync(user, RecordUse.Change), Is.EqualTo("dns-1"));
            Assert.That(await CodeOfAsync(Modules.OrderAsync(user, Request("record.add", "www"), CancellationToken.None)), Is.EqualTo(ModuleErrorCodes.Unreachable));
        }

        await ProductionPasskeyTestSetup.SetAsync(_Api.Services, true);
        try
        {
            Assert.That(await OfAsync(_Person, RecordUse.Change), Is.EqualTo("dns-1"));
            Assert.That(await OfAsync(_Key, RecordUse.Change), Is.Null);
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Api.Services, false);
        }

        Assert.That(far.Received, Is.Zero);
    }

    // Approved when it was saved: nobody is there to sign at its time, passkey for the productions or not.
    [TestCase(false)]
    [TestCase(true)]
    public async Task Order_WhenAScheduleRunsUnderItsOwnApproval_ShouldReachTheModuleWithAProofForThatOrderAlone(bool isPasskeyOn)
    {
        var (_, far, session) = await LinkedAsync(Protection.Production, product: "docker");
        var servers = await ServersAsync();
        await GiveAsync("docker", "production/101");
        var other = _Scheduled with { TokenId = _Key.TokenId };
        await ProductionPasskeyTestSetup.SetAsync(_Api.Services, isPasskeyOn);
        try
        {
            Arming.HoldForScheduledJob("plan-run:1", _Tester, servers["production"]);
            Arming.HoldForResumedJob("job-2", _Tester, servers["production"], DateTimeOffset.UtcNow.AddHours(1));
            Arming.HoldForResumedJob("job-3", other.ArmingId, servers["production"], DateTimeOffset.UtcNow.AddHours(1));
            using (Arming.EnterJob("plan-run:1"))
            {
                Arming.HoldForJob("job-1", _Tester, servers["production"]);
                using var job = Arming.EnterJob("job-1");
                for (var i = 1; i <= 2; i++)
                {
                    Assert.That(await Keepers.OfAsync(_Scheduled, "docker", "production/101", RecordUse.Change, CancellationToken.None), Is.EqualTo("dns-1"));
                    var call = Modules.CallAsync(_Scheduled, Request("record.add", "www"), CancellationToken.None);
                    var order = await far.OrderAsync(i);
                    Answer(session, order);
                    Assert.That(await call, Is.TypeOf<Answer.Done>());
                    Assert.That((order.Proof as Proof.Armed)?.Count, Is.EqualTo(1), "this order alone");
                }
            }

            // Another job, or a key: the same doors as before.
            foreach (var (user, job) in new[] { (_Scheduled, "job-2"), (other, "job-3") })
                using (Arming.EnterJob(job))
                    if (isPasskeyOn)
                    {
                        Assert.That(await Keepers.OfAsync(user, "docker", "production/101", RecordUse.Change, CancellationToken.None), Is.Null);
                        Assert.That(await CodeOfAsync(Modules.CallAsync(user, Request("record.add", "www"), CancellationToken.None)), Is.EqualTo(ApiErrorCodes.PasskeySignatureRequired));
                    }

            Assert.That(await CodeOfAsync(Modules.CallAsync(_Person, Request("record.add", "www"), CancellationToken.None)),
                Is.EqualTo(isPasskeyOn ? ApiErrorCodes.PasskeySignatureRequired : ApiErrorCodes.DatacenterLocked), "nor its person");
            Assert.That(far.Received, Is.EqualTo(2));
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Api.Services, false);
        }
    }

    [TestCase(ProofBy.Core, false)]
    [TestCase(ProofBy.Core, true)]
    [TestCase(ProofBy.Passkey, false)]
    public async Task EnsureSchedulable_WhenTheModuleAsksForAPasskey_ShouldRefuseThatScheduleOnly(ProofBy proof, bool isPasskeyOn)
    {
        await LinkedAsync(Protection.Production, proof, product: "docker");
        await GiveAsync("docker", "production/101");
        await ProductionPasskeyTestSetup.SetAsync(_Api.Services, isPasskeyOn);
        try
        {
            Task EnsureAsync(AppUser user, string host) => Keepers.EnsureSchedulableAsync(user, "production", PlanTargetKind.Docker, host, CancellationToken.None);

            await EnsureAsync(_Person, "102");
            if (proof == ProofBy.Passkey)
                Assert.That((await Assert.ThrowsAsync<ApiException>(() => EnsureAsync(_Person, "101")))!.Message, Is.EqualTo(Messages.Error_Module_NoSchedule));
            else
                await EnsureAsync(_Person, "101");
            if (isPasskeyOn)
                Assert.That(await CodeOfAsync(EnsureAsync(_Key, "101")), Is.EqualTo(ApiErrorCodes.InvalidState), "a key never signs");
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Api.Services, false);
        }
    }

    [Test]
    public async Task KeeperOf_WhenTheModuleIsGone_ShouldBeAnErrorForEverybody()
    {
        var (id, _, _) = await LinkedAsync(Protection.Test, product: "pbs");
        await GiveAsync("pbs", "backup-test");
        await Links.RemoveAsync(id);

        foreach (var user in new[] { _Person, _Key, _Scheduled, AppUser.System })
            foreach (var use in Enum.GetValues<RecordUse>())
                Assert.That(await CodeOfAsync(Keepers.OfAsync(user, "pbs", "backup-test", use, CancellationToken.None)), Is.EqualTo(ModuleErrorCodes.UnknownPlace));
    }

    [TestCase("outcome-unknown", ModuleErrorCodes.OutcomeUnknown, true)]
    [TestCase("bad-result", ModuleErrorCodes.OutcomeUnknown, true)]
    [TestCase("too-large", ModuleErrorCodes.OutcomeUnknown, true)]
    [TestCase("no-right", ModuleErrorCodes.Failed, false)]
    [TestCase("conflict", ModuleErrorCodes.Failed, false)]
    [TestCase("not-found", ModuleErrorCodes.Failed, false)]
    public async Task Order_WhenTheModuleDoesNotKnowHowItEnded_ShouldSayThatItMayBeDone(string said, string expected, bool isPerhapsDone)
    {
        var (_, far, session) = await LinkedAsync(Protection.Test);
        var sent = Modules.OrderAsync(_Person, Request("record.add", "www"), CancellationToken.None);
        var order = await far.OrderAsync();
        Links.Hub.Answered(session, order.Number, new Answer.Failed(said, "text of the module"));

        var error = await Assert.ThrowsAsync<ApiException>(() => sent);

        Assert.That((error!.Code, error.ModuleCode, error.AnswerLost, error.Context), Is.EqualTo((expected, said, isPerhapsDone, "text of the module")));
        Assert.That(far.Received, Is.EqualTo(1));
    }

    [Test]
    public async Task Order_WhenItsFunctionIsNotAccepted_ShouldSayWhoIsWaitedFor()
    {
        var (id, far, _) = await LinkedAsync(Protection.Test);
        await Links.Hub.ChangeAsync(registry => registry.Accept(id,
            ModuleHouse.With(ModuleHouse.AllOf(DeclarationOf(Protection.Test, false, "dns-example")), "record.add", null)), CancellationToken.None);

        var refused = await Assert.ThrowsAsync<ApiException>(() => Modules.OrderAsync(_Person, Request("record.add", "www"), CancellationToken.None));

        Assert.That((refused!.StatusCode, refused.Message, far.Received), Is.EqualTo((403, Messages.Error_Module_NotAccepted, 0)));
    }

    // --- Several orders in one gesture ---

    [TestCase(Protection.Production, ProofBy.Passkey, true)]
    [TestCase(Protection.Test, ProofBy.Passkey, false)]
    [TestCase(Protection.Production, ProofBy.Core, false)]
    public async Task EnsureSignable_WhenAPersonAsksForSeveralOrders_ShouldRefuseBeforeTheFirst(Protection protection, ProofBy proof, bool isRefused)
    {
        var (_, far, _) = await LinkedAsync(protection, proof, product: "guacamole");

        Task EnsureAsync(AppUser user, int orders) => Keepers.EnsureSignableAsync(user, "guacamole", "guacamole", orders, CancellationToken.None);

        await EnsureAsync(_Person, 2);
        await GiveAsync("guacamole", "guacamole");
        await EnsureAsync(_Person, 1);
        foreach (var nobody in new[] { _Key, _Scheduled, AppUser.System })
            await EnsureAsync(nobody, 3);
        if (isRefused)
            Assert.That((await Assert.ThrowsAsync<ApiException>(() => EnsureAsync(_Person, 2)))!.Message, Is.EqualTo(Messages.Error_Module_SeveralSignatures));
        else
            await EnsureAsync(_Person, 2);
        Assert.That(far.Received, Is.Zero);
    }

    // --- Steps ---

    private Task GiveAsync(string kind, string record, string place = "dns-1") => Places.GiveAsync(kind, record, place, CancellationToken.None);

    /// <summary>One datacenter and one PBS of each class, or only these. Nobody calls them.</summary>
    // Its address is the same in each test, and so is its kept connection: to a fake Proxmox that the previous one closed.
    private async Task UnreachableAsync()
    {
        await _Api.InitializeFakePveAsync();
        _Api.Network.Kill("192.0.2.1");
    }

    private async Task<IReadOnlyDictionary<string, DatacenterRecord>> ServersAsync(params string[] only)
    {
        var servers = new Dictionary<string, DatacenterRecord>();
        foreach (var id in only.Length > 0 ? only : ["production", "test", "backup-production", "backup-test"])
        {
            servers[id] = new DatacenterRecord
            {
                Id = id, Name = id, ApiUrl = "https://192.0.2.1:8006", TokenId = "wilco@pve!t", TokenSecret = "secret",
                Protection = id.EndsWith("test", StringComparison.Ordinal) ? DatacenterProtection.Test : DatacenterProtection.Production
            };
            IEndpointRepository kept = id.StartsWith("backup", StringComparison.Ordinal)
                ? _Api.Services.GetRequiredService<IPbsServerRepository>()
                : _Api.Services.GetRequiredService<IDatacenterRepository>();
            await kept.InsertAsync(servers[id], CancellationToken.None);
            // Armed by the previous test, in memory.
            Arming.Forget(id);
        }

        return servers;
    }

    /// <summary>Code of the refusal; null: accepted.</summary>
    private static async Task<string?> CodeOfAsync(Task call)
    {
        try
        {
            await call.WaitAsync(TimeSpan.FromSeconds(30));
            return null;
        }
        catch (ApiException refused)
        {
            return refused.Code;
        }
    }
}
