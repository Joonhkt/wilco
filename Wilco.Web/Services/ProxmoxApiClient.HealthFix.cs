using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    /// <summary>Diagnosis of a Health item ("Set up" window): cause and chosen action.</summary>
    public Task<ApiResponse<HealthFixDto>> GetHealthFixAsync(string targetId, string check, string? subject, string? shown = null,
        bool light = false, CancellationToken ct = default) =>
        GetAsync<HealthFixDto>($"/health/fix/{E(check)}/{FixSubject(subject)}?target={E(targetId)}{(shown is null ? "" : $"&shown={E(shown)}")}{(light ? "&light=true" : "")}", ct);

    /// <summary>Light diagnoses of the rows of a Health block (verb of the "Set up" button), in one call.</summary>
    public Task<ApiResponse<List<HealthFixDto>>> GetHealthFixRowsAsync(string targetId, CancellationToken ct = default) =>
        GetAsync<List<HealthFixDto>>($"/health/fix-rows?target={E(targetId)}", ct);

    /// <summary>Action for a Health item, then its check run again by the API.</summary>
    public Task<ApiResponse<OperationResult>> ApplyHealthFixAsync(string targetId, string check, string? subject, string? shown,
        CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/health/fix/{E(check)}/{FixSubject(subject)}?target={E(targetId)}", new HealthFixRequest { Shown = shown }, ct);

    /// <summary>"Set up root 2FA", step 1: secret drawn by the API, shown only once.</summary>
    public Task<ApiResponse<RootTotpSecretDto>> StartRootTotpAsync(string targetId, CancellationToken ct = default) =>
        PostAsync<RootTotpSecretDto>($"/health/root-totp/secret?target={E(targetId)}", new { }, ct);

    /// <summary>"Set up root 2FA", step 2: TOTP set, recovery codes returned only once.</summary>
    public Task<ApiResponse<RootTotpResultDto>> ApplyRootTotpAsync(string targetId, RootTotpRequest request, CancellationToken ct = default) =>
        PostAsync<RootTotpResultDto>($"/health/root-totp?target={E(targetId)}", request, ct);

    /// <summary>Object of the check in the address ("nœud/disque" keeps its slash); "-" without an object.</summary>
    private static string FixSubject(string? subject) =>
        string.IsNullOrEmpty(subject) ? "-" : string.Join('/', subject.Split('/').Select(Uri.EscapeDataString));
}
