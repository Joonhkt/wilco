using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Network report: firewall access (tunnels read from them) and UniFi controllers ---

    /// <summary>Saves (<paramref name="id" /> null: new) the access to a firewall; empty secret: the saved one is kept.</summary>
    Task<ApiResponse<NetworkFirewallDto>> SaveNetworkFirewallAsync(string? id, NetworkFirewallRequest request, CancellationToken ct = default);

    Task<ApiResponse<bool>> DeleteNetworkFirewallAsync(string id, CancellationToken ct = default);

    /// <summary>Reads the firewall's tunnels at once (read-only).</summary>
    Task<ApiResponse<NetworkAccessTestDto>> ReadNetworkFirewallAsync(string id, CancellationToken ct = default);

    Task<ApiResponse<NetworkUnifiControllerDto>> SaveNetworkUnifiAsync(string? id, NetworkUnifiRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> DeleteNetworkUnifiAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<NetworkAccessTestDto>> ReadNetworkUnifiAsync(string id, CancellationToken ct = default);
}
