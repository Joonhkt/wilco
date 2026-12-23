using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Availability (SLA): Reports › Availability, tiles of the node, datacenter and PBS pages ---

    /// <summary>Availability over 30 days, 90 days and 12 months; <paramref name="id" />: a single datacenter or PBS.</summary>
    Task<ApiResponse<AvailabilityReportDto>> GetAvailabilityAsync(string? id = null, CancellationToken ct = default);
}
