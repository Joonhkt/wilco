using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- SDN (SDN page of a datacenter) ---

    /// <summary>Zones, VNets, subnets, pending changes, nodes (bridges, zone state).</summary>
    Task<ApiResponse<SdnPageDto>> GetSdnAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Creates (<paramref name="zone" /> null) or edits a zone.</summary>
    Task<ApiResponse<OperationResult>> SaveSdnZoneAsync(string datacenterId, string? zone, SdnZoneRequest request, CancellationToken ct = default);

    /// <summary>Creates (<paramref name="vnet" /> null) or edits a VNet.</summary>
    Task<ApiResponse<OperationResult>> SaveSdnVnetAsync(string datacenterId, string? vnet, SdnVnetRequest request, CancellationToken ct = default);

    /// <summary>Creates (<paramref name="subnet" /> null) or edits a subnet.</summary>
    Task<ApiResponse<OperationResult>> SaveSdnSubnetAsync(string datacenterId, string vnet, string? subnet, SdnSubnetRequest request, CancellationToken ct = default);

    /// <summary>Deletes a zone, a VNet (<paramref name="vnet" /> null) or a subnet of <paramref name="vnet" /> (name retyped).</summary>
    Task<ApiResponse<OperationResult>> DeleteSdnAsync(string datacenterId, SdnKind kind, string name, string? vnet, SdnDeleteRequest request,
        CancellationToken ct = default);

    /// <summary>"Apply": one job; <paramref name="shown" />: fingerprint of the pending changes confirmed (refused if they have changed).</summary>
    Task<ApiResponse<JobDto>> ApplySdnAsync(string datacenterId, string shown, CancellationToken ct = default);

    /// <summary>"Discard the changes": the pending SDN configuration reset to the one in place (POST /cluster/sdn/rollback).</summary>
    Task<ApiResponse<OperationResult>> RollbackSdnAsync(string datacenterId, string shown, CancellationToken ct = default);

    /// <summary>"New VNet" (zone, VNet, subnet) applied to all nodes: one job.</summary>
    Task<ApiResponse<JobDto>> CreateSdnVnetAsync(string datacenterId, SdnNewVnetRequest request, CancellationToken ct = default);
}
