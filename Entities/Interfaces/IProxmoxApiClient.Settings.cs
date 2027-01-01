using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Settings ---
    Task<ApiResponse<IReadOnlyList<SettingDto>>> GetSettingsAsync(CancellationToken ct = default);
    Task<ApiResponse<SettingDto>> SaveSettingAsync(string key, string value, string? expected = null, PasskeyResponseRequest? signature = null,
        CancellationToken ct = default);

    /// <summary>Challenge to sign with an administrator passkey to switch off "Production arming by passkey".</summary>
    Task<ApiResponse<PasskeyChallengeDto>> ProductionPasskeyOffChallengeAsync(CancellationToken ct = default);

    /// <summary>Schedules that go on, and those to sign, once "Production arming by passkey" is on.</summary>
    Task<ApiResponse<PasskeySchedulesDto>> ProductionPasskeySchedulesAsync(CancellationToken ct = default);

    Task<ApiResponse<SettingDto>> ResetSettingAsync(string key, CancellationToken ct = default);

    // Management group only, for the "Set the costs" function (without "Adjust settings").
    Task<ApiResponse<IReadOnlyList<SettingDto>>> GetPilotageSettingsAsync(CancellationToken ct = default);
    Task<ApiResponse<SettingDto>> SavePilotageSettingAsync(string key, string value, string? expected = null, CancellationToken ct = default);
    Task<ApiResponse<SettingDto>> ResetPilotageSettingAsync(string key, CancellationToken ct = default);

    /// <summary>Values of the public settings (key → value), readable by any signed-in person.</summary>
    Task<ApiResponse<Dictionary<string, string>>> GetPublicSettingsAsync(CancellationToken ct = default);
}
