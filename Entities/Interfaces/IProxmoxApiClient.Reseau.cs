using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Network report: hosts, gateways, VLANs, ports; devices, tunnels and VLANs entered by hand ---

    /// <summary>
    ///     Network report; <paramref name="refresh" /> reads Proxmox and the PBS servers again without waiting for the delay from the Settings.
    /// </summary>
    Task<ApiResponse<NetworkReportDto>> GetNetworkReportAsync(bool refresh = false, CancellationToken ct = default);

    /// <summary>Adds (<paramref name="id" /> null) or edits a device.</summary>
    Task<ApiResponse<NetworkDeviceDto>> SaveNetworkDeviceAsync(string? id, NetworkDeviceRequest request, CancellationToken ct = default);

    Task<ApiResponse<bool>> DeleteNetworkDeviceAsync(string id, CancellationToken ct = default);

    /// <summary>Declares (<paramref name="id" /> null) or edits a VPN tunnel.</summary>
    Task<ApiResponse<NetworkTunnelRecordDto>> SaveNetworkTunnelAsync(string? id, NetworkTunnelRequest request, CancellationToken ct = default);

    Task<ApiResponse<bool>> DeleteNetworkTunnelAsync(string id, CancellationToken ct = default);

    /// <summary>Name and color of a datacenter's VLAN (empty: the default ones).</summary>
    Task<ApiResponse<NetworkVlanSettingDto>> SaveNetworkVlanAsync(string datacenterId, int tag, NetworkVlanRequest request, CancellationToken ct = default);
}
