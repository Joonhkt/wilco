using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Network report ---

    public Task<ApiResponse<NetworkReportDto>> GetNetworkReportAsync(bool refresh = false, CancellationToken ct = default) =>
        GetAsync<NetworkReportDto>(refresh ? "/network?refresh=true" : "/network", ct);

    public Task<ApiResponse<NetworkDeviceDto>> SaveNetworkDeviceAsync(string? id, NetworkDeviceRequest request, CancellationToken ct = default) =>
        id is null
            ? SendApiAsync<NetworkDeviceDto>(() => http.PostAsJsonAsync(Url("/network/devices"), request, _PostOptions, ct), ct)
            : SendApiAsync<NetworkDeviceDto>(() => http.PutAsJsonAsync(Url($"/network/devices/{E(id)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> DeleteNetworkDeviceAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/network/devices/{E(id)}"), ct), ct);

    public Task<ApiResponse<NetworkTunnelRecordDto>> SaveNetworkTunnelAsync(string? id, NetworkTunnelRequest request, CancellationToken ct = default) =>
        id is null
            ? SendApiAsync<NetworkTunnelRecordDto>(() => http.PostAsJsonAsync(Url("/network/tunnels"), request, _PostOptions, ct), ct)
            : SendApiAsync<NetworkTunnelRecordDto>(() => http.PutAsJsonAsync(Url($"/network/tunnels/{E(id)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> DeleteNetworkTunnelAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/network/tunnels/{E(id)}"), ct), ct);

    public Task<ApiResponse<NetworkVlanSettingDto>> SaveNetworkVlanAsync(string datacenterId, int tag, NetworkVlanRequest request, CancellationToken ct = default) =>
        SendApiAsync<NetworkVlanSettingDto>(() => http.PutAsJsonAsync(Url($"/network/datacenters/{E(datacenterId)}/vlans/{tag.ToString(CultureInfo.InvariantCulture)}"),
            request, _PostOptions, ct), ct);
}
