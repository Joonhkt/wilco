using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Api.Services;
using Wilco.Api.Tests.LinkedModules;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats.Modules;
using Wilco.Demo;

namespace Wilco.Api.Tests.Integration;

/// <summary>A server that a form gives to its module: added, changed and removed there first, its secrets never kept here.</summary>
[TestFixture]
public sealed partial class ModuleServersIntegrationTests
{
    /// <summary>The module declares it already: what the real one does right after its answer.</summary>
    internal const string _New = "place-of-the-form";

    private const string _Token = "0f1e2d3c-never-shown-again";
    private const string _Print = "AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89";
    private const string _HostKey = "SHA256:q3VnT8yLr0ZkW5cJx1uFhE7dPbS9aMoGi2RtKvNwY4U";
    private const string _Line = "restrict ssh-ed25519 AAAA wilco-place";
    private const string _PasskeyId = "passkey-of-the-tester";

    private ApiFactory _Api = null!;
    private HttpClient _Client = null!;
    private Far _Far = null!;
    private string _Module = null!;
    private string _Datacenter = null!;

    private ModuleLinks Links => _Api.Services.GetRequiredService<ModuleLinks>();
    private ModulePlaces Places => _Api.Services.GetRequiredService<ModulePlaces>();

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
    }

    // --- PBS ---

    [Test]
    public async Task Pbs_WhenAModuleKeepsThem_ShouldGoThereAndLeaveItsSecretNowhereHere()
    {
        await HouseAsync(ModuleServers.Pbs);

        var created = await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", Pbs());

        Assert.That(created.Data, Is.Not.Null, created.Error?.Message);
        var given = _Far.Done("place.add").Single().Arguments;
        Assert.Multiple(() =>
        {
            Assert.That(Text(given, "label", "address", "certificate", "token-id", "token"),
                Is.EqualTo(new[] { "PBS new", "https://192.0.2.10:8007", _Print, "wilco@pbs!wilco", _Token }));
            Assert.That(created.Data!.HasTokenSecret, Is.False);
            Assert.That(Kept(created.Data.Id), Is.Empty);
            Assert.That(Places.OfAsync("pbs", created.Data.Id, CancellationToken.None).Result, Is.EqualTo(_New));
        });
        var audit = await AuditAsync();
        Assert.That((audit.Contains("PBS new", StringComparison.Ordinal), audit.Contains(_Token, StringComparison.Ordinal)), Is.EqualTo((true, false)));
        Assert.That((await ShownAsync()).Places.Single().Unused, Is.False);
    }

    [Test]
    public async Task Pbs_WhenProductionIsNotArmed_ShouldSendNothing()
    {
        await HouseAsync(ModuleServers.Pbs, armed: false);

        var refused = await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", Pbs());

        Assert.That(refused.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
        Assert.That((_Far.Done("place.add").Count, await ServersAsync()), Is.EqualTo((0, 0)));
    }

    [Test]
    public async Task Pbs_WhenThePasskeyIsAsked_ShouldWaitForTheSignatureThenGoOnce()
    {
        await HouseAsync(ModuleServers.Pbs);
        await ProductionPasskeyTestSetup.SetAsync(_Api.Services, true);

        var refused = await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", Pbs());

        Assert.That(refused.Error?.Code, Is.EqualTo(ApiErrorCodes.PasskeySignatureRequired));
        Assert.That((_Far.Done("place.add").Count, await ServersAsync()), Is.EqualTo((0, 0)));
        Assert.That(await AuditAsync(), Does.Not.Contain("PBS new"), "nothing was refused");
        Prove(refused.Error!);
        Assert.That((await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", Pbs())).Data, Is.Not.Null);
        Assert.That(_Far.Done("place.add"), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Pbs_WhenItsModuleRefusesIt_ShouldSayWhyAndLeaveNothing()
    {
        await HouseAsync(ModuleServers.Pbs);
        _Far.Failing["place.add"] = "clear-address";

        var refused = await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", Pbs());

        Assert.That(refused.Error?.Message, Is.EqualTo(Messages.Module_Reason_ClearAddress));
        Assert.That(await ServersAsync(), Is.Zero);
    }

    // SECURITY. A production secret never goes to one of two modules that nobody chose, even if only one of them may add.
    [Test]
    public async Task Pbs_WhenTwoModulesAreThere_ShouldAskForAChoice()
    {
        await HouseAsync(ModuleServers.Pbs);
        await LinkAsync("A test one", Declared(ModuleServers.Pbs) with { Places = [] });
        var offer = (await SendAsync<PlaceOfferDto>(HttpMethod.Get, "/api/pbs/place")).Data!;

        Assert.That((offer.MustChoose, offer.Modules.Select(m => m.Name)), Is.EqualTo((true, new[] { "A test one", "Our module" })).UsingPropertiesComparer());
        foreach (var chosen in new[] { null, " ", "nobody" })
            Assert.That((await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", Pbs() with { Module = chosen })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(_Far.Done("place.add"), Is.Empty);
        Assert.That((await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", Pbs() with { Module = offer.Modules[1].Id })).Data, Is.Not.Null);
        Assert.That(_Far.Done("place.add"), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ChangedToken_WhenAModuleKeepsThePbs_ShouldGoToItAlone()
    {
        await HouseAsync(ModuleServers.Pbs);
        var id = await AddedAsync();

        Assert.That((await SendAsync<DatacenterDto>(HttpMethod.Put, $"/api/pbs/{id}", Pbs() with { Name = "PBS renamed", TokenSecret = null })).Data?.Name, Is.EqualTo("PBS renamed"));
        Assert.That(_Far.Done("place.change"), Is.Empty, "its name is only here");
        Assert.That((await SendAsync<DatacenterDto>(HttpMethod.Put, $"/api/pbs/{id}", Pbs() with { TokenSecret = "another-secret" })).Data, Is.Not.Null);
        Assert.That(Text(_Far.Done("place.change").Single().Arguments, "target", "token"), Is.EqualTo(new[] { _New, "another-secret" }));
        Assert.That(Kept(id), Is.Empty);
    }

    [Test]
    public async Task Deletion_WhenItsModuleRefuses_ShouldDeleteNothingUntilItForgetsIt()
    {
        await HouseAsync(ModuleServers.Pbs);
        var id = await AddedAsync();
        _Far.Failing["place.remove"] = "still-needed";

        Assert.That((await SendAsync<bool?>(HttpMethod.Delete, $"/api/pbs/{id}")).Error?.Message, Is.EqualTo(Messages.Module_Reason_StillNeeded));
        Assert.That(await ServersAsync(), Is.EqualTo(1));
        _Far.Failing.Clear();
        Assert.That((await SendAsync<bool?>(HttpMethod.Delete, $"/api/pbs/{id}")).Data, Is.True);
        Assert.That((await ServersAsync(), _Far.Done("place.remove").Count), Is.EqualTo((0, 2)));
        Assert.That(await Places.OfAsync("pbs", id, CancellationToken.None), Is.Null);
    }

    public enum Unable
    {
        /// <summary>The place is in the settings of the module.</summary>
        Fixed,

        /// <summary>An administrator did not accept the function, or it changed since.</summary>
        NotAccepted
    }

    // SECURITY. A typed token would otherwise be tried by wilco itself, then kept here, while the module goes on with the old one.
    [TestCase(Unable.Fixed, ModuleErrorCodes.FixedPlace)]
    [TestCase(Unable.NotAccepted, ModuleErrorCodes.NotAccepted)]
    public async Task TypedToken_WhenItsModuleCannotTakeIt_ShouldNeverStayInTheCore(Unable why, string code)
    {
        await HouseAsync(ModuleServers.Pbs);
        var id = await AddedAsync();
        await MakeAsync(why);
        var changed = Pbs() with { TokenSecret = "another-secret" };

        Assert.That((await SendAsync<DatacenterDto>(HttpMethod.Put, $"/api/pbs/{id}", changed)).Error?.Code, Is.EqualTo(code));
        Assert.That((await SendAsync<ConnectionTestResult>(HttpMethod.Post, "/api/pbs/test", new ConnectionTestRequest { DatacenterId = id, Settings = changed })).Error?.Code,
            Is.EqualTo(code));
        Assert.That((Kept(id), _Far.Done("place.change").Count), Is.EqualTo(("", 0)));
        Assert.That((await SendAsync<DatacenterDto>(HttpMethod.Put, $"/api/pbs/{id}", Pbs() with { Name = "PBS renamed", TokenSecret = null })).Data, Is.Not.Null);
    }

    [TestCase(Unable.Fixed)]
    [TestCase(Unable.NotAccepted)]
    public async Task Deletion_WhenItsModuleCannotForgetIt_ShouldSayWhatStaysThere(Unable why)
    {
        await HouseAsync(ModuleServers.Pbs);
        var id = await AddedAsync();
        await MakeAsync(why);
        var stays = string.Format(System.Globalization.CultureInfo.InvariantCulture, Messages.Module_Place_Stays, "Our module");

        var served = (await SendAsync<PlaceOfferDto>(HttpMethod.Get, $"/api/pbs/place?record={id}")).Data!.Served!;
        Assert.That((served.Module!.Name, served.IsAdded, served.Stays), Is.EqualTo(("Our module", false, stays)));
        Assert.That((await SendAsync<bool?>(HttpMethod.Delete, $"/api/pbs/{id}")).Data, Is.True);
        Assert.That((_Far.Done("place.remove").Count, await ServersAsync()), Is.EqualTo((0, 0)));
        Assert.That(await AuditAsync(), Does.Contain(stays));
    }

    [Test]
    public async Task Deletion_WhenItsModuleIsGone_ShouldSayThatItMayStillHaveTheSecret()
    {
        await HouseAsync(ModuleServers.Pbs);
        var id = await AddedAsync();
        await Links.RemoveAsync(_Module);

        Assert.That((await SendAsync<PlaceOfferDto>(HttpMethod.Get, $"/api/pbs/place?record={id}")).Data!.Served!.Stays, Is.EqualTo(Messages.Module_Place_StaysGone));
        Assert.That((await SendAsync<DatacenterDto>(HttpMethod.Put, $"/api/pbs/{id}", Pbs() with { TokenSecret = "another-secret" })).Error?.Code, Is.EqualTo(ModuleErrorCodes.UnknownPlace));
        Assert.That(Kept(id), Is.Empty);
        Assert.That((await SendAsync<bool?>(HttpMethod.Delete, $"/api/pbs/{id}")).Data, Is.True);
        Assert.That(await AuditAsync(), Does.Contain(Messages.Module_Place_StaysGone));
    }

    // The two writes that follow "place.add", each refused by the database.
    [TestCase("ALTER TABLE endpoints ADD CONSTRAINT never CHECK (name <> 'PBS new') NOT VALID", false)]
    [TestCase("ALTER TABLE endpoints ADD CONSTRAINT never CHECK (name <> 'PBS new') NOT VALID", true)]
    [TestCase("ALTER TABLE module_places ADD CONSTRAINT never CHECK (place <> 'place-of-the-form') NOT VALID", false)]
    [TestCase("ALTER TABLE module_places ADD CONSTRAINT never CHECK (place <> 'place-of-the-form') NOT VALID", true)]
    public async Task Pbs_WhenItsRecordIsNotSaved_ShouldLeaveItsPlaceOrSayThatItStays(string never, bool stays)
    {
        await HouseAsync(ModuleServers.Pbs);
        await RefuseAsync(never);
        if (stays)
            _Far.Failing["place.remove"] = "busy";

        var refused = await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", Pbs());

        Assert.That(refused.Error, Is.Not.Null);
        Assert.That(Text(_Far.Done("place.remove").Single().Arguments, "target"), Is.EqualTo(new[] { _New }));
        Assert.That(await ServersAsync(), Is.Zero, "a server without its place would never answer");
        if (!stays)
            return;
        var said = string.Format(System.Globalization.CultureInfo.InvariantCulture, Messages.Module_Place_Left, "PBS new", "Our module");
        Assert.That((refused.Error!.Code, refused.Error.Message), Is.EqualTo((ModuleErrorCodes.PlaceLeft, said)));
        var audit = await AuditAsync();
        Assert.That((audit.Contains(said, StringComparison.Ordinal), audit.Contains(_Token, StringComparison.Ordinal)), Is.EqualTo((true, false)));
        // The page of the module, for whoever comes later.
        Assert.That((await ShownAsync()).Places.Single().Unused, Is.True);
    }

    [Test]
    public async Task Test_WhenAModuleKeepsThePbs_ShouldCompareTheCertificateThatItSees()
    {
        await HouseAsync(ModuleServers.Pbs);
        Task<Reply<ConnectionTestResult>> TestAsync(string? print, string? id = null) =>
            SendAsync<ConnectionTestResult>(HttpMethod.Post, "/api/pbs/test", new ConnectionTestRequest { DatacenterId = id, Settings = Pbs() with { TlsFingerprint = print } });

        var same = (await TestAsync(_Print)).Data!;
        var other = (await TestAsync(_Print.Replace("AB", "00", StringComparison.Ordinal))).Data!;

        Assert.That((same.Success, same.Warnings.Single(), same.ObservedFingerprint), Is.EqualTo((true, Messages.Module_Place_Tested, _Print)));
        Assert.That((other.Success, other.ErrorMessage is null, other.ObservedFingerprint), Is.EqualTo((false, false, _Print)));
        Assert.That(_Far.Sent("place.probe").Select(o => o.Arguments.ContainsKey("token")), Is.All.False);

        // Its settings keep it: its own state, with nothing typed.
        var id = await AddedAsync();
        await MakeAsync(Unable.Fixed);
        _Far.Health = new Health.Down("token refused");
        var state = (await SendAsync<ConnectionTestResult>(HttpMethod.Post, "/api/pbs/test",
            new ConnectionTestRequest { DatacenterId = id, Settings = Pbs() with { TokenSecret = null } })).Data!;
        Assert.That((state.Success, state.ErrorMessage), Is.EqualTo((false, "token refused")));
    }

    // Declared here with its token, then linked to a place by hand: the token stays, and comes back into use if the record is taken back.
    [TestCase(false)]
    [TestCase(true)]
    public async Task KeptSecret_WhenADeclaredPbsIsLinked_ShouldStayAndServeAgainOnceTakenBack(bool passkey)
    {
        await HouseAsync(ModuleServers.Pbs, accepted: false);
        var id = (await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer())).Data!.Id;
        var before = Kept(id);
        await ProductionPasskeyTestSetup.SetAsync(_Api.Services, passkey);

        await Places.GiveAsync("pbs", id, _New, CancellationToken.None);

        Assert.That((before.Length > 0, Kept(id)), Is.EqualTo((true, before)));
        Assert.That(await Places.TakeBackAsync("pbs", id, CancellationToken.None), Is.True);
        Assert.That((await SendAsync<ConnectionTestResult>(HttpMethod.Post, "/api/pbs/test",
            new ConnectionTestRequest { DatacenterId = id, Settings = ApiFactory.FakePbsServer() with { TokenSecret = null } })).Data?.Success, Is.True, "nothing to type again");
    }

    // The old token is worth nothing at a new address, and wilco still reaches a linked PBS for a few reads: it never leaves for there.
    [TestCase(true)]
    [TestCase(false)]
    public async Task KeptSecret_WhenItsModuleChangesTheConnection_ShouldOnlyStayForTheSameAddress(bool moved)
    {
        await HouseAsync(ModuleServers.Pbs, accepted: false);
        var id = (await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer())).Data!.Id;
        var before = Kept(id);
        await Places.GiveAsync("pbs", id, _New, CancellationToken.None);
        await AcceptAsync();
        var request = ApiFactory.FakePbsServer() with { TokenSecret = "another-secret" };

        var changed = await SendAsync<DatacenterDto>(HttpMethod.Put, $"/api/pbs/{id}", moved ? request with { ApiUrl = "https://192.0.2.10:8007" } : request);

        Assert.That(changed.Data, Is.Not.Null, changed.Error?.Message);
        Assert.That(_Far.Done("place.change"), Has.Count.EqualTo(1));
        Assert.That(Kept(id), Is.EqualTo(moved ? "" : before));
        Assert.That(await AuditAsync(), moved ? Does.Contain("Ancien secret du jeton effacé") : Does.Not.Contain("Ancien secret du jeton effacé"));
    }

    // Its module would go on with the old address, whatever the record says.
    [Test]
    public async Task HealthFix_WhenAModuleKeepsThePbs_ShouldNotChangeItsAddress()
    {
        await HouseAsync(ModuleServers.Pbs, accepted: false);
        var pbs = ApiFactory.FakePbsServer();
        pbs = pbs with { ApiUrl = "http://dead-pbs.test:8007", FallbackUrls = [pbs.ApiUrl] };
        var id = (await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", pbs)).Data!.Id;
        var servers = _Api.Services.GetRequiredService<IPbsServerRepository>();
        var fix = _Api.Services.GetServices<IHealthFix>().OfType<EntryPointFix>().Single();
        var context = new HealthFixContext(AppUser.System, id,
            new HealthFindingDto { Category = "c", Title = "t", Detail = "d", Check = HealthCheckIds.EntryPoint, Subject = pbs.ApiUrl });
        var before = await fix.DiagnoseAsync(context, CancellationToken.None);
        Assert.That(before.Gesture, Is.EqualTo(Messages.Sante_Fix_Entry_Switch_Gesture), "wilco reaches it itself");

        await Places.GiveAsync("pbs", id, _New, CancellationToken.None);

        var given = await fix.DiagnoseAsync(context, CancellationToken.None);
        Assert.That((given.Gesture, given.Blocker), Is.EqualTo(((string?)null, Messages.Sante_Fix_Entry_ByModule)));
        Assert.That(() => fix.ApplyAsync(context with { Shown = before.Shown }, CancellationToken.None),
            Throws.InstanceOf<ApiException>().With.Message.EqualTo(Messages.Sante_Fix_Entry_ByModule));
        Assert.That((await servers.GetAsync(id, CancellationToken.None))!.ApiUrl, Is.EqualTo(pbs.ApiUrl));
    }

    [Test]
    public async Task Pbs_WhenWilcoReachesItItself_ShouldNeverAskTheModule()
    {
        await HouseAsync(ModuleServers.Pbs, accepted: false);
        var id = (await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer())).Data!.Id;
        await AcceptAsync();
        _Far.Orders.Clear();

        var offer = (await SendAsync<PlaceOfferDto>(HttpMethod.Get, $"/api/pbs/place?record={id}")).Data!;
        Assert.That((offer.Served, offer.Modules.Count), Is.EqualTo(((PlaceServedDto?)null, 0)));
        Assert.That((await SendAsync<DatacenterDto>(HttpMethod.Put, $"/api/pbs/{id}", ApiFactory.FakePbsServer())).Data, Is.Not.Null);
        Assert.That((await SendAsync<bool?>(HttpMethod.Delete, $"/api/pbs/{id}")).Data, Is.True);
        Assert.That(_Far.Orders, Is.Empty);
    }

    // --- Its key, and who may ask ---

    [Test]
    public async Task PbsRoutes_WhenCalled_ShouldAskForTheRightOfTheForm()
    {
        await HouseAsync(ModuleServers.Pbs);
        var id = await AddedAsync();
        await _Client.ArmPbsAsync(id);
        await EnsureGuardedAsync("/api/pbs/place", id, "https://192.0.2.10:8007");
    }

    [TestCase(PlaceKeyStep.New, "place.key-new")]
    [TestCase(PlaceKeyStep.Use, "place.key-use")]
    public async Task NewKey_WhenProductionIsNotArmed_ShouldWaitLikeAnyChange(PlaceKeyStep step, string function)
    {
        await HouseAsync(ModuleServers.Pbs, armed: false);
        await Places.GiveAsync("pbs", "pbs-7", _New, CancellationToken.None);
        var request = new PlaceKeyRequest(step, "pbs-7");

        Assert.That((await SendAsync<PlaceKeyDto>(HttpMethod.Post, "/api/pbs/place/key", request)).Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
        Assert.That(_Far.Done(function), Is.Empty);
    }

    // --- Docker ---

    [Test]
    public async Task DockerHost_WhenAModuleKeepsThem_ShouldGoThereOnceItsKeyWasCompared()
    {
        var (path, record, request) = await DockerHouseAsync();
        var asked = (await SendAsync<PlaceOfferDto>(HttpMethod.Get, $"{path}/place")).Data!;
        Assert.That((asked.Modules.Single().Name, asked.MustChoose), Is.EqualTo(("Our module", false)));

        Assert.That((await SendAsync<DockerHostDto>(HttpMethod.Put, path, request with { HostKeyConfirmed = false })).Error?.Message, Is.EqualTo(Messages.Module_Reason_FirstContact));
        Assert.That(_Far.Done("place.add"), Is.Empty);
        Assert.That((await SendAsync<DockerHostDto>(HttpMethod.Put, path, request)).Data?.Access, Is.EqualTo(DockerAccessLevel.Read));
        var given = _Far.Done("place.add").Single().Arguments;
        Assert.That((Text(given, "address", "ssh-user", "ssh-host-key", "level", "stacks-dir"), given["ssh-port"].GetInt32()),
            Is.EqualTo((new[] { request.Address, "wilco", _HostKey, "read", "/opt/stacks" }, 22)).UsingPropertiesComparer());
        Assert.That(await Places.OfAsync("docker", record, CancellationToken.None), Is.EqualTo(_New));

        Assert.That((await SendAsync<DockerHostDto>(HttpMethod.Put, path, request with { HostKey = null, HostKeyConfirmed = false })).Data, Is.Not.Null, "nothing changed");
        Assert.That(_Far.Done("place.change"), Is.Empty);
        Assert.That((await SendAsync<DockerHostDto>(HttpMethod.Put, path, request with { StacksDir = "/srv/stacks" })).Data, Is.Not.Null);
        Assert.That(Text(_Far.Done("place.change").Single().Arguments, "target", "stacks-dir"), Is.EqualTo(new[] { _New, "/srv/stacks" }));

        var key = (await SendAsync<PlaceKeyDto>(HttpMethod.Post, $"{path}/place/key", new PlaceKeyRequest(PlaceKeyStep.Try))).Data!;
        Assert.That((key.Lines.Single().Line, key.Command), Is.EqualTo((_Line, "sh -c 'the whole access'")));

        Assert.That((await SendAsync<DockerHostDto>(HttpMethod.Delete, path)).Data, Is.Not.Null);
        Assert.That(_Far.Done("place.remove"), Has.Count.EqualTo(1));
        Assert.That(await Places.OfAsync("docker", record, CancellationToken.None), Is.Null);
    }

    [Test]
    public async Task DockerHost_WhenItsPlaceIsInTheSettingsOfTheModule_ShouldChangeThereOnlyAndKeepItsLink()
    {
        var (path, record, request) = await DockerHouseAsync();
        await SendAsync<DockerHostDto>(HttpMethod.Put, path, request);
        await MakeAsync(Unable.Fixed);

        foreach (var typed in new[] { request with { StacksDir = "/srv/stacks" }, request with { User = "another" }, request with { Port = 2222 } })
        {
            Assert.That((await SendAsync<DockerHostDto>(HttpMethod.Put, path, typed)).Error?.Code, Is.EqualTo(ModuleErrorCodes.FixedPlace));
            var tried = await SendAsync<DockerTryDto>(HttpMethod.Post, $"{path}/try", typed);
            Assert.That((tried.Error?.Code, tried.Error?.Message), Is.EqualTo((ModuleErrorCodes.FixedPlace, Messages.Module_Reason_FixedPlace)));
        }

        Assert.That((await SendAsync<DockerTryDto>(HttpMethod.Post, $"{path}/try", request)).Data?.Success, Is.True, "its own state");
        var stays = string.Format(System.Globalization.CultureInfo.InvariantCulture, Messages.Module_Place_Stays, "Our module");
        Assert.That((await SendAsync<PlaceOfferDto>(HttpMethod.Get, $"{path}/place")).Data!.Served!.Stays, Is.EqualTo(stays));
        Assert.That((await SendAsync<DockerHostDto>(HttpMethod.Delete, path)).Data, Is.Not.Null);
        Assert.That(await AuditAsync(), Does.Contain(stays));
        Assert.That((_Far.Done("place.remove").Count, await Places.OfAsync("docker", record, CancellationToken.None)), Is.EqualTo((0, _New)),
            "connected again, this VM would otherwise go back to the client of the core");
    }

    // SECURITY. "Try" sends nothing typed from the core, once a module keeps the host or is there to keep it.
    [Test]
    public async Task Try_WhenAModuleKeepsTheHost_ShouldShowTheKeyThatItSees()
    {
        var (path, _, request) = await DockerHouseAsync();
        foreach (var step in new[] { "new", "kept" })
        {
            var tried = (await SendAsync<DockerTryDto>(HttpMethod.Post, $"{path}/try", request with { Port = 2222 })).Data!;
            Assert.That((tried.HostKey, tried.Version, tried.Error), Is.EqualTo((_HostKey, (string?)null, (string?)null)), step);
            Assert.That(Text(_Far.Sent("place.probe")[^1].Arguments, "address"), Is.EqualTo(new[] { $"{request.Address}:2222" }), step);
            await SendAsync<DockerHostDto>(HttpMethod.Put, path, request);
        }

        Assert.That(_Far.Sent("place.probe"), Has.Count.EqualTo(2));
        Assert.That(await AuditAsync(), Does.Contain(_HostKey));
        await Links.RemoveAsync(_Module);
        Assert.That((await SendAsync<DockerTryDto>(HttpMethod.Post, $"{path}/try", request)).Error?.Code, Is.EqualTo(ModuleErrorCodes.UnknownPlace));
    }

    [Test]
    public async Task DockerHost_WhenItsLinkIsNotSaved_ShouldLeaveNothing()
    {
        var (path, _, request) = await DockerHouseAsync();
        await RefuseAsync("ALTER TABLE module_places ADD CONSTRAINT never CHECK (place <> 'place-of-the-form') NOT VALID");

        Assert.That((await SendAsync<DockerHostDto>(HttpMethod.Put, path, request)).Error, Is.Not.Null);
        await using var db = await _Api.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        Assert.That((_Far.Done("place.remove").Count, await db.DockerHosts.CountAsync()), Is.EqualTo((1, 0)));
    }

    [Test]
    public async Task DockerRoutes_WhenCalled_ShouldAskForTheRightOfTheFormAndAnAddressOfTheVm()
    {
        var (path, record, request) = await DockerHouseAsync();
        await Places.GiveAsync("docker", record, _New, CancellationToken.None);
        await EnsureGuardedAsync($"{path}/place", record, request.Address);
        _Far.Orders.Clear();

        Assert.That((await SendAsync<PlacePrintDto>(HttpMethod.Post, $"{path}/place/probe", new PlaceProbeRequest { Address = "192.0.2.250" })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(_Far.Sent("place.probe"), Is.Empty);
    }

    // --- HAProxy ---

    [Test]
    public async Task HaProxy_WhenAModuleKeepsThem_ShouldBeAddedChangedAndRemovedThereFirst()
    {
        await HouseAsync(ModuleServers.HaProxy);
        var request = Proxy();
        Assert.That((await SendAsync<PlaceOfferDto>(HttpMethod.Get, "/api/reverse-proxies/place")).Data!.Modules, Has.Count.EqualTo(1));
        Assert.That((await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", request with { HostKeyConfirmed = false })).Error?.Message, Is.EqualTo(Messages.Module_Reason_FirstContact));
        Assert.That(_Far.Done("place.add"), Is.Empty);

        var added = (await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", request)).Data!;
        var path = $"/api/reverse-proxies/{added.Id}";
        Assert.That(added.HostKey, Is.EqualTo(_HostKey));
        Assert.That(Text(_Far.Done("place.add").Single().Arguments, "label", "address", "ssh-user", "ssh-host-key", "config"),
            Is.EqualTo(new[] { "Front", "192.0.2.20", "wilco-ro", _HostKey, "/etc/haproxy/haproxy.cfg" }));
        Assert.That(await Places.OfAsync("haproxy", added.Id, CancellationToken.None), Is.EqualTo(_New));

        Assert.That((await SendAsync<ReverseProxyDto>(HttpMethod.Put, path, request with { Note = "public", HostKey = null })).Data?.HostKey, Is.EqualTo(_HostKey));
        Assert.That(_Far.Done("place.change"), Is.Empty, "its note is only here");
        Assert.That((await SendAsync<ReverseProxyDto>(HttpMethod.Put, path, request with { Address = "192.0.2.21", HostKey = null })).Error?.Message,
            Is.EqualTo(Messages.Module_Reason_FirstContact), "another machine");
        Assert.That((await SendAsync<ReverseProxyDto>(HttpMethod.Put, path, request with { Address = "192.0.2.21" })).Data?.Address, Is.EqualTo("192.0.2.21"));
        Assert.That(Text(_Far.Done("place.change").Single().Arguments, "target", "address"), Is.EqualTo(new[] { _New, "192.0.2.21" }));

        _Far.Failing["place.remove"] = "still-needed";
        Assert.That((await SendAsync<bool?>(HttpMethod.Delete, path)).Error, Is.Not.Null);
        Assert.That((await SendAsync<IReadOnlyList<ReverseProxyDto>>(HttpMethod.Get, "/api/reverse-proxies/config")).Data, Has.Count.EqualTo(1));
        _Far.Failing.Clear();
        Assert.That((await SendAsync<bool?>(HttpMethod.Delete, path)).Data, Is.True);
        Assert.That(await Places.OfAsync("haproxy", added.Id, CancellationToken.None), Is.Null);
    }

    [Test]
    public async Task HaProxy_WhenItsModuleCannotChangeIt_ShouldRefuseWhatIsTypedAndSayWhatStays()
    {
        await HouseAsync(ModuleServers.HaProxy);
        var added = (await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", Proxy())).Data!;
        await MakeAsync(Unable.Fixed);
        var stays = string.Format(System.Globalization.CultureInfo.InvariantCulture, Messages.Module_Place_Stays, "Our module");

        Assert.That((await SendAsync<ReverseProxyDto>(HttpMethod.Put, $"/api/reverse-proxies/{added.Id}", Proxy() with { Username = "another" })).Error?.Code,
            Is.EqualTo(ModuleErrorCodes.FixedPlace));
        Assert.That((await SendAsync<IReadOnlyList<ReverseProxyDto>>(HttpMethod.Get, "/api/reverse-proxies/config")).Data!.Single().Username, Is.EqualTo("wilco-ro"));
        Assert.That((await SendAsync<PlaceOfferDto>(HttpMethod.Get, $"/api/reverse-proxies/place?record={added.Id}")).Data!.Served!.Stays, Is.EqualTo(stays));
        Assert.That((await SendAsync<bool?>(HttpMethod.Delete, $"/api/reverse-proxies/{added.Id}")).Data, Is.True);
        Assert.That(await AuditAsync(), Does.Contain(stays));
    }

    [Test]
    public async Task HaProxyRoutes_WhenCalled_ShouldAskForTheRightOfTheForm()
    {
        await HouseAsync(ModuleServers.HaProxy);
        var added = (await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", Proxy())).Data!;
        await EnsureGuardedAsync("/api/reverse-proxies/place", added.Id, "192.0.2.20");
    }

    // SECURITY. The form of a Traefik gives nothing to a module: what is typed for one that a module serves is refused, not kept here.
    [Test]
    public async Task TraefikPassword_WhenAModuleServesIt_ShouldNeverStayInTheCore()
    {
        await HouseAsync("traefik");
        var request = new ReverseProxyRequest { Name = "Edge", Kind = ReverseProxyKind.Traefik, Address = "https://192.0.2.30" };
        var id = (await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", request)).Data!.Id;
        await Places.GiveAsync("traefik", id, _New, CancellationToken.None);

        var refused = await SendAsync<ReverseProxyDto>(HttpMethod.Put, $"/api/reverse-proxies/{id}", request with { Username = "admin", Secret = _Token });

        Assert.That(refused.Error?.Code, Is.EqualTo(ModuleErrorCodes.FixedPlace));
        Assert.That((await _Api.Services.GetRequiredService<IReverseProxyStore>().GetTargetsAsync(CancellationToken.None)).Single().Secret, Is.Null);
        Assert.That((await SendAsync<ReverseProxyDto>(HttpMethod.Put, $"/api/reverse-proxies/{id}", request with { Name = "Edge 2" })).Data?.Name, Is.EqualTo("Edge 2"));
    }

    // --- Addresses ---

    [TestCase("192.0.2.1", "192.0.2.1", 22)]
    [TestCase(" host.example.com:2222 ", "host.example.com", 2222)]
    [TestCase("host:none", "host", 22)]
    [TestCase("[2001:db8::1]:2222", "2001:db8::1", 2222)]
    [TestCase("[2001:db8::1]", "2001:db8::1", 22)]
    [TestCase("[2001:db8::1", "2001:db8::1", 22)]
    [TestCase("2001:db8::1", "2001:db8::1", 22)]
    [TestCase("", "", 22)]
    public void HostAndPort_WhenWrittenInAnyForm_ShouldBeRead(string address, string host, int port)
    {
        (_Client, _Api) = (new HttpClient(), new ApiFactory());
        Assert.That(ModuleServers.HostAndPort(address), Is.EqualTo((host, port)));
    }

    // --- Steps ---

    /// <summary>A linked module of this product that adds servers, on a wilco with an armed production.</summary>
    private async Task HouseAsync(string product, bool armed = true, bool accepted = true, Protection declared = Protection.Production,
        DatacenterProtection site = DatacenterProtection.Production)
    {
        _Api = new ApiFactory("DevOps", new Dictionary<string, string>
        {
            ["Wilco:SimulatedNodeShell"] = "true", ["Wilco:SimulatedDocker"] = "true", ["Wilco:HostPlace"] = "the-host", ["Wilco:ModulesOpen"] = "true"
        });
        await _Api.InitializeFakePveAsync(o => o with { PbsServer = "fake-pbs.test" });
        _Client = _Api.CreateClient();
        _Datacenter = (await ApiFactory.CreateDatacenterAsync(_Client, site)).Id;
        await _Api.Services.GetRequiredService<IStockPasskeys>().EcrireAsync(
            new PasskeyConnue(_PasskeyId, DevAuthenticationHandler.PrincipalId("tester@example.com"), "Key", [1], [2], 0, true, EtatPasskey.Active, DateTimeOffset.UtcNow, null, true),
            CancellationToken.None);
        (_Module, _Far) = await LinkAsync("Our module", Declared(product) with { Places = [new Place(_New, "New", declared)] }, accepted);
        if (armed)
            await _Client.ArmAsync(_Datacenter);
    }

    private async Task<(string Path, string Record, DockerHostRequest Request)> DockerHouseAsync(Protection declared = Protection.Production,
        DatacenterProtection site = DatacenterProtection.Production)
    {
        await HouseAsync(ModuleServers.Docker, site == DatacenterProtection.Production, declared: declared, site: site);
        await _Client.PostAsync("/api/node-ssh/key", null);
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{_Datacenter}/{node}", null);
        await _Api.Services.GetRequiredService<INetworkService>().RefreshAllAsync(CancellationToken.None);
        await _Api.Services.GetRequiredService<IGuestServicesService>().RefreshAllAsync(onlyNew: false, CancellationToken.None);
        var vm = (await SendAsync<DockerOverviewDto>(HttpMethod.Get, "/api/docker")).Data!.Candidates.First(c => SimulatedDockerShell.SeedsWebStacks(c.Address));
        return ($"/api/datacenters/{_Datacenter}/guests/{vm.VmId}/docker", $"{_Datacenter}/{vm.VmId}", new DockerHostRequest
        {
            Address = vm.Address, User = "wilco", StacksDir = "/opt/stacks", HostKey = _HostKey, HostKeyConfirmed = true, Access = DockerAccessLevel.Read
        });
    }

    private static DatacenterUpsertRequest Pbs() => new()
    {
        Name = "PBS new", ApiUrl = "https://192.0.2.10:8007", TokenId = "wilco@pbs!wilco", TokenSecret = _Token, VerifyTls = true, TlsFingerprint = _Print,
        Protection = DatacenterProtection.Production
    };

    private static ReverseProxyRequest Proxy() => new()
    {
        Name = "Front", Kind = ReverseProxyKind.HaProxy, Address = "192.0.2.20", Username = "wilco-ro", ConfigPath = "/etc/haproxy/haproxy.cfg", HostKey = _HostKey,
        HostKeyConfirmed = true
    };

    /// <summary>The new PBS, added through its form.</summary>
    private async Task<string> AddedAsync()
    {
        var added = await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", Pbs());
        Assert.That(added.Data, Is.Not.Null, added.Error?.Message);
        return added.Data!.Id;
    }

    internal static Declaration Declared(string product)
    {
        string[] secrets = ["token"];
        string[] texts = ["label", "address", "certificate", "token-id", "ssh-user", "ssh-host-key", "level", "stacks-dir", "config"];
        Parameter[] settings =
        [
            .. texts.Select(name => new Parameter(name, new Accepts.Text(500), Optional: true)), .. secrets.Select(name => new Parameter(name, new Accepts.Secret(500), Optional: true)),
            new Parameter("ssh-port", new Accepts.Number(1, 65535), Optional: true)
        ];
        var target = new Parameter("target", new Accepts.Text(64));
        return new Declaration(product, "wilco", "1.0.0", [new Place(_New, "New", Protection.Production)],
        [
            new Function("place.probe", 1, Kind.Read, 30, [new Parameter("address", new Accepts.Text(500))], Shape.Values),
            new Function("place.add", 1, Kind.Danger, 30, settings, Shape.Values),
            new Function("place.change", 1, Kind.Danger, 30, [.. settings, target], Shape.Values),
            new Function("place.remove", 1, Kind.Danger, 30, [target], Shape.Values),
            new Function("place.key", 1, Kind.Read, 30, [new Parameter("try", new Accepts.YesNo(), Optional: true)], Shape.Values),
            new Function("place.key-new", 1, Kind.Change, 30, [], Shape.Values),
            new Function("place.key-use", 1, Kind.Change, 30, [], Shape.Values),
            new Function("host.access", 1, Kind.Read, 30, [], Shape.Text),
            new Function("host.read", 1, Kind.Read, 30, [new Parameter("stats", new Accepts.YesNo())], Shape.Values),
            new Function("backup.list", 1, Kind.Read, 30,
                [.. new[] { "store", "namespace", "kind", "id" }.Select(name => new Parameter(name, new Accepts.Text(500), Optional: true))], Shape.Values),
            .. new[] { "server.status", "datastore.list", "proxy.state" }.Select(name => new Function(name, 1, Kind.Read, 30, [], Shape.Values)),
            .. new[] { "server.certificate", "site.list" }.Select(name => new Function(name, 1, Kind.Read, 30, [], Shape.Table))
        ]);
    }

    private Task<(string Id, Far Far)> LinkAsync(string name, Declaration declared, bool accepted = true) => LinkAsync(Links, name, declared, accepted);

    internal static async Task<(string Id, Far Far)> LinkAsync(ModuleLinks links, string name, Declaration declared, bool accepted)
    {
        var (enrolment, token) = await links.InviteAsync(name, new Origin(null, "", null), null, "admin", CancellationToken.None);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=module", key, HashAlgorithmName.SHA256).CreateSigningRequestPem();
        await links.RequestAsync(token, request, Base64Url.EncodeToString(ModuleJson.Write(declared)), CancellationToken.None);
        var invited = (await links.Hub.FindAsync(enrolment.Id, CancellationToken.None)).Module;
        var yes = ModuleHouse.AllOf(declared, invited.Invitation!.Request);
        if (!accepted)
            yes = ModuleHouse.With(yes, "place.add", null);
        var id = await links.LinkAsync(enrolment.Id, links.Enrolments.Trouver(enrolment.Id)!.Code!, yes, "admin", CancellationToken.None);
        var far = new Far(links.Hub);
        far.Session = await links.Hub.OpenedAsync(id, declared, far, CancellationToken.None);
        await far.AskHealthAsync(CancellationToken.None);
        return (id, far);
    }

    /// <summary>As the owner of the tables: the database refuses these rows from now on.</summary>
    private async Task RefuseAsync(string constraint)
    {
        await using var owner = new NpgsqlConnection(_Api.ConnectionString);
        await owner.OpenAsync();
        await using var command = new NpgsqlCommand(constraint, owner);
        await command.ExecuteNonQueryAsync();
    }

    private async Task AcceptAsync(Func<Acceptance, Acceptance>? choice = null)
    {
        var declared = (await Links.Hub.FindAsync(_Module, CancellationToken.None)).Module.Declared;
        var all = ModuleHouse.AllOf(declared);
        await Links.Hub.ChangeAsync(registry => registry.Accept(_Module, choice is null ? all : choice(all)), CancellationToken.None);
    }

    private async Task MakeAsync(Unable why)
    {
        if (why == Unable.Fixed)
            _Far.Failing["place.change?"] = "fixed-place";
        else
            await AcceptAsync(all => ModuleHouse.With(ModuleHouse.With(all, "place.change", null), "place.remove", null));
    }

    /// <summary>The page sends its request again, signed.</summary>
    private void Prove(ErrorDetail refused)
    {
        var toSign = JsonSerializer.Deserialize<ModuleToSignDto>(refused.Context!)!;
        var response = new JsonObject { ["simule"] = true, ["id"] = _PasskeyId, ["challenge"] = JsonNode.Parse(toSign.Challenge.Options)!["challenge"]!.GetValue<string>() };
        _Client.DefaultRequestHeaders.Add(ApiHeaders.ModuleProof,
            JsonSerializer.Serialize(new ModuleProofDto { ChallengeId = toSign.Challenge.ChallengeId, Response = response.ToJsonString() }));
    }

    /// <summary>Refused to who only reads and to an API key before the module hears of it, then open to who has the right of the form.</summary>
    private async Task EnsureGuardedAsync(string path, string record, string address)
    {
        (HttpMethod Method, string Path, object? Body)[] routes =
        [
            (HttpMethod.Get, path, null), (HttpMethod.Post, $"{path}/probe", new PlaceProbeRequest { Address = address }),
            .. Enum.GetValues<PlaceKeyStep>().Select(step => (HttpMethod.Post, $"{path}/key", (object?)new PlaceKeyRequest(step, record)))
        ];
        var token = (await SendAsync<ApiTokenCreatedDto>(HttpMethod.Post, "/api/me/tokens", new ApiTokenCreateRequest { Name = "all", Days = 7, Scope = ApiTokenScopes.WriteAll })).Data!.Token;
        await using var reading = new ApiFactory("Support");
        using var reader = reading.CreateClient();
        using var key = _Api.CreateClient();
        key.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _Far.Orders.Clear();
        foreach (var client in new[] { reader, key })
        {
            foreach (var route in routes)
                Assert.That((await SendAsync<JsonElement?>(route.Method, route.Path, route.Body, client)).Status, Is.EqualTo(HttpStatusCode.Forbidden), route.Path);
        }

        Assert.That(_Far.Orders, Is.Empty);
        foreach (var route in routes)
        {
            var answer = await SendAsync<JsonElement?>(route.Method, route.Path, route.Body);
            Assert.That(answer.Status, Is.EqualTo(HttpStatusCode.OK), $"{route.Path}: {answer.Error?.Message}");
        }
    }

    private static string?[] Text(IReadOnlyDictionary<string, JsonElement> arguments, params string[] names) =>
        [.. names.Select(name => arguments.TryGetValue(name, out var value) ? value.GetString() : null)];

    /// <summary>The token that wilco keeps for this PBS.</summary>
    private string Kept(string id) => _Api.Services.GetRequiredService<IPbsServerRepository>().GetAsync(id, CancellationToken.None).Result!.TokenSecret;

    private async Task<int> ServersAsync() => (await _Api.Services.GetRequiredService<IPbsServerRepository>().GetAllAsync(CancellationToken.None)).Count;

    private async Task<ModuleDto> ShownAsync() => (await SendAsync<ModuleDto>(HttpMethod.Get, $"/api/modules/{_Module}")).Data!;

    private async Task<string> AuditAsync()
    {
        await using var db = await _Api.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        return string.Join('\n', (await db.AuditLog.AsNoTracking().ToListAsync()).Select(e => $"{e.Action} {e.EntityId} {e.EntityName} {e.Details} {e.DetailParts}"));
    }

    private sealed record Reply<T>(HttpStatusCode Status, T? Data, ErrorDetail? Error);

    private async Task<Reply<T>> SendAsync<T>(HttpMethod method, string path, object? body = null, HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body, body.GetType(), options: ApiFactory.Json) };
        using var answer = await (client ?? _Client).SendAsync(request);
        var text = await answer.Content.ReadAsStringAsync();
        var read = text.Length == 0 ? null : JsonSerializer.Deserialize<ApiResponse<T>>(text, ApiFactory.Json);
        return new Reply<T>(answer.StatusCode, read is null ? default : read.Data, read?.Error);
    }

    /// <summary>Far end of the tunnel: it answers at once with these values, and rehearses in one step.</summary>
    internal sealed class Far(ModuleHub hub) : IModuleTunnel
    {
        private static readonly string _Accounts = $$"""[{"user":"wilco","line":"{{_Line}}","opens":"a shell"}]""";

        public ConcurrentQueue<Order> Orders { get; } = new();
        public ModuleSession Session { get; set; } = null!;

        /// <summary>Code of the functions that fail; of their rehearsal, with "?".</summary>
        public Dictionary<string, string> Failing { get; } = [];

        /// <summary>What a function gives, instead of what it gives here.</summary>
        public Dictionary<string, string> Giving { get; } = [];

        public Health Health { get; set; } = new Health.Up(null);

        public IReadOnlyList<Order> Sent(string function) => [.. Orders.Where(o => o.Function == function)];

        /// <summary>Without the rehearsals.</summary>
        public IReadOnlyList<Order> Done(string function) => [.. Sent(function).Where(o => !o.DryRun)];

        public Task<IModuleStream?> OpenAsync(Order order, CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> SendAsync(Order order, CancellationToken ct)
        {
            Orders.Enqueue(order);
            hub.Answered(Session, order.Number, Failing.TryGetValue(order.Function + (order.DryRun ? "?" : ""), out var code)
                ? new Answer.Failed(code, "the product said no")
                : ModuleHouse.Done(order.DryRun ? """["one step"]""" : Giving.GetValueOrDefault(order.Function) ?? ValueOf(order.Function)));
            return Task.FromResult(true);
        }

        private static string ValueOf(string function) => function switch
        {
            "place.add" => $$"""{"place":"{{_New}}","accounts":{{_Accounts}}}""",
            "place.probe" => $$"""{"certificate":"{{_Print}}","hostKey":"{{_HostKey}}","issuer":"Example CA","notAfter":1900000000,"trusted":false}""",
            "place.key" => $$"""{"accounts":{{_Accounts}},"next":null}""",
            "place.key-new" => $$"""{"accounts":{{_Accounts}}}""",
            "place.key-use" => $$"""{"accounts":{{_Accounts}},"removable":{{_Accounts}}}""",
            "host.access" => "\"sh -c 'the whole access'\"",
            _ => "{}"
        };

        public Task<bool> AskOutcomeAsync(string number, CancellationToken ct) => Task.FromResult(true);

        public Task<bool> AskHealthAsync(CancellationToken ct)
        {
            hub.ToldHealth(Session, new AllHealth(new Dictionary<string, Health> { [_New] = Health }, ProofBy.Core));
            return Task.FromResult(true);
        }

        public void Close(string why)
        {
        }
    }
}
