using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Cloud-init templates (ISOs and images page) ---

    public Task<ApiResponse<OperationResult>> FixCloudTemplateAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/cloud-templates/{vmId.ToString(CultureInfo.InvariantCulture)}/fix", new { }, ct);
}
