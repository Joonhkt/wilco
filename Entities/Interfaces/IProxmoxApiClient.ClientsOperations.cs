using Entities.Models;

namespace Entities.Interfaces;

/// <summary>Clients area, operations: catalog, operations of a client, started tasks, destruction, deployment wizard.</summary>
public partial interface IProxmoxApiClient
{
    Task<ApiResponse<ClientOperationsDto>> GetClientOperationsAsync(string code, CancellationToken ct = default);
    Task<ApiResponse<ClientRunDto>> LaunchClientOperationAsync(string code, int operationId, ClientOperationLaunchRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClientRunDetailDto>> GetClientRunAsync(string code, long runId, CancellationToken ct = default);

    /// <summary>Client tasks started by the person (Tasks › My actions).</summary>
    Task<ApiResponse<IReadOnlyList<ClientRunDto>>> GetMyClientRunsAsync(CancellationToken ct = default);
    Task<ApiResponse<ClientRunDto>> StopClientRunAsync(string code, long runId, CancellationToken ct = default);
    Task<ApiResponse<ClientRunDto>> DestroyClientAsync(string code, ClientDestroyRequest request, CancellationToken ct = default);

    // --- Deployment wizard ---

    Task<ApiResponse<ClientDeploySetupDto>> GetClientDeploySetupAsync(CancellationToken ct = default);
    Task<ApiResponse<ClientDeployPlanDto>> PlanClientDeployAsync(ClientDeployRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClientDeployResultDto>> DeployClientAsync(ClientDeployRequest request, CancellationToken ct = default);

    /// <summary>Deployment of a client: last attempt, parameters to prefill, what prevents retrying or abandoning it.</summary>
    Task<ApiResponse<ClientDeployRecoveryDto>> GetClientDeployRecoveryAsync(string code, CancellationToken ct = default);

    Task<ApiResponse<ClientDeployResultDto>> RetryClientDeployAsync(string code, ClientDeployRetryRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClientDeployAbandonResultDto>> AbandonClientDeployAsync(string code, ClientDeployAbandonRequest request, CancellationToken ct = default);

    /// <summary>Deletes the record of a client that was never deployed (name retyped, datacenter armed); returns the deleted code.</summary>
    Task<ApiResponse<string>> DeleteClientSheetAsync(string code, string confirmName, CancellationToken ct = default);

    // --- Operation catalog ---

    Task<ApiResponse<IReadOnlyList<ClientOperationDto>>> GetClientCatalogAsync(CancellationToken ct = default);
    Task<ApiResponse<ClientCatalogTemplatesDto>> GetClientCatalogTemplatesAsync(CancellationToken ct = default);
    Task<ApiResponse<ClientCatalogProposalsDto>> GetClientCatalogProposalsAsync(CancellationToken ct = default);
    Task<ApiResponse<ClientOperationDto>> CreateClientOperationAsync(ClientOperationUpsertRequest request, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<ClientOperationDto>>> ImportClientOperationsAsync(ClientCatalogImportRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClientOperationDto>> UpdateClientOperationAsync(int id, ClientOperationUpsertRequest request, CancellationToken ct = default);
}
