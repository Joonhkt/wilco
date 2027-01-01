using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Integration;

/// <summary>Turning off production arming by passkey: an administrator session is not enough, one of their passkeys signs it, once.</summary>
[TestFixture]
public sealed partial class ProductionPasskeyOffIntegrationTests
{
    private const string PasskeyId = "passkey-du-testeur";
    private static readonly string _Url = "/api/settings/" + ZoneSettings.ProductionPasskey.Key;
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task TurnOff_WhenNobodySigns_ShouldRefuseTheSaveAndTheReset()
    {
        var factory = await _Hosts.GetAsync();
        using var client = factory.CreateClient();
        await TurnOnAsync(factory);

        var saved = await client.PutAsJsonAsync(_Url, new { value = "false" });
        var reset = await client.DeleteAsync(_Url);

        Assert.Multiple(() =>
        {
            Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(reset.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "revenir au défaut l'éteint aussi");
            Assert.That(IsOn(factory), Is.True);
        });
    }

    [Test]
    public async Task TurnOff_WhenAnAdminPasskeySigns_ShouldSaveAndNeverAcceptThatSignatureAgain()
    {
        var factory = await _Hosts.GetAsync();
        using var client = factory.CreateClient();
        await TurnOnAsync(factory);
        await AddTesterPasskeyAsync(factory);

        var defi = await ChallengeAsync(client, "/api/settings/production-passkey/challenge");
        var body = new { value = "false", signature = new PasskeyResponseRequest { ChallengeId = defi.ChallengeId, Response = Simulated(defi.Options) } };
        var signed = await client.PutAsJsonAsync(_Url, body);
        var off = !IsOn(factory);
        await ProductionPasskeyTestSetup.SetAsync(factory.Services, true);
        var replayed = await client.PutAsJsonAsync(_Url, body);
        var refusal = await replayed.Content.ReadFromJsonAsync<ApiResponse<SettingDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(signed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(off, Is.True);
            Assert.That(replayed.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(refusal?.Error?.Message, Is.EqualTo(Messages.Error_Setting_ProductionPasskeyOffRefused));
            Assert.That(IsOn(factory), Is.True, "la même signature n'éteint pas une seconde fois");
        });
    }

    /// <summary>Passkey lost, or wilco moved to another address: whoever holds the server sets the file aside, the next administrator passkey signs.</summary>
    [Test]
    public async Task TurnOff_WhenThePasskeyFileIsRemovedOnTheServer_ShouldAcceptTheNextAdminPasskey()
    {
        var factory = await _Hosts.GetAsync();
        using var client = factory.CreateClient();
        await TurnOnAsync(factory);

        File.Delete(PasskeyFile(factory));
        var creation = await ChallengeAsync(client, "/api/me/passkeys/challenge", new PasskeyNameRequest { Name = "Clé neuve" });
        var added = await client.PostAsJsonAsync("/api/me/passkeys", new PasskeyResponseRequest { ChallengeId = creation.ChallengeId, Response = Simulated(creation.Options) });
        var defi = await ChallengeAsync(client, "/api/settings/production-passkey/challenge");
        var id = (await StockAsync(factory)).Single().Id;
        var signed = await client.PutAsJsonAsync(_Url,
            new { value = "false", signature = new PasskeyResponseRequest { ChallengeId = defi.ChallengeId, Response = Simulated(defi.Options, id) } });

        Assert.Multiple(() =>
        {
            Assert.That(added.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(signed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(IsOn(factory), Is.False);
        });
    }

    [Test]
    public async Task MyPasskeys_WhenNoAdminPasskeyIsActive_ShouldSayItAndWhetherProductionIsArmedByPasskey()
    {
        var factory = await _Hosts.GetAsync();
        using var client = factory.CreateClient();
        await TurnOnAsync(factory);
        var on = await client.GetDataAsync<PasskeysDto>("/api/me/passkeys");
        await ProductionPasskeyTestSetup.SetAsync(factory.Services, false);
        File.Delete(PasskeyFile(factory));
        var off = await client.GetDataAsync<PasskeysDto>("/api/me/passkeys");

        Assert.That((on.LastRemovable, on.NeedsAnchor, off.LastRemovable, off.NeedsAnchor), Is.EqualTo((false, false, true, true)));
    }

    /// <summary>Otherwise a stolen session removes every administrator passkey, adds its own, and signs.</summary>
    [Test]
    public async Task RemoveFor_WhenAnotherAdminPasskeyIsRemovedWithoutSignature_ShouldRefuse()
    {
        var factory = await _Hosts.GetAsync();
        using var client = factory.CreateClient();
        await TurnOnAsync(factory);
        var other = (await StockAsync(factory)).Single(p => p.Oid == "oid-admin-test");

        var removed = await client.DeleteAsync($"/api/passkeys/{other.Oid}/{other.Id}");
        var kept = (await StockAsync(factory)).Any(p => p.Id == other.Id);

        Assert.That((removed.StatusCode, kept), Is.EqualTo((HttpStatusCode.Forbidden, true)));
    }

    [Test]
    public async Task RemoveFor_WhenAnAdminPasskeySigns_ShouldRemoveThatPasskeyOnly()
    {
        var factory = await _Hosts.GetAsync();
        using var client = factory.CreateClient();
        await TurnOnAsync(factory);
        await AddTesterPasskeyAsync(factory);
        var other = (await StockAsync(factory)).Single(p => p.Oid == "oid-admin-test");
        await factory.Services.GetRequiredService<IStockPasskeys>().EcrireAsync(other with { Id = "autre-cle" }, CancellationToken.None);

        var wrong = await RemoveSignedAsync(client, await ChallengeAsync(client, $"/api/passkeys/{other.Oid}/autre-cle/removal/challenge"), other);
        var right = await RemoveSignedAsync(client, await ChallengeAsync(client, $"/api/passkeys/{other.Oid}/{other.Id}/removal/challenge"), other);
        var left = (await StockAsync(factory)).Select(p => p.Id).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "signature d'un autre retrait");
            Assert.That(right.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(left, Is.EquivalentTo(new[] { PasskeyId, "autre-cle" }));
        });
    }

    private static Task<HttpResponseMessage> RemoveSignedAsync(HttpClient client, PasskeyChallengeDto defi, PasskeyConnue passkey) =>
        client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/passkeys/{passkey.Oid}/{passkey.Id}")
        {
            Content = JsonContent.Create(new PasskeyResponseRequest { ChallengeId = defi.ChallengeId, Response = Simulated(defi.Options) })
        });

    private static async Task<PasskeyChallengeDto> ChallengeAsync(HttpClient client, string url, object? body = null)
    {
        var answer = await (await client.PostAsJsonAsync(url, body ?? new { })).Content.ReadFromJsonAsync<ApiResponse<PasskeyChallengeDto>>(ApiFactory.Json);
        Assert.That(answer?.Success, Is.True, answer?.Error?.Message);
        return answer!.Data!;
    }

    private static Task<IReadOnlyList<PasskeyConnue>> StockAsync(ApiFactory factory) =>
        factory.Services.GetRequiredService<IStockPasskeys>().ListerAsync(CancellationToken.None);

    private static Task AddTesterPasskeyAsync(ApiFactory factory) =>
        factory.Services.GetRequiredService<IStockPasskeys>().EcrireAsync(new PasskeyConnue(PasskeyId, DevAuthenticationHandler.PrincipalId("tester@example.com"),
            "Clé du testeur", [1], [2], 0, true, EtatPasskey.Active, DateTimeOffset.UtcNow, null, true), CancellationToken.None);

    private static string PasskeyFile(ApiFactory factory) => Path.Combine(factory.DataDirectory, "passkeys.json");

    /// <summary>Setting on, with the passkey of another administrator only: those of the previous test are gone.</summary>
    private static Task TurnOnAsync(ApiFactory factory)
    {
        File.Delete(PasskeyFile(factory));
        return ProductionPasskeyTestSetup.SetAsync(factory.Services, true);
    }

    private static bool IsOn(ApiFactory factory) => factory.Services.GetRequiredService<ISettingsService>().GetBoolean(ZoneSettings.ProductionPasskey);

    /// <summary>Answer of the simulated passkey (development authentication): the challenge given back as is.</summary>
    private static string Simulated(string options, string id = PasskeyId) =>
        new JsonObject { ["simule"] = true, ["id"] = id, ["challenge"] = JsonNode.Parse(options)!["challenge"]!.GetValue<string>() }.ToJsonString();
}
