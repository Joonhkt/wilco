using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Nouvelle VM (inventaire) ---

    public Task<ApiResponse<NewVmOptionsDto>> GetNewVmOptionsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<NewVmOptionsDto>($"/datacenters/{E(datacenterId)}/new-vm/options", ct);

    public Task<ApiResponse<NewVmCheckDto>> CheckNewVmIpAsync(string datacenterId, string vnet, int octet, string? node = null, CancellationToken ct = default) =>
        GetAsync<NewVmCheckDto>($"/datacenters/{E(datacenterId)}/new-vm/check?vnet={E(vnet)}&octet={octet.ToString(CultureInfo.InvariantCulture)}"
                                + (string.IsNullOrEmpty(node) ? "" : $"&node={E(node)}"), ct);

    public Task<ApiResponse<JobDto>> CreateVmAsync(string datacenterId, NewVmRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/new-vm", request, ct);

    public Task<ApiResponse<JobDto>> CreateContainerAsync(string datacenterId, NewLxcRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/new-vm/lxc", request, ct);

    public Task<ApiResponse<HelperScriptCatalogDto>> GetHelperScriptsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<HelperScriptCatalogDto>($"/datacenters/{E(datacenterId)}/new-vm/helper-scripts", ct);

    public Task<ApiResponse<JobDto>> LaunchHelperScriptAsync(string datacenterId, HelperScriptRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/new-vm/helper-script", request, ct);
}
