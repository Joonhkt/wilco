using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Passkeys: My account › Passkeys, arming of a production action through a signed scope ---

    Task<ApiResponse<PasskeysDto>> GetMyPasskeysAsync(CancellationToken ct = default);
    Task<ApiResponse<PasskeyChallengeDto>> PasskeyRegisterChallengeAsync(string name, CancellationToken ct = default);
    Task<ApiResponse<PasskeyDto>> PasskeyRegisterAsync(PasskeyResponseRequest request, CancellationToken ct = default);
    Task<ApiResponse<PasskeyDto>> RenameMyPasskeyAsync(string id, string name, CancellationToken ct = default);
    Task<ApiResponse<bool>> DeleteMyPasskeyAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<PasskeyChallengeDto>> PasskeyCountersignChallengeAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<PasskeyDto>> PasskeyCountersignAsync(PasskeyResponseRequest request, CancellationToken ct = default);
    Task<ApiResponse<PasskeyChallengeDto>> PasskeyProtectionChallengeAsync(string datacenterId, CancellationToken ct = default);
    Task<ApiResponse<PasskeyChallengeDto>> PasskeyArmChallengeAsync(string datacenterId, PasskeyScopeRequest scope, CancellationToken ct = default);
    Task<ApiResponse<PasskeyChallengeDto>> PasskeyJobChallengeAsync(string datacenterId, PasskeyJobChallengeRequest request, CancellationToken ct = default);

    /// <summary>Challenge to open the screen or the terminal of a VM; no data: nothing to sign.</summary>
    Task<ApiResponse<PasskeyChallengeDto>> PasskeyConsoleChallengeAsync(string datacenterId, int vmId, ConsolePasskeyRequest request, CancellationToken ct = default);
    Task<ApiResponse<PasskeyOpeningDto>> PasskeyConsoleAsync(string datacenterId, int vmId, PasskeyResponseRequest request, CancellationToken ct = default);
    Task<ApiResponse<PasskeyChallengeDto>> PasskeyClientConsoleChallengeAsync(string code, int vmId, CancellationToken ct = default);
    Task<ApiResponse<PasskeyOpeningDto>> PasskeyClientConsoleAsync(string code, int vmId, PasskeyResponseRequest request, CancellationToken ct = default);

    /// <summary>Challenge to download files of a backup; no data: nothing to sign.</summary>
    Task<ApiResponse<PasskeyChallengeDto>> PasskeyBackupFilesChallengeAsync(string datacenterId, int vmId, BackupFilesPasskeyRequest request, CancellationToken ct = default);
    Task<ApiResponse<PasskeyOpeningDto>> PasskeyBackupFilesAsync(string datacenterId, int vmId, PasskeyResponseRequest request, CancellationToken ct = default);
    Task<ApiResponse<ArmingStatusDto>> PasskeyArmAsync(string datacenterId, PasskeyResponseRequest request, CancellationToken ct = default);
}
