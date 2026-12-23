using Entities.Models;

namespace Entities.Interfaces;

/// <summary>Connectors outside the stack: "Add a production".</summary>
public partial interface IProxmoxApiClient
{
    Task<ApiResponse<ConnecteursDto>> GetConnecteursAsync(CancellationToken ct = default);

    /// <summary>New enrollment; <paramref name="coeur" />: https address of wilco as seen by the admin (put in the command).</summary>
    Task<ApiResponse<AjouterProdDto>> AjouterProdAsync(AjouterProdRequest request, string coeur, CancellationToken ct = default);

    /// <summary>Pairing without a passkey (setting off): the admin armed on the production's datacenters.</summary>
    Task<ApiResponse<ConnecteurDto>> LierConnecteurAsync(string id, CancellationToken ct = default);

    Task<ApiResponse<PasskeyChallengeDto>> DefiLiaisonConnecteurAsync(string id, CancellationToken ct = default);

    Task<ApiResponse<ConnecteurDto>> LierConnecteurParPasskeyAsync(string id, PasskeyResponseRequest request, CancellationToken ct = default);

    /// <summary>Rotation of the core key: prepares the next key and returns the challenge that an admin's passkey signs.</summary>
    Task<ApiResponse<PasskeyChallengeDto>> DefiCleCoeurAsync(CancellationToken ct = default);

    /// <summary>Changes the core key (signed by the passkey when the setting requires it; otherwise <paramref name="request" /> empty).</summary>
    Task<ApiResponse<CleCoeurDto>> RenouvelerCleCoeurAsync(PasskeyResponseRequest? request, CancellationToken ct = default);

    /// <summary>Cancels an enrollment in progress or removes a paired connector.</summary>
    Task<ApiResponse<ConnecteurDto>> RetirerConnecteurAsync(string id, CancellationToken ct = default);
}
