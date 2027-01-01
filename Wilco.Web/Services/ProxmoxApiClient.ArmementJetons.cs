using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Arming request from an API token, approved through a link ---

    public Task<ApiResponse<TokenArmingRequestDto>> GetTokenArmingRequestAsync(string datacenterId, long id, CancellationToken ct = default) =>
        GetAsync<TokenArmingRequestDto>($"/datacenters/{E(datacenterId)}/arming-requests/{id.ToString(CultureInfo.InvariantCulture)}", ct);

    public Task<ApiResponse<TokenArmingRequestDto>> DecideTokenArmingRequestAsync(string datacenterId, long id, bool grant, CancellationToken ct = default) =>
        SendApiAsync<TokenArmingRequestDto>(() => http.PostAsync(
            Url($"/datacenters/{E(datacenterId)}/arming-requests/{id.ToString(CultureInfo.InvariantCulture)}/{(grant ? "grant" : "refuse")}"), null, ct), ct);

    public Task<ApiResponse<TokenArmingRequestDto>> DecideTokenArmingRequestByLinkAsync(string datacenterId, long id, bool grant, string link, CancellationToken ct = default) =>
        SendApiAsync<TokenArmingRequestDto>(() => http.PostAsync(
            Url($"/datacenters/{E(datacenterId)}/arming-requests/{id.ToString(CultureInfo.InvariantCulture)}/{(grant ? "grant" : "refuse")}?lien={E(link)}"), null, ct), ct);

    // --- Same request on a PBS server or a client: their own routes, under the rights of their Arm button ---

    /// <summary>Root of the requests of a target: datacenter, PBS server or client.</summary>
    private static string ArmingRequests(TokenArmingTarget kind, string targetId) => kind switch
    {
        TokenArmingTarget.Pbs => $"/pbs/{E(targetId)}/arming-requests",
        TokenArmingTarget.Client => $"/clients/{E(targetId)}/arming-requests",
        _ => $"/datacenters/{E(targetId)}/arming-requests"
    };

    public Task<ApiResponse<TokenArmingRequestDto>> GetTargetArmingRequestAsync(TokenArmingTarget kind, string targetId, long id, CancellationToken ct = default) =>
        GetAsync<TokenArmingRequestDto>($"{ArmingRequests(kind, targetId)}/{id.ToString(CultureInfo.InvariantCulture)}", ct);

    public Task<ApiResponse<TokenArmingRequestDto>> DecideTargetArmingRequestAsync(TokenArmingTarget kind, string targetId, long id, bool grant, string? link,
        PasskeyResponseRequest? signature = null, CancellationToken ct = default) =>
        SendApiAsync<TokenArmingRequestDto>(() => http.PostAsync(
            Url($"{ArmingRequests(kind, targetId)}/{id.ToString(CultureInfo.InvariantCulture)}/{(grant ? "grant" : "refuse")}" + (link is null ? "" : $"?lien={E(link)}")),
            signature is null ? null : System.Net.Http.Json.JsonContent.Create(signature, options: _PostOptions), ct), ct);
}
