using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Team Entra ID connection (Integrations): application created by wilco ---

    Task<ApiResponse<EntraAppStateDto>> GetEntraAppAsync(CancellationToken ct = default);

    /// <summary>Teams app for personal notifications (zip to upload in the Teams admin center).</summary>
    Task<ApiResponse<TeamsAppPackageDto>> GetTeamsAppAsync(CancellationToken ct = default);

    Task<ApiResponse<EntraAppStateDto>> EntraAppSignInAsync(CancellationToken ct = default);
    /// <summary>Remaining steps; <paramref name="again" /> ("Retry"): application applied again (addresses, name) then tested.</summary>
    Task<ApiResponse<EntraAppStateDto>> EntraAppRunAsync(bool again = false, CancellationToken ct = default);

    /// <summary>Answer to "This Entra application is already used by …": share, or replace (<paramref name="confirm" />: the address of the other installation).</summary>
    Task<ApiResponse<EntraAppStateDto>> EntraAppAnswerAsync(bool replace, string? confirm, CancellationToken ct = default);

    /// <summary>Label of the installation (empty: the shared application).</summary>
    Task<ApiResponse<EntraAppStateDto>> SetEntraAppTagAsync(string? tag, CancellationToken ct = default);

    /// <summary>"Disconnect": wilco forgets the connection; <paramref name="people" />: also removes the accounts that came through it.</summary>
    Task<ApiResponse<EntraAppDisconnectDto>> EntraAppDisconnectAsync(bool people, CancellationToken ct = default);
}
