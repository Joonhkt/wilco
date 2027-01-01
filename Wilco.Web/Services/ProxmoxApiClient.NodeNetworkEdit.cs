using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Node network, PCI/USB hardware and mappings, SMART ---

    private static string NodeNet(string datacenterId, string node) => $"/datacenters/{E(datacenterId)}/nodes/{E(node)}/network-edit";

    public Task<ApiResponse<NodeNetworkStateDto>> GetNodeNetworkStateAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<NodeNetworkStateDto>(NodeNet(datacenterId, node), ct);

    public Task<ApiResponse<NodeNetworkStateDto>> SaveNodeInterfaceAsync(string datacenterId, string node, NodeIfaceEditRequest request, CancellationToken ct = default) =>
        PostAsync<NodeNetworkStateDto>($"{NodeNet(datacenterId, node)}/interfaces", request, ct);

    public Task<ApiResponse<NodeNetworkStateDto>> DeleteNodeInterfaceAsync(string datacenterId, string node, string iface, CancellationToken ct = default) =>
        SendApiAsync<NodeNetworkStateDto>(() => http.DeleteAsync(Url($"{NodeNet(datacenterId, node)}/interfaces/{E(iface)}"), ct), ct);

    public Task<ApiResponse<NodeNetworkStateDto>> CancelNodeNetworkAsync(string datacenterId, string node, string? shown, CancellationToken ct = default) =>
        PostAsync<NodeNetworkStateDto>($"{NodeNet(datacenterId, node)}/cancel", new NodeNetworkApplyShownRequest { Shown = shown }, ct);

    public Task<ApiResponse<NodeNetworkStateDto>> ApplyNodeNetworkAsync(string datacenterId, string node, string? shown, CancellationToken ct = default) =>
        PostAsync<NodeNetworkStateDto>($"{NodeNet(datacenterId, node)}/apply", new NodeNetworkApplyShownRequest { Shown = shown }, ct);

    public Task<ApiResponse<NodeNetworkStateDto>> KeepNodeNetworkAsync(string datacenterId, string node, CancellationToken ct = default) =>
        PostAsync<NodeNetworkStateDto>($"{NodeNet(datacenterId, node)}/keep", new { }, ct);

    public Task<ApiResponse<NodeNetworkStateDto>> RevertNodeNetworkAsync(string datacenterId, string node, CancellationToken ct = default) =>
        PostAsync<NodeNetworkStateDto>($"{NodeNet(datacenterId, node)}/revert", new { }, ct);

    public Task<ApiResponse<NodeSmartDto>> GetNodeSmartAsync(string datacenterId, string node, string disk, CancellationToken ct = default) =>
        GetAsync<NodeSmartDto>($"/datacenters/{E(datacenterId)}/nodes/{E(node)}/smart?disk={E(disk)}", ct);

    public Task<ApiResponse<NodeHardwareListDto>> GetNodeDevicesAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<NodeHardwareListDto>($"/datacenters/{E(datacenterId)}/nodes/{E(node)}/devices", ct);

    public Task<ApiResponse<HardwareMappingsDto>> GetHardwareMappingsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<HardwareMappingsDto>($"/datacenters/{E(datacenterId)}/mappings", ct);

    public Task<ApiResponse<HardwareMappingsDto>> CreateHardwareMappingAsync(string datacenterId, HardwareMappingCreateRequest request, CancellationToken ct = default) =>
        PostAsync<HardwareMappingsDto>($"/datacenters/{E(datacenterId)}/mappings", request, ct);

    public Task<ApiResponse<OperationResult>> AddGuestDeviceAsync(string datacenterId, int vmId, GuestDeviceAddRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/devices", request, ct);
}
