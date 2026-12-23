using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Network report: access to UniFi firewalls and controllers ---

    public Task<ApiResponse<NetworkFirewallDto>> SaveNetworkFirewallAsync(string? id, NetworkFirewallRequest request, CancellationToken ct = default) =>
        id is null
            ? SendApiAsync<NetworkFirewallDto>(() => http.PostAsJsonAsync(Url("/network/firewalls"), request, _PostOptions, ct), ct)
            : SendApiAsync<NetworkFirewallDto>(() => http.PutAsJsonAsync(Url($"/network/firewalls/{E(id)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> DeleteNetworkFirewallAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/network/firewalls/{E(id)}"), ct), ct);

    public Task<ApiResponse<NetworkAccessTestDto>> ReadNetworkFirewallAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<NetworkAccessTestDto>(() => http.PostAsync(Url($"/network/firewalls/{E(id)}/read"), null, ct), ct);

    public Task<ApiResponse<NetworkUnifiControllerDto>> SaveNetworkUnifiAsync(string? id, NetworkUnifiRequest request, CancellationToken ct = default) =>
        id is null
            ? SendApiAsync<NetworkUnifiControllerDto>(() => http.PostAsJsonAsync(Url("/network/unifi"), request, _PostOptions, ct), ct)
            : SendApiAsync<NetworkUnifiControllerDto>(() => http.PutAsJsonAsync(Url($"/network/unifi/{E(id)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> DeleteNetworkUnifiAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/network/unifi/{E(id)}"), ct), ct);

    public Task<ApiResponse<NetworkAccessTestDto>> ReadNetworkUnifiAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<NetworkAccessTestDto>(() => http.PostAsync(Url($"/network/unifi/{E(id)}/read"), null, ct), ct);
}
