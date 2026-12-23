using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Arming: 4-digit code to copy, then arming with that code ---
    // When no code is required (setting disabled, test datacenter), arming is done with a null request.

    Task<ApiResponse<ArmingChallengeDto>> GetArmingChallengeAsync(string datacenterId, CancellationToken ct = default);
    Task<ApiResponse<ArmingChallengeDto>> GetPbsArmingChallengeAsync(string id, CancellationToken ct = default);

    /// <summary>A single code to arm two datacenters in one action (Relocate: source and destination).</summary>
    Task<ApiResponse<ArmingChallengeDto>> GetPairArmingChallengeAsync(string datacenterId, string otherId, CancellationToken ct = default);

    /// <summary>A single code for this datacenter and the others (Logs): each one uses it up when arming, checked and audited one by one.</summary>
    Task<ApiResponse<ArmingChallengeDto>> GetGroupArmingChallengeAsync(string datacenterId, IReadOnlyList<string> otherIds, CancellationToken ct = default);
    Task<ApiResponse<ArmingChallengeDto>> GetLaboArmingChallengeAsync(CancellationToken ct = default);

    Task<ApiResponse<ArmingStatusDto>> ArmAsync(string datacenterId, ArmRequest? request, CancellationToken ct = default);
    Task<ApiResponse<ArmingStatusDto>> ArmPbsAsync(string id, ArmRequest? request, CancellationToken ct = default);
    Task<ApiResponse<ArmingStatusDto>> ArmLaboAsync(ArmRequest? request, CancellationToken ct = default);

    /// <summary>Disarms the Lab datacenter for the caller, before its arming ends.</summary>
    Task<ApiResponse<ArmingStatusDto>> DisarmLaboAsync(CancellationToken ct = default);
}
