using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Settings ---

    public Task<ApiResponse<IReadOnlyList<SettingDto>>> GetSettingsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<SettingDto>>("/settings", ct);

    public Task<ApiResponse<SettingDto>> SaveSettingAsync(string key, string value, string? expected = null, PasskeyResponseRequest? signature = null,
        CancellationToken ct = default) =>
        SendApiAsync<SettingDto>(() => http.PutAsJsonAsync(Url($"/settings/{E(key)}"),
            new SettingUpdateRequest { Value = value, ExpectedValue = expected, Signature = signature }, _PostOptions, ct), ct);

    public Task<ApiResponse<PasskeyChallengeDto>> ProductionPasskeyOffChallengeAsync(CancellationToken ct = default) =>
        PostAsync<PasskeyChallengeDto>("/settings/production-passkey/challenge", new { }, ct);

    public Task<ApiResponse<PasskeySchedulesDto>> ProductionPasskeySchedulesAsync(CancellationToken ct = default) =>
        GetAsync<PasskeySchedulesDto>("/settings/production-passkey/schedules", ct);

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
