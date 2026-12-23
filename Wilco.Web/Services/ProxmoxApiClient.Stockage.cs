using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Add a storage ---

    public Task<ApiResponse<IReadOnlyList<NfsExportDto>>> GetNfsExportsAsync(string datacenterId, string server, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<NfsExportDto>>($"/datacenters/{E(datacenterId)}/storages/nfs-exports?server={E(server)}", ct);

    public Task<ApiResponse<StorageFingerprintDto>> GetPbsFingerprintAsync(string datacenterId, string server, CancellationToken ct = default) =>
        GetAsync<StorageFingerprintDto>($"/datacenters/{E(datacenterId)}/storages/pbs-fingerprint?server={E(server)}", ct);

    public Task<ApiResponse<StorageAddResultDto>> AddEncryptedStorageAsync(string datacenterId, StorageAddRequest request, CancellationToken ct = default) =>
        PostAsync<StorageAddResultDto>($"/datacenters/{E(datacenterId)}/storages/encrypted", request, ct);

    public Task<ApiResponse<JobDto>> AddStorageAsync(string datacenterId, StorageAddRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/storages", request, ct);

    public Task<ApiResponse<IReadOnlyList<StorageScanItemDto>>> GetStorageScanAsync(string datacenterId, string kind, string? node = null,
        string? volumeGroup = null, string? portal = null, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<StorageScanItemDto>>($"/datacenters/{E(datacenterId)}/storages/scan?kind={E(kind)}"
                                                     + (node is null ? "" : $"&node={E(node)}") + (volumeGroup is null ? "" : $"&vg={E(volumeGroup)}")
                                                     + (portal is null ? "" : $"&portal={E(portal)}"), ct);

    public Task<ApiResponse<IReadOnlyList<StorageScanItemDto>>> GetCifsSharesAsync(string datacenterId, CifsSharesRequest request, CancellationToken ct = default) =>
        PostAsync<IReadOnlyList<StorageScanItemDto>>($"/datacenters/{E(datacenterId)}/storages/cifs-shares", request, ct);

    public Task<ApiResponse<IReadOnlyList<StorageSummary>>> GetDisabledStoragesAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<StorageSummary>>($"/datacenters/{E(datacenterId)}/storages/disabled", ct);

    public Task<ApiResponse<StorageEditFormDto>> GetStorageEditAsync(string datacenterId, string storage, CancellationToken ct = default) =>
        GetAsync<StorageEditFormDto>($"/datacenters/{E(datacenterId)}/storages/{E(storage)}/edit", ct);

    public Task<ApiResponse<OperationResult>> EditStorageAsync(string datacenterId, string storage, StorageEditRequest request, CancellationToken ct = default) =>
        PutAsync<OperationResult>($"/datacenters/{E(datacenterId)}/storages/{E(storage)}", request, ct);

    public Task<ApiResponse<StoragePurgePreviewDto>> GetStoragePurgeAsync(string datacenterId, string storage, CancellationToken ct = default) =>
        GetAsync<StoragePurgePreviewDto>($"/datacenters/{E(datacenterId)}/storages/{E(storage)}/purge", ct);

    public Task<ApiResponse<JobDto>> PurgeStorageAsync(string datacenterId, string storage, StoragePurgeRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/storages/{E(storage)}/purge", request, ct);

    public Task<ApiResponse<StorageRemovalDto>> GetStorageRemovalAsync(string datacenterId, string storage, CancellationToken ct = default) =>
        GetAsync<StorageRemovalDto>($"/datacenters/{E(datacenterId)}/storages/{E(storage)}/removal", ct);

    public Task<ApiResponse<OperationResult>> RemoveStorageAsync(string datacenterId, string storage, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.DeleteAsync(Url($"/datacenters/{E(datacenterId)}/storages/{E(storage)}"), ct), ct);
}
