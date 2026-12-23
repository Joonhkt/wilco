using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Arming from an integration test, as the interface does: 4-digit code requested from the API, then retyped. To be used
///     wherever a test arms a datacenter, a PBS server or the lab datacenter.
/// </summary>
internal static class ArmingHttp
{
    public static string DatacenterArming(string datacenterId) => $"/api/datacenters/{datacenterId}/arming";

    public static string PbsArming(string id) => $"/api/pbs/{id}/arming";

    public const string LaboArming = "/api/labo/arming";

    /// <summary>Arms a production datacenter for the client's person (code requested then retyped).</summary>
    public static Task<ArmingStatusDto> ArmAsync(this HttpClient client, string datacenterId) => ArmWithCodeAsync(client, DatacenterArming(datacenterId));

    /// <summary>Arms a production PBS server.</summary>
    public static Task<ArmingStatusDto> ArmPbsAsync(this HttpClient client, string id) => ArmWithCodeAsync(client, PbsArming(id));

    /// <summary>Arms the lab datacenter.</summary>
    public static Task<ArmingStatusDto> ArmLaboAsync(this HttpClient client) => ArmWithCodeAsync(client, LaboArming);

    /// <summary>Code to retype for the given arming route (<see cref="DatacenterArming" />, <see cref="PbsArming" />, <see cref="LaboArming" />).</summary>
    public static async Task<ArmingChallengeDto> GetChallengeAsync(this HttpClient client, string armingUrl)
    {
        var response = await client.PostAsync(armingUrl + "/challenge", null);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ArmingChallengeDto>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }

    /// <summary>Raw arming request (optional code), to check a refusal.</summary>
    public static async Task<(HttpResponseMessage Response, ApiResponse<ArmingStatusDto>? Body)> PostArmAsync(this HttpClient client, string armingUrl,
        ArmRequest? request)
    {
        var response = request is null ? await client.PostAsync(armingUrl, null) : await client.PostAsJsonAsync(armingUrl, request, ApiFactory.Json);
        return (response, await response.Content.ReadFromJsonAsync<ApiResponse<ArmingStatusDto>>(ApiFactory.Json));
    }

    private static async Task<ArmingStatusDto> ArmWithCodeAsync(HttpClient client, string armingUrl)
    {
        var challenge = await client.GetChallengeAsync(armingUrl);
        var (_, body) = await client.PostArmAsync(armingUrl, new ArmRequest { ChallengeId = challenge.ChallengeId, Code = challenge.Code });
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        Assert.That(body!.Data!.IsArmed, Is.True);
        return body.Data;
    }
}
