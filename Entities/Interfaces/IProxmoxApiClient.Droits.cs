using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Rights: custom roles, function catalog, scopes (pools), traced "view as" ---

    Task<ApiResponse<IReadOnlyList<RoleDto>>> GetRolesAsync(CancellationToken ct = default);
    Task<ApiResponse<RoleDto>> CreateRoleAsync(RoleUpsertRequest request, CancellationToken ct = default);
    Task<ApiResponse<RoleDto>> UpdateRoleAsync(string id, RoleUpsertRequest request, CancellationToken ct = default);

    /// <summary>Built-in role: original functions and description.</summary>
    Task<ApiResponse<RoleDto>> ResetRoleAsync(string id, CancellationToken ct = default);

    Task<ApiResponse<bool>> DeleteRoleAsync(string id, CancellationToken ct = default);

    /// <summary>Datacenters for choosing a scope (Rights page, without reading Proxmox).</summary>
    Task<ApiResponse<IReadOnlyList<DatacenterRef>>> GetRightsDatacentersAsync(CancellationToken ct = default);

    /// <summary>Clients of the registry, for an "A client" scope (empty: free input of the code).</summary>
    Task<ApiResponse<IReadOnlyList<ClientChoiceDto>>> GetRightsClientsAsync(CancellationToken ct = default);

    /// <summary>Pools and VMs of a datacenter, for a "pool" or "VM" scope.</summary>
    Task<ApiResponse<ScopeOptionsDto>> GetScopeOptionsAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Start of "view as" (traced): rights of the person viewed.</summary>
    Task<ApiResponse<EffectiveAccessDto>> StartViewAsAsync(string principal, CancellationToken ct = default);

    /// <summary>End of "view as" (traced); to be called once the header is removed.</summary>
    Task<ApiResponse<bool>> StopViewAsAsync(string principal, CancellationToken ct = default);
}
