using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Resources;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.LinkedModules;
using Wilco.Contrats.Modules;

namespace Wilco.Api.Tests.Integration;

/// <summary>A server that wilco already reaches itself, linked by hand to a place of its module.</summary>
public sealed partial class ModuleServersIntegrationTests
{
    private const string _PbsPrint = "5B:21:9C:44:0E:7A:D3:18:62:F0:AB:39:C5:7E:12:94:3D:88:B6:0F:41:E7:2C:95:A0:13:6D:F4:8B:27:CE:50";

    // --- Linked ---

    [TestCase("pbs")]
    [TestCase("docker")]
    public async Task Link_WhenTheModuleReadsTheSameServer_ShouldGiveItAndTellWho(string kind)
    {
        var record = await DeclaredHereAsync(kind);
        var before = kind == "pbs" ? Kept(record) : "";

        var linked = await LinkedByHandAsync(kind, record);

        Assert.That(linked.Data, Is.EqualTo(new ModulePlaceLinkedDto(false, null)), linked.Error?.Message);
        Assert.That(await Places.OfAsync(kind, record, CancellationToken.None), Is.EqualTo(_New));
        if (kind == "pbs")
            Assert.That((before.Length > 0, Kept(record)), Is.EqualTo((true, before)), "kept unless asked");
        var audit = await AuditAsync();
        Assert.That(audit, Does.Contain(nameof(Messages.AuditText_Module_PlaceLinked)).And.Contain("Our module").And.Contain(nameof(Messages.AuditText_Module_SecretKept)));
        if (kind == "pbs")
            Assert.That(audit, Does.Contain("PBS Paris").And.Not.Contain(before));
    }

    // A test for its module, a production for wilco: this very server is armed, and it stays a production.
    [TestCase("pbs")]
    [TestCase("docker")]
    public async Task Link_WhenThisServerIsNotArmed_ShouldLinkNothingEvenIfAnotherProductionIs(string kind)
    {
        var record = await DeclaredHereAsync(kind, declared: Protection.Test, protection: DatacenterProtection.Production);
        if (kind == "docker")
        {
            var datacenter = await _Api.Services.GetRequiredService<IDatacenterRepository>().GetAsync(_Datacenter, CancellationToken.None);
            _Api.Services.GetRequiredService<IArmingService>().Disarm(DevAuthenticationHandler.PrincipalId("tester@example.com"), datacenter!);
            await _Client.ArmPbsAsync(await OtherProductionAsync());
        }

        var refused = await LinkedByHandAsync(kind, record);

        Assert.That((refused.Status, refused.Error?.Code), Is.EqualTo((HttpStatusCode.Forbidden, ApiErrorCodes.DatacenterLocked)));
        Assert.That(await Places.IsGivenAsync(kind, record, CancellationToken.None), Is.False);
        if (kind == "docker")
            await _Client.ArmAsync(_Datacenter);
        else
            await _Client.ArmPbsAsync(record);
        Assert.That((await LinkedByHandAsync(kind, record)).Data, Is.Not.Null);
        Assert.That((await ShownAsync()).Places.Single().Protection, Is.EqualTo(ModuleProtection.Production));
    }

    [TestCase("pbs")]
    [TestCase("docker")]
    public async Task Link_WhenTheServerAndThePlaceAreTests_ShouldAskForNoArming(string kind)
    {
        var record = await DeclaredHereAsync(kind, Protection.Test, DatacenterProtection.Test, armed: false);
        await OtherProductionAsync();

        var linked = await LinkedByHandAsync(kind, record);

        Assert.That(linked.Data, Is.Not.Null, linked.Error?.Message);
        Assert.That((await ShownAsync()).Places.Single().Protection, Is.EqualTo(ModuleProtection.Test));
    }

    // The other way round: what the module holds as a production is not given to a test without the arming of a production.
    [Test]
    public async Task Link_WhenThePlaceIsAProductionAndTheServerATest_ShouldWantAProductionArmed()
    {
        var record = await DeclaredHereAsync("pbs", armed: false);

        Assert.That((await LinkedByHandAsync("pbs", record)).Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));

        await _Client.ArmAsync(_Datacenter);
        Assert.That((await LinkedByHandAsync("pbs", record)).Data, Is.Not.Null);
        Assert.That((await ShownAsync()).Places.Single().Protection, Is.EqualTo(ModuleProtection.Production));
    }

    [Test]
    public async Task Link_WhenThePasskeyIsAsked_ShouldWaitForASignatureOfThisVeryLink()
    {
        var record = await DeclaredHereAsync("pbs");
        await ProductionPasskeyTestSetup.SetAsync(_Api.Services, true);

        var refused = await LinkedByHandAsync("pbs", record);

        Assert.That(refused.Error?.Code, Is.EqualTo(ApiErrorCodes.PasskeySignatureRequired));
        await SignAsync(refused.Error!.Context!);
        Assert.That((await LinkedByHandAsync("pbs", record, r => r with { ForgetSecret = true })).Error?.Code, Is.EqualTo(ApiErrorCodes.PasskeySignatureRequired), "not what was signed");
        Assert.That(await Places.IsGivenAsync("pbs", record, CancellationToken.None), Is.False);
        await SignAsync(refused.Error.Context!);
        Assert.That((await LinkedByHandAsync("pbs", record)).Data, Is.Not.Null);
    }

    // --- Not that place, or not that server ---

    [Test]
    public async Task Link_WhenThePlaceOrTheServerIsNotTheRightOne_ShouldSayWhichAndLinkNothing()
    {
        var record = await DeclaredHereAsync("pbs");
        var second = (await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer("PBS Lyon"))).Data!.Id;
        await LinkAsync("Dockers", Declared("docker") with { Places = [new Place("docker-place", "Docker", Protection.Test)] });

        await RefusedAsync(HttpStatusCode.BadRequest, ApiErrorCodes.ValidationError, r => r with { Kind = "pve" });
        await RefusedAsync(HttpStatusCode.BadRequest, ApiErrorCodes.ValidationError, r => r with { Place = "docker-place" });
        await RefusedAsync(HttpStatusCode.NotFound, ModuleErrorCodes.UnknownPlace, r => r with { Place = "nowhere" });
        await RefusedAsync(HttpStatusCode.NotFound, ApiErrorCodes.NotFound, r => r with { Record = "nowhere" });
        Assert.That(_Far.Sent("datastore.list"), Is.Empty, "the module was asked nothing");

        Assert.That((await LinkedByHandAsync("pbs", record)).Data, Is.Not.Null);
        await RefusedAsync(HttpStatusCode.Conflict, ModuleErrorCodes.PlaceNotFree, r => r);
        await RefusedAsync(HttpStatusCode.Conflict, ModuleErrorCodes.PlaceNotFree, r => r with { Record = second });
        Assert.That(await Places.IsGivenAsync("pbs", second, CancellationToken.None), Is.False);

        async Task RefusedAsync(HttpStatusCode status, string code, Func<ModulePlaceLinkRequest, ModulePlaceLinkRequest> change)
        {
            var refused = await LinkedByHandAsync("pbs", record, change);
            Assert.That((refused.Status, refused.Error?.Code), Is.EqualTo((status, code)), refused.Error?.Message);
        }
    }

    // A host that was forgotten keeps its link, to come back to the same module: until somebody gives its place to another one.
    [Test]
    public async Task Link_WhenThePlaceWasThatOfAForgottenHost_ShouldTakeItOver()
    {
        var record = await DeclaredHereAsync("docker");
        await Places.GiveAsync("docker", $"{_Datacenter}/99999", _New, CancellationToken.None);

        Assert.That((await LinkedByHandAsync("docker", record)).Data, Is.Not.Null);

        Assert.That(await Places.OfAsync("docker", record, CancellationToken.None), Is.EqualTo(_New));
        Assert.That(await Places.IsGivenAsync("docker", $"{_Datacenter}/99999", CancellationToken.None), Is.False);
    }

    // Its module is gone: another one may take it.
    [Test]
    public async Task Link_WhenTheModuleOfTheServerIsGone_ShouldLinkItToAnotherOnceConfirmed()
    {
        var record = await DeclaredHereAsync("pbs");
        await Places.GiveAsync("pbs", record, _New, CancellationToken.None);
        await Links.RemoveAsync(_Module);
        (_Module, _Far) = await LinkAsync("New module", Declared("pbs"));
        await SameAsync("pbs", record);

        Assert.That((await LinkedByHandAsync("pbs", record)).Error?.Code, Is.EqualTo(ModuleErrorCodes.PlaceUnproven), "wilco reads nothing there by itself meanwhile");
        Assert.That((await LinkedByHandAsync("pbs", record, r => r with { Confirmed = true })).Data, Is.Not.Null);
        Assert.That(await Places.OfAsync("pbs", record, CancellationToken.None), Is.EqualTo(_New));
    }

    [Test]
    public async Task Link_WhenTwoServersAskForThePlaceTogether_ShouldGiveItToOneOnly()
    {
        var first = await DeclaredHereAsync("pbs");
        var second = (await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer("PBS Lyon"))).Data!.Id;

        var answers = await Task.WhenAll(new[] { first, second, first, second }.Select(record => LinkedByHandAsync("pbs", record)));

        Assert.That(answers.Count(a => a.Data is not null), Is.EqualTo(1));
        Assert.That(answers.Where(a => a.Data is null).Select(a => a.Error!.Code), Is.All.EqualTo(ModuleErrorCodes.PlaceNotFree));
        Assert.That(await Places.IsGivenAsync("pbs", first, CancellationToken.None) ^ await Places.IsGivenAsync("pbs", second, CancellationToken.None), Is.True);
    }

    // Both would change the server at once, or the job would stop halfway.
    [Test]
    public async Task Link_WhenAJobIsRunningOnTheServer_ShouldWaitForItsEnd()
    {
        var record = await DeclaredHereAsync("pbs");
        var server = await _Api.Services.GetRequiredService<IPbsServerRepository>().GetAsync(record, CancellationToken.None);
        var end = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobs = _Api.Services.GetRequiredService<IJobRunner>();
        var job = await jobs.StartAsync(ToolIds.PbsGroups, "Prune", server!, AppUser.System, [new JobStep("one", _ => end.Task)], 1);

        var refused = await LinkedByHandAsync("pbs", record);

        Assert.That((refused.Error?.Code, refused.Error?.Message), Is.EqualTo((ApiErrorCodes.Conflict, string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Module_Place_Working, "PBS Paris", job.Title))));
        end.SetResult(null);
        await ApiCalls.WaitUntilAsync(() => Task.FromResult(jobs.GetRecent().Single(j => j.Id == job.Id).IsFinished));
        Assert.That((await LinkedByHandAsync("pbs", record)).Data, Is.Not.Null);
    }

    // --- The trial read ---

    [Test]
    public async Task Link_WhenTheModuleCannotReadTheServer_ShouldSayWhyAndTouchNothing()
    {
        var record = await DeclaredHereAsync("pbs");
        var before = Kept(record);
        _Far.Failing["datastore.list"] = "no-right";

        var refused = await LinkedByHandAsync("pbs", record, r => r with { ForgetSecret = true, Confirmed = true });

        Assert.That((refused.Error?.Code, refused.Error?.Context), Is.EqualTo((ModuleErrorCodes.Failed, "the product said no")));
        Assert.That((await Places.IsGivenAsync("pbs", record, CancellationToken.None), Kept(record)), Is.EqualTo((false, before)));
    }

    [TestCase("certificate")]
    [TestCase("datastores")]
    public async Task Link_WhenTheModuleReadsAnotherServer_ShouldRefuseEvenOnceConfirmed(string differs)
    {
        var record = await DeclaredHereAsync("pbs");
        if (differs == "certificate")
            _Far.Giving["server.certificate"] = Certificate(_Print);
        else
            _Far.Giving["datastore.list"] = """{"datastores":[{"name":"elsewhere"}]}""";

        var refused = await LinkedByHandAsync("pbs", record, r => r with { Confirmed = true, ForgetSecret = true });

        Assert.That((refused.Status, refused.Error?.Code), Is.EqualTo((HttpStatusCode.Conflict, ModuleErrorCodes.OtherServer)));
        Assert.That((await Places.IsGivenAsync("pbs", record, CancellationToken.None), Kept(record).Length > 0), Is.EqualTo((false, true)));
    }

    [Test]
    public async Task Link_WhenNothingProvesTheServer_ShouldGiveBothNamesAndAddressesToCompare()
    {
        var record = await DeclaredHereAsync("pbs");
        _Far.Failing["server.certificate"] = "no-right";

        var refused = await LinkedByHandAsync("pbs", record);

        Assert.That((refused.Status, refused.Error?.Code), Is.EqualTo((HttpStatusCode.Conflict, ModuleErrorCodes.PlaceUnproven)));
        Assert.That(JsonSerializer.Deserialize<ModulePlaceUnprovenDto>(refused.Error!.Context!, JsonSerializerOptions.Web),
            Is.EqualTo(new ModulePlaceUnprovenDto("PBS Paris", "http://fake-pbs.test:8007", "Our module", "New", "https://192.0.2.10:8007")));
        Assert.That(await Places.IsGivenAsync("pbs", record, CancellationToken.None), Is.False);
        Assert.That((await LinkedByHandAsync("pbs", record, r => r with { Confirmed = true })).Data, Is.Not.Null);
    }

    // --- The secret of wilco ---

    [Test]
    public async Task ForgetSecret_WhenAPbsIsLinked_ShouldEraseItsTokenAndSaySo()
    {
        var record = await DeclaredHereAsync("pbs");

        var linked = await LinkedByHandAsync("pbs", record, r => r with { ForgetSecret = true });

        Assert.That(linked.Data, Is.EqualTo(new ModulePlaceLinkedDto(true, null)), linked.Error?.Message);
        Assert.That(Kept(record), Is.Empty);
        Assert.That(await AuditAsync(), Does.Contain(nameof(Messages.AuditText_Module_SecretForgotten)).And.Not.Contain(nameof(Messages.AuditText_Module_SecretKept)));
    }

    // Its own password; wilco cannot read it here: the person confirms.
    [TestCase(false)]
    [TestCase(true)]
    public async Task ForgetSecret_WhenATraefikIsLinked_ShouldEraseItsPasswordOnlyIfAsked(bool asked)
    {
        var record = await DeclaredHereAsync("traefik");
        var refused = await LinkedByHandAsync("traefik", record, r => r with { ForgetSecret = asked });
        Assert.That((refused.Error?.Code, await PasswordAsync()), Is.EqualTo((ModuleErrorCodes.PlaceUnproven, _Token)));
        Assert.That(JsonSerializer.Deserialize<ModulePlaceUnprovenDto>(refused.Error!.Context!, JsonSerializerOptions.Web)!.PlaceAddress, Is.Null);

        var linked = await LinkedByHandAsync("traefik", record, r => r with { ForgetSecret = asked, Confirmed = true });

        Assert.That(linked.Data, Is.EqualTo(new ModulePlaceLinkedDto(asked, null)), linked.Error?.Message);
        Assert.That(await PasswordAsync(), Is.EqualTo(asked ? null : _Token));

        async Task<string?> PasswordAsync() => (await _Api.Services.GetRequiredService<IReverseProxyStore>().GetTargetsAsync(CancellationToken.None)).Single().Secret;
    }

    // One key for all of them: nothing to erase for one server.
    [TestCase("docker")]
    [TestCase("haproxy")]
    public async Task ForgetSecret_WhenTheServerIsOpenedByTheSharedKey_ShouldLinkItAndSayWhyTheKeyStays(string kind)
    {
        var record = await DeclaredHereAsync(kind);

        var linked = await LinkedByHandAsync(kind, record, r => r with { ForgetSecret = true, Confirmed = true });

        Assert.That(linked.Data, Is.EqualTo(new ModulePlaceLinkedDto(false, Messages.Module_Place_SharedKey)), linked.Error?.Message);
        Assert.That(await Places.OfAsync(kind, record, CancellationToken.None), Is.EqualTo(_New));
    }

    // --- Steps ---

    /// <summary>A server that wilco reaches itself, and a module that reads the same one but was not given it.</summary>
    private async Task<string> DeclaredHereAsync(string kind, Protection declared = Protection.Production, DatacenterProtection? protection = null, bool armed = true)
    {
        var record = "";
        if (kind == "docker")
        {
            var (path, host, request) = await DockerHouseAsync(declared, protection ?? DatacenterProtection.Production);
            await AcceptAsync(all => ModuleHouse.With(all, "place.add", null));
            Assert.That((await SendAsync<DockerHostDto>(HttpMethod.Put, path, request with { HostKey = null, HostKeyConfirmed = false, Access = DockerAccessLevel.ReadWrite })).Data, Is.Not.Null);
            record = host;
        }
        else
        {
            await HouseAsync(kind, armed, accepted: false, declared);
            record = kind == "pbs"
                ? (await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer(protection: protection ?? DatacenterProtection.Test))).Data!.Id
                : (await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", kind == "haproxy"
                    ? Proxy()
                    : new ReverseProxyRequest { Name = "Edge", Kind = ReverseProxyKind.Traefik, Address = "https://192.0.2.30", Username = "admin", Secret = _Token })).Data!.Id;
        }

        await SameAsync(kind, record);
        return record;
    }

    private async Task<string> OtherProductionAsync() =>
        (await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer("PBS Lyon", DatacenterProtection.Production))).Data!.Id;

    /// <summary>The module reads what wilco reads on this server.</summary>
    private async Task SameAsync(string kind, string record)
    {
        switch (kind)
        {
            case "pbs":
                var server = await _Api.Services.GetRequiredService<IPbsServerRepository>().GetAsync(record, CancellationToken.None);
                var stores = await _Api.Services.GetRequiredService<IProxmoxClientFactory>().CreateOwnTokenReader(server!).GetAsync<List<PbsDatastoreListItem>>("admin/datastore");
                _Far.Giving["datastore.list"] = new JsonObject { ["datastores"] = new JsonArray([.. stores.Select(s => new JsonObject { ["name"] = s.Store })]) }.ToJsonString();
                _Far.Giving["server.certificate"] = Certificate(_PbsPrint);
                _Far.Giving["server.status"] = """{"version":"4.0","address":"https://192.0.2.10:8007","partial":false}""";
                break;
            case "docker":
                var parts = record.Split('/');
                var read = await _Api.Services.GetRequiredService<IDockerService>().ReadAsync(parts[0], int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), true, CancellationToken.None);
                Assert.That(read.Containers, Is.Not.Empty, read.Error);
                _Far.Giving["host.read"] = new JsonObject
                {
                    ["containers"] = new JsonArray([.. read.Containers.Select(c => new JsonObject { ["id"] = c.Id, ["name"] = c.Name, ["image"] = c.Image, ["state"] = c.State, ["status"] = c.Status, ["ports"] = new JsonArray() })]),
                    ["stacks"] = new JsonArray()
                }.ToJsonString();
                break;
            default:
                _Far.Giving["proxy.state"] = """{"state":"read"}""";
                _Far.Giving["site.list"] = """[{"name":"www","addresses":[{"host":"www.example.org","tls":true}],"targets":["192.0.2.40:80"],"state":"ok","editable":false}]""";
                break;
        }
    }

    private static string Certificate(string fingerprint) =>
        $$"""[{"subject":"CN=pbs","issuer":"Example CA","fingerprint":"{{fingerprint}}","names":[],"starts":1700000000,"ends":1900000000,"served":true}]""";

    private Task<Reply<ModulePlaceLinkedDto>> LinkedByHandAsync(string kind, string record, Func<ModulePlaceLinkRequest, ModulePlaceLinkRequest>? change = null)
    {
        var request = new ModulePlaceLinkRequest { Kind = kind, Record = record, Place = _New };
        return SendAsync<ModulePlaceLinkedDto>(HttpMethod.Post, "/api/modules/places/link", change?.Invoke(request) ?? request);
    }

    /// <summary>The page has this change signed by the passkey.</summary>
    private async Task SignAsync(string change)
    {
        var asked = (await SendAsync<PasskeyChallengeDto>(HttpMethod.Post, "/api/me/passkeys/settings/challenge", new PasskeySettingRequest { Change = change })).Data!;
        var response = new JsonObject { ["simule"] = true, ["id"] = _PasskeyId, ["challenge"] = JsonNode.Parse(asked.Options)!["challenge"]!.GetValue<string>() };
        Assert.That((await SendAsync<bool>(HttpMethod.Post, "/api/me/passkeys/settings", new PasskeyResponseRequest { ChallengeId = asked.ChallengeId, Response = response.ToJsonString() })).Data, Is.True);
    }
}
