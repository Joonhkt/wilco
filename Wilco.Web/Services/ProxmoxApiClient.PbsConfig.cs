using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- PBS: Jobs and Datastores tabs ---

    public Task<ApiResponse<PbsConfigDto>> GetPbsConfigAsync(string id, CancellationToken ct = default) =>
        GetAsync<PbsConfigDto>($"/pbs/{E(id)}/config", ct);

    public Task<ApiResponse<OperationResult>> SavePbsJobAsync(string id, PbsJobRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/pbs/{E(id)}/jobs", request, ct);

    public Task<ApiResponse<OperationResult>> DeletePbsJobAsync(string id, PbsJobKind kind, string jobId, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/pbs/{E(id)}/jobs/{kind}/{E(jobId)}/delete", new { }, ct);

    public Task<ApiResponse<OperationResult>> RunPbsJobAsync(string id, PbsJobKind kind, string jobId, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/pbs/{E(id)}/jobs/{kind}/{E(jobId)}/run", new { }, ct);

    public Task<ApiResponse<PbsPruneSimulationDto>> PreviewPbsPruneJobAsync(string id, PbsPrunePreviewRequest request, CancellationToken ct = default) =>
        PostAsync<PbsPruneSimulationDto>($"/pbs/{E(id)}/jobs/prune-preview", request, ct);

    public Task<ApiResponse<PbsRemoteFingerprintDto>> GetPbsRemoteFingerprintAsync(string id, string host, int? port, CancellationToken ct = default) =>
        GetAsync<PbsRemoteFingerprintDto>(
            $"/pbs/{E(id)}/remotes/fingerprint?host={E(host)}{(port is { } p ? "&port=" + p.ToString(CultureInfo.InvariantCulture) : "")}", ct);

    public Task<ApiResponse<OperationResult>> AddPbsRemoteAsync(string id, PbsRemoteRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/pbs/{E(id)}/remotes", request, ct);

    public Task<ApiResponse<OperationResult>> DeletePbsRemoteAsync(string id, string name, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/pbs/{E(id)}/remotes/{E(name)}/delete", new { }, ct);

    // --- Sync between two PBS known to wilco ---

    public Task<ApiResponse<OperationResult>> CreatePbsSyncPairAsync(string id, PbsSyncPairRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/pbs/{E(id)}/sync-pairs", request, ct);

    public Task<ApiResponse<IReadOnlyList<PbsSyncRunDto>>> GetPbsSyncRunsAsync(string id, string jobId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<PbsSyncRunDto>>($"/pbs/{E(id)}/jobs/sync/{E(jobId)}/runs", ct);

    public Task<ApiResponse<OperationResult>> CreatePbsDatastoreAsync(string id, PbsDatastoreRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/pbs/{E(id)}/datastores", request, ct);

    public Task<ApiResponse<OperationResult>> CreatePbsNamespaceAsync(string id, string store, PbsNamespaceRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/pbs/{E(id)}/datastores/{E(store)}/namespaces", request, ct);
}
