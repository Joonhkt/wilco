using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- My account › API/MCP keys › Mandates ---

    public Task<ApiResponse<ApiTokenMandateListDto>> GetMyTokenMandatesAsync(long tokenId, CancellationToken ct = default) =>
        GetAsync<ApiTokenMandateListDto>($"/me/tokens/{Id(tokenId)}/mandates", ct);

    public Task<ApiResponse<ApiTokenMandateChallengeDto>> ChallengeMyTokenMandateAsync(long tokenId, ApiTokenMandateCreate request, CancellationToken ct = default) =>
        PostAsync<ApiTokenMandateChallengeDto>($"/me/tokens/{Id(tokenId)}/mandates/challenge", request, ct);

    public Task<ApiResponse<ApiTokenMandateDto>> CreateMyTokenMandateAsync(long tokenId, ApiTokenMandateCreate request, CancellationToken ct = default) =>
        PostAsync<ApiTokenMandateDto>($"/me/tokens/{Id(tokenId)}/mandates", request, ct);

    public Task<ApiResponse<bool>> WithdrawMyTokenMandateAsync(long tokenId, long id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/me/tokens/{Id(tokenId)}/mandates/{Id(id)}"), ct), ct);

    public Task<ApiResponse<ApiTokenMandateListDto>> GetRequestMandateOptionsAsync(string datacenterId, long requestId, CancellationToken ct = default) =>
        GetAsync<ApiTokenMandateListDto>(RequestMandate(datacenterId, requestId), ct);

    public Task<ApiResponse<ApiTokenMandateChallengeDto>> ChallengeRequestMandateAsync(string datacenterId, long requestId, ApiTokenMandateCreate request,
        CancellationToken ct = default) =>
        PostAsync<ApiTokenMandateChallengeDto>(RequestMandate(datacenterId, requestId) + "/challenge", request, ct);

    public Task<ApiResponse<ApiTokenMandateDto>> CreateRequestMandateAsync(string datacenterId, long requestId, ApiTokenMandateCreate request,
        CancellationToken ct = default) =>
        PostAsync<ApiTokenMandateDto>(RequestMandate(datacenterId, requestId), request, ct);

    private static string RequestMandate(string datacenterId, long requestId) =>
        $"/datacenters/{Uri.EscapeDataString(datacenterId)}/arming-requests/{Id(requestId)}/mandate";

    private static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);
}
