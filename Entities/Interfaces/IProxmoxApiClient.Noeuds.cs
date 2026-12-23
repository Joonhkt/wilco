using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Datacenters and hosts (Datacenters page, datacenter page, node page) ---
    Task<ApiResponse<IReadOnlyList<DatacenterNodesDto>>> GetDatacenterNodesAsync(bool refresh = false, CancellationToken ct = default);
    Task<ApiResponse<DatacenterNodesDto>> GetDatacenterNodesAsync(string datacenterId, bool refresh = false, CancellationToken ct = default);
    /// <summary>Page of a node; <paramref name="refresh" /> reads again at once what the API keeps (packages, subscription, certificates).</summary>
    Task<ApiResponse<NodeDetailDto>> GetNodeAsync(string datacenterId, string node, bool refresh = false, CancellationToken ct = default);

    /// <summary>Node shell in wilco: single-use session, to attach on /node-shell/ws/{session}.</summary>
    Task<ApiResponse<NodeShellSessionDto>> OpenNodeShellAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>Ready terminal: same shell, with the conversation whose command will be typed without Enter recorded in the audit.</summary>
    Task<ApiResponse<NodeShellSessionDto>> OpenNodeShellAsync(string datacenterId, string node, long? aiConversation, CancellationToken ct = default);

    /// <summary>Window closed before the connection: the opened session is abandoned (closure recorded).</summary>
    Task<ApiResponse<bool>> AbandonNodeShellAsync(string datacenterId, string node, string sessionId, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<NodeRrdPointDto>>> GetNodeRrdAsync(string datacenterId, string node, string timeframe, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<NodeInterfaceDto>>> GetNodeNetworkAsync(string datacenterId, string node, CancellationToken ct = default);
    Task<ApiResponse<NodeDisksDto>> GetNodeDisksAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>Hardware encryption (SED) of each disk of the node, read with the SSH key.</summary>
    Task<ApiResponse<NodeDiskSedDto>> GetNodeDiskSedAsync(string datacenterId, string node, CancellationToken ct = default);
    Task<ApiResponse<NodeServicesDto>> GetNodeServicesAsync(string datacenterId, string node, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<TaskDto>>> GetNodeTasksAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>"Remove a node" page: nodes of the datacenter and, once a node is chosen, the removal plan (nothing is modified).</summary>
    Task<ApiResponse<NodeRemovalPageDto>> GetNodeRemovalAsync(string datacenterId, string? node, CancellationToken ct = default);

    /// <summary>Removes the node from the cluster (name retyped, everything checked again): job started.</summary>
    Task<ApiResponse<JobDto>> RemoveNodeAsync(string datacenterId, string node, NodeRemovalRequest request, CancellationToken ct = default);
}
