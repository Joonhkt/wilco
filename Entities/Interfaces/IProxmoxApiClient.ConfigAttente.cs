using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Pending config changes (VM page) ---

    /// <summary>"Keep current": cancels the pending config change of this key (revert).</summary>
    Task<ApiResponse<OperationResult>> RevertPendingConfigAsync(string datacenterId, int vmId, string key, CancellationToken ct = default);
}
