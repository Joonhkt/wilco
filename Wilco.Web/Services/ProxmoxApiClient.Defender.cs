using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Windows Defender of a Windows VM ---

    public Task<ApiResponse<GuestDefenderDto>> GetGuestDefenderAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestDefenderDto>($"{Guest(datacenterId, vmId)}/defender", ct);

    public Task<ApiResponse<OperationResult>> SetGuestDefenderAsync(string datacenterId, int vmId, GuestDefenderRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/defender", request, ct);
}
