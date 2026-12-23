using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Prefetch of the next click ---

    Task<ApiResponse<int>> PrefetchAsync(PrefetchRequest request, CancellationToken ct = default);
}
