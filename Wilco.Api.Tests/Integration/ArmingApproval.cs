using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Integration;

/// <summary>"Allow" on the request of a key as the page does it: the click, then the passkey of the person (development authentication: simulated).</summary>
internal static class ArmingApproval
{
    private const string PasskeyId = "passkey-accord-1";

    /// <summary>Active passkey of the person of the development session.</summary>
    public static Task AddPasskeyAsync(ApiFactory factory) =>
        factory.Services.GetRequiredService<IStockPasskeys>().EcrireAsync(new PasskeyConnue(PasskeyId, DevAuthenticationHandler.PrincipalId("tester@example.com"),
            "Clé", [1], [2], 0, false, EtatPasskey.Active, DateTimeOffset.UtcNow, null, true), CancellationToken.None);

    /// <summary>Click on "Allow" (<paramref name="url" /> up to "/grant"), then its signature when it is asked.</summary>
    public static async Task<TokenArmingRequestDto> GrantAsync(HttpClient client, string url)
    {
        var answer = await PostAsync(client, url, null);
        if (answer.Data?.Challenge is { } challenge)
            answer = await PostAsync(client, url, Simulated(challenge));
        Assert.That(answer.Success, Is.True, answer.Error?.Message);
        return answer.Data!;
    }

    public static async Task<ApiResponse<TokenArmingRequestDto>> PostAsync(HttpClient client, string url, PasskeyResponseRequest? signature)
    {
        var response = signature is null ? await client.PostAsync(url, null) : await client.PostAsJsonAsync(url, signature);
        return (await response.Content.ReadFromJsonAsync<ApiResponse<TokenArmingRequestDto>>(ApiFactory.Json))!;
    }

    /// <summary>Is the code written there? The same four digits inside an identifier or a fingerprint are not the code.</summary>
    public static bool Shows(string text, string code) => Regex.IsMatch(text, $"(?<![0-9a-fA-F]){code}(?![0-9a-fA-F])", RegexOptions.None, TimeSpan.FromSeconds(1));

    /// <summary>Answer of the simulated passkey: the challenge given back as is.</summary>
    public static PasskeyResponseRequest Simulated(PasskeyChallengeDto defi) => new()
    {
        ChallengeId = defi.ChallengeId,
        Response = new JsonObject { ["simule"] = true, ["id"] = PasskeyId, ["challenge"] = JsonNode.Parse(defi.Options)!["challenge"]!.GetValue<string>() }.ToJsonString()
    };
}
