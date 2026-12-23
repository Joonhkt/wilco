using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- VM page: startup order ("Autostart" card) ---

    public Task<ApiResponse<GuestStartupDto>> GetGuestStartupAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestStartupDto>($"{Guest(datacenterId, vmId)}/startup", ct);

    public Task<ApiResponse<OperationResult>> SetGuestStartupAsync(string datacenterId, int vmId, GuestStartupRequest request, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/startup"), request, _PostOptions, ct), ct);

    // --- My account: My SSH keys ---

    public Task<ApiResponse<IReadOnlyList<LaboSshKeyDto>>> GetMySshKeysAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<LaboSshKeyDto>>("/me/ssh-keys", ct);

    public Task<ApiResponse<LaboSshKeyDto>> AddMySshKeyAsync(string line, CancellationToken ct = default) =>
        PostAsync<LaboSshKeyDto>("/me/ssh-keys", new LaboSshKeyRequest { Line = line }, ct);

    public Task<ApiResponse<bool>> DeleteMySshKeyAsync(long id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/me/ssh-keys/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}"), ct), ct);
}
