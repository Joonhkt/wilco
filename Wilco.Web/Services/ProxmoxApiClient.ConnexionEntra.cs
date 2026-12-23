using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Sign-in with the team's Entra ID (Integrations) ---

    public Task<ApiResponse<EntraAppStateDto>> GetEntraAppAsync(CancellationToken ct = default) =>
        GetAsync<EntraAppStateDto>("/connexion/entra", ct);

    public Task<ApiResponse<TeamsAppPackageDto>> GetTeamsAppAsync(CancellationToken ct = default) =>
        GetAsync<TeamsAppPackageDto>("/integrations/entra/teams-app", ct);

    public Task<ApiResponse<EntraAppStateDto>> EntraAppSignInAsync(CancellationToken ct = default) =>
        SendApiAsync<EntraAppStateDto>(() => http.PostAsync(Url("/connexion/entra/signin"), null, ct), ct);

    public Task<ApiResponse<EntraAppStateDto>> EntraAppRunAsync(bool again = false, CancellationToken ct = default) =>
        SendApiAsync<EntraAppStateDto>(() => http.PostAsync(Url(again ? "/connexion/entra/run?again=true" : "/connexion/entra/run"), null, ct), ct);

    public Task<ApiResponse<EntraAppStateDto>> EntraAppAnswerAsync(bool replace, string? confirm, CancellationToken ct = default) =>
        SendApiAsync<EntraAppStateDto>(() => http.PostAsync(Url("/connexion/entra/run?again=true&choice=" + (replace ? "replace&confirm=" + Uri.EscapeDataString(confirm ?? "") : "share")),
            null, ct), ct);

    public Task<ApiResponse<EntraAppStateDto>> SetEntraAppTagAsync(string? tag, CancellationToken ct = default) =>
        SendApiAsync<EntraAppStateDto>(() => http.PutAsJsonAsync(Url("/connexion/entra/tag"), new EntraAppTagRequest { Tag = tag }, _PostOptions, ct), ct);

    public Task<ApiResponse<EntraAppDisconnectDto>> EntraAppDisconnectAsync(bool people, CancellationToken ct = default) =>
        SendApiAsync<EntraAppDisconnectDto>(() => http.PostAsync(Url(people ? "/connexion/entra/disconnect?people=true" : "/connexion/entra/disconnect"), null, ct), ct);
}
