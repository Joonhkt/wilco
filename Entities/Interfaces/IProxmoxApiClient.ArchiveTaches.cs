using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Task archive: slices of the task lists ("Show older tasks") ---

    /// <summary>Tasks page: one slice (running and recent without a marker, otherwise the finished ones older than the marker).</summary>
    Task<ApiResponse<TaskPageDto>> GetTaskPageAsync(TaskCursor? older = null, CancellationToken ct = default);

    /// <summary>Tasks tab of a VM: one slice of its tasks (including those before a migration).</summary>
    Task<ApiResponse<TaskPageDto>> GetGuestTaskPageAsync(string datacenterId, int vmId, TaskCursor? older = null, CancellationToken ct = default);

    /// <summary>Page of a deleted VM: one slice of the tasks of its last life, kept by wilco.</summary>
    Task<ApiResponse<TaskPageDto>> GetGoneGuestTaskPageAsync(string datacenterId, int vmId, TaskCursor? older = null, CancellationToken ct = default);

    /// <summary>"Its life" for a VM: its Proxmox tasks and its wilco operations, from its creation to its deletion (<paramref name="gone" />).</summary>
    Task<ApiResponse<GuestLifeStoryDto>> GetGuestLifeStoryAsync(string datacenterId, int vmId, bool gone, CancellationToken ct = default);
}
