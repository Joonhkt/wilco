using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Planificateur d'actions (Outils) ---

    public Task<ApiResponse<IReadOnlyList<ActionScheduleDto>>> GetActionSchedulesAsync(string? datacenterId = null, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ActionScheduleDto>>("/action-planner" + (string.IsNullOrEmpty(datacenterId) ? "" : $"?datacenterId={E(datacenterId)}"), ct);

    public Task<ApiResponse<ActionScheduleDto>> GetActionScheduleAsync(int id, CancellationToken ct = default) =>
        GetAsync<ActionScheduleDto>($"/action-planner/{PlanId(id)}", ct);

    public Task<ApiResponse<IReadOnlyList<ActionAgendaItemDto>>> GetActionAgendaAsync(DateTimeOffset from, DateTimeOffset to, string? datacenterId = null,
        int? vmId = null, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ActionAgendaItemDto>>($"/action-planner/agenda?from={E(from.ToString("O", CultureInfo.InvariantCulture))}"
                                                     + $"&to={E(to.ToString("O", CultureInfo.InvariantCulture))}"
                                                     + (string.IsNullOrEmpty(datacenterId) ? "" : $"&datacenterId={E(datacenterId)}")
                                                     + (vmId is { } vm ? $"&vmId={vm.ToString(CultureInfo.InvariantCulture)}" : ""), ct);

    public Task<ApiResponse<ActionScheduleDto>> CreateActionScheduleAsync(ActionScheduleRequest request, CancellationToken ct = default) =>
        PostAsync<ActionScheduleDto>("/action-planner", request, ct);

    public Task<ApiResponse<ActionScheduleDto>> UpdateActionScheduleAsync(int id, ActionScheduleRequest request, CancellationToken ct = default) =>
        PutAsync<ActionScheduleDto>($"/action-planner/{PlanId(id)}", request, ct);

    public Task<ApiResponse<bool>> DeleteActionScheduleAsync(int id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/action-planner/{PlanId(id)}"), ct), ct);

    public Task<ApiResponse<ActionScheduleDto>> SetActionScheduleActiveAsync(int id, bool active, CancellationToken ct = default) =>
        PostAsync<ActionScheduleDto>($"/action-planner/{PlanId(id)}/{(active ? "resume" : "pause")}", new { }, ct);

    public Task<ApiResponse<JobDto>> RunActionScheduleNowAsync(int id, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/action-planner/{PlanId(id)}/run-now", new { }, ct);

    private static string PlanId(int id) => id.ToString(CultureInfo.InvariantCulture);
}
