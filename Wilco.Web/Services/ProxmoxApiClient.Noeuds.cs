using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Datacenters and hosts ---

    public Task<ApiResponse<IReadOnlyList<DatacenterNodesDto>>> GetDatacenterNodesAsync(bool refresh = false, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<DatacenterNodesDto>>(refresh ? "/nodes?refresh=true" : "/nodes", ct);

    public Task<ApiResponse<DatacenterNodesDto>> GetDatacenterNodesAsync(string datacenterId, bool refresh = false, CancellationToken ct = default) =>
        GetAsync<DatacenterNodesDto>($"/datacenters/{E(datacenterId)}/nodes" + (refresh ? "?refresh=true" : ""), ct);

    public Task<ApiResponse<NodeDetailDto>> GetNodeAsync(string datacenterId, string node, bool refresh = false, CancellationToken ct = default) =>
        GetAsync<NodeDetailDto>(NodePath(datacenterId, node) + (refresh ? "?refresh=true" : ""), ct);

    public Task<ApiResponse<NodeShellSessionDto>> OpenNodeShellAsync(string datacenterId, string node, CancellationToken ct = default) =>
        OpenNodeShellAsync(datacenterId, node, null, ct);

    public Task<ApiResponse<NodeShellSessionDto>> OpenNodeShellAsync(string datacenterId, string node, long? aiConversation, CancellationToken ct = default) =>
        SendApiAsync<NodeShellSessionDto>(() => http.PostAsync(Url($"{NodePath(datacenterId, node)}/shell{(aiConversation is { } id ? $"?aiConversation={id}" : "")}"), null, ct), ct);

    public Task<ApiResponse<bool>> AbandonNodeShellAsync(string datacenterId, string node, string sessionId, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"{NodePath(datacenterId, node)}/shell/{E(sessionId)}"), ct), ct);

    public Task<ApiResponse<IReadOnlyList<NodeRrdPointDto>>> GetNodeRrdAsync(string datacenterId, string node, string timeframe, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<NodeRrdPointDto>>($"{NodePath(datacenterId, node)}/rrd?timeframe={E(timeframe)}", ct);

    public Task<ApiResponse<IReadOnlyList<NodeInterfaceDto>>> GetNodeNetworkAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<NodeInterfaceDto>>($"{NodePath(datacenterId, node)}/network", ct);

    public Task<ApiResponse<NodeDisksDto>> GetNodeDisksAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<NodeDisksDto>($"{NodePath(datacenterId, node)}/disks", ct);

    public Task<ApiResponse<NodeDiskSedDto>> GetNodeDiskSedAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<NodeDiskSedDto>($"{NodePath(datacenterId, node)}/disks/sed", ct);

    public Task<ApiResponse<NodeServicesDto>> GetNodeServicesAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<NodeServicesDto>($"{NodePath(datacenterId, node)}/services", ct);

    public Task<ApiResponse<IReadOnlyList<TaskDto>>> GetNodeTasksAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<TaskDto>>($"{NodePath(datacenterId, node)}/tasks", ct);

    public Task<ApiResponse<NodeRemovalPageDto>> GetNodeRemovalAsync(string datacenterId, string? node, CancellationToken ct = default) =>
        GetAsync<NodeRemovalPageDto>($"/datacenters/{E(datacenterId)}/node-removal" + (string.IsNullOrEmpty(node) ? "" : $"?node={E(node)}"), ct);

    public Task<ApiResponse<JobDto>> RemoveNodeAsync(string datacenterId, string node, NodeRemovalRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/node-removal/{E(node)}", request, ct);

    private static string NodePath(string datacenterId, string node) => $"/datacenters/{E(datacenterId)}/nodes/{E(node)}";
}
