using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Cloud-init templates (ISOs and images page) ---

    /// <summary>Completes a template (cloud-init drive, agent, serial console).</summary>
    Task<ApiResponse<OperationResult>> FixCloudTemplateAsync(string datacenterId, int vmId, CancellationToken ct = default);
}
