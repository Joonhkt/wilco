using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    public Task<ApiResponse<ConnecteursDto>> GetConnecteursAsync(CancellationToken ct = default) => GetAsync<ConnecteursDto>("/connecteurs", ct);

    public Task<ApiResponse<AjouterProdDto>> AjouterProdAsync(AjouterProdRequest request, string coeur, CancellationToken ct = default) =>
        PostAsync<AjouterProdDto>($"/connecteurs?coeur={Uri.EscapeDataString(coeur)}", request, ct);

    public Task<ApiResponse<ConnecteurDto>> LierConnecteurAsync(string id, CancellationToken ct = default) =>
        PostAsync<ConnecteurDto>($"/connecteurs/{Uri.EscapeDataString(id)}/lier", new { }, ct);

    public Task<ApiResponse<PasskeyChallengeDto>> DefiLiaisonConnecteurAsync(string id, CancellationToken ct = default) =>
        PostAsync<PasskeyChallengeDto>($"/connecteurs/{Uri.EscapeDataString(id)}/lier/defi", new { }, ct);

    public Task<ApiResponse<ConnecteurDto>> LierConnecteurParPasskeyAsync(string id, PasskeyResponseRequest request, CancellationToken ct = default) =>
        PostAsync<ConnecteurDto>($"/connecteurs/{Uri.EscapeDataString(id)}/lier/passkey", request, ct);

    public Task<ApiResponse<PasskeyChallengeDto>> DefiCleCoeurAsync(CancellationToken ct = default) =>
        PostAsync<PasskeyChallengeDto>("/connecteurs/cle-coeur/defi", new { }, ct);

    public Task<ApiResponse<CleCoeurDto>> RenouvelerCleCoeurAsync(PasskeyResponseRequest? request, CancellationToken ct = default) =>
        PostAsync<CleCoeurDto>("/connecteurs/cle-coeur", request ?? new PasskeyResponseRequest(), ct);

    public Task<ApiResponse<ConnecteurDto>> RetirerConnecteurAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<ConnecteurDto>(() => http.DeleteAsync(Url($"/connecteurs/{Uri.EscapeDataString(id)}"), ct), ct);
}
