using Entities.Models;

namespace Wilco.Services;

/// <summary>Administration › wilco status page: read-only.</summary>
public sealed partial class ProxmoxApiClient
{
    public Task<ApiResponse<EtatWilcoDto>> GetEtatWilcoAsync(CancellationToken ct = default) => GetAsync<EtatWilcoDto>("/etat-wilco", ct);

    public Task<ApiResponse<OperationResult>> RequestConnectorUpdateAsync(string connectorId, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/connecteurs/{E(connectorId)}/mise-a-jour", new { }, ct);

    public Task<ApiResponse<CoffreSecoursEtatDto>> GetCoffreSecoursAsync(CancellationToken ct = default) => GetAsync<CoffreSecoursEtatDto>("/coffre/secours", ct);

    public Task<ApiResponse<CoffreSecoursCreeDto>> CreateCoffreSecoursAsync(string? giveUp = null, CancellationToken ct = default) =>
        PostAsync<CoffreSecoursCreeDto>(giveUp is null ? "/coffre/secours" : $"/coffre/secours?giveUp={Uri.EscapeDataString(giveUp)}", new { }, ct);

    public Task<ApiResponse<CoffreSecoursRestaureDto>> RestoreCoffreSecoursAsync(CoffreSecoursRestaurerRequest request, CancellationToken ct = default) =>
        PostAsync<CoffreSecoursRestaureDto>("/coffre/secours/restaurer", request, ct);
}
