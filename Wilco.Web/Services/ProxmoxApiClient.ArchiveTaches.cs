using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Task archive: slices of the task lists ("Show older tasks") ---

    public Task<ApiResponse<TaskPageDto>> GetTaskPageAsync(TaskCursor? older = null, CancellationToken ct = default) =>
        GetAsync<TaskPageDto>("/tasks/page" + Older(older, "?"), ct);

    public Task<ApiResponse<TaskPageDto>> GetGuestTaskPageAsync(string datacenterId, int vmId, TaskCursor? older = null, CancellationToken ct = default) =>
        GetAsync<TaskPageDto>($"/tasks/guests/{E(datacenterId)}/{vmId.ToString(CultureInfo.InvariantCulture)}" + Older(older, "?"), ct);

    public Task<ApiResponse<TaskPageDto>> GetGoneGuestTaskPageAsync(string datacenterId, int vmId, TaskCursor? older = null, CancellationToken ct = default) =>
        GetAsync<TaskPageDto>($"/tasks/guests/{E(datacenterId)}/{vmId.ToString(CultureInfo.InvariantCulture)}/gone" + Older(older, "?"), ct);

    public Task<ApiResponse<GuestLifeStoryDto>> GetGuestLifeStoryAsync(string datacenterId, int vmId, bool gone, CancellationToken ct = default) =>
        GetAsync<GuestLifeStoryDto>($"/tasks/guests/{E(datacenterId)}/{vmId.ToString(CultureInfo.InvariantCulture)}" + (gone ? "/gone/life" : "/life"), ct);

    private static string Older(TaskCursor? older, string separator) =>
        older is null ? "" : $"{separator}before={older.Before.ToString(CultureInfo.InvariantCulture)}&upid={E(older.Upid)}";
}
