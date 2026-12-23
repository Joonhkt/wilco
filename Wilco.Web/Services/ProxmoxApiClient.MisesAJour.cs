using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Updates of the PBS servers ---

    public Task<ApiResponse<PbsUpdatesDto>> GetPbsUpdatesAsync(string id, CancellationToken ct = default) =>
        GetAsync<PbsUpdatesDto>($"/pbs/{E(id)}/updates", ct);

    public Task<ApiResponse<PbsHistoryDto>> GetPbsHistoryAsync(string id, CancellationToken ct = default) =>
        GetAsync<PbsHistoryDto>($"/pbs/{E(id)}/history", ct);
}
