using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- PBS: Jobs and Datastores tabs ---

    Task<ApiResponse<PbsConfigDto>> GetPbsConfigAsync(string id, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> SavePbsJobAsync(string id, PbsJobRequest request, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> DeletePbsJobAsync(string id, PbsJobKind kind, string jobId, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> RunPbsJobAsync(string id, PbsJobKind kind, string jobId, CancellationToken ct = default);

    Task<ApiResponse<PbsPruneSimulationDto>> PreviewPbsPruneJobAsync(string id, PbsPrunePreviewRequest request, CancellationToken ct = default);

    Task<ApiResponse<PbsRemoteFingerprintDto>> GetPbsRemoteFingerprintAsync(string id, string host, int? port, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> AddPbsRemoteAsync(string id, PbsRemoteRequest request, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> DeletePbsRemoteAsync(string id, string name, CancellationToken ct = default);

    /// <summary>Sync to or from another PBS known to wilco.</summary>
    Task<ApiResponse<OperationResult>> CreatePbsSyncPairAsync(string id, PbsSyncPairRequest request, CancellationToken ct = default);

    /// <summary>Last runs of a sync job.</summary>
    Task<ApiResponse<IReadOnlyList<PbsSyncRunDto>>> GetPbsSyncRunsAsync(string id, string jobId, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> CreatePbsDatastoreAsync(string id, PbsDatastoreRequest request, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> CreatePbsNamespaceAsync(string id, string store, PbsNamespaceRequest request, CancellationToken ct = default);
}
