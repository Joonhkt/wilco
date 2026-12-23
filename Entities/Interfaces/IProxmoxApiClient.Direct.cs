using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Live: chart window remembered per person; the measurements arrive through the live hub (LiveClient) ---

    /// <summary>The person's window: their choice, the one from the Settings, the one in effect (minutes).</summary>
    Task<ApiResponse<MyLiveWindowDto>> GetMyLiveWindowAsync(CancellationToken ct = default);

    /// <summary>Remembers the chosen window (5, 15 or 60 min); null: the one from the Settings.</summary>
    Task<ApiResponse<MyLiveWindowDto>> SetMyLiveWindowAsync(int? minutes, CancellationToken ct = default);
}
