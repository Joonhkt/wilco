using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- "Check rights" of a host ---

    public Task<ApiResponse<HostRightsDto>> GetNodeRightsAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<HostRightsDto>($"/host-rights/nodes/{E(datacenterId)}/{E(node)}", ct);

    public Task<ApiResponse<HostRightsDto>> GetDockerRightsAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<HostRightsDto>($"/host-rights/docker/{E(datacenterId)}/{vmId.ToString(CultureInfo.InvariantCulture)}", ct);
}
