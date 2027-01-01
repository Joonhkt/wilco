using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Corbeille ---
    Task<ApiResponse<IReadOnlyList<TrashItemDto>>> GetTrashAsync(CancellationToken ct = default);
    Task<ApiResponse<TrashRestoreResultDto>> RestoreTrashItemAsync(long id, CancellationToken ct = default);
    Task<ApiResponse<bool>> EraseTrashItemAsync(long id, CancellationToken ct = default);
    Task<ApiResponse<int>> EmptyTrashAsync(long? through = null, CancellationToken ct = default);
}
