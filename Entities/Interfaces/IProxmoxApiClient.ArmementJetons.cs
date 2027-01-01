using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Arming request from an API token, approved through a link ---

    Task<ApiResponse<TokenArmingRequestDto>> GetTokenArmingRequestAsync(string datacenterId, long id, CancellationToken ct = default);

    /// <summary>Grants (<paramref name="grant" />) or refuses the request.</summary>
    Task<ApiResponse<TokenArmingRequestDto>> DecideTokenArmingRequestAsync(string datacenterId, long id, bool grant, CancellationToken ct = default);

    /// <summary>Response coming from the Teams card button: the signed link is verified again by the API for the signed-in person.</summary>
    Task<ApiResponse<TokenArmingRequestDto>> DecideTokenArmingRequestByLinkAsync(string datacenterId, long id, bool grant, string link, CancellationToken ct = default);

    /// <summary>Request on a target: datacenter (its id), PBS server (its id) or client (its code), through that target's routes.</summary>
    Task<ApiResponse<TokenArmingRequestDto>> GetTargetArmingRequestAsync(TokenArmingTarget kind, string targetId, long id, CancellationToken ct = default);

    /// <summary>
    ///     Grants or refuses a request on a target; <paramref name="link" />: signed link of the Teams card, verified again by the API;
    ///     <paramref name="signature" />: passkey that signs the challenge of a first call on a production armed by passkey.
    /// </summary>
    Task<ApiResponse<TokenArmingRequestDto>> DecideTargetArmingRequestAsync(TokenArmingTarget kind, string targetId, long id, bool grant, string? link,
        PasskeyResponseRequest? signature = null, CancellationToken ct = default);
}
