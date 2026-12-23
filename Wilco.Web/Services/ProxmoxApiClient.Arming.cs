using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Arming: 4-digit code to retype, then arming with this code ---

    public Task<ApiResponse<ArmingChallengeDto>> GetArmingChallengeAsync(string datacenterId, CancellationToken ct = default) =>
        PostAsync<ArmingChallengeDto>($"/datacenters/{E(datacenterId)}/arming/challenge", new { }, ct);

    public Task<ApiResponse<ArmingChallengeDto>> GetPairArmingChallengeAsync(string datacenterId, string otherId, CancellationToken ct = default) =>
        PostAsync<ArmingChallengeDto>($"/datacenters/{E(datacenterId)}/arming/challenge?with={E(otherId)}", new { }, ct);

    public Task<ApiResponse<ArmingChallengeDto>> GetGroupArmingChallengeAsync(string datacenterId, IReadOnlyList<string> otherIds, CancellationToken ct = default) =>
        PostAsync<ArmingChallengeDto>($"/datacenters/{E(datacenterId)}/arming/challenge?with={string.Join(",", otherIds.Select(E))}", new { }, ct);

    public Task<ApiResponse<ArmingChallengeDto>> GetPbsArmingChallengeAsync(string id, CancellationToken ct = default) =>
        PostAsync<ArmingChallengeDto>($"/pbs/{E(id)}/arming/challenge", new { }, ct);

    public Task<ApiResponse<ArmingChallengeDto>> GetLaboArmingChallengeAsync(CancellationToken ct = default) =>
        PostAsync<ArmingChallengeDto>("/labo/arming/challenge", new { }, ct);

    public Task<ApiResponse<ArmingStatusDto>> ArmAsync(string datacenterId, ArmRequest? request, CancellationToken ct = default) =>
        PostAsync<ArmingStatusDto>($"/datacenters/{E(datacenterId)}/arming", request ?? new ArmRequest(), ct);

    public Task<ApiResponse<ArmingStatusDto>> ArmPbsAsync(string id, ArmRequest? request, CancellationToken ct = default) =>
        PostAsync<ArmingStatusDto>($"/pbs/{E(id)}/arming", request ?? new ArmRequest(), ct);

    public Task<ApiResponse<ArmingStatusDto>> ArmLaboAsync(ArmRequest? request, CancellationToken ct = default) =>
        PostAsync<ArmingStatusDto>("/labo/arming", request ?? new ArmRequest(), ct);

    public Task<ApiResponse<ArmingStatusDto>> DisarmLaboAsync(CancellationToken ct = default) =>
        SendApiAsync<ArmingStatusDto>(() => http.DeleteAsync(Url("/labo/arming"), ct), ct);
}
