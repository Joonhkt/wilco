using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Hardware of a host through its IPMI ---

    public Task<ApiResponse<NodeHardwareDto>> GetNodeHardwareAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<NodeHardwareDto>($"{NodePath(datacenterId, node)}/hardware", ct);

    public Task<ApiResponse<NodeHardwareSpecs>> GetNodeHardwareSpecsAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<NodeHardwareSpecs>($"{NodePath(datacenterId, node)}/hardware/specs", ct);

    public Task<ApiResponse<NodeHardwareDto>> SaveManagementCardAsync(string datacenterId, string node, ManagementCardRequest request, CancellationToken ct = default) =>
        PutAsync<NodeHardwareDto>($"{NodePath(datacenterId, node)}/hardware/card", request, ct);

    public Task<ApiResponse<ManagementCardTestDto>> TestManagementCardAsync(string datacenterId, string node, ManagementCardRequest request, CancellationToken ct = default) =>
        PostAsync<ManagementCardTestDto>($"{NodePath(datacenterId, node)}/hardware/card/test", request, ct);

    public Task<ApiResponse<NodeHardwareDto>> PowerOnNodeAsync(string datacenterId, string node, CancellationToken ct = default) =>
        PostAsync<NodeHardwareDto>($"{NodePath(datacenterId, node)}/hardware/power-on", new { }, ct);

    public Task<ApiResponse<NodeHardwareDto>> PowerOffNodeAsync(string datacenterId, string node, CancellationToken ct = default) =>
        PostAsync<NodeHardwareDto>($"{NodePath(datacenterId, node)}/hardware/power-off", new { }, ct);

    public Task<ApiResponse<IReadOnlyList<HardwareEventDto>>> GetNodeHardwareEventsAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<HardwareEventDto>>($"{NodePath(datacenterId, node)}/hardware/events", ct);

    public Task<ApiResponse<NodeHardwareDto>> PowerCycleNodeAsync(string datacenterId, string node, CancellationToken ct = default) =>
        PostAsync<NodeHardwareDto>($"{NodePath(datacenterId, node)}/hardware/power-cycle", new { }, ct);

    public Task<ApiResponse<JobDto>> UpdateNodeFirmwareAsync(string datacenterId, string node, FirmwareUpdateRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"{NodePath(datacenterId, node)}/hardware/firmware-update", request, ct);
}
