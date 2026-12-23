using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- "PBS identities" block of the page of a PBS server: same actions as that of a datacenter ---

    public Task<ApiResponse<IdentitiesDto>> GetPbsIdentitiesAsync(string serverId, CancellationToken ct = default) =>
        GetAsync<IdentitiesDto>($"/pbs/{E(serverId)}/identities", ct);

    public Task<ApiResponse<IdentitiesDto>> RunPbsIdentitiesAsync(string serverId, CancellationToken ct = default) =>
        SendApiAsync<IdentitiesDto>(() => http.PostAsync(Url($"/pbs/{E(serverId)}/identities/run"), null, ct), ct);

    public Task<ApiResponse<IdentitiesDto>> StopPbsIdentitiesAsync(string serverId, IdentityStopRequest request, CancellationToken ct = default) =>
        SendApiAsync<IdentitiesDto>(() => http.PostAsJsonAsync(Url($"/pbs/{E(serverId)}/identities/stop"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<IdentitiesDto>> SetPbsIdentitiesTokenAsync(string serverId, IdentityTokenRequest request, CancellationToken ct = default) =>
        SendApiAsync<IdentitiesDto>(() => http.PutAsJsonAsync(Url($"/pbs/{E(serverId)}/identities/token"), request, _PostOptions, ct), ct);
}
