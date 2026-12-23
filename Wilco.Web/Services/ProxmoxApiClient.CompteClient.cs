using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Portal account of a client (client page, "Portal" block) ---

    public Task<ApiResponse<ClientPortalAccountDto>> GetClientPortalAccountAsync(string code, CancellationToken ct = default) =>
        GetAsync<ClientPortalAccountDto>($"/clients/{E(code)}/portal-account", ct);

    public Task<ApiResponse<ClientPortalAccountDto>> SetClientPortalAccountAsync(string code, ClientPortalAccountRequest request, CancellationToken ct = default) =>
        SendApiAsync<ClientPortalAccountDto>(() => http.PutAsJsonAsync(Url($"/clients/{E(code)}/portal-account"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<ClientPortalAccountDto>> RemoveClientPortalAccountAsync(string code, CancellationToken ct = default) =>
        SendApiAsync<ClientPortalAccountDto>(() => http.DeleteAsync(Url($"/clients/{E(code)}/portal-account"), ct), ct);
}
