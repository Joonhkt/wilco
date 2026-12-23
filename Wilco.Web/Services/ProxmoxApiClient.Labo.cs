using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

/// <summary>Lab: VMs of the pool, capacity, access to templates, extensions and requests to administrators.</summary>
public sealed partial class ProxmoxApiClient
{
    public Task<ApiResponse<LaboPoolDto>> GetLaboPoolAsync(CancellationToken ct = default) => GetAsync<LaboPoolDto>("/labo/pool", ct);

    public Task<ApiResponse<LaboCapacityDto?>> GetLaboCapacityAsync(CancellationToken ct = default) => GetAsync<LaboCapacityDto?>("/labo/capacity", ct);

    public Task<ApiResponse<LaboExtensionRequestDto>> RequestLaboExtensionAsync(string id, LaboExtensionRequestCreate request, CancellationToken ct = default) =>
        PostAsync<LaboExtensionRequestDto>($"/labo/environments/{E(id)}/extension-requests", request, ct);

    public Task<ApiResponse<LaboTemplateAccessPageDto>> GetLaboTemplateAccessAsync(CancellationToken ct = default) =>
        GetAsync<LaboTemplateAccessPageDto>("/labo/admin/template-access", ct);

    public Task<ApiResponse<LaboTemplateAccessDto>> AddLaboTemplateAccessAsync(LaboTemplateAccessRequest request, CancellationToken ct = default) =>
        PostAsync<LaboTemplateAccessDto>("/labo/admin/template-access", request, ct);

    public Task<ApiResponse<bool>> RemoveLaboTemplateAccessAsync(long id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/labo/admin/template-access/{id.ToString(CultureInfo.InvariantCulture)}"), ct), ct);

    public Task<ApiResponse<IReadOnlyList<LaboExtensionRequestDto>>> GetLaboExtensionRequestsAsync(bool pendingOnly, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<LaboExtensionRequestDto>>($"/labo/admin/extension-requests?pending={Bool(pendingOnly)}", ct);

    public Task<ApiResponse<int>> CountLaboPendingRequestsAsync(CancellationToken ct = default) =>
        GetAsync<int>("/labo/admin/extension-requests/pending-count", ct);

    public Task<ApiResponse<LaboExtensionRequestDto>> DecideLaboExtensionAsync(long id, bool grant, LaboExtensionDecision decision,
        CancellationToken ct = default) =>
        PostAsync<LaboExtensionRequestDto>($"/labo/admin/extension-requests/{id.ToString(CultureInfo.InvariantCulture)}/{(grant ? "grant" : "refuse")}",
            decision, ct);

    public Task<ApiResponse<IReadOnlyList<LaboDatacenterDto>>> GetLaboDatacentersAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<LaboDatacenterDto>>("/labo/admin/datacenters", ct);

    public Task<ApiResponse<IReadOnlyList<string>>> GetLaboStoragesAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<string>>($"/labo/admin/datacenters/{E(datacenterId)}/storages", ct);

    public Task<ApiResponse<LaboGuacamoleLinkDto>> OpenLaboGuacamoleAsync(string id, int vmId, CancellationToken ct = default) =>
        PostAsync<LaboGuacamoleLinkDto>($"/labo/environments/{E(id)}/vms/{vmId.ToString(CultureInfo.InvariantCulture)}/guacamole", new { }, ct);

    public Task<ApiResponse<IReadOnlyList<GuacamoleGroupDto>>> GetLaboGuacamoleGroupsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<GuacamoleGroupDto>>("/labo/admin/guacamole-groups", ct);
}
