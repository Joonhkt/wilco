using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Settings ---

    public Task<ApiResponse<IReadOnlyList<SettingDto>>> GetSettingsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<SettingDto>>("/settings", ct);

    public Task<ApiResponse<SettingDto>> SaveSettingAsync(string key, string value, string? expected = null, CancellationToken ct = default) =>
        SendApiAsync<SettingDto>(() => http.PutAsJsonAsync(Url($"/settings/{E(key)}"), new SettingUpdateRequest { Value = value, ExpectedValue = expected }, _PostOptions, ct), ct);

    public Task<ApiResponse<SettingDto>> ResetSettingAsync(string key, CancellationToken ct = default) =>
        SendApiAsync<SettingDto>(() => http.DeleteAsync(Url($"/settings/{E(key)}"), ct), ct);

    public Task<ApiResponse<IReadOnlyList<SettingDto>>> GetPilotageSettingsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<SettingDto>>("/settings/pilotage", ct);

    public Task<ApiResponse<SettingDto>> SavePilotageSettingAsync(string key, string value, string? expected = null, CancellationToken ct = default) =>
        SendApiAsync<SettingDto>(() => http.PutAsJsonAsync(Url($"/settings/pilotage/{E(key)}"), new SettingUpdateRequest { Value = value, ExpectedValue = expected }, _PostOptions, ct),
            ct);

    public Task<ApiResponse<SettingDto>> ResetPilotageSettingAsync(string key, CancellationToken ct = default) =>
        SendApiAsync<SettingDto>(() => http.DeleteAsync(Url($"/settings/pilotage/{E(key)}"), ct), ct);

    public Task<ApiResponse<Dictionary<string, string>>> GetPublicSettingsAsync(CancellationToken ct = default) =>
        GetAsync<Dictionary<string, string>>("/settings/public", ct);
}
