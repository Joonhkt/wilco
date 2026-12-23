using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Planificateur d'actions (Outils) ---

    Task<ApiResponse<IReadOnlyList<ActionScheduleDto>>> GetActionSchedulesAsync(string? datacenterId = null, CancellationToken ct = default);
    Task<ApiResponse<ActionScheduleDto>> GetActionScheduleAsync(int id, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<ActionAgendaItemDto>>> GetActionAgendaAsync(DateTimeOffset from, DateTimeOffset to, string? datacenterId = null, int? vmId = null, CancellationToken ct = default);
    Task<ApiResponse<ActionScheduleDto>> CreateActionScheduleAsync(ActionScheduleRequest request, CancellationToken ct = default);
    Task<ApiResponse<ActionScheduleDto>> UpdateActionScheduleAsync(int id, ActionScheduleRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> DeleteActionScheduleAsync(int id, CancellationToken ct = default);
    Task<ApiResponse<ActionScheduleDto>> SetActionScheduleActiveAsync(int id, bool active, CancellationToken ct = default);

    /// <summary>"Run now": starts the scheduled action right away, under the person's identity.</summary>
    Task<ApiResponse<JobDto>> RunActionScheduleNowAsync(int id, CancellationToken ct = default);
}
