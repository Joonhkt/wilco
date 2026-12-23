using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Availability (SLA) ---

    public Task<ApiResponse<AvailabilityReportDto>> GetAvailabilityAsync(string? id = null, CancellationToken ct = default) =>
        GetAsync<AvailabilityReportDto>(id is null ? "/availability" : $"/availability?id={E(id)}", ct);
}
