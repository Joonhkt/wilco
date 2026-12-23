using Entities.Models;

namespace Entities.Interfaces;

/// <summary>"Operator view" of the client page: big buttons, client lock, .rdp file of a VM.</summary>
public partial interface IProxmoxApiClient
{
    /// <summary>Runs a big button (Semaphore rerun, or a sequence on the client's VMs).</summary>
    Task<ApiResponse<ClientActionResultDto>> RunClientActionAsync(string code, ClientActionKind action, string? confirmCode = null, CancellationToken ct = default);

    /// <summary>Operation in progress on the client (null: none).</summary>
    Task<ApiResponse<ClientLockStateDto>> GetClientLockAsync(string code, CancellationToken ct = default);

    /// <summary>.rdp file of a client's VM (address read by the QEMU agent, never a password).</summary>
    Task<ApiResponse<ClientRdpFileDto>> GetClientRdpFileAsync(string code, int vmId, CancellationToken ct = default);
}
