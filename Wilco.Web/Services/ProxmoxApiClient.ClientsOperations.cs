using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

/// <summary>Clients area, operations: catalog, operations of a client, started tasks, destruction, deployment wizard.</summary>
public sealed partial class ProxmoxApiClient
{
    public Task<ApiResponse<ClientOperationsDto>> GetClientOperationsAsync(string code, CancellationToken ct = default) =>
        GetAsync<ClientOperationsDto>($"/clients/{E(code)}/operations", ct);

    public Task<ApiResponse<ClientRunDto>> LaunchClientOperationAsync(string code, int operationId, ClientOperationLaunchRequest request, CancellationToken ct = default) =>
        PostAsync<ClientRunDto>($"/clients/{E(code)}/operations/{operationId.ToString(CultureInfo.InvariantCulture)}", request, ct);

    public Task<ApiResponse<ClientRunDetailDto>> GetClientRunAsync(string code, long runId, CancellationToken ct = default) =>
        GetAsync<ClientRunDetailDto>($"/clients/{E(code)}/runs/{runId.ToString(CultureInfo.InvariantCulture)}", ct);

    public Task<ApiResponse<IReadOnlyList<ClientRunDto>>> GetMyClientRunsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ClientRunDto>>("/clients/runs/mine", ct);

    public Task<ApiResponse<ClientRunDto>> StopClientRunAsync(string code, long runId, CancellationToken ct = default) =>
        PostAsync<ClientRunDto>($"/clients/{E(code)}/runs/{runId.ToString(CultureInfo.InvariantCulture)}/stop", new { }, ct);

    public Task<ApiResponse<ClientRunDto>> DestroyClientAsync(string code, ClientDestroyRequest request, CancellationToken ct = default) =>
        PostAsync<ClientRunDto>($"/clients/{E(code)}/destroy", request, ct);

    // --- Deployment wizard ---

    public Task<ApiResponse<ClientDeploySetupDto>> GetClientDeploySetupAsync(CancellationToken ct = default) =>
        GetAsync<ClientDeploySetupDto>("/clients-deploy/setup", ct);

    public Task<ApiResponse<ClientDeployPlanDto>> PlanClientDeployAsync(ClientDeployRequest request, CancellationToken ct = default) =>
        PostAsync<ClientDeployPlanDto>("/clients-deploy/plan", request, ct);

    public Task<ApiResponse<ClientDeployResultDto>> DeployClientAsync(ClientDeployRequest request, CancellationToken ct = default) =>
        PostAsync<ClientDeployResultDto>("/clients-deploy", request, ct);

    public Task<ApiResponse<ClientDeployRecoveryDto>> GetClientDeployRecoveryAsync(string code, CancellationToken ct = default) =>
        GetAsync<ClientDeployRecoveryDto>($"/clients-deploy/{E(code)}/recovery", ct);

    public Task<ApiResponse<ClientDeployResultDto>> RetryClientDeployAsync(string code, ClientDeployRetryRequest request, CancellationToken ct = default) =>
        PostAsync<ClientDeployResultDto>($"/clients-deploy/{E(code)}/retry", request, ct);

    public Task<ApiResponse<ClientDeployAbandonResultDto>> AbandonClientDeployAsync(string code, ClientDeployAbandonRequest request, CancellationToken ct = default) =>
        PostAsync<ClientDeployAbandonResultDto>($"/clients-deploy/{E(code)}/abandon", request, ct);

    /// <summary>Deletes the record of a never-deployed client: retyped name, armed datacenter; returns the deleted code.</summary>
    public Task<ApiResponse<string>> DeleteClientSheetAsync(string code, string confirmName, CancellationToken ct = default) =>
        SendApiAsync<string>(() => http.DeleteAsync(Url($"/clients-registry/{E(code)}?confirm={E(confirmName)}"), ct), ct);

    // --- Operation catalog ---

    public Task<ApiResponse<IReadOnlyList<ClientOperationDto>>> GetClientCatalogAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ClientOperationDto>>("/clients-catalog", ct);

    public Task<ApiResponse<ClientCatalogTemplatesDto>> GetClientCatalogTemplatesAsync(CancellationToken ct = default) =>
        GetAsync<ClientCatalogTemplatesDto>("/clients-catalog/templates", ct);

    public Task<ApiResponse<ClientCatalogProposalsDto>> GetClientCatalogProposalsAsync(CancellationToken ct = default) =>
        GetAsync<ClientCatalogProposalsDto>("/clients-catalog/proposals", ct);

    public Task<ApiResponse<ClientOperationDto>> CreateClientOperationAsync(ClientOperationUpsertRequest request, CancellationToken ct = default) =>
        PostAsync<ClientOperationDto>("/clients-catalog", request, ct);

    public Task<ApiResponse<IReadOnlyList<ClientOperationDto>>> ImportClientOperationsAsync(ClientCatalogImportRequest request, CancellationToken ct = default) =>
        PostAsync<IReadOnlyList<ClientOperationDto>>("/clients-catalog/import", request, ct);

    public Task<ApiResponse<ClientOperationDto>> UpdateClientOperationAsync(int id, ClientOperationUpsertRequest request, CancellationToken ct = default) =>
        SendApiAsync<ClientOperationDto>(() => http.PutAsJsonAsync(Url($"/clients-catalog/{id.ToString(CultureInfo.InvariantCulture)}"), request, _PostOptions, ct), ct);
}
