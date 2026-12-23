using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Pending config changes (VM page) ---

    public Task<ApiResponse<OperationResult>> RevertPendingConfigAsync(string datacenterId, int vmId, string key, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PostAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/pending/revert"), new PendingRevertRequest(key), _PostOptions, ct), ct);
}
