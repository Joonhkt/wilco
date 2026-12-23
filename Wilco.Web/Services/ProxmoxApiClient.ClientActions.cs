using Entities.Models;

namespace Wilco.Services;

/// <summary>"Operator view" of the client page: big buttons, client lock, .rdp file of a VM.</summary>
public sealed partial class ProxmoxApiClient
{
    public Task<ApiResponse<ClientActionResultDto>> RunClientActionAsync(string code, ClientActionKind action, string? confirmCode = null,
        CancellationToken ct = default) =>
        PostAsync<ClientActionResultDto>($"/clients/{E(code)}/actions", new ClientActionRequest { Action = action, ConfirmCode = confirmCode }, ct);

    public Task<ApiResponse<ClientLockStateDto>> GetClientLockAsync(string code, CancellationToken ct = default) =>
        GetAsync<ClientLockStateDto>($"/clients/{E(code)}/lock", ct);

    public Task<ApiResponse<ClientRdpFileDto>> GetClientRdpFileAsync(string code, int vmId, CancellationToken ct = default) =>
        GetAsync<ClientRdpFileDto>($"/clients/{E(code)}/vms/{vmId}/rdp", ct);
}
