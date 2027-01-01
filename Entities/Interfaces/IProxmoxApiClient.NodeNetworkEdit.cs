using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Node network, PCI/USB hardware and mappings, SMART ---

    /// <summary>Network of a node: interfaces, management chain, pending changes, automatic rollback in progress.</summary>
    Task<ApiResponse<NodeNetworkStateDto>> GetNodeNetworkStateAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>Bridge, bond or VLAN created or edited, written as pending.</summary>
    Task<ApiResponse<NodeNetworkStateDto>> SaveNodeInterfaceAsync(string datacenterId, string node, NodeIfaceEditRequest request, CancellationToken ct = default);

    /// <summary>Interface removed, pending.</summary>
    Task<ApiResponse<NodeNetworkStateDto>> DeleteNodeInterfaceAsync(string datacenterId, string node, string iface, CancellationToken ct = default);

    /// <summary>Pending changes discarded.</summary>
    Task<ApiResponse<NodeNetworkStateDto>> CancelNodeNetworkAsync(string datacenterId, string node, string? shown, CancellationToken ct = default);

    /// <summary>Applied with automatic rollback.</summary>
    Task<ApiResponse<NodeNetworkStateDto>> ApplyNodeNetworkAsync(string datacenterId, string node, string? shown, CancellationToken ct = default);

    /// <summary>Applied network kept.</summary>
    Task<ApiResponse<NodeNetworkStateDto>> KeepNodeNetworkAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>Ancienne configuration remise tout de suite.</summary>
    Task<ApiResponse<NodeNetworkStateDto>> RevertNodeNetworkAsync(string datacenterId, string node, CancellationToken ct = default);

    Task<ApiResponse<NodeSmartDto>> GetNodeSmartAsync(string datacenterId, string node, string disk, CancellationToken ct = default);
    Task<ApiResponse<NodeHardwareListDto>> GetNodeDevicesAsync(string datacenterId, string node, CancellationToken ct = default);
    Task<ApiResponse<HardwareMappingsDto>> GetHardwareMappingsAsync(string datacenterId, CancellationToken ct = default);
    Task<ApiResponse<HardwareMappingsDto>> CreateHardwareMappingAsync(string datacenterId, HardwareMappingCreateRequest request, CancellationToken ct = default);

    /// <summary>PCI or USB device passed to a VM through a mapping (refused under HA).</summary>
    Task<ApiResponse<OperationResult>> AddGuestDeviceAsync(string datacenterId, int vmId, GuestDeviceAddRequest request, CancellationToken ct = default);
}
