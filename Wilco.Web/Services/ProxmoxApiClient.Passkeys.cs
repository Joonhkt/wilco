using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Passkeys ---

    public Task<ApiResponse<PasskeysDto>> GetMyPasskeysAsync(CancellationToken ct = default) => GetAsync<PasskeysDto>("/me/passkeys", ct);

    public Task<ApiResponse<PasskeyChallengeDto>> PasskeyRegisterChallengeAsync(string name, CancellationToken ct = default) =>
        PostAsync<PasskeyChallengeDto>("/me/passkeys/challenge", new PasskeyNameRequest { Name = name }, ct);

    public Task<ApiResponse<PasskeyDto>> PasskeyRegisterAsync(PasskeyResponseRequest request, CancellationToken ct = default) =>
        PostAsync<PasskeyDto>("/me/passkeys", request, ct);

    public Task<ApiResponse<PasskeyDto>> RenameMyPasskeyAsync(string id, string name, CancellationToken ct = default) =>
        SendApiAsync<PasskeyDto>(() => http.PutAsJsonAsync(Url($"/me/passkeys/{E(id)}"), new PasskeyNameRequest { Name = name }, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> DeleteMyPasskeyAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/me/passkeys/{E(id)}"), ct), ct);

    public Task<ApiResponse<PasskeyChallengeDto>> PasskeyCountersignChallengeAsync(string id, CancellationToken ct = default) =>
        PostAsync<PasskeyChallengeDto>($"/me/passkeys/{E(id)}/countersign/challenge", new { }, ct);

    public Task<ApiResponse<PasskeyDto>> PasskeyCountersignAsync(PasskeyResponseRequest request, CancellationToken ct = default) =>
        PostAsync<PasskeyDto>("/me/passkeys/countersign", request, ct);

    public Task<ApiResponse<PasskeyChallengeDto>> PasskeyProtectionChallengeAsync(string datacenterId, CancellationToken ct = default) =>
        PostAsync<PasskeyChallengeDto>($"/datacenters/{E(datacenterId)}/protection/challenge", new { }, ct);

    public Task<ApiResponse<PasskeyChallengeDto>> PasskeyArmChallengeAsync(string datacenterId, PasskeyScopeRequest scope, CancellationToken ct = default) =>
        PostAsync<PasskeyChallengeDto>($"/datacenters/{E(datacenterId)}/arming/passkey/challenge", scope, ct);

    public Task<ApiResponse<PasskeyChallengeDto>> PasskeyJobChallengeAsync(string datacenterId, PasskeyJobChallengeRequest request, CancellationToken ct = default) =>
        PostAsync<PasskeyChallengeDto>($"/datacenters/{E(datacenterId)}/arming/passkey/job-challenge", request, ct);

    public Task<ApiResponse<ArmingStatusDto>> PasskeyArmAsync(string datacenterId, PasskeyResponseRequest request, CancellationToken ct = default) =>
        PostAsync<ArmingStatusDto>($"/datacenters/{E(datacenterId)}/arming/passkey", request, ct);

    public Task<ApiResponse<PasskeyChallengeDto>> PasskeyConsoleChallengeAsync(string datacenterId, int vmId, ConsolePasskeyRequest request, CancellationToken ct = default) =>
        PostAsync<PasskeyChallengeDto>($"/datacenters/{E(datacenterId)}/guests/{vmId}/console/passkey/challenge", request, ct);

    public Task<ApiResponse<PasskeyOpeningDto>> PasskeyConsoleAsync(string datacenterId, int vmId, PasskeyResponseRequest request, CancellationToken ct = default) =>
        PostAsync<PasskeyOpeningDto>($"/datacenters/{E(datacenterId)}/guests/{vmId}/console/passkey", request, ct);

    public Task<ApiResponse<PasskeyChallengeDto>> PasskeyClientConsoleChallengeAsync(string code, int vmId, CancellationToken ct = default) =>
        PostAsync<PasskeyChallengeDto>($"/clients/{E(code)}/vms/{vmId}/console/passkey/challenge", new { }, ct);

    public Task<ApiResponse<PasskeyOpeningDto>> PasskeyClientConsoleAsync(string code, int vmId, PasskeyResponseRequest request, CancellationToken ct = default) =>
        PostAsync<PasskeyOpeningDto>($"/clients/{E(code)}/vms/{vmId}/console/passkey", request, ct);

    public Task<ApiResponse<PasskeyChallengeDto>> PasskeyBackupFilesChallengeAsync(string datacenterId, int vmId, BackupFilesPasskeyRequest request, CancellationToken ct = default) =>
        PostAsync<PasskeyChallengeDto>($"/datacenters/{E(datacenterId)}/guests/{vmId}/backup-files/passkey/challenge", request, ct);

    public Task<ApiResponse<PasskeyOpeningDto>> PasskeyBackupFilesAsync(string datacenterId, int vmId, PasskeyResponseRequest request, CancellationToken ct = default) =>
        PostAsync<PasskeyOpeningDto>($"/datacenters/{E(datacenterId)}/guests/{vmId}/backup-files/passkey", request, ct);
}
