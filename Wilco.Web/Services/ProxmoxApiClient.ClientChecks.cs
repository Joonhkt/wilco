using Entities.Models;

namespace Wilco.Services;

/// <summary>Client management (beta): checks of a client, "Check".</summary>
public sealed partial class ProxmoxApiClient
{
    public Task<ApiResponse<ClientChecksDto>> GetClientChecksAsync(string code, CancellationToken ct = default) =>
        GetAsync<ClientChecksDto>($"/clients/{E(code)}/checks", ct);

    public Task<ApiResponse<ClientChecksDto>> CheckClientAsync(string code, ClientCheckScope scope, CancellationToken ct = default) =>
        PostAsync<ClientChecksDto>($"/clients/{E(code)}/checks", new ClientCheckRequest { Scope = scope }, ct);
}
