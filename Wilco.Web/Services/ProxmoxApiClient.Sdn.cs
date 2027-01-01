using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- SDN ---

    public Task<ApiResponse<SdnPageDto>> GetSdnAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<SdnPageDto>($"/datacenters/{E(datacenterId)}/sdn", ct);

    public Task<ApiResponse<OperationResult>> SaveSdnZoneAsync(string datacenterId, string? zone, SdnZoneRequest request, CancellationToken ct = default) =>
        zone is null
            ? PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/sdn/zones", request, ct)
            : PutAsync<OperationResult>($"/datacenters/{E(datacenterId)}/sdn/zones/{E(zone)}", request, ct);

    public Task<ApiResponse<OperationResult>> SaveSdnVnetAsync(string datacenterId, string? vnet, SdnVnetRequest request, CancellationToken ct = default) =>
        vnet is null
            ? PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/sdn/vnets", request, ct)
            : PutAsync<OperationResult>($"/datacenters/{E(datacenterId)}/sdn/vnets/{E(vnet)}", request, ct);

    public Task<ApiResponse<OperationResult>> SaveSdnSubnetAsync(string datacenterId, string vnet, string? subnet, SdnSubnetRequest request,
        CancellationToken ct = default) =>
        subnet is null
            ? PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/sdn/vnets/{E(vnet)}/subnets", request, ct)
            : PutAsync<OperationResult>($"/datacenters/{E(datacenterId)}/sdn/vnets/{E(vnet)}/subnets/{E(subnet)}", request, ct);

    public Task<ApiResponse<OperationResult>> DeleteSdnAsync(string datacenterId, SdnKind kind, string name, string? vnet, SdnDeleteRequest request,
        CancellationToken ct = default) =>
        PostAsync<OperationResult>(kind switch
        {
            SdnKind.Zone => $"/datacenters/{E(datacenterId)}/sdn/zones/{E(name)}/delete",
            SdnKind.Vnet => $"/datacenters/{E(datacenterId)}/sdn/vnets/{E(name)}/delete",
            _ => $"/datacenters/{E(datacenterId)}/sdn/vnets/{E(vnet ?? "")}/subnets/{E(name)}/delete"
        }, request, ct);

    public Task<ApiResponse<JobDto>> ApplySdnAsync(string datacenterId, string shown, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/sdn/apply", new SdnApplyRequest { Shown = shown }, ct);

    public Task<ApiResponse<OperationResult>> RollbackSdnAsync(string datacenterId, string shown, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/sdn/rollback", new SdnApplyRequest { Shown = shown }, ct);

    public Task<ApiResponse<JobDto>> CreateSdnVnetAsync(string datacenterId, SdnNewVnetRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/sdn/new-vnet", request, ct);

    private Task<ApiResponse<T>> PutAsync<T>(string path, object body, CancellationToken ct) =>
        SendApiAsync<T>(() => http.PutAsJsonAsync(Url(path), body, _PostOptions, ct), ct);
}
