using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Updates of PBS servers (Reports › Updates, after the datacenters) ---

    /// <summary>Pending apt packages of a PBS server, its version and its kernel.</summary>
    Task<ApiResponse<PbsUpdatesDto>> GetPbsUpdatesAsync(string id, CancellationToken ct = default);

    /// <summary>History of a PBS: the server over 24 h, the usage of each datastore over 30 days.</summary>
    Task<ApiResponse<PbsHistoryDto>> GetPbsHistoryAsync(string id, CancellationToken ct = default);
}
