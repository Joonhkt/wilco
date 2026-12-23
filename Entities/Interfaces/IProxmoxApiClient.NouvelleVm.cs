using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Nouvelle VM (inventaire) ---

    /// <summary>VNets (start of the IP and last suggested number), nodes, storages, ISOs and suggested values for "New VM…".</summary>
    Task<ApiResponse<NewVmOptionsDto>> GetNewVmOptionsAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>
    ///     Checks the last number of the IP on a VNet: VM number derived from the IP, short refusal (who holds the address); if free, pinged from
    ///     <paramref name="node" />.
    /// </summary>
    Task<ApiResponse<NewVmCheckDto>> CheckNewVmIpAsync(string datacenterId, string vnet, int octet, string? node = null, CancellationToken ct = default);

    /// <summary>Creates the empty VM (job: creation from the ISO, start).</summary>
    Task<ApiResponse<JobDto>> CreateVmAsync(string datacenterId, NewVmRequest request, CancellationToken ct = default);

    /// <summary>Creates an LXC (job: template downloaded if missing, container created, start).</summary>
    Task<ApiResponse<JobDto>> CreateContainerAsync(string datacenterId, NewLxcRequest request, CancellationToken ct = default);

    /// <summary>Stored Helper-Scripts catalog (read again in the background every night, never on opening).</summary>
    Task<ApiResponse<HelperScriptCatalogDto>> GetHelperScriptsAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Runs a Helper-Scripts script (job: script executed on the node, container checked).</summary>
    Task<ApiResponse<JobDto>> LaunchHelperScriptAsync(string datacenterId, HelperScriptRequest request, CancellationToken ct = default);
}
