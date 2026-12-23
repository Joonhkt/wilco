using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- "Proxmox identities" block of a datacenter page ---

    public Task<ApiResponse<IdentitiesDto>> GetIdentitiesAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<IdentitiesDto>($"/datacenters/{E(datacenterId)}/identities", ct);

    public Task<ApiResponse<IdentitiesDto>> RunIdentitiesAsync(string datacenterId, CancellationToken ct = default) =>
        SendApiAsync<IdentitiesDto>(() => http.PostAsync(Url($"/datacenters/{E(datacenterId)}/identities/run"), null, ct), ct);

    public Task<ApiResponse<IdentitiesDto>> StopIdentitiesAsync(string datacenterId, IdentityStopRequest request, CancellationToken ct = default) =>
        SendApiAsync<IdentitiesDto>(() => http.PostAsJsonAsync(Url($"/datacenters/{E(datacenterId)}/identities/stop"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<IdentitiesDto>> SetIdentitiesTokenAsync(string datacenterId, IdentityTokenRequest request, CancellationToken ct = default) =>
        SendApiAsync<IdentitiesDto>(() => http.PutAsJsonAsync(Url($"/datacenters/{E(datacenterId)}/identities/token"), request, _PostOptions, ct), ct);
}
