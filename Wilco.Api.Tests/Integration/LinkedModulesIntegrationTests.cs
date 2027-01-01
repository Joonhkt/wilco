using System.Buffers.Text;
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
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.LinkedModules;
using Wilco.Api.Tests.LinkedModules;
using Wilco.Api.Tunnel;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats.Modules;

namespace Wilco.Api.Tests.Integration;

/// <summary>The modules through the API: who reaches them, what a change asks for, and what is written of it.</summary>
[TestFixture]
public sealed partial class LinkedModulesIntegrationTests
{
    private const string _PasskeyId = "passkey-of-the-tester";
    private static readonly string _Tester = DevAuthenticationHandler.PrincipalId("tester@example.com");
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Api = null!;
    private HttpClient _Client = null!;

    private ModuleLinks Links => _Api.Services.GetRequiredService<ModuleLinks>();
    private ModuleService Modules => _Api.Services.GetRequiredService<ModuleService>();

    [SetUp]
    public async Task SetUp()
    {
        // Without its own host, every place would be a production.
        _Api = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:HostPlace"] = "the-host", ["Wilco:ModulesOpen"] = "true" });
        _Client = _Api.CreateClient();
        foreach (var left in await Links.Hub.AllAsync(CancellationToken.None))
            await Links.RemoveAsync(left.Module.Id);
        // Passkeys of the previous test.
        File.Delete(Path.Combine(_Api.DataDirectory, "passkeys.json"));
        await SaveKeyAsync(null);
    }

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task EachDoor_WhenOpenedWithAnApiKey_ShouldRefuseIt()
    {
        var (id, _, _) = await LinkedAsync(Protection.Test);
        var created = await SendAsync<ApiTokenCreatedDto>(HttpMethod.Post, "/api/me/tokens",
            new ApiTokenCreateRequest { Name = "all", Days = 7, Scope = ApiTokenScopes.WriteAll });
        using var key = _Api.CreateClient();
        key.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created.Data!.Token);
        var doors = _Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerTypeInfo.AsType() is { } controller
                && (controller == typeof(LinkedModulesController) || controller == typeof(SignedChangesController) || controller == typeof(ModuleEnrolmentController)))
            .SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Select(m =>
                (Method: m, Path: "/" + e.RoutePattern.RawText!.Replace("{id}", id, StringComparison.Ordinal))))
            .ToList();
        var opened = new List<string>();

        foreach (var (method, path) in doors)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = method == "GET" ? null : JsonContent.Create(new { }) };
            using var answer = await key.SendAsync(request);
            if (answer.StatusCode != HttpStatusCode.Forbidden)
                opened.Add($"{method} {path}: {(int)answer.StatusCode}");
        }

        Assert.That(doors, Has.Count.GreaterThanOrEqualTo(13));
        Assert.That(opened, Is.Empty);
        Assert.That((await Links.Hub.FindAsync(id, CancellationToken.None)).Module.IsLinked, Is.True);
    }

    [Test]
    public async Task Call_WhenProductionIsNotArmed_ShouldSendNothing()
    {
        var (id, far, session) = await LinkedAsync(Protection.Production);
        await _Api.InitializeFakePveAsync();
        var datacenter = await ApiFactory.CreateDatacenterAsync(_Client);

        var refused = await CallAsync("record.add");
        var danger = await CallAsync("record.delete");
        var removal = await SendAsync<bool?>(HttpMethod.Delete, $"/api/modules/{id}");

        Assert.Multiple(() =>
        {
            Assert.That((refused.Status, refused.Error?.Code), Is.EqualTo((HttpStatusCode.Forbidden, ApiErrorCodes.DatacenterLocked)));
            Assert.That((danger.Status, danger.Error?.Code), Is.EqualTo((HttpStatusCode.Forbidden, ApiErrorCodes.DatacenterLocked)));
            Assert.That((removal.Status, removal.Error?.Code), Is.EqualTo((HttpStatusCode.Forbidden, ApiErrorCodes.DatacenterLocked)));
            Assert.That(far.Received, Is.Zero);
        });
        Assert.That(await AuditAsync(), Does.Not.Contain("record."), "nothing was done");

        // A rehearsal is free, and proves nothing.
        var rehearsal = CallAsync("record.delete", dryRun: true);
        var steps = await far.OrderAsync();
        Answer(session, steps, """["one step"]""");
        Assert.That(((await rehearsal).Status, steps.Proof), Is.EqualTo((HttpStatusCode.OK, (Proof?)null)));

        // Where a passkey arms the productions of wilco, so does it here.
        await _Client.ArmAsync(datacenter.Id);
        await ProductionPasskeyTestSetup.SetAsync(_Api.Services, true);
        try
        {
            await AddPasskeyAsync(_Tester);
            Assert.That((await CallAsync("record.add")).Error?.Code, Is.EqualTo(ApiErrorCodes.PasskeySignatureRequired));
            var asked = await SendAsync<bool?>(HttpMethod.Delete, $"/api/modules/{id}");
            Assert.That((asked.Error?.Code, asked.Error?.Context), Is.EqualTo((ApiErrorCodes.PasskeySignatureRequired, $"module-remove {id}")));

            // Signed for the core: the module, which leaves it to the core, gets the arming of this one change.
            var challenge = await ChallengeAsync("record.add", "www");
            var signed = CallAsync("record.add", proof: new ModuleProofDto { ChallengeId = challenge.ChallengeId, Response = Simulated(challenge.Options) });
            var order = await far.OrderAsync(2);
            Answer(session, order);
            Assert.That((await signed).Data, Is.TypeOf<ModuleAnswerDto.Done>());
            Assert.That((order.Proof as Proof.Armed)?.Count, Is.EqualTo(1));
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Api.Services, false);
        }

        Assert.That(far.Received, Is.EqualTo(2));
    }

    [Test]
    public async Task Call_WhenTheModuleLeavesTheArmingToTheCore_ShouldCarryThisArmingUntilItIsDisarmed()
    {
        var (_, far, session) = await LinkedAsync(Protection.Production);
        await _Api.InitializeFakePveAsync();
        var datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
        var until = (await _Client.ArmAsync(datacenter.Id)).ArmedUntil!.Value.ToUnixTimeSeconds();

        async Task<Order> SentAsync(string function, int count)
        {
            var call = CallAsync(function);
            var order = await far.OrderAsync(count);
            Answer(session, order);
            Assert.That((await call).Data, Is.TypeOf<ModuleAnswerDto.Done>());
            return order;
        }

        var first = (Proof.Armed)(await SentAsync("record.add", 1)).Proof!;
        Assert.That(first, Is.EqualTo(new Proof.Armed(first.Arming, _Tester, null, "dns-1", ArmingProofs.MostOrders, until)));
        Assert.That(first.Arming, Does.Match("^[0-9a-f]{64}$"));
        Assert.That((await SentAsync("record.delete", 2)).Proof, Is.EqualTo(first), "one arming, one identifier");
        Assert.That((await SentAsync("record.list", 3)).Proof, Is.Null, "a read proves nothing");

        await _Client.DeleteAsync($"/api/datacenters/{datacenter.Id}/arming");
        var taken = await far.OrderAsync(4);
        Assert.That((taken.Function, taken.Arguments["scope"].GetString(), taken.Arguments["end"].GetInt64()), Is.EqualTo((ModuleContract.Revoke, first.Arming, until)));
        Answer(session, taken, "{}");
        Assert.That((await CallAsync("record.add")).Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));

        await _Client.ArmAsync(datacenter.Id);
        Assert.That(((Proof.Armed)(await SentAsync("record.add", 5)).Proof!).Arming, Is.Not.EqualTo(first.Arming), "another arming");
        for (var i = 1; i < ArmingProofs.MostOrders; i++)
            await SentAsync("record.add", 5 + i);
        Assert.That((await CallAsync("record.add")).Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "all that this arming covers was used");
    }

    // One word, one opening: whoever holds the word for a hundred changes would open root a hundred times.
    [Test]
    public async Task Call_WhenTheFunctionOpensRoot_ShouldGiveEachOrderAWordOfItsOwnAndTakeThemAllBack()
    {
        var (_, far, session) = await LinkedAsync(Protection.Production, root: true);
        await _Api.InitializeFakePveAsync();
        var datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
        await _Client.ArmAsync(datacenter.Id);
        var words = new List<Proof.Armed>();
        for (var i = 1; i <= 2; i++)
        {
            var call = CallAsync("record.add");
            var order = await far.OrderAsync(i);
            Answer(session, order);
            Assert.That((await call).Status, Is.EqualTo(HttpStatusCode.OK));
            words.Add((Proof.Armed)order.Proof!);
        }

        Assert.That(words.Select(w => w.Count), Is.EqualTo(new[] { 1, 1 }));
        Assert.That(words[0].Arming, Is.Not.EqualTo(words[1].Arming));

        await _Client.DeleteAsync($"/api/datacenters/{datacenter.Id}/arming");
        var taken = new[] { await far.OrderAsync(3), await far.OrderAsync(4) };
        Assert.That(taken.Select(o => (o.Function, o.Arguments["scope"].GetString())),
            Is.EquivalentTo(words.Select(w => (ModuleContract.Revoke, (string?)w.Arming))));
    }

    // Nothing is asked on a test place, root included: neither an arming that no datacenter could give, nor a signature that nobody would check.
    [TestCase(false)]
    [TestCase(true)]
    public async Task Call_WhenRootIsAskedOnATestPlace_ShouldLeaveWithoutAnyProof(bool isPasskeyOn)
    {
        var (_, far, session) = await LinkedAsync(Protection.Test, root: true);
        await ProductionPasskeyTestSetup.SetAsync(_Api.Services, isPasskeyOn);
        try
        {
            Assert.That(await Modules.IsSignedAsync(_Person, Request("record.add", "www"), CancellationToken.None), Is.False);
            var call = CallAsync("record.add");
            var order = await far.OrderAsync();
            Answer(session, order);
            Assert.That(((await call).Status, order.Proof, far.Received), Is.EqualTo((HttpStatusCode.OK, (Proof?)null, 1)));
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Api.Services, false);
        }
    }

    // A module that checks the passkey itself wants it for root anywhere.
    [Test]
    public async Task Call_WhenRootIsAskedOnATestPlaceOfAModuleThatWantsThePasskey_ShouldWantTheSignature()
    {
        var (_, far, _) = await LinkedAsync(Protection.Test, ProofBy.Passkey, true);
        Assert.That(await Modules.IsSignedAsync(_Person, Request("record.add", "www"), CancellationToken.None), Is.True);
        Assert.That((await CallAsync("record.add")).Error?.Code, Is.EqualTo(ApiErrorCodes.PasskeySignatureRequired));
        Assert.That(far.Received, Is.Zero);
    }

    // The account of the copy is made on the server that is copied: the module calls both a test, wilco knows better.
    [Test]
    public async Task Call_WhenOnePbsIsCopiedToAnother_ShouldWantTheArmingOfBoth()
    {
        var (far, session) = await TwoPbsAsync();
        var source = await PbsAsync("dns-1", DatacenterProtection.Production);
        var target = await PbsAsync("dns-2", DatacenterProtection.Production);

        // Neither the target alone, nor a datacenter.
        await _Client.ArmAsync((await ApiFactory.CreateDatacenterAsync(_Client)).Id);
        var first = (await _Client.ArmPbsAsync(target)).ArmedUntil!.Value.ToUnixTimeSeconds();
        Assert.That((await CopyAsync()).Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
        Assert.That(far.Received, Is.Zero);

        await Task.Delay(1100);
        var second = (await _Client.ArmPbsAsync(source)).ArmedUntil!.Value.ToUnixTimeSeconds();
        var copy = CopyAsync();
        var order = await far.OrderAsync();
        Answer(session, order);
        Assert.That((await copy).Status, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(second, Is.GreaterThan(first));
        Assert.That(order.Proof is Proof.Armed word ? (word.Place, word.End) : default, Is.EqualTo(("dns-2", first)), "the first arming that ends");

        // A change of the source alone ends with its own.
        var alone = CallAsync("record.add");
        order = await far.OrderAsync(2);
        Answer(session, order);
        Assert.That((await alone).Status, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(((Proof.Armed)order.Proof!).End, Is.EqualTo(second));
    }

    // No datacenter of production: only the PBS themselves say it.
    [TestCase(DatacenterProtection.Production, DatacenterProtection.Test)]
    [TestCase(DatacenterProtection.Test, DatacenterProtection.Production)]
    [TestCase(DatacenterProtection.Test, DatacenterProtection.Test)]
    public async Task Call_WhenOneOfTheTwoPbsIsAProduction_ShouldCountAsProduction(DatacenterProtection copied, DatacenterProtection written)
    {
        var (far, session) = await TwoPbsAsync();
        var source = await PbsAsync("dns-1", copied);
        var target = await PbsAsync("dns-2", written);
        string? production = copied == DatacenterProtection.Production ? source : written == DatacenterProtection.Production ? target : null;
        long? until = null;
        if (production is not null)
        {
            Assert.That((await CopyAsync()).Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(far.Received, Is.Zero);
            until = (await _Client.ArmPbsAsync(production)).ArmedUntil!.Value.ToUnixTimeSeconds();
        }

        var copy = CopyAsync();
        var order = await far.OrderAsync();
        Answer(session, order);
        Assert.That(((await copy).Status, (order.Proof as Proof.Armed)?.End), Is.EqualTo((HttpStatusCode.OK, until)));
    }

    [Test]
    public async Task Call_WhenTheModuleAsksForThePasskey_ShouldNotBeContentWithTheArming()
    {
        var (id, far, _) = await LinkedAsync(Protection.Production, ProofBy.Passkey);
        Assert.That((await SendAsync<ModuleDto>(HttpMethod.Get, $"/api/modules/{id}")).Data!.Proof, Is.EqualTo("passkey"));
        await _Api.InitializeFakePveAsync();
        await _Client.ArmAsync((await ApiFactory.CreateDatacenterAsync(_Client)).Id);

        foreach (var function in new[] { "record.add", "record.delete" })
        {
            var refused = await CallAsync(function);
            Assert.That((refused.Status, refused.Error?.Code), Is.EqualTo((HttpStatusCode.Forbidden, ApiErrorCodes.PasskeySignatureRequired)));
            Assert.That(refused.Error?.Context, Is.Null, "the call itself is signed, not a change of settings");
        }

        Assert.That(far.Received, Is.Zero);
    }

    [Test]
    public async Task Call_WhenSigned_ShouldLeaveOnceWithItsProofAndBeAuditedWithoutItsArguments()
    {
        var (id, far, session) = await LinkedAsync(Protection.Production, ProofBy.Passkey);
        var challenge = await ChallengeAsync("record.delete", "www");
        var proof = new ModuleProofDto { ChallengeId = challenge.ChallengeId, Response = Simulated(challenge.Options) };

        var sent = CallAsync("record.delete", proof: proof);
        var order = await far.OrderAsync();
        Answer(session, order);
        var again = await CallAsync("record.delete", proof: proof);
        var other = await ChallengeAsync("record.delete", "www");
        var changed = await CallAsync("record.delete", "ftp", new ModuleProofDto { ChallengeId = other.ChallengeId, Response = Simulated(other.Options) });
        var written = await AuditAsync();

        Assert.That((await sent).Data, Is.TypeOf<ModuleAnswerDto.Done>());
        var given = (Proof.Signed)order.Proof!;
        Assert.Multiple(() =>
        {
            Assert.That((given.Person, given.Count, given.Job, given.Response), Is.EqualTo((_Tester, 1, (string?)null, proof.Response)));
            Assert.That(given.Changes, Is.EqualTo(new[] { new Change("record.delete", 1, "dns-1", Digests.OfArguments(Record("www"))) }));
            Assert.That(Base64Url.EncodeToString(given.Challenge(id)), Is.EqualTo(JsonNode.Parse(challenge.Options)!["challenge"]!.GetValue<string>()));
            Assert.That((again.Status, again.Error?.Message), Is.EqualTo((HttpStatusCode.Forbidden, Messages.Error_Module_Signature)));
            Assert.That(changed.Status, Is.EqualTo(HttpStatusCode.Forbidden), "other arguments than those that were signed");
            Assert.That(far.Received, Is.EqualTo(1));
            Assert.That(written, Does.Contain("record.delete").And.Contain("dns-1").And.Not.Contain("www"));
        });
    }

    [Test]
    public async Task Challenge_WhenThePersonHasNoPasskey_ShouldRefuse()
    {
        await LinkedAsync(Protection.Production);
        var passkeys = _Api.Services.GetRequiredService<IStockPasskeys>();
        await passkeys.RetirerAsync(_PasskeyId, CancellationToken.None);
        await AddPasskeyAsync("somebody-else");

        var refused = await SendAsync<PasskeyChallengeDto>(HttpMethod.Post, "/api/modules/call/challenge", Request("record.delete", "www"));

        Assert.That((refused.Status, refused.Error?.Message), Is.EqualTo((HttpStatusCode.Forbidden, Messages.Error_Module_Signature)));
    }

    // --- Who accepts it ---

    /// <summary>The option of wilco, or the choice of the module itself.</summary>
    [TestCase(true, ProofBy.Core)]
    [TestCase(false, ProofBy.Passkey)]
    public async Task Accept_WhenThePasskeyIsAsked_ShouldWantASignatureOfThisVeryChoiceOnce(bool isPasskeyOn, ProofBy proof)
    {
        var (id, _, _) = await LinkedAsync(Protection.Production, proof);
        await ProductionPasskeyTestSetup.SetAsync(_Api.Services, isPasskeyOn);
        await AddPasskeyAsync(_Tester);
        try
        {
            var url = $"/api/modules/{id}/accept";
            var module = (await SendAsync<ModuleDto>(HttpMethod.Get, $"/api/modules/{id}")).Data!;
            var less = Choice(module) with { Functions = [.. Choice(module).Functions.Where(f => f.Name != "record.delete")] };

            var unsigned = await SendAsync<ModuleDto>(HttpMethod.Post, url, less);
            Assert.That((unsigned.Status, unsigned.Error?.Code), Is.EqualTo((HttpStatusCode.Forbidden, ApiErrorCodes.PasskeySignatureRequired)));
            await SignAsync(unsigned.Error!.Context!);

            // Refused for what it asks: the signature is still there.
            var lowered = less with { Functions = [.. less.Functions.Select(f => f.Name == "record.add" ? f with { Kind = ModuleKind.Read } : f)] };
            Assert.That((await SendAsync<ModuleDto>(HttpMethod.Post, url, lowered)).Error?.Code, Is.EqualTo(ModuleErrorCodes.KindLowered));
            var accepted = await SendAsync<ModuleDto>(HttpMethod.Post, url, less);
            Assert.That(accepted.Data?.Functions.Single(f => f.Name == "record.delete").Standing, Is.Not.EqualTo(ModuleStanding.Yes), accepted.Error?.Message);
            Assert.That((await SendAsync<ModuleDto>(HttpMethod.Post, url, less)).Error?.Code, Is.EqualTo(ApiErrorCodes.PasskeySignatureRequired), "one use");

            // The signature of one choice is not that of another.
            await SignAsync(unsigned.Error.Context!);
            Assert.That((await SendAsync<ModuleDto>(HttpMethod.Post, url, Choice(module))).Error?.Code, Is.EqualTo(ApiErrorCodes.PasskeySignatureRequired));
            Assert.That((await CallAsync("record.delete")).Error?.Code, Is.EqualTo(ModuleErrorCodes.NotAccepted));
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Api.Services, false);
        }
    }

    [Test]
    public async Task Link_WhenThePasskeyIsNotAsked_ShouldWantAnArmedPersonAndNotTheCodeAlone()
    {
        await _Api.InitializeFakePveAsync();
        var datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
        var (shown, _) = await WaitingAsync();
        var url = $"/api/modules/{shown.Id}/accept";
        Assert.That(shown.Invitation!.Code, Is.EqualTo(CodeOf(shown)), "to compare");

        var refused = await SendAsync<ModuleDto>(HttpMethod.Post, url, First(shown));

        Assert.That((refused.Status, refused.Error?.Code), Is.EqualTo((HttpStatusCode.Forbidden, ApiErrorCodes.DatacenterLocked)));
        Assert.That((await Links.Hub.FindAsync(shown.Id, CancellationToken.None)).Module.IsLinked, Is.False);
        await _Client.ArmAsync(datacenter.Id);
        var linked = await SendAsync<ModuleDto>(HttpMethod.Post, url, First(shown));
        Assert.That(linked.Data, Is.Not.Null, linked.Error?.Message);

        // The choice changed later, like the link.
        url = $"/api/modules/{linked.Data!.Id}/accept";
        Assert.That((await SendAsync<ModuleDto>(HttpMethod.Post, url, Choice(linked.Data))).Data, Is.Not.Null);
        await _Client.DeleteAsync($"/api/datacenters/{datacenter.Id}/arming");
        Assert.That((await SendAsync<ModuleDto>(HttpMethod.Post, url, Choice(linked.Data))).Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
    }

    // Nothing can be armed yet: whoever types the code has read it on the server of the module.
    [Test]
    public async Task Link_WhenThereIsNoDatacenter_ShouldWantTheCodeTypedByHand()
    {
        var (shown, _) = await WaitingAsync();
        var url = $"/api/modules/{shown.Id}/accept";
        var code = CodeOf(shown);
        Assert.That((shown.Invitation!.Request is null, shown.Invitation.Code), Is.EqualTo((false, (string?)null)));
        foreach (var page in new[] { "/api/modules", $"/api/modules/{shown.Id}", $"/api/modules/{shown.Id}/health" })
            Assert.That(await _Client.GetStringAsync(page), Does.Not.Contain(code), page);

        foreach (var wrong in new[] { null, "", "AAAA-AAAA-AAAA" })
            Assert.That((await SendAsync<ModuleDto>(HttpMethod.Post, url, First(shown) with { Code = wrong })).Error?.Code, Is.EqualTo(ModuleErrorCodes.NotWaiting));
        Assert.That((await Links.Hub.FindAsync(shown.Id, CancellationToken.None)).Module.IsLinked, Is.False);
        var linked = await SendAsync<ModuleDto>(HttpMethod.Post, url, First(shown) with { Code = $" {code.ToLowerInvariant().Replace('-', ' ')}" });

        Assert.That(linked.Data, Is.Not.Null, linked.Error?.Message);
        Assert.That(await AuditAsync(), Does.Contain(nameof(Messages.AuditText_Module_AcceptedByCode)));
    }

    [Test]
    public async Task Link_WhenThePasskeyIsAskedWithoutADatacenter_ShouldWantTheSignatureAndNotTheCodeAlone()
    {
        await ProductionPasskeyTestSetup.SetAsync(_Api.Services, true);
        try
        {
            var (shown, _) = await WaitingAsync();
            Assert.That(shown.Invitation!.Code, Is.EqualTo(CodeOf(shown)));
            Assert.That((await SendAsync<ModuleDto>(HttpMethod.Post, $"/api/modules/{shown.Id}/accept", First(shown))).Error?.Code,
                Is.EqualTo(ApiErrorCodes.PasskeySignatureRequired));
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Api.Services, false);
        }
    }

    [Test]
    public async Task Remove_WhenSigned_ShouldRevokeItAndForgetIt()
    {
        var (id, far, _) = await LinkedAsync(Protection.Production);
        await ProductionPasskeyTestSetup.SetAsync(_Api.Services, true);
        try
        {
            await AddPasskeyAsync(_Tester);
            await SignAsync($"module-remove {id}");
            var removed = await SendAsync<bool?>(HttpMethod.Delete, $"/api/modules/{id}");

            Assert.That((removed.Status, removed.Data), Is.EqualTo((HttpStatusCode.OK, (bool?)true)), removed.Error?.Message);
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Api.Services, false);
        }

        Assert.That(far.Closed, Is.Not.Empty);
        Assert.That(Links.Enrolments.Trouver(id)?.Etat, Is.Not.EqualTo(Wilco.Api.Tunnel.EtatEnrolement.Lie));
        Assert.That((await SendAsync<ModuleDto>(HttpMethod.Get, $"/api/modules/{id}")).Error?.Code, Is.EqualTo(ModuleErrorCodes.Unknown));
    }

    /// <summary>What a service of the core does, with a module that does not exist.</summary>
    [Test]
    public async Task ReadAsync_WhenAModuleServesTheProduct_ShouldGiveItsDataInTheShapeOfTheCore()
    {
        var (_, far, session) = await LinkedAsync(Protection.Production);
        Assert.That(await Modules.PlacesAsync("another-product", CancellationToken.None), Is.Empty);
        var place = (await Modules.PlacesAsync("dns-example", CancellationToken.None)).Single();

        var read = Modules.ReadAsync<Dictionary<string, int>>(AppUser.System, place.Id, "record.list", Record("www"), CancellationToken.None);
        Answer(session, await far.OrderAsync(), """{"records":3}""");
        Assert.That(await read, Is.EqualTo(new Dictionary<string, int> { ["records"] = 3 }));

        var other = Modules.ReadAsync<Dictionary<string, int>>(AppUser.System, place.Id, "record.list", Record("www"), CancellationToken.None);
        Answer(session, await far.OrderAsync(2), """{"records":"many"}""");
        var refused = await Assert.ThrowsAsync<Wilco.Api.Exceptions.ApiException>(() => other);
        Assert.That(refused!.Code, Is.EqualTo(ModuleErrorCodes.BadAnswer));

        // A change never goes through here.
        var change = await Assert.ThrowsAsync<Wilco.Api.Exceptions.ApiException>(() =>
            Modules.ReadAsync<Dictionary<string, int>>(AppUser.System, place.Id, "record.delete", Record("www"), CancellationToken.None));
        Assert.That((change!.Code, far.Received), Is.EqualTo((ApiErrorCodes.DatacenterLocked, 2)));
        Assert.That(await AuditAsync(), Does.Not.Contain("record.list"), "a read is not written");
    }

    [Test]
    public async Task Enrolment_WhenTheTokenIsNotWaitedFor_ShouldRefuseWithoutAReasonAndWriteIt()
    {
        var web = await _Hosts.GetAsync(roles: UserRoles.WilcoWeb, settings: new Dictionary<string, string> { ["Wilco:ModulesOpen"] = "true" });
        using var client = web.CreateClient();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var body = new ModuleEnrolmentRequest { Token = "nobody-gave-this", Request = Csr(key), Declaration = Declared(Protection.Test) };

        var refused = await client.PostAsJsonAsync("/api/modules/enrolment", body);
        var error = (await refused.Content.ReadFromJsonAsync<ApiResponse<ModuleEnrolmentDto>>(ApiFactory.Json))!.Error;
        var pickUp = await client.PostAsJsonAsync("/api/modules/enrolment/certificate", new ModulePickUpRequest { Ticket = "neither-this" });
        var state = (await pickUp.Content.ReadFromJsonAsync<ApiResponse<ModulePickUpDto>>(ApiFactory.Json))!.Data!;

        Assert.That((refused.StatusCode, error?.Code), Is.EqualTo((HttpStatusCode.Forbidden, ApiErrorCodes.Forbidden)));
        Assert.That((state.State, state.Certificate, state.CoreKey), Is.EqualTo(("refused", (string?)null, (string?)null)));
        Assert.That(await ReadAuditAsync(web), Does.Contain(Messages.AuditText_Module_TokenRefused));
    }

    /// <summary>Installed with wilco: linked by files, without a person, and only once.</summary>
    [Test]
    public async Task FirstLinks_WhenAModuleAsks_ShouldLinkItOnceAndWithoutItsDangers()
    {
        var folder = Directory.CreateTempSubdirectory("wilco-first-links");
        try
        {
            var mine = Directory.CreateDirectory(Path.Combine(folder.FullName, "pbs")).FullName;
            using var first = Installed(folder.FullName);
            var path = Path.Combine(folder.FullName, FirstLinks.MarkFile);
            var mark = FirstLinks.Open(path, isNew: true, DateTimeOffset.UtcNow)!;
            var declared = ModuleHouse.Declaration("dns-1", Protection.Test);
            declared = declared with { Functions = [.. declared.Functions, ModuleHouse.Function("shell.run", Kind.Change) with { Root = true }] };

            async Task<JsonNode?> AskAsync()
            {
                await LinkedModulesIntegrationTests.AskAsync(folder.FullName, Path.GetFileName(mine), declared);
                var answer = Path.Combine(mine, FirstLinks.AnswerFile);
                File.Delete(answer);
                await first.TurnAsync(folder.FullName, mark, CancellationToken.None);
                return File.Exists(answer) ? JsonNode.Parse(await File.ReadAllTextAsync(answer)) : null;
            }

            var given = await AskAsync();
            Assert.That((string?)given?["state"], Is.EqualTo("ready"));
            Assert.That((string?)given!["tunnel"], Is.EqualTo("wss://api:7425/tunnel"));
            Assert.That((string?)given["coreKey"], Is.Not.Null);
            var view = (await Links.Hub.AllAsync(CancellationToken.None)).Single();
            Assert.That(view.Module.Accepted.Functions.Keys, Is.EquivalentTo(new[] { "record.list", "record.add" }), "a danger and root wait for a person");
            Assert.That(view.Module.Accepted.TestPlaces, Is.Empty);
            using var certificate = X509Certificate2.CreateFromPem((string?)given["certificate"]);
            Assert.That(certificate.SerialNumber, Is.EqualTo(Links.Enrolments.Trouver(view.Module.Id)?.Serie).IgnoreCase);

            // The name is used, whoever asks again, and after a restart.
            Assert.That(await AskAsync(), Is.Null);
            Assert.That(FirstLinks.Open(path, isNew: false, DateTimeOffset.UtcNow)!.Used, Is.EqualTo(new[] { "pbs" }));
            Assert.That(await Links.Hub.AllAsync(CancellationToken.None), Has.Count.EqualTo(1));

            // Its tunnel is open: nothing stays in the folder.
            await Links.Hub.OpenedAsync(view.Module.Id, declared, new ModuleHouse.Far(), CancellationToken.None);
            await first.TurnAsync(folder.FullName, mark, CancellationToken.None);
            Assert.That(Directory.GetFiles(mine), Is.Empty);

            // Refused: said to the module, written, and nothing is left of it in the list.
            mine = Directory.CreateDirectory(Path.Combine(folder.FullName, "docker")).FullName;
            Assert.That((string?)(await AskAsync())?["state"], Is.EqualTo("refused"), "its place is that of the other module");
            Assert.That(await Links.Hub.AllAsync(CancellationToken.None), Has.Count.EqualTo(1));
            Assert.That(await AuditAsync(), Does.Contain(nameof(Messages.AuditText_Module_FirstLink) + "\"").And.Contain(nameof(Messages.AuditText_Module_FirstLinkRefused)));
            Assert.That((await SendAsync<ModulesDto>(HttpMethod.Get, "/api/modules")).Data!.FirstLinksRefused, Is.EqualTo(new[] { "Docker" }), "to link by hand");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Test]
    public async Task FirstLinks_WhenTheAnswerOfOneCannotBeWritten_ShouldOnlyLoseItsOwnLink()
    {
        var folder = Directory.CreateTempSubdirectory("wilco-first-links");
        try
        {
            using var first = Installed(folder.FullName);
            var mark = FirstLinks.Open(Path.Combine(folder.FullName, FirstLinks.MarkFile), isNew: true, DateTimeOffset.UtcNow)!;
            // Docker comes first, and has a folder where its answer goes.
            Directory.CreateDirectory(Path.Combine(folder.FullName, "docker", FirstLinks.AnswerFile));
            foreach (var (name, declared) in new[] { ("docker", ModuleHouse.Declaration("host-1", Protection.Test)), ("pbs", ModuleHouse.Declaration("pbs-1", Protection.Test)) })
                await AskAsync(folder.FullName, name, declared);

            await first.TurnAsync(folder.FullName, mark, CancellationToken.None);

            Assert.That((await Links.Hub.AllAsync(CancellationToken.None)).Single().Module.Origin.Picked, Is.EqualTo("pbs"), "a certificate that never left opens nothing");
            Assert.That(mark.Refused, Is.EqualTo(new[] { "docker" }));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>The Proxmox module is a connector: no declaration, and the names of its own enrolment.</summary>
    [Test]
    public async Task FirstLinks_WhenTheProxmoxModuleAsks_ShouldLinkAConnectorWithoutADatacenter()
    {
        var connectors = _Api.Services.GetRequiredService<ServiceEnrolement>();
        var folder = Directory.CreateTempSubdirectory("wilco-first-links");
        try
        {
            using var first = Installed(folder.FullName);

            async Task<JsonObject> LinkAsync(Declaration? declared)
            {
                await AskAsync(folder.FullName, "proxmox", declared);
                await first.TurnAsync(folder.FullName, new FirstLinks.Mark(DateTimeOffset.UtcNow, [], []), CancellationToken.None);
                return JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(folder.FullName, "proxmox", FirstLinks.AnswerFile)))!.AsObject();
            }

            Assert.That((await LinkAsync(ModuleHouse.Declaration("pve-1", Protection.Test))).ToJsonString(), Is.EqualTo("{\"etat\":\"refuse\"}"));
            Assert.That((await SendAsync<ModulesDto>(HttpMethod.Get, "/api/modules")).Data!.FirstLinksRefused, Is.EqualTo(new[] { "Proxmox" }));

            var given = await LinkAsync(null);
            Assert.That(given.Select(p => p.Key), Is.EqualTo(new[] { "etat", "certificat", "ac", "tunnel", "kidCoeur", "cleCoeur" }));
            Assert.That(((string?)given["etat"], (string?)given["tunnel"]), Is.EqualTo(("pret", "wss://api:7425/tunnel")));
            var linked = connectors.Tous.Single(c => c.Etat == EtatEnrolement.Lie);
            Assert.That((linked.Nom, linked.Datacenters.Count, linked.LiePar), Is.EqualTo(("Proxmox", 0, "wilco")));
            Assert.That((await SendAsync<ModulesDto>(HttpMethod.Get, "/api/modules")).Data!.FirstLinksRefused, Is.Empty, "linked since");

            Assert.That((string?)(await LinkAsync(null))["etat"], Is.EqualTo("refuse"), "a connector serves already");
            Assert.That(connectors.Tous.Count(c => c.Etat == EtatEnrolement.Lie), Is.EqualTo(1));
        }
        finally
        {
            foreach (var left in connectors.Tous)
                connectors.Revoquer(left.Id);
            folder.Delete(recursive: true);
        }
    }

    // The first links of this host, with folders and a mark of their own.
    private FirstLinks Installed(string folder)
    {
        var options = Options.Create(new WilcoOptions { DataDirectory = folder, FirstLinks = folder, FirstLinksTunnel = "wss://api:7425/tunnel" });
        var services = _Api.Services;
        var connector = new FirstConnectorLink(services.GetRequiredService<ServiceEnrolement>(), services.GetRequiredService<RegistreConnecteurs>(),
            services.GetRequiredService<ClesCoeur>(), services.GetRequiredService<OptionsTunnel>(), options);
        return new FirstLinks(Modules, Links, connector, services.GetRequiredService<FirstLinksRefused>(), options, TimeProvider.System, NullLogger<FirstLinks>.Instance);
    }

    private static async Task AskAsync(string folder, string name, Declaration? declared)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var asked = new JsonObject { ["request"] = Csr(key) };
        if (declared is not null)
            asked["declaration"] = Base64Url.EncodeToString(ModuleJson.Write(declared));
        await File.WriteAllTextAsync(Path.Combine(Directory.CreateDirectory(Path.Combine(folder, name)).FullName, FirstLinks.RequestFile), asked.ToJsonString());
    }

    // --- Steps ---

    /// <summary>"Our DNS", added, enrolled and accepted as the page does, all its functions with it; its tunnel is a list of what it received.</summary>
    private async Task<(string Id, ModuleHouse.Far Far, ModuleSession Session)> LinkedAsync(
        Protection protection, ProofBy proof = ProofBy.Core, bool root = false, string product = "dns-example", string? replaces = null)
    {
        var (shown, ticket) = await WaitingAsync(protection, root, product, replaces);
        var url = $"/api/modules/{shown.Id}/accept";
        var linked = await SendAsync<ModuleDto>(HttpMethod.Post, url, First(shown));
        if (linked.Error?.Code == ApiErrorCodes.DatacenterLocked)
        {
            var arming = $"/api/datacenters/{(await SendAsync<List<DatacenterDto>>(HttpMethod.Get, "/api/datacenters")).Data![0].Id}/arming";
            await _Client.ArmAsync(arming.Split('/')[3]);
            linked = await SendAsync<ModuleDto>(HttpMethod.Post, url, First(shown));
            await _Client.DeleteAsync(arming);
        }

        Assert.That(linked.Data, Is.Not.Null, linked.Error?.Message);
        var given = await Modules.PickUpAsync(new ModulePickUpRequest { Ticket = ticket }, CancellationToken.None);
        Assert.That((given.State, given.CoreKey is not null), Is.EqualTo(("ready", true)));

        var far = new ModuleHouse.Far();
        var session = await Links.Hub.OpenedAsync(linked.Data!.Id, DeclarationOf(protection, root, product), far, CancellationToken.None);
        Links.Hub.ToldHealth(session, new AllHealth(new Dictionary<string, Health>(), proof));
        return (linked.Data.Id, far, session);
    }

    /// <summary>"Our DNS", added and enrolled: it waits for a yes. With the ticket of its certificate.</summary>
    private async Task<(ModuleDto Shown, string Ticket)> WaitingAsync(
        Protection protection = Protection.Production, bool root = false, string product = "dns-example", string? replaces = null)
    {
        await AddPasskeyAsync(_Tester);
        var invited = (await SendAsync<ModuleInvitationDto>(HttpMethod.Post, "/api/modules?core=https://wilco.example.com", new ModuleAddRequest { Name = "Our DNS", Replaces = replaces })).Data!;
        Assert.That(invited.Core, Is.EqualTo("https://wilco.example.com"));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var asked = await Modules.RequestAsync(AppUser.System,
            new ModuleEnrolmentRequest { Token = invited.Token, Request = Csr(key), Declaration = Declared(protection, root, product) }, CancellationToken.None);
        Assert.That((await Modules.PickUpAsync(new ModulePickUpRequest { Ticket = asked.Ticket }, CancellationToken.None)).State, Is.EqualTo("waiting"));
        return ((await SendAsync<ModulesDto>(HttpMethod.Get, "/api/modules")).Data!.Items.Single(m => m.Invitation is not null), asked.Ticket);
    }

    /// <summary>The code that the module shows on its server.</summary>
    private string CodeOf(ModuleDto shown) => Links.Enrolments.Trouver(shown.Id)!.Code!;

    /// <summary>All the functions of a module that is not linked yet, with its code.</summary>
    private ModuleAcceptanceRequest First(ModuleDto shown) => Choice(shown) with { Request = shown.Invitation!.Request, Code = CodeOf(shown) };

    /// <summary>A module of two PBS, "dns-1" and "dns-2", that it calls tests, and that copies the first to the second.</summary>
    private async Task<(ModuleHouse.Far Far, ModuleSession Session)> TwoPbsAsync()
    {
        var (id, _, _) = await LinkedAsync(Protection.Test, product: "pbs");
        await _Api.InitializeFakePveAsync();
        var one = DeclarationOf(Protection.Test, false, "pbs");
        var two = one with
        {
            Places = [.. one.Places, new Place("dns-2", "Other", Protection.Test)],
            Functions = [.. one.Functions, ModuleHouse.Function("sync.pair", Kind.Danger) with { Parameters = [new Parameter("source", new Accepts.Text(64))] }]
        };
        var far = new ModuleHouse.Far();
        var session = await Links.Hub.OpenedAsync(id, two, far, CancellationToken.None);
        Links.Hub.ToldHealth(session, new AllHealth(new Dictionary<string, Health>(), ProofBy.Core));
        await Links.Hub.ChangeAsync(registry => registry.Accept(id, ModuleHouse.AllOf(two)), CancellationToken.None);
        return (far, session);
    }

    /// <summary>A PBS of wilco, served by this place of the only module since before it is there: nothing in the background read it directly.</summary>
    private async Task<string> PbsAsync(string place, DatacenterProtection protection)
    {
        var id = Guid.NewGuid().ToString("N");
        var asked = ApiFactory.FakePbsServer("PBS " + id, protection);
        await GiveAsync("pbs", id, place);
        await _Api.Services.GetRequiredService<IPbsServerRepository>().InsertAsync(new DatacenterRecord
        {
            Id = id, Kind = EndpointKind.Pbs, Name = asked.Name, ApiUrl = asked.ApiUrl, TokenId = asked.TokenId, TokenSecret = asked.TokenSecret!, Protection = protection
        }, CancellationToken.None);
        return id;
    }

    private Task<Reply<ModuleAnswerDto>> CopyAsync() => SendAsync<ModuleAnswerDto>(HttpMethod.Post, "/api/modules/call",
        new ModuleCallRequest { Place = "dns-2", Function = "sync.pair", Arguments = new Dictionary<string, JsonElement> { ["source"] = ModuleHouse.Json("\"dns-1\"") } });

    private static ModuleAcceptanceRequest Choice(ModuleDto module) => new()
    {
        Functions = [.. module.Functions.Select(f => new ModuleChoiceDto { Name = f.Name, Version = f.Version, Kind = f.Kind, Root = f.Root, Digest = f.Digest })],
        TestPlaces = [.. module.Places.Where(p => p.DeclaredTest).Select(p => p.Id)]
    };

    private void Answer(ModuleSession session, Order order, string data = """{"ok":true}""") =>
        Assert.That(Links.Hub.Answered(session, order.Number, ModuleHouse.Done(data)), Is.EqualTo(Wilco.Api.LinkedModules.Received.Taken));

    private static Dictionary<string, JsonElement> Record(string value) => new() { ["record"] = JsonSerializer.SerializeToElement(value) };

    private static ModuleCallRequest Request(string function, string record) => new() { Place = "dns-1", Function = function, Arguments = Record(record) };

    private Task<Reply<ModuleAnswerDto>> CallAsync(string function, string record = "www", ModuleProofDto? proof = null, bool dryRun = false) =>
        SendAsync<ModuleAnswerDto>(HttpMethod.Post, "/api/modules/call", Request(function, record) with { Proof = proof, DryRun = dryRun });

    private async Task<PasskeyChallengeDto> ChallengeAsync(string function, string record)
    {
        var challenge = await SendAsync<PasskeyChallengeDto>(HttpMethod.Post, "/api/modules/call/challenge", Request(function, record));
        Assert.That(challenge.Data, Is.Not.Null, challenge.Error?.Message);
        return challenge.Data!;
    }

    private async Task SignAsync(string change)
    {
        var challenge = await SendAsync<PasskeyChallengeDto>(HttpMethod.Post, "/api/me/passkeys/settings/challenge", new PasskeySettingRequest { Change = change });
        Assert.That(challenge.Data, Is.Not.Null, challenge.Error?.Message);
        var signed = await SendAsync<bool?>(HttpMethod.Post, "/api/me/passkeys/settings",
            new PasskeyResponseRequest { ChallengeId = challenge.Data!.ChallengeId, Response = Simulated(challenge.Data.Options) });
        Assert.That(signed.Data, Is.True, signed.Error?.Message);
    }

    private Task AddPasskeyAsync(string person) => _Api.Services.GetRequiredService<IStockPasskeys>().EcrireAsync(
        new PasskeyConnue(_PasskeyId, person, "Key", [1], [2], 0, true, EtatPasskey.Active, DateTimeOffset.UtcNow, null, true), CancellationToken.None);

    /// <summary>Answer of the simulated passkey: the challenge given back as is.</summary>
    private static string Simulated(string options) =>
        new JsonObject { ["simule"] = true, ["id"] = _PasskeyId, ["challenge"] = JsonNode.Parse(options)!["challenge"]!.GetValue<string>() }.ToJsonString();

    private static string Csr(ECDsa key) => new CertificateRequest("CN=module", key, HashAlgorithmName.SHA256).CreateSigningRequestPem();

    private static string Declared(Protection protection, bool root = false, string product = "dns-example") =>
        Base64Url.EncodeToString(ModuleJson.Write(DeclarationOf(protection, root, product)));

    // With root, or without, for its changes.
    private static Declaration DeclarationOf(Protection protection, bool root, string product)
    {
        var declaration = ModuleHouse.Declaration("dns-1", protection);
        return declaration with { Product = product, Functions = [.. declaration.Functions.Select(f => f with { Root = root && f.Kind != Kind.Read })] };
    }

    private Task<string> AuditAsync() => ReadAuditAsync(_Api);

    private static async Task<string> ReadAuditAsync(ApiFactory api)
    {
        await using var db = await api.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        return string.Join('\n', (await db.AuditLog.AsNoTracking().ToListAsync()).Select(e => $"{e.Action} {e.EntityId} {e.EntityName} {e.Details} {e.DetailParts}"));
    }

    private sealed record Reply<T>(HttpStatusCode Status, T? Data, ErrorDetail? Error);

    private async Task<Reply<T>> SendAsync<T>(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body, options: ApiFactory.Json) };
        using var answer = await _Client.SendAsync(request);
        var read = await answer.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        return new Reply<T>(answer.StatusCode, read is null ? default : read.Data, read?.Error);
    }
}
