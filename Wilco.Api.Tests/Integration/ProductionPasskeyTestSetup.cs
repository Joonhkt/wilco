using System.Buffers.Binary;
using System.Buffers.Text;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Turns passkey arming on or off as the Settings page does: the guard requires a valid address and an active administrator
///     passkey, so the helper prepares them before turning it on, signs with that passkey to turn it off, then removes them.
///     The signature is a real one (ES256 key held here) when the application runs the real verifier.
/// </summary>
internal static class ProductionPasskeyTestSetup
{
    private const string TesterPasskeyId = "passkey-du-testeur";
    private const string Origin = "https://wilco.test";
    private static readonly string _PasskeyId = Base64Url.EncodeToString("test-admin-passkey"u8);
    private static readonly ECDsa _Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private static readonly Wilco.Api.Auth.AppUser _Admin = new("oid-admin-test", "admin@wilco.test", [UserRoles.DevOps], null, null);

    public static async Task SetAsync(IServiceProvider services, bool on)
    {
        await using var scope = services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        var stock = services.GetRequiredService<IStockPasskeys>();
        var ct = CancellationToken.None;
        if (on)
        {
            await settings.SetAsync(ZoneSettings.PasskeyOrigin.Key, Origin, Wilco.Api.Auth.AppUser.System, ct);
            await stock.EcrireAsync(new PasskeyConnue(_PasskeyId, _Admin.Id, "Admin test", PublicKey(), [2], 0, true, EtatPasskey.Active,
                DateTimeOffset.UtcNow, null, services.GetRequiredService<ServicePasskeys>().Simule, "admin@wilco.test"), ct);
            await settings.SetAsync(ZoneSettings.ProductionPasskey.Key, "true", Wilco.Api.Auth.AppUser.System, ct);
            return;
        }

        // Already off: nothing to sign.
        if (settings.GetBoolean(ZoneSettings.ProductionPasskey))
        {
            var defi = await services.GetRequiredService<IPasskeyService>().SwitchOffChallengeAsync(_Admin, ct);
            await settings.SetAsync(ZoneSettings.ProductionPasskey.Key, "false", _Admin, ct, Answer(defi, _PasskeyId));
        }

        await stock.RetirerAsync(_PasskeyId, ct);
        await settings.SetAsync(ZoneSettings.PasskeyOrigin.Key, "", Wilco.Api.Auth.AppUser.System, ct);
    }

    /// <summary>Active passkey for this person, under an identifier of its own.</summary>
    public static Task AddAsync(IServiceProvider services, string oid, string id) =>
        services.GetRequiredService<IStockPasskeys>().EcrireAsync(new PasskeyConnue(id, oid, "Clé de test", PublicKey(), [2], 0, true, EtatPasskey.Active,
            DateTimeOffset.UtcNow, null, services.GetRequiredService<ServicePasskeys>().Simule), CancellationToken.None);

    /// <summary>What the browser sends back once the passkey <paramref name="id" /> (by default the one of the tester) answered.</summary>
    public static PasskeyResponseRequest Answer(PasskeyChallengeDto defi, string id = TesterPasskeyId)
    {
        var challenge = JsonNode.Parse(defi.Options)!["challenge"]!.GetValue<string>();
        var response = defi.Simulated ? new JsonObject { ["simule"] = true, ["id"] = id, ["challenge"] = challenge } : Sign(challenge, id);
        return new PasskeyResponseRequest { ChallengeId = defi.ChallengeId, Response = response.ToJsonString() };
    }

    /// <summary>Passkey arming on, with a simulated passkey for the person of the test client (development authentication).</summary>
    public static async Task SetForTesterAsync(IServiceProvider services)
    {
        await SetAsync(services, true);
        await services.GetRequiredService<IStockPasskeys>().EcrireAsync(new PasskeyConnue(TesterPasskeyId,
            Wilco.Api.Auth.DevAuthenticationHandler.PrincipalId("tester@example.com"), "Clé du testeur", [1], [2], 0, true, EtatPasskey.Active, DateTimeOffset.UtcNow,
            null, true), CancellationToken.None);
    }

    /// <summary>Signs what a window asks for on a datacenter or a PBS, as the person of the test client (<see cref="SetForTesterAsync" />).</summary>
    public static async Task SignAsync(HttpClient client, string datacenter, PasskeyPlan plan)
    {
        var url = $"/api/datacenters/{datacenter}/arming/passkey";
        var defi = (await (await client.PostAsJsonAsync(url + "/challenge", plan.ToRequest())).Content
            .ReadFromJsonAsync<ApiResponse<PasskeyChallengeDto>>(ApiFactory.Json))!;
        Assert.That(defi.Success, Is.True, defi.Error?.Message);
        var signed = await client.PostAsJsonAsync(url, Answer(defi.Data!));
        Assert.That(signed.IsSuccessStatusCode, Is.True, await signed.Content.ReadAsStringAsync());
    }

    /// <summary>What a security key answers (WebAuthn assertion): person present and verified, first use of the counter.</summary>
    private static JsonObject Sign(string challenge, string id)
    {
        var clientData = Encoding.UTF8.GetBytes(new JsonObject { ["type"] = "webauthn.get", ["challenge"] = challenge, ["origin"] = Origin }.ToJsonString());
        var authenticator = new byte[37];
        SHA256.HashData(Encoding.UTF8.GetBytes(new Uri(Origin).Host), authenticator);
        authenticator[32] = 0x05;
        BinaryPrimitives.WriteUInt32BigEndian(authenticator.AsSpan(33), 1);
        var signature = _Key.SignData([.. authenticator, .. SHA256.HashData(clientData)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return new JsonObject
        {
            ["id"] = id, ["rawId"] = id, ["type"] = "public-key", ["clientExtensionResults"] = new JsonObject(),
            ["response"] = new JsonObject
            {
                ["authenticatorData"] = Base64Url.EncodeToString(authenticator), ["clientDataJSON"] = Base64Url.EncodeToString(clientData),
                ["signature"] = Base64Url.EncodeToString(signature)
            }
        };
    }

    /// <summary>COSE form of the public key: EC2, ES256, P-256, x, y.</summary>
    private static byte[] PublicKey()
    {
        var point = _Key.ExportParameters(false).Q;
        return [0xA5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01, 0x21, 0x58, 0x20, .. point.X!, 0x22, 0x58, 0x20, .. point.Y!];
    }
}
