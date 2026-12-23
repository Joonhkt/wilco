using Entities.Models;

namespace Entities.Interfaces;

/// <summary>Client management: checks of a client read in the background, "Check".</summary>
public partial interface IProxmoxApiClient
{
    /// <summary>Client checks as read in the background (never a call to the connectors when the page opens).</summary>
    Task<ApiResponse<ClientChecksDto>> GetClientChecksAsync(string code, CancellationToken ct = default);

    /// <summary>Runs the check (Semaphore templates for the VPN and the firewall rules), then returns the checks read again.</summary>
    Task<ApiResponse<ClientChecksDto>> CheckClientAsync(string code, ClientCheckScope scope, CancellationToken ct = default);
}
