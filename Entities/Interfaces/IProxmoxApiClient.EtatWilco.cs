using Entities.Models;

namespace Entities.Interfaces;

/// <summary>Administration › wilco status page: read-only.</summary>
public partial interface IProxmoxApiClient
{
    Task<ApiResponse<EtatWilcoDto>> GetEtatWilcoAsync(CancellationToken ct = default);

    /// <summary>Update of a production's connector in its next window (armed and audited).</summary>
    Task<ApiResponse<OperationResult>> RequestConnectorUpdateAsync(string connectorId, CancellationToken ct = default);

    /// <summary>Vault recovery code: state (never the code).</summary>
    Task<ApiResponse<CoffreSecoursEtatDto>> GetCoffreSecoursAsync(CancellationToken ct = default);

    /// <summary>New recovery code, returned this time only (armed). <paramref name="giveUp" />: context of the refusal, to accept the loss it names.</summary>
    Task<ApiResponse<CoffreSecoursCreeDto>> CreateCoffreSecoursAsync(string? giveUp = null, CancellationToken ct = default);

    /// <summary>Restore the vault with the recovery code (armed).</summary>
    Task<ApiResponse<CoffreSecoursRestaureDto>> RestoreCoffreSecoursAsync(CoffreSecoursRestaurerRequest request, CancellationToken ct = default);
}
