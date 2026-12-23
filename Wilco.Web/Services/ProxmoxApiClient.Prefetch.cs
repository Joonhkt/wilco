using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Prefetch of the next click (performance) ---

    public Task<ApiResponse<int>> PrefetchAsync(PrefetchRequest request, CancellationToken ct = default) => PostAsync<int>("/prefetch", request, ct);
}
