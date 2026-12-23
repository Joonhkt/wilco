using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    /// <summary>Diagnosis of a Health item ("Set up" window): cause and chosen action.</summary>
    Task<ApiResponse<HealthFixDto>> GetHealthFixAsync(string targetId, string check, string? subject, string? shown = null, bool light = false,
        CancellationToken ct = default);

    /// <summary>Light diagnoses of the rows of a Health block (verb of the "Set up" button), in one call.</summary>
    Task<ApiResponse<List<HealthFixDto>>> GetHealthFixRowsAsync(string targetId, CancellationToken ct = default);

    /// <summary>Action for a Health item, then its check run again by the API.</summary>
    Task<ApiResponse<OperationResult>> ApplyHealthFixAsync(string targetId, string check, string? subject, string? shown, CancellationToken ct = default);

    /// <summary>"Set up root 2FA", step 1: secret drawn by the API, shown only once.</summary>
    Task<ApiResponse<RootTotpSecretDto>> StartRootTotpAsync(string targetId, CancellationToken ct = default);

    /// <summary>"Set up root 2FA", step 2: TOTP set, recovery codes returned only once.</summary>
    Task<ApiResponse<RootTotpResultDto>> ApplyRootTotpAsync(string targetId, RootTotpRequest request, CancellationToken ct = default);
}
