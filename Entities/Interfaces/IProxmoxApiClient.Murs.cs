using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Wall screens: the main wall (/wall) and the others (/wall/<name>) ---
    Task<ApiResponse<IReadOnlyList<WallDto>>> GetWallsAsync(CancellationToken ct = default);
    /// <summary>Charts, disks and services of a wall, read separately from the dashboard (GET /wall-extras).</summary>
    Task<ApiResponse<WallExtras>> GetWallExtrasAsync(CancellationToken ct = default);

    /// <summary>The same measurements, with the long charts of Graphs ("day", "week").</summary>
    Task<ApiResponse<WallExtras>> GetWallExtrasAsync(IReadOnlyList<string> windows, CancellationToken ct = default);

    Task<ApiResponse<WallDto>> GetWallAsync(string name, CancellationToken ct = default);
    Task<ApiResponse<WallDto>> CreateWallAsync(WallSaveRequest request, CancellationToken ct = default);
    Task<ApiResponse<WallDto>> SaveWallAsync(string name, WallSaveRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> DeleteWallAsync(string name, CancellationToken ct = default);
    Task<ApiResponse<WallDto>> DuplicateWallAsync(string name, CancellationToken ct = default);

    // --- Wall display links: the TV without signing in (/tv#token) ---
    Task<ApiResponse<IReadOnlyList<WallLinkDto>>> GetWallLinksAsync(string name, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyDictionary<int, int>>> GetWallLinkCountsAsync(CancellationToken ct = default);
    Task<ApiResponse<WallLinkCreatedDto>> CreateWallLinkAsync(string name, WallLinkCreateRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> RevokeWallLinkAsync(string name, long id, CancellationToken ct = default);
}
